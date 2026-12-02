using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

public static class EntryEndpoints
{
    private static readonly string[] ExportHeaders =
    [
        "Project Name", "Task Name", "SubTask Name", "Employee Name", "Employee ID", "Unit Type", "Units Completed",
        "Start Time", "End Time", "Duration (h)", "Break (min)", "Typing Practice (min)", "Work Hours", "Date",
        "Target/h", "Units/h", "% of Target", "Reason For Low Productivity", "Status", "Entered By",
    ];

    public static void MapEntries(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/entries").WithTags("Productivity entries");

        g.MapGet("/", async (PrsDbContext db, CurrentUser me, Clock clock, DateOnly? from, DateOnly? to, int? projectId, int? taskId,
            int? employeeId, int? supervisorId, EntryStatus? status, string? q, string? department, string? code,
            string sort = "-workDate", int page = 1, int pageSize = 25, string? format = null) =>
        {
            var query = await EntryQuery.ApplyAsync(db, me,
                new EntryFilter(from, to, projectId, taskId, employeeId, supervisorId, status, q, department, code));
            query = Sort(query, sort);

            if (format == "all")
                return Results.Ok((await query.Take(5_000).Select(Mapping.EntryProjection).ToListAsync()).Select(x => x.WithMath()).ToList());
            if (Export.IsExport(format))
            {
                var rows = (await query.Take(200_000).Select(Mapping.EntryProjection).ToListAsync()).Select(x => x.WithMath());
                return Export.File("productivity-entries", ExportHeaders, rows.Select(e => new object?[]
                {
                    e.ProjectName, e.TaskName, e.SubtaskName, e.EmployeeName, e.EmployeeCode, e.UnitType.ToString(),
                    e.UnitsCompleted, e.StartTime, e.EndTime, Math.Round(e.DurationMinutes / 60.0, 2), e.BreakMinutes,
                    e.TypingPracticeMinutes, Math.Round(e.WorkMinutes / 60.0, 2), e.WorkDate, e.TargetPerHour,
                    e.UnitsPerHour, e.PercentOfTarget, e.LowReason, e.Status.ToString(), e.CreatedBy,
                }), format!);
            }

            pageSize = Math.Clamp(pageSize, 1, 200);
            var agg = await query.GroupBy(_ => 1).Select(x => new
            {
                Count = x.Count(),
                Work = x.Sum(e => e.WorkMinutes),
                Units = x.Sum(e => e.UnitsCompleted),
                Expected = x.Sum(e => e.TargetPerHour != null ? e.TargetPerHour.Value * e.WorkMinutes / 60.0 : 0),
                UnitsWithTarget = x.Sum(e => e.TargetPerHour != null ? e.UnitsCompleted : 0),
            }).FirstOrDefaultAsync();
            var items = (await query.Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize)
                .Select(Mapping.EntryProjection).ToListAsync()).Select(x => x.WithMath()).ToList();
            var totals = agg is null
                ? new EntryTotals(0, 0, 0, null)
                : new EntryTotals(agg.Count, Math.Round(agg.Work / 60.0, 2), Math.Round(agg.Units, 2),
                    agg.Expected > 0 ? Math.Round(agg.UnitsWithTarget / agg.Expected * 100, 1) : null);
            // Today's running work (not ended yet) shows on top as "In progress", so the PRS matches the current time.
            if (page <= 1 && (status is null || status == EntryStatus.InProgress))
            {
                var visible = await me.VisibleIdsAsync();
                var live = db.TaskSessions.Where(t => t.Status == "open");
                if (visible is not null) live = live.Where(t => visible.Contains(t.EmployeeId));
                if (employeeId is not null) live = live.Where(t => t.EmployeeId == employeeId);
                if (projectId is not null) live = live.Where(t => t.ProjectId == projectId);
                if (taskId is not null) live = live.Where(t => t.TaskId == taskId);
                if (from is not null) live = live.Where(t => t.LocalDate >= from);
                if (to is not null) live = live.Where(t => t.LocalDate <= to);
                if (!string.IsNullOrWhiteSpace(code)) live = live.Where(t => t.Employee.Code.Contains(code.Trim()));
                if (!string.IsNullOrWhiteSpace(q)) live = live.Where(t => t.Employee.FullName.Contains(q.Trim()));
                if (!string.IsNullOrWhiteSpace(department)) live = live.Where(t => t.Employee.Department == department);
                var inProgress = await WorkTasks.InProgressAsync(db, live, clock);
                if (inProgress.Count > 0) items = [.. inProgress, .. items];
                totals = totals with { Count = totals.Count + inProgress.Count };
            }
            return Results.Ok(new EntryListDto(new PagedResult<EntryDto>(items, totals.Count, page, pageSize), totals));
        });

        g.MapGet("/{id:int}", async (int id, PrsDbContext db, CurrentUser me, Clock clock) =>
        {
            var e = await db.Entries.Where(x => x.Id == id).Select(Mapping.EntryProjection).FirstOrDefaultAsync();
            if (e is null || !await me.CanSeeAsync(e.EmployeeId)) return Results.NotFound();
            return Results.Ok(await e.WithMath().WithActivityAsync(db, clock));
        });

        // This entry's own history (created / edited / approved / rejected / deleted) - same visibility rule as the entry itself,
        // not the full Audit Log permission, so the person it belongs to can see it too.
        g.MapGet("/{id:int}/audit", async (int id, PrsDbContext db, CurrentUser me) =>
        {
            var e = await db.Entries.Where(x => x.Id == id).Select(x => new { x.Id, x.EmployeeId }).FirstOrDefaultAsync();
            if (e is null || !await me.CanSeeAsync(e.EmployeeId)) return Results.NotFound();
            var rows = await db.AuditLogs.Where(a => a.Entity == "entry" && a.EntityId == id).OrderByDescending(a => a.Id)
                .Select(a => new AuditDto(a.Id, a.At, a.Actor == null ? "system" : a.Actor.Code + " " + a.Actor.FullName,
                    a.Action, a.Entity, a.EntityId, a.Detail)).ToListAsync();
            return Results.Ok(rows);
        });

        g.MapPost("/", async (EntryUpsert req, EntryService svc) => Results.Ok(await svc.CreateAsync(req)));
        g.MapPut("/{id:int}", async (int id, EntryUpsert req, EntryService svc) => Results.Ok(await svc.UpdateAsync(id, req)));
        g.MapDelete("/{id:int}", async (int id, EntryService svc) => { await svc.DeleteAsync(id); return Results.NoContent(); });

        g.MapPost("/review", async (ReviewRequest req, EntryService svc) => Results.Ok(new { updated = await svc.ReviewAsync(req) }))
            .RequireAuthorization(Policies.Any(Permission.ApproveProductivity));

        // Data for cascading dropdowns: project -> task -> subtask, plus employees I can log for.
        app.MapGet("/api/lookups", (PrsDbContext db, CurrentUser me, Clock clock) => LookupsAsync(db, me, clock)).WithTags("Productivity entries");
    }

    /// <summary>Projects / tasks / subtasks this person may log on, and employees they can log for (website and desktop app).</summary>
    public static async Task<LookupsDto> LookupsAsync(PrsDbContext db, CurrentUser me, Clock clock)
    {
        var user = await me.GetAsync();
        var projects = await db.Projects.Where(p => p.IsActive)
            .Include(p => p.Tasks.Where(t => t.IsActive)).ThenInclude(t => t.Subtasks.Where(s => s.IsActive))
            .OrderBy(p => p.IsInternal).ThenBy(p => p.Name).AsSplitQuery().ToListAsync();
        var emps = await (await me.ScopeEmployees(db.Employees)).Where(e => e.IsActive).OrderBy(e => e.FullName)
            .Select(e => new LookupEmployee(e.Id, e.Code, e.FullName, e.Department, e.EmploymentType)).ToListAsync();
        // Like PMP: every active project is listed (only an admin-set project limit narrows it).
        var allowed = await me.AllowedProjectIdsAsync();
        if (allowed is not null) projects = projects.Where(p => p.IsInternal || allowed.Contains(p.Id)).ToList();
        // The list is long, so this person's own projects come first: assigned ones, then ones they logged on lately.
        var today = clock.Today;
        var mine = (await db.Assignments.Where(a => a.EmployeeId == user.Id && (a.EndDate == null || a.EndDate >= today.AddDays(-62)))
                .Select(a => a.ProjectId).ToListAsync())
            .Concat(await db.Entries.Where(e => e.EmployeeId == user.Id && e.WorkDate >= today.AddDays(-62))
                .Select(e => e.ProjectId).Distinct().ToListAsync()).ToHashSet();
        projects = projects.OrderByDescending(p => mine.Contains(p.Id)).ThenBy(p => p.IsInternal).ThenBy(p => p.Name).ToList();
        var depts = await db.Employees.Where(e => e.Department != null).Select(e => e.Department!).Distinct().OrderBy(d => d).ToListAsync();
        return new LookupsDto(
            projects.Select(p => new LookupProject(p.Id, p.Name, p.Code, p.IsInternal,
                p.Tasks.OrderBy(t => t.Name).Select(t => new LookupTask(t.Id, t.Name, t.UnitType, t.TargetPerHour,
                    t.Subtasks.OrderBy(s => s.Name).Select(s => new LookupSubtask(s.Id, s.Name, s.TargetPerHour)).ToList())).ToList(), p.Client)).ToList(),
            emps, depts);
    }

    private static IQueryable<ProductivityEntry> Sort(IQueryable<ProductivityEntry> q, string sort)
    {
        var desc = sort.StartsWith('-');
        var key = sort.TrimStart('-');
        return key switch
        {
            "employeeName" => desc ? q.OrderByDescending(e => e.Employee.FullName) : q.OrderBy(e => e.Employee.FullName),
            "employeeCode" => desc ? q.OrderByDescending(e => e.Employee.Code) : q.OrderBy(e => e.Employee.Code),
            "projectName" => desc ? q.OrderByDescending(e => e.Project.Name) : q.OrderBy(e => e.Project.Name),
            "taskName" => desc ? q.OrderByDescending(e => e.Task.Name) : q.OrderBy(e => e.Task.Name),
            "unitsCompleted" => desc ? q.OrderByDescending(e => e.UnitsCompleted) : q.OrderBy(e => e.UnitsCompleted),
            "workMinutes" => desc ? q.OrderByDescending(e => e.WorkMinutes) : q.OrderBy(e => e.WorkMinutes),
            "subtaskName" => desc ? q.OrderByDescending(e => e.Subtask.Name) : q.OrderBy(e => e.Subtask.Name),
            "unitType" => desc ? q.OrderByDescending(e => e.UnitType) : q.OrderBy(e => e.UnitType),
            "startTime" => desc ? q.OrderByDescending(e => e.StartTime) : q.OrderBy(e => e.StartTime),
            "endTime" => desc ? q.OrderByDescending(e => e.EndTime) : q.OrderBy(e => e.EndTime),
            "durationMinutes" => desc ? q.OrderByDescending(e => e.DurationMinutes) : q.OrderBy(e => e.DurationMinutes),
            "status" => desc ? q.OrderByDescending(e => e.Status) : q.OrderBy(e => e.Status),
            _ => desc ? q.OrderByDescending(e => e.WorkDate).ThenByDescending(e => e.StartTime).ThenByDescending(e => e.Id)
                      : q.OrderBy(e => e.WorkDate).ThenBy(e => e.StartTime).ThenBy(e => e.Id),
        };
    }

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd HH:mm:ss", "dd-MM-yyyy"];
    private static DateOnly ParseDate(string s) =>
        DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateOnly.FromDateTime(d) : throw new FormatException($"Date '{s}' is not valid (use YYYY-MM-DD or DD/MM/YYYY).");
    private static TimeOnly ParseTime(string s)
    {
        if (s.Length > 8 && DateTime.TryParse(s, CultureInfo.InvariantCulture, out var dt)) return TimeOnly.FromDateTime(dt);
        return TimeOnly.TryParseExact(s, ["H:mm", "HH:mm", "HH:mm:ss", "H:mm:ss", "h:mm tt"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : throw new FormatException($"Time '{s}' is not valid (use HH:MM).");
    }
    private static int ParseInt(string s) => s.Length == 0 ? 0
        : int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : throw new FormatException($"'{s}' is not a whole number.");
    private static double ParseDouble(string s) => s.Length == 0 ? 0
        : double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new FormatException($"'{s}' is not a number.");
    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}
