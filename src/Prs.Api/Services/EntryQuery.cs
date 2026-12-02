using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Services;

/// <summary>Filters shared by the entries grid, reports and dashboard (always role-scoped).</summary>
public record EntryFilter(
    DateOnly? From = null, DateOnly? To = null, int? ProjectId = null, int? TaskId = null, int? EmployeeId = null,
    int? SupervisorId = null, EntryStatus? Status = null, string? Q = null, string? Department = null, string? Code = null,
    IReadOnlyList<int>? ProjectIds = null, string? Client = null);

public static class EntryQuery
{
    public static async Task<IQueryable<ProductivityEntry>> ApplyAsync(PrsDbContext db, CurrentUser me, EntryFilter f)
    {
        var q = await me.ScopeEntries(db.Entries.AsNoTracking());
        if (f.From is not null) q = q.Where(e => e.WorkDate >= f.From);
        if (f.To is not null) q = q.Where(e => e.WorkDate <= f.To);
        if (f.ProjectId is not null) q = q.Where(e => e.ProjectId == f.ProjectId);
        if (f.ProjectIds is { Count: > 0 }) { var ids = f.ProjectIds; q = q.Where(e => ids.Contains(e.ProjectId)); }
        if (!string.IsNullOrWhiteSpace(f.Client)) { var c = f.Client.Trim(); q = q.Where(e => e.Project.Client == c); }
        if (f.TaskId is not null) q = q.Where(e => e.TaskId == f.TaskId);
        if (f.EmployeeId is not null) q = q.Where(e => e.EmployeeId == f.EmployeeId);
        if (f.Status is not null) q = q.Where(e => e.Status == f.Status);
        if (!string.IsNullOrWhiteSpace(f.Code)) { var c = f.Code.Trim(); q = q.Where(e => e.Employee.Code.Contains(c)); }
        if (!string.IsNullOrWhiteSpace(f.Department)) q = q.Where(e => e.Employee.Department == f.Department);
        if (!string.IsNullOrWhiteSpace(f.Q))
        {
            var s = f.Q.Trim();
            q = q.Where(e => e.Employee.FullName.Contains(s) || e.Employee.Code.Contains(s)
                             || e.Project.Name.Contains(s) || e.Task.Name.Contains(s));
        }
        if (f.SupervisorId is not null)
        {
            var team = await TeamOf(db, f.SupervisorId.Value);
            q = q.Where(e => team.Contains(e.EmployeeId));
        }
        return q;
    }

    public static async Task<HashSet<int>> TeamOf(PrsDbContext db, int supervisorId)
    {
        var links = await db.Employees.Where(e => e.SupervisorId != null)
            .Select(e => new { e.Id, Sup = e.SupervisorId!.Value }).ToListAsync();
        var bySup = links.ToLookup(l => l.Sup, l => l.Id);
        var ids = new HashSet<int>(); var queue = new Queue<int>([supervisorId]);
        while (queue.Count > 0)
            foreach (var c in bySup[queue.Dequeue()])
                if (ids.Add(c)) queue.Enqueue(c);
        return ids;
    }
}
