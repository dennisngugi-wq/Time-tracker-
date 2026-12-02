using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

public static class ProjectEndpoints
{
    public static void MapProjects(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/projects").WithTags("Projects").RequireAuthorization(Policies.Any(Permission.ManageProjects, Permission.AssignProjects));

        g.MapGet("/", async (PrsDbContext db, Clock clock, string? q, bool? active) =>
        {
            var today = clock.Today;
            var query = db.Projects.AsQueryable();
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.Name.Contains(q) || (p.Code != null && p.Code.Contains(q)) || (p.Client != null && p.Client.Contains(q)));
            if (active is not null) query = query.Where(p => p.IsActive == active);
            var list = await query.OrderByDescending(p => p.IsActive).ThenBy(p => p.Name).Select(p => new ProjectDto(
                p.Id, p.Code, p.Name, p.Client, p.Description, p.IsInternal, p.IsActive,
                p.Tasks.Count(t => t.IsActive),
                db.Assignments.Where(a => a.ProjectId == p.Id && a.StartDate <= today && (a.EndDate == null || a.EndDate >= today))
                    .Select(a => a.EmployeeId).Distinct().Count(),
                p.CreatedAt)).ToListAsync();
            return list;
        });

        g.MapGet("/{id:int}", async (int id, PrsDbContext db, Clock clock) =>
        {
            var today = clock.Today;
            var p = await db.Projects.Include(x => x.Tasks).ThenInclude(t => t.Subtasks).FirstOrDefaultAsync(x => x.Id == id);
            if (p is null) return Results.NotFound();
            var members = await db.Assignments.Where(a => a.ProjectId == id && a.StartDate <= today && (a.EndDate == null || a.EndDate >= today))
                .Select(a => a.EmployeeId).Distinct().CountAsync();
            return Results.Ok(new ProjectDetailDto(
                new ProjectDto(p.Id, p.Code, p.Name, p.Client, p.Description, p.IsInternal, p.IsActive,
                    p.Tasks.Count(t => t.IsActive), members, p.CreatedAt),
                p.Tasks.OrderByDescending(t => t.IsActive).ThenBy(t => t.Name).Select(ToDto).ToList()));
        });

        g.MapPost("/", async (ProjectUpsert req, PrsDbContext db, Audit audit) =>
        {
            if (await ValidateProject(req, db, null) is { } bad) return bad;
            var p = new Project();
            Apply(p, req);
            db.Projects.Add(p);
            await db.SaveChangesAsync();
            audit.Log("create", "project", p.Id, new { p.Name, p.Code });
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id });
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));

        g.MapPut("/{id:int}", async (int id, ProjectUpsert req, PrsDbContext db, Audit audit) =>
        {
            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == id);
            if (p is null) return Results.NotFound();
            if (await ValidateProject(req, db, id) is { } bad) return bad;
            Apply(p, req);
            audit.Log("update", "project", id, req);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));

        // ---- Tasks ----
        g.MapPost("/{projectId:int}/tasks", async (int projectId, TaskUpsert req, PrsDbContext db, Audit audit) =>
        {
            if (!await db.Projects.AnyAsync(p => p.Id == projectId)) return Results.NotFound();
            if (await ValidateTask(req, db, projectId, null) is { } bad) return bad;
            var t = new TaskItem { ProjectId = projectId, Name = req.Name.Trim(), UnitType = req.UnitType, TargetPerHour = req.TargetPerHour, IsActive = req.IsActive };
            db.Tasks.Add(t);
            await db.SaveChangesAsync();
            // Every task gets a default subtask so it is immediately usable in the entry form.
            db.Subtasks.Add(new Subtask { TaskId = t.Id, Name = t.Name });
            audit.Log("create", "task", t.Id, new { projectId, t.Name });
            await db.SaveChangesAsync();
            return Results.Ok(new { t.Id });
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));

        g.MapPut("/tasks/{taskId:int}", async (int taskId, TaskUpsert req, PrsDbContext db, Audit audit) =>
        {
            var t = await db.Tasks.FirstOrDefaultAsync(x => x.Id == taskId);
            if (t is null) return Results.NotFound();
            if (await ValidateTask(req, db, t.ProjectId, taskId) is { } bad) return bad;
            t.Name = req.Name.Trim(); t.UnitType = req.UnitType; t.TargetPerHour = req.TargetPerHour; t.IsActive = req.IsActive;
            audit.Log("update", "task", taskId, req);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));

        // Unit types to choose from: the built-in ones plus any an admin has added to a task.
        g.MapGet("/unit-types", async (PrsDbContext db) =>
        {
            var used = await db.Tasks.Select(t => t.UnitType).Distinct().ToListAsync();
            return Results.Ok(UnitType.BuiltIn.Concat(used.Where(u => !UnitType.BuiltIn.Contains(u)).OrderBy(u => u.Value)).Select(u => u.Value).ToList());
        });

        // ---- Subtasks ----
        g.MapPost("/tasks/{taskId:int}/subtasks", async (int taskId, SubtaskUpsert req, PrsDbContext db, Audit audit) =>
        {
            if (!await db.Tasks.AnyAsync(t => t.Id == taskId)) return Results.NotFound();
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return Results.Problem("Subtask name is required.", statusCode: 400);
            if (await db.Subtasks.AnyAsync(s => s.TaskId == taskId && s.Name == name))
                return Results.Problem("This task already has a subtask with that name.", statusCode: 409);
            if (req.TargetPerHour is < 0) return Results.Problem("Target cannot be negative.", statusCode: 400);
            var s = new Subtask { TaskId = taskId, Name = name, IsActive = req.IsActive, TargetPerHour = req.TargetPerHour is > 0 ? req.TargetPerHour : null };
            db.Subtasks.Add(s);
            await db.SaveChangesAsync();
            audit.Log("create", "subtask", s.Id, new { taskId, s.Name });
            await db.SaveChangesAsync();
            return Results.Ok(new { s.Id });
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));

        g.MapPut("/subtasks/{id:int}", async (int id, SubtaskUpsert req, PrsDbContext db, Audit audit) =>
        {
            var s = await db.Subtasks.FirstOrDefaultAsync(x => x.Id == id);
            if (s is null) return Results.NotFound();
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return Results.Problem("Subtask name is required.", statusCode: 400);
            if (await db.Subtasks.AnyAsync(x => x.TaskId == s.TaskId && x.Name == name && x.Id != id))
                return Results.Problem("This task already has a subtask with that name.", statusCode: 409);
            if (req.TargetPerHour is < 0) return Results.Problem("Target cannot be negative.", statusCode: 400);
            s.Name = name; s.IsActive = req.IsActive; s.TargetPerHour = req.TargetPerHour is > 0 ? req.TargetPerHour : null;
            audit.Log("update", "subtask", id, req);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));

        // Delete a subtask nobody has used yet. Once work is logged on it, make it inactive instead (history stays).
        g.MapDelete("/subtasks/{id:int}", async (int id, PrsDbContext db, Audit audit) =>
        {
            var s = await db.Subtasks.FirstOrDefaultAsync(x => x.Id == id);
            if (s is null) return Results.NotFound();
            if (await db.Entries.AnyAsync(e => e.SubtaskId == id) || await db.TaskSessions.AnyAsync(t => t.SubtaskId == id))
                return Results.Problem("Work has been logged on this subtask, so it cannot be deleted. Make it inactive instead.", statusCode: 409);
            if (!await db.Subtasks.AnyAsync(x => x.TaskId == s.TaskId && x.Id != id))
                return Results.Problem("A task needs at least one subtask. Add another subtask first, or make the task inactive.", statusCode: 409);
            db.Subtasks.Remove(s);
            audit.Log("delete", "subtask", id, new { s.TaskId, s.Name });
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization(Policies.Any(Permission.ManageProjects));
    }

    private static TaskDto ToDto(TaskItem t) => new(t.Id, t.ProjectId, t.Name, t.UnitType, t.TargetPerHour, t.IsActive,
        t.Subtasks.OrderBy(s => s.Name).Select(s => new SubtaskDto(s.Id, s.TaskId, s.Name, s.IsActive, s.TargetPerHour)).ToList());

    private static void Apply(Project p, ProjectUpsert r)
    {
        p.Code = EmployeeEndpoints.Clean(r.Code); p.Name = r.Name.Trim(); p.Client = EmployeeEndpoints.Clean(r.Client);
        p.Description = EmployeeEndpoints.Clean(r.Description); p.IsInternal = r.IsInternal; p.IsActive = r.IsActive;
    }

    private static async Task<IResult?> ValidateProject(ProjectUpsert r, PrsDbContext db, int? id)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return Results.Problem("Project name is required.", statusCode: 400);
        var name = r.Name.Trim(); var code = EmployeeEndpoints.Clean(r.Code);
        if (await db.Projects.AnyAsync(p => p.Name == name && p.Id != id))
            return Results.Problem("A project with this name already exists.", statusCode: 409);
        if (code is not null && await db.Projects.AnyAsync(p => p.Code == code && p.Id != id))
            return Results.Problem($"Project code {code} is already used.", statusCode: 409);
        return null;
    }

    private static async Task<IResult?> ValidateTask(TaskUpsert r, PrsDbContext db, int projectId, int? id)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return Results.Problem("Task name is required.", statusCode: 400);
        if (r.TargetPerHour is < 0) return Results.Problem("Target cannot be negative.", statusCode: 400);
        var name = r.Name.Trim();
        if (await db.Tasks.AnyAsync(t => t.ProjectId == projectId && t.Name == name && t.Id != id))
            return Results.Problem("This project already has a task with that name.", statusCode: 409);
        return null;
    }
}
