using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

public static class ReportEndpoints
{
    private record Fact(int EmployeeId, string Code, string Name, int? SupId, string? SupName, int ProjectId, string Project,
        int TaskId, string Task, int SubtaskId, string Subtask, DateOnly Date, int WorkMinutes, double Units, double? Target, UnitType UnitType);

    public static void MapReports(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/reports/summary", async (PrsDbContext db, CurrentUser me, IOptions<PrsOptions> opts,
            ReportGroupBy groupBy, DateOnly? from, DateOnly? to, int? projectId, int? taskId, int? employeeId,
            int? supervisorId, EntryStatus? status, string? department, string? format, string? projectIds, string? client) =>
        {
            var ids = (projectIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out var n) ? n : (int?)null).Where(n => n is not null).Select(n => n!.Value).ToList();
            var facts = await LoadFacts(db, me, new EntryFilter(from, to, projectId, taskId, employeeId, supervisorId, status, null, department, null, ids, client));
            var rows = Group(facts, groupBy, opts.Value.LowProductivityThreshold);
            if (Export.IsExport(format))
                return Export.File($"report-by-{groupBy.ToString().ToLowerInvariant()}",
                    [groupBy.ToString(), "Entries", "Employees", "Work hours", "Units", "Unit types", "Units/hour", "% of target", "Low-productivity entries"],
                    rows.Select(r => new object?[] { r.Label, r.Entries, r.Employees, r.WorkHours, r.Units, r.UnitTypes, r.UnitsPerHour, r.PercentOfTarget, r.LowCount }),
                    format!);
            return Results.Ok(rows);
        }).WithTags("Reports");

        app.MapGet("/api/dashboard", async (PrsDbContext db, CurrentUser me, Clock clock, IOptions<PrsOptions> opts,
            DateOnly? from, DateOnly? to, int? projectId) =>
        {
            var t = to ?? clock.Today;
            var f = from ?? t.AddDays(-29);
            var span = t.DayNumber - f.DayNumber + 1;
            var prevTo = f.AddDays(-1); var prevFrom = prevTo.AddDays(-(span - 1));
            var threshold = opts.Value.LowProductivityThreshold;

            var facts = await LoadFacts(db, me, new EntryFilter(f, t, projectId));
            var prev = await LoadFacts(db, me, new EntryFilter(prevFrom, prevTo, projectId));
            var pendingQ = await EntryQuery.ApplyAsync(db, me, new EntryFilter(Status: EntryStatus.Pending, ProjectId: projectId));
            var user = await me.GetAsync();
            // Supervisors only see pending entries they can approve (not their own).
            var pending = user.Role == Role.Employee ? await pendingQ.CountAsync() : await pendingQ.CountAsync(e => e.EmployeeId != user.Id);

            var trend = Enumerable.Range(0, span).Select(i => f.AddDays(i)).Select(d =>
            {
                var day = facts.Where(x => x.Date == d).ToList();
                return new TrendPoint(d, Math.Round(day.Sum(x => x.WorkMinutes) / 60.0, 1), Math.Round(day.Sum(x => x.Units), 1), Pct(day), day.Count);
            }).ToList();

            var byEmployee = Group(facts, ReportGroupBy.Employee, threshold).Where(r => r.PercentOfTarget is not null && r.WorkHours >= 4).ToList();
            var recentQ = await EntryQuery.ApplyAsync(db, me, new EntryFilter(ProjectId: projectId));
            var recent = (await recentQ.OrderByDescending(e => e.CreatedAt).Take(8).Select(Mapping.EntryProjection).ToListAsync())
                .Select(x => x.WithMath()).ToList();

            return new DashboardDto(
                Kpi(facts, pending, threshold), Kpi(prev, 0, threshold), trend,
                Group(facts, ReportGroupBy.Project, threshold).OrderByDescending(r => r.WorkHours).Take(10).ToList(),
                byEmployee.OrderByDescending(r => r.PercentOfTarget).Take(5).ToList(),
                byEmployee.OrderBy(r => r.PercentOfTarget).Take(5).ToList(),
                recent);
        }).WithTags("Reports");

        // What the Audit Log filters can offer: only actions / item types that actually happened.
        app.MapGet("/api/audit/options", async (PrsDbContext db) => new
        {
            actions = await db.AuditLogs.Select(a => a.Action).Distinct().OrderBy(x => x).ToListAsync(),
            entities = await db.AuditLogs.Select(a => a.Entity).Distinct().OrderBy(x => x).ToListAsync(),
        }).WithTags("Audit").RequireAuthorization(Policies.Any(Permission.ViewAuditLog));

        app.MapGet("/api/audit", async (PrsDbContext db, string? entity, string? action, string? q, DateOnly? from, DateOnly? to, int page = 1, int pageSize = 50) =>
        {
            var query = db.AuditLogs.AsQueryable();
            if (!string.IsNullOrWhiteSpace(entity)) query = query.Where(a => a.Entity == entity);
            if (!string.IsNullOrWhiteSpace(action)) query = query.Where(a => a.Action == action);
            if (from is not null) { var f = from.Value.ToDateTime(TimeOnly.MinValue); query = query.Where(a => a.At >= f); }
            if (to is not null) { var t = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue); query = query.Where(a => a.At < t); }
            if (!string.IsNullOrWhiteSpace(q))
            {
                // Who (ID or name), what (action / item) or anything in the details, ignoring case.
                var s = q.Trim().ToLower();
                query = query.Where(a => a.Action.ToLower().Contains(s) || a.Entity.ToLower().Contains(s)
                    || (a.Detail != null && a.Detail.ToLower().Contains(s))
                    || (a.Actor != null && (a.Actor.Code.ToLower().Contains(s) || a.Actor.FullName.ToLower().Contains(s))));
            }
            var q2 = query;
            pageSize = Math.Clamp(pageSize, 1, 200);
            var total = await q2.CountAsync();
            var items = await q2.OrderByDescending(a => a.Id).Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize)
                .Select(a => new AuditDto(a.Id, a.At, a.Actor == null ? "system" : a.Actor.Code + " " + a.Actor.FullName,
                    a.Action, a.Entity, a.EntityId, a.Detail)).ToListAsync();
            return new PagedResult<AuditDto>(items, total, page, pageSize);
        }).WithTags("Audit").RequireAuthorization(Policies.Any(Permission.ViewAuditLog));
    }

    private static async Task<List<Fact>> LoadFacts(PrsDbContext db, CurrentUser me, EntryFilter f)
    {
        var q = await EntryQuery.ApplyAsync(db, me, f);
        if (f.Status is null) q = q.Where(e => e.Status != EntryStatus.Rejected);
        return await q.Select(e => new Fact(e.EmployeeId, e.Employee.Code, e.Employee.FullName, e.Employee.SupervisorId,
            e.Employee.Supervisor == null ? null : e.Employee.Supervisor.FullName, e.ProjectId, e.Project.Name,
            e.TaskId, e.Task.Name, e.SubtaskId, e.Subtask.Name, e.WorkDate, e.WorkMinutes, e.UnitsCompleted, e.TargetPerHour, e.UnitType)).ToListAsync();
    }

    private static List<ReportRow> Group(List<Fact> facts, ReportGroupBy by, double threshold)
    {
        IEnumerable<IGrouping<(string Key, string Label), Fact>> groups = by switch
        {
            ReportGroupBy.Employee => facts.GroupBy(x => (x.EmployeeId.ToString(), $"{x.Name} ({x.Code})")),
            ReportGroupBy.Project => facts.GroupBy(x => (x.ProjectId.ToString(), x.Project)),
            ReportGroupBy.Task => facts.GroupBy(x => (x.TaskId.ToString(), $"{x.Task} · {x.Project}")),
            ReportGroupBy.Subtask => facts.GroupBy(x => (x.SubtaskId.ToString(), $"{x.Subtask} · {x.Task} · {x.Project}")),
            ReportGroupBy.Supervisor => facts.GroupBy(x => (x.SupId?.ToString() ?? "none", x.SupName ?? "No supervisor")),
            _ => facts.GroupBy(x => (x.Date.ToString("yyyy-MM-dd"), x.Date.ToString("ddd dd MMM yyyy"))),
        };
        var rows = groups.Select(g => new ReportRow(
            g.Key.Key, g.Key.Label, g.Count(), g.Select(x => x.EmployeeId).Distinct().Count(),
            Math.Round(g.Sum(x => x.WorkMinutes) / 60.0, 2), Math.Round(g.Sum(x => x.Units), 2),
            string.Join(", ", g.Select(x => x.UnitType.ToString()).Distinct().Order()),
            g.Select(x => x.UnitType).Distinct().Count() == 1 && g.Sum(x => x.WorkMinutes) > 0
                ? Math.Round(g.Sum(x => x.Units) / (g.Sum(x => x.WorkMinutes) / 60.0), 2) : null,
            Pct(g), g.Count(x => ProductivityMath.PercentOfTarget(x.Units, x.Target, x.WorkMinutes) < threshold)));
        return by == ReportGroupBy.Date ? rows.OrderBy(r => r.Key).ToList() : rows.OrderBy(r => r.Label).ToList();
    }

    /// <summary>Weighted % of target = units / expected units (only entries that have a target).</summary>
    private static double? Pct(IEnumerable<Fact> facts)
    {
        double expected = 0, units = 0;
        foreach (var x in facts)
        {
            var e = ProductivityMath.ExpectedUnits(x.Target, x.WorkMinutes);
            if (e is null) continue;
            expected += e.Value; units += x.Units;
        }
        return expected > 0 ? Math.Round(units / expected * 100, 1) : null;
    }

    private static Kpis Kpi(List<Fact> facts, int pending, double threshold) => new(
        Math.Round(facts.Sum(x => x.WorkMinutes) / 60.0, 1), facts.Count, facts.Select(x => x.EmployeeId).Distinct().Count(),
        Pct(facts), pending, facts.Count(x => ProductivityMath.PercentOfTarget(x.Units, x.Target, x.WorkMinutes) < threshold));
}
