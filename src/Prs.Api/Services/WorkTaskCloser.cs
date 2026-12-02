using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;

namespace Prs.Api.Services;

/// <summary>
/// Saves the PRS entry for people who went home without pressing End task. Every minute it looks at all open tasks and
/// saves the ones whose computer was switched off (more than the grace time ago, so a restart for updates doesn't
/// count), whose day has ended (midnight), or whose computer has been silent for hours.
///
/// Built for 2,000+ people leaving between 5 and 9 pm: shutting down sends one small event from the laptop; the saving
/// is done here, in the background, so laptops never wait for it. Finding who is due is 3 bulk queries however many
/// people are open; saving then runs one person at a time for up to <see cref="Budget"/> per minute, so the database
/// gets a steady trickle instead of a 5 pm spike. Several API servers can run this safely: each save re-checks the task
/// is still open.
/// </summary>
public sealed class WorkTaskCloser(IServiceScopeFactory scopes, ILogger<WorkTaskCloser> log, IConfiguration cfg) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    /// <summary>At most this long of saving per pass; the rest waits for the next minute.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(45);
    private TimeSpan Grace => TimeSpan.FromMinutes(cfg.GetValue("Tasks:ShutdownGraceMinutes", WorkTasks.ShutdownGrace.TotalMinutes));

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!cfg.GetValue("Tasks:AutoSaveJob", true)) return; // tests run passes themselves
        await Task.Delay(TimeSpan.FromSeconds(cfg.GetValue("Tasks:FirstRunSeconds", 20)), stop); // let the app finish starting
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var started = DateTime.UtcNow;
                var n = await RunOnceAsync(stop);
                if (n > 0) log.LogInformation("Saved {Count} finished task(s) in {Ms} ms.", n, (int)(DateTime.UtcNow - started).TotalMilliseconds);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Saving finished tasks failed; will retry."); }
            await Task.Delay(Every, stop);
        }
    }

    private sealed record Open(int Id, int EmployeeId, DateOnly Day, DateTime Start, string? Tz, bool Night);

    /// <summary>One pass. Returns how many tasks were saved (tests call this directly).</summary>
    public async Task<int> RunOnceAsync(CancellationToken stop = default)
    {
        List<(Open T, DateTime End, string Why)> due;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PrsDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Clock>();
            var now = clock.UtcNow;
            var open = (await db.TaskSessions.AsNoTracking().Where(t => t.Status == "open")
                .Select(t => new { t.Id, t.EmployeeId, t.LocalDate, t.StartUtc, t.Employee.TimeZone, t.Employee.NightShift }).ToListAsync(stop))
                .Select(t => new Open(t.Id, t.EmployeeId, t.LocalDate, t.StartUtc, t.TimeZone, t.NightShift)).ToList();
            if (open.Count == 0) return 0;
            var emps = open.Select(o => o.EmployeeId).Distinct().ToList();
            var fromDay = open.Min(o => o.Day); var fromUtc = open.Min(o => o.Start);
            // 3 bulk queries for everyone, instead of 3 per person.
            var lastAct = (await db.Activities.Where(a => emps.Contains(a.EmployeeId) && a.LocalDate >= fromDay)
                    .GroupBy(a => new { a.EmployeeId, a.LocalDate }).Select(g => new { g.Key.EmployeeId, g.Key.LocalDate, End = g.Max(a => a.EndUtc) })
                    .ToListAsync(stop)).ToLookup(x => x.EmployeeId);
            var power = (await db.AgentEvents.Where(e => emps.Contains(e.EmployeeId) && e.AtUtc > fromUtc && (e.Kind == "power_off" || e.Kind == "power_on"))
                    .GroupBy(e => new { e.EmployeeId, e.Kind }).Select(g => new { g.Key.EmployeeId, g.Key.Kind, At = g.Max(e => e.AtUtc) })
                    .ToListAsync(stop)).ToDictionary(x => (x.EmployeeId, x.Kind), x => x.At);
            due = [];
            foreach (var t in open)
            {
                // Night shifts run into the next day; day shifts are one day.
                var days = t.Night ? new[] { t.Day, t.Day.AddDays(1) } : [t.Day];
                DateTime? act = lastAct[t.EmployeeId].Where(x => days.Contains(x.LocalDate) && x.End > t.Start).Select(x => (DateTime?)x.End).Max();
                DateTime? off = power.TryGetValue((t.EmployeeId, "power_off"), out var o) && o > t.Start ? o : null;
                DateTime? on = power.TryGetValue((t.EmployeeId, "power_on"), out var p) && off is not null && p > off ? p : null;
                var tz = clock.TzOf(t.Tz);
                var today = clock.TodayIn(tz);
                var stayedOff = off is not null && on is null && (act is null || act <= off.Value.AddMinutes(2)) && now - off.Value >= Grace;
                // Done for the day? Day shift: off at/after 17:30 with 3h+ worked that day. Night shift: off after 3h+ of the shift.
                var done = false;
                if (stayedOff)
                {
                    var offLocal = TimeZoneInfo.ConvertTimeFromUtc(off!.Value, tz);
                    var from = t.Night ? t.Start : Breaks.MidnightUtc(t.Day, tz);
                    var worked = TimeSpan.FromSeconds(await WorkTasks.WorkedSecondsAsync(db, t.EmployeeId, t.Day, from, off.Value, now));
                    done = worked >= WorkTasks.MinWorkedForDone && (t.Night || TimeOnly.FromDateTime(offLocal) >= WorkTasks.DayDoneAfter);
                }
                var (end, why) = Decide(t.Start, t.Day, act, done ? off : null, t.Night, today, now);
                if (end is not null) due.Add((t, end.Value, why!));
            }
        }

        var saved = 0;
        var until = DateTime.UtcNow + Budget;
        foreach (var (t, end, why) in due)
        {
            if (DateTime.UtcNow > until || stop.IsCancellationRequested) break;
            // A fresh scope per person: the save runs as that employee, with their own time zone.
            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            var http = sp.GetRequiredService<IHttpContextAccessor>();
            var ctx = new DefaultHttpContext { User = WorkTasks.As(t.EmployeeId), RequestServices = sp };
            if (!string.IsNullOrEmpty(t.Tz)) ctx.Request.Headers[Clock.Header] = t.Tz;
            http.HttpContext = ctx;
            try
            {
                var db = sp.GetRequiredService<PrsDbContext>();
                var clock = sp.GetRequiredService<Clock>();
                var task = await db.TaskSessions.FirstOrDefaultAsync(x => x.Id == t.Id && x.Status == "open", stop);
                if (task is null) continue; // already ended (End task, or another server)
                var errors = await WorkTasks.CloseAsync(db, sp.GetRequiredService<EntryService>(), task, end, why, clock.TzOf(t.Tz), clock.UtcNow);
                if (errors.Count > 0) log.LogInformation("Task {Id} for employee {Emp} could not be saved: {Errors}", t.Id, t.EmployeeId, string.Join(" ", errors));
                saved++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Task {Id} could not be saved; will retry.", t.Id); }
            finally { http.HttpContext = null; }
        }
        return saved;
    }

    /// <summary>
    /// When (and why) an open task should end, or (null, null) to leave it running. <paramref name="doneAt"/> = the computer
    /// was switched off and that counts as the end of the day (see the rules in RunOnceAsync).
    /// </summary>
    public static (DateTime? End, string? Why) Decide(DateTime start, DateOnly day, DateTime? lastActivity, DateTime? doneAt, bool night,
        DateOnly today, DateTime now)
    {
        var end = lastActivity ?? start;
        if (doneAt is { } off) return (lastActivity is { } la && la < off ? la : off, "shutdown");
        if (!night)
        {
            // Day shift: the day is over at midnight - save what was recorded (an early shutdown, a half day...).
            if (day < today) return (end, "midnight");
            return (null, null);
        }
        // Night shift: no midnight cut. It ends when the computer has been silent for hours, or at the longest shift.
        if (now - end >= TimeSpan.FromHours(6)) return (end, "idle");
        if (now - start >= WorkTasks.MaxShift) return (end, "shift");
        if (day < today.AddDays(-1)) return (end, "midnight"); // safety net
        return (null, null);
    }
}
