using Microsoft.EntityFrameworkCore;

namespace Prs.Api.Data;

/// <summary>
/// One-off copy of everything from another database into the configured one (e.g. the local MySQL into Supabase):
///   dotnet run --project src/Prs.Api -- copy-from mysql "Server=127.0.0.1;Port=3307;Database=prs;User=...;Password=..."
/// The target must be empty (it refuses to mix data). Ids are kept, so the desktop apps' sign-ins keep working.
/// </summary>
public static class CopyDb
{
    public static async Task<int> RunAsync(string provider, string conn, PrsDbContext dst, ILogger log)
    {
        var b = new DbContextOptionsBuilder<PrsDbContext>();
        if (provider == "sqlite") b.UseSqlite(conn);
        else if (provider == "postgres") b.UseNpgsql(conn);
        else b.UseMySql(conn, new MySqlServerVersion(new Version(8, 0, 36)));
        await using var src = new PrsDbContext(b.Options);

        if (await dst.Employees.AnyAsync(e => e.Role != Prs.Contracts.Role.Admin) || await dst.Projects.AnyAsync())
        {
            log.LogError("The target database already has data. Copy only into an empty database.");
            return 1;
        }
        // The bootstrap admin created on first start would clash with the copied one.
        dst.AuditLogs.RemoveRange(dst.AuditLogs);
        dst.Employees.RemoveRange(dst.Employees);
        await dst.SaveChangesAsync();

        await Copy(src.Employees, dst, log);
        await Copy(src.Projects, dst, log);
        await Copy(src.Tasks, dst, log);
        await Copy(src.Subtasks, dst, log);
        await Copy(src.ProjectAccess, dst, log);
        await Copy(src.Assignments, dst, log);
        await Copy(src.Entries, dst, log);
        await Copy(src.WorkSessions, dst, log);
        await Copy(src.Devices, dst, log);
        await Copy(src.Activities, dst, log);
        await Copy(src.AgentEvents, dst, log);
        await Copy(src.Breaks, dst, log);
        await Copy(src.TaskSessions, dst, log);
        await Copy(src.AuditLogs, dst, log);

        if (dst.Database.IsNpgsql())
        {
            // Ids were copied as-is: move each table's id counter past the highest one.
            foreach (var t in new[] { "employees", "projects", "tasks", "subtasks", "assignments", "productivity_entries", "work_sessions",
                                      "devices", "activities", "agent_events", "work_breaks", "task_sessions", "audit_log" })
            {
                try
                {
                    await dst.Database.ExecuteSqlRawAsync(
                        $"SELECT setval(pg_get_serial_sequence('{t}', 'Id'), COALESCE((SELECT MAX(\"Id\") FROM {t}), 0) + 1, false)");
                }
                catch (Exception ex) { log.LogWarning("Could not reset the id counter of {Table}: {Msg}", t, ex.Message); }
            }
        }
        log.LogInformation("Copy finished.");
        return 0;
    }

    private static async Task Copy<T>(DbSet<T> from, PrsDbContext dst, ILogger log) where T : class
    {
        var rows = await from.AsNoTracking().ToListAsync();
        foreach (var chunk in rows.Chunk(1000))
        {
            dst.AddRange(chunk);
            await dst.SaveChangesAsync();
            dst.ChangeTracker.Clear();
        }
        log.LogInformation("Copied {Count} {Type}", rows.Count, typeof(T).Name);
    }
}
