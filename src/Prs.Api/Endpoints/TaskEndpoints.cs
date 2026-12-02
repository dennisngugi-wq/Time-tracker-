using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>The current task: see it, switch it, end it. The desktop app calls the same functions (AgentEndpoints).</summary>
public static class TaskEndpoints
{
    public static void MapWorkTask(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/task").WithTags("Current task");
        g.MapGet("/", (PrsDbContext db, CurrentUser me, Clock clock) => CurrentAsync(db, me.Id, clock));
        g.MapPost("/start", (TaskStartRequest req, PrsDbContext db, CurrentUser me, Clock clock, EntryService svc, Audit audit, double? units, string? reason) =>
            StartAsync(db, svc, clock, audit, me.Id, req, "website", units, reason));
        g.MapPost("/end", (TaskEndRequest req, PrsDbContext db, CurrentUser me, Clock clock, EntryService svc, Audit audit) =>
            EndAsync(db, svc, clock, audit, me.Id, req));
        // Correct a running task: your own, or (with "create for others") someone in your team.
        g.MapPut("/{id:int}", async (int id, TaskEditRequest req, PrsDbContext db, CurrentUser me, Clock clock, Audit audit) =>
        {
            var owner = await db.TaskSessions.Where(t => t.Id == id).Select(t => (int?)t.EmployeeId).FirstOrDefaultAsync();
            if (owner is null) return Results.NotFound();
            if (owner != me.Id && !(await me.HasAsync(Permission.CreateForOthers) && await me.CanSeeAsync(owner.Value))) return Results.NotFound();
            return await EditAsync(db, clock, audit, owner.Value, id, req);
        });
    }

    public static async Task<IResult> CurrentAsync(PrsDbContext db, int empId, Clock clock) =>
        Results.Ok(await WorkTasks.CurrentAsync(db, empId, clock.Today, clock.UtcNow));

    /// <summary>
    /// Work on this project / task / subtask from now on. If another one is running, it is saved first (with the units
    /// given, if any); if that save fails (e.g. a reason is needed), nothing changes and the errors come back.
    /// </summary>
    public static async Task<IResult> StartAsync(PrsDbContext db, EntryService svc, Clock clock, Audit audit, int empId, TaskStartRequest req,
        string via, double? units = null, string? reason = null)
    {
        if (await db.Employees.Where(e => e.Id == empId).Select(e => e.Role).FirstAsync() == Role.Admin)
            return Results.Problem("Admins are not tracked.", statusCode: 409);
        if (!await WorkTasks.ValidAsync(db, req.ProjectId, req.TaskId, req.SubtaskId))
            return Results.Problem("Choose an active project, task and subtask.", statusCode: 422);
        var now = clock.UtcNow; var today = clock.Today;
        var open = await db.TaskSessions.Where(t => t.EmployeeId == empId && t.Status == "open").OrderByDescending(t => t.StartUtc).FirstOrDefaultAsync();
        if (open is not null)
        {
            if (open.SubtaskId == req.SubtaskId)
                return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), []));
            if (open.SubtaskId is null || now - open.StartUtc < TimeSpan.FromMinutes(1))
            {
                // Nothing chosen yet (or changed straight away): this choice applies from when the task started.
                open.ProjectId = req.ProjectId; open.TaskId = req.TaskId; open.SubtaskId = req.SubtaskId; open.Source = via; open.UpdatedUtc = now;
                audit.Log("task_choose", "task", open.Id, new { req.ProjectId, req.TaskId, req.SubtaskId });
                await db.SaveChangesAsync();
                return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), []));
            }
            var errors = await WorkTasks.CloseAsync(db, svc, open, now, "switch", clock.Tz, now, units, reason, keepOpenOnError: true);
            if (errors.Count > 0) return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), errors));
        }
        var t = new TaskSession
        {
            EmployeeId = empId, LocalDate = today, ProjectId = req.ProjectId, TaskId = req.TaskId, SubtaskId = req.SubtaskId,
            StartUtc = now, Source = via, CreatedUtc = now, UpdatedUtc = now,
        };
        db.TaskSessions.Add(t);
        await db.SaveChangesAsync();
        audit.Log("task_start", "task", t.Id, new { req.ProjectId, req.TaskId, req.SubtaskId });
        await db.SaveChangesAsync();
        return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), []));
    }

    /// <summary>
    /// Fix a running task that was set wrongly: its project / task / subtask. Nothing is split or saved; it stays
    /// In progress. The start time is read-only (any StartTime sent is ignored).
    /// </summary>
    public static async Task<IResult> EditAsync(PrsDbContext db, Clock clock, Audit audit, int empId, int id, TaskEditRequest req)
    {
        var t = await db.TaskSessions.FirstOrDefaultAsync(x => x.Id == id && x.EmployeeId == empId);
        if (t is null) return Results.NotFound();
        var now = clock.UtcNow;
        var tz = clock.TzOf(await db.Employees.Where(e => e.Id == empId).Select(e => e.TimeZone).FirstAsync());
        var today = clock.TodayIn(tz);
        TaskEndResult Fail(string msg) => new(new CurrentTaskDto(null, []), [msg]);
        if (t.Status != "open") return Results.Ok(Fail("This task has already been saved to the PRS. Edit the entry instead."));
        if (!await WorkTasks.ValidAsync(db, req.ProjectId, req.TaskId, req.SubtaskId))
            return Results.Ok(Fail("Choose an active project, task and subtask."));
        var before = new { t.ProjectId, t.TaskId, t.SubtaskId, t.StartUtc };
        // The start time is read-only: it comes from the computer's records (first activity / the previous part),
        // so it can't be typed earlier or later here. Only the project / task / subtask can be corrected.
        t.ProjectId = req.ProjectId; t.TaskId = req.TaskId; t.SubtaskId = req.SubtaskId; t.UpdatedUtc = now;
        audit.Log("task_edit", "task", t.Id, new { before, after = new { req.ProjectId, req.TaskId, req.SubtaskId } });
        await db.SaveChangesAsync();
        return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), []));
    }

    /// <summary>End task: save the running task as a PRS entry now. On errors (e.g. a reason is needed) it keeps running.</summary>
    public static async Task<IResult> EndAsync(PrsDbContext db, EntryService svc, Clock clock, Audit audit, int empId, TaskEndRequest req)
    {
        var now = clock.UtcNow; var today = clock.Today;
        var open = await db.TaskSessions.Where(t => t.EmployeeId == empId && t.Status == "open").OrderByDescending(t => t.StartUtc).FirstOrDefaultAsync();
        if (open is null) return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), []));
        if (open.SubtaskId is null)
            return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), ["Choose the project, task and subtask first."]));
        var errors = await WorkTasks.CloseAsync(db, svc, open, now, "user", clock.Tz, now, req.UnitsCompleted, req.LowReason, keepOpenOnError: true);
        if (errors.Count == 0) { audit.Log("task_end", "task", open.Id, new { open.EntryId }); await db.SaveChangesAsync(); }
        return Results.Ok(new TaskEndResult(await WorkTasks.CurrentAsync(db, empId, today, now), errors));
    }
}
