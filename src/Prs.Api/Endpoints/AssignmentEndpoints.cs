using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

public static class AssignmentEndpoints
{
    public static void MapAssignments(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/assignments").WithTags("Assignments").RequireAuthorization(Policies.Any(Permission.AssignProjects));

        g.MapGet("/", async (PrsDbContext db, CurrentUser me, Clock clock, int? projectId, int? employeeId,
            bool currentOnly = true, string? format = null) =>
        {
            var today = clock.Today;
            var ids = await me.VisibleIdsAsync();
            var q = db.Assignments.AsQueryable();
            if (ids is not null) q = q.Where(a => ids.Contains(a.EmployeeId));
            if (projectId is not null) q = q.Where(a => a.ProjectId == projectId);
            if (employeeId is not null) q = q.Where(a => a.EmployeeId == employeeId);
            if (currentOnly) q = q.Where(a => a.EndDate == null || a.EndDate >= today);
            var list = await q.OrderBy(a => a.Project.Name).ThenBy(a => a.Employee.FullName)
                .Select(a => new AssignmentDto(a.Id, a.EmployeeId, a.Employee.Code, a.Employee.FullName, a.ProjectId,
                    a.Project.Name, a.TaskId, a.Task == null ? null : a.Task.Name, a.StartDate, a.EndDate,
                    a.StartDate <= today && (a.EndDate == null || a.EndDate >= today),
                    a.AssignedBy == null ? null : a.AssignedBy.FullName, a.Employee.EmploymentType))
                .ToListAsync();
            if (Export.IsExport(format))
                return Export.File("assignments", ["Employee ID", "Employee", "Project", "Task", "From", "To", "Assigned by"],
                    list.Select(a => new object?[] { a.EmployeeCode, a.EmployeeName, a.ProjectName, a.TaskName ?? "All tasks", a.StartDate, a.EndDate, a.AssignedBy }), format!);
            return Results.Ok(list);
        });

        g.MapPost("/", async (AssignRequest req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == req.ProjectId && p.IsActive);
            if (project is null) return Results.Problem("Choose an active project.", statusCode: 400);
            if (req.TaskId is not null && !await db.Tasks.AnyAsync(t => t.Id == req.TaskId && t.ProjectId == req.ProjectId))
                return Results.Problem("The task does not belong to this project.", statusCode: 400);
            if (req.EndDate is not null && req.EndDate < req.StartDate)
                return Results.Problem("End date is before the start date.", statusCode: 400);
            if (req.EmployeeIds.Count == 0) return Results.Problem("Choose at least one employee.", statusCode: 400);

            var created = 0; var skipped = new List<string>();
            var emps = await db.Employees.Where(e => req.EmployeeIds.Contains(e.Id)).ToListAsync();
            foreach (var e in emps)
            {
                if (!await me.CanManageAsync(e.Id) && !(await me.GetAsync()).Role.Equals(Role.Admin))
                { skipped.Add($"{e.Code}: not in your team"); continue; }
                var overlap = await db.Assignments.AnyAsync(a => a.EmployeeId == e.Id && a.ProjectId == req.ProjectId
                    && a.TaskId == req.TaskId && (a.EndDate == null || a.EndDate >= req.StartDate)
                    && (req.EndDate == null || a.StartDate <= req.EndDate));
                if (overlap) { skipped.Add($"{e.Code}: already assigned for this period"); continue; }
                db.Assignments.Add(new Assignment
                {
                    EmployeeId = e.Id, ProjectId = req.ProjectId, TaskId = req.TaskId,
                    StartDate = req.StartDate, EndDate = req.EndDate, AssignedById = me.Id,
                });
                created++;
            }
            audit.Log("assign", "project", req.ProjectId, new { employees = req.EmployeeIds, req.TaskId, req.StartDate, req.EndDate, created });
            await db.SaveChangesAsync();
            return Results.Ok(new { created, skipped });
        });

        g.MapPost("/{id:int}/end", async (int id, EndAssignmentRequest req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            var a = await db.Assignments.FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            if (!await me.CanManageAsync(a.EmployeeId)) return Results.Forbid();
            if (req.EndDate < a.StartDate) return Results.Problem("End date is before the start date.", statusCode: 400);
            a.EndDate = req.EndDate;
            audit.Log("unassign", "assignment", id, new { req.EndDate });
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }
}
