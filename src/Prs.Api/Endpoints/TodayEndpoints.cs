using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>Live day counter: Start/Stop, counts towards 8h, resets at local midnight.</summary>
public static class TodayEndpoints
{
    public static void MapToday(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/today").WithTags("Today");

        g.MapGet("/me", async (PrsDbContext db, CurrentUser me, Clock clock) => await MeAsync(db, me.Id, clock));

        // Time is counted only by the desktop app, so the website can never start a second, separate count.
        // Start is refused; Stop only closes any old website session left open.
        g.MapPost("/start", () => Results.Problem("Time is counted automatically by the DDD Time Tracker app on your computer.", statusCode: 409));

        g.MapPost("/stop", async (PrsDbContext db, CurrentUser me, Clock clock, Audit audit) =>
        {
            var open = await db.WorkSessions.Where(s => s.EmployeeId == me.Id && s.EndUtc == null).ToListAsync();
            foreach (var s in open) s.EndUtc = clock.UtcNow;
            if (open.Count > 0) { audit.Log("clock_out", "employee", me.Id); await db.SaveChangesAsync(); }
            return await MeAsync(db, me.Id, clock);
        });

        g.MapGet("/team", async (PrsDbContext db, CurrentUser me, Clock clock) =>
        {
            var today = clock.Today; var now = clock.UtcNow;
            var emps = await (await me.ScopeEmployees(db.Employees)).Where(e => e.IsActive && e.Role != Role.Admin) // admins are not tracked
                .OrderBy(e => e.FullName).Select(e => new { e.Id, e.Code, e.FullName, e.Department, e.TimeZone }).ToListAsync();
            var ids = emps.Select(e => e.Id).ToList();
            var yesterday = today.AddDays(-2);
            var logged = (await db.Entries.Where(e => ids.Contains(e.EmployeeId) && e.WorkDate >= yesterday && e.Status != EntryStatus.Rejected)
                .Select(e => new { e.EmployeeId, e.WorkMinutes, Task = e.Task.Name, e.EndTime, e.WorkDate }).ToListAsync())
                .ToLookup(x => x.EmployeeId);
            var agentSecs = (await db.Activities.Where(a => ids.Contains(a.EmployeeId) && a.LocalDate >= yesterday && a.Device.Status == "approved")
                .Select(a => new { a.EmployeeId, a.State, a.Seconds, a.StartUtc, a.EndUtc, a.LocalDate }).ToListAsync()).ToLookup(a => a.EmployeeId);
            var brks = (await db.Breaks.AsNoTracking().Where(b => ids.Contains(b.EmployeeId) && b.LocalDate >= yesterday).ToListAsync()).ToLookup(b => b.EmployeeId);
            // A laptop that runs the app but has not been approved yet records nothing for the supervisor: say so,
            // instead of showing "Not started" for someone who is in fact working.
            var pendingDevices = (await db.Devices.AsNoTracking().Where(d => ids.Contains(d.EmployeeId) && d.Status == "pending")
                .Select(d => d.EmployeeId).Distinct().ToListAsync()).ToHashSet();
            var rows = emps.Select(e =>
            {
                // each person's own "today", in their own time zone
                var tz = clock.TzOf(e.TimeZone); var today = clock.TodayIn(tz);
                var ag = agentSecs[e.Id].Where(a => a.LocalDate == today).ToList();
                var br = brks[e.Id].Where(b => b.LocalDate == today).ToList();
                var (off, worked) = Breaks.Spans(br, now);
                var secs = DayClock.WorkedSeconds(ag.Where(a => a.State == "active").Select(a => (a.StartUtc, a.EndUtc)), off, worked);
                var onBreak = br.Any(b => b.Status == "open");
                var lastAg = ag.OrderByDescending(a => a.EndUtc).FirstOrDefault();
                var l = logged[e.Id].Where(x => x.WorkDate == today).ToList();
                var agentLive = lastAg is not null && lastAg.EndUtc > now.AddMinutes(-5);
                var status = onBreak ? "On break" : agentLive && lastAg!.State == "active" ? "Working"
                    : agentLive && lastAg!.State == "idle" ? "Idle"
                    : secs > 0 ? "Away" : pendingDevices.Contains(e.Id) ? "Awaiting approval" : l.Count > 0 ? "Logged" : "Not started";
                return new TodayTeamRow(e.Id, e.Code, e.FullName, e.Department, status, agentLive && lastAg!.State == "active" ? ag.Min(a => a.StartUtc) : null, secs,
                    DayClock.StandardDaySeconds, Math.Round(l.Sum(x => x.WorkMinutes) / 60.0, 2),
                    l.OrderByDescending(x => x.EndTime).FirstOrDefault()?.Task);
            }).ToList();
            return new TodayTeamDto(today, now, rows);
        }).RequireAuthorization(Policies.Any(Permission.ViewTeamToday));
    }

    /// <summary>
    /// Pre-fills the entry form from the laptop agent: first/last activity of the day (after any entry already
    /// logged that day), with idle + away time between them suggested as break. The employee confirms or adjusts.
    /// </summary>
    public static void MapSuggestion(this IEndpointRouteBuilder app)
    {
        // Project / Task / Subtask to start a new entry with (the person can change them).
        app.MapGet("/api/entries/defaults", (PrsDbContext db, CurrentUser me, Clock clock, int? employeeId) => DefaultsAsync(db, me, clock, employeeId)).WithTags("Productivity entries");

        app.MapGet("/api/entries/suggestion", (PrsDbContext db, CurrentUser me, Clock clock, int? employeeId, DateOnly? date) => SuggestionAsync(db, me, clock, employeeId, date)).WithTags("Productivity entries");
    }

    public static async Task<IResult> DefaultsAsync(PrsDbContext db, CurrentUser me, Clock clock, int? employeeId)
    {
        var emp = employeeId ?? me.Id;
        if (emp != me.Id && !await me.CanSeeAsync(emp)) return Results.NotFound();
        var today = clock.Today;
        // 0. What they are working on right now (the running task: website, app and form always agree).
        var running = await db.TaskSessions.AsNoTracking().Where(t => t.EmployeeId == emp && t.Status == "open" && t.SubtaskId != null)
            .Select(t => new { t.ProjectId, t.TaskId, t.SubtaskId }).FirstOrDefaultAsync();
        if (running is not null && await WorkTasks.ValidAsync(db, running.ProjectId!.Value, running.TaskId!.Value, running.SubtaskId!.Value))
            return Results.Ok(new EntryDefaults(running.ProjectId, running.TaskId, running.SubtaskId, "current"));
        // 1. What they worked on last time (most people stay on the same task day after day).
        var last = await db.Entries.AsNoTracking()
            .Where(e => e.EmployeeId == emp && e.Status != EntryStatus.Rejected && e.Project.IsActive && e.Task.IsActive && e.Subtask.IsActive)
            .OrderByDescending(e => e.WorkDate).ThenByDescending(e => e.Id)
            .Select(e => new { e.ProjectId, e.TaskId, e.SubtaskId }).FirstOrDefaultAsync();
        if (last is not null) return Results.Ok(new EntryDefaults(last.ProjectId, last.TaskId, last.SubtaskId, "last"));
        // 2. Otherwise the project (and task) they are assigned to now.
        var a = await db.Assignments.AsNoTracking()
            .Where(x => x.EmployeeId == emp && x.StartDate <= today && (x.EndDate == null || x.EndDate >= today) && x.Project.IsActive)
            .OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Id)
            .Select(x => new { x.ProjectId, x.TaskId }).FirstOrDefaultAsync();
        if (a is null) return Results.Ok(new EntryDefaults(null, null, null, null));
        var taskId = a.TaskId;
        if (taskId is null)
        {
            var tasks = await db.Tasks.Where(t => t.ProjectId == a.ProjectId && t.IsActive).Select(t => t.Id).Take(2).ToListAsync();
            if (tasks.Count == 1) taskId = tasks[0];
        }
        int? subId = null;
        if (taskId is not null)
        {
            var subs = await db.Subtasks.Where(s => s.TaskId == taskId && s.IsActive).Select(s => s.Id).Take(2).ToListAsync();
            if (subs.Count == 1) subId = subs[0];
        }
        return Results.Ok(new EntryDefaults(a.ProjectId, taskId, subId, "assignment"));
    }

    public static async Task<IResult> SuggestionAsync(PrsDbContext db, CurrentUser me, Clock clock, int? employeeId, DateOnly? date)
    {
        var emp = employeeId ?? me.Id;
        if (emp != me.Id && !await me.CanSeeAsync(emp)) return Results.NotFound();
        var tz = clock.TzOf(await db.Employees.Where(x => x.Id == emp).Select(x => x.TimeZone).FirstOrDefaultAsync());
        var d = date ?? clock.TodayIn(tz);
        var acts = await db.Activities.AsNoTracking()
            .Where(a => a.EmployeeId == emp && a.LocalDate == d && a.Device.Status == "approved")
            .OrderBy(a => a.StartUtc).Select(a => new { a.StartUtc, a.EndUtc, a.State, a.Seconds, a.Process }).ToListAsync();
        // start after the last entry already logged that day
        var existing = await db.Entries.Where(e => e.EmployeeId == emp && e.WorkDate == d && e.Status != EntryStatus.Rejected)
            .Select(e => new { e.StartTime, e.DurationMinutes }).ToListAsync();
        DateTime? after = existing.Count == 0 ? null
            : TimeZoneInfo.ConvertTimeToUtc(existing.Select(e => d.ToDateTime(e.StartTime).AddMinutes(e.DurationMinutes)).Max(), tz);
        if (after is not null) acts = acts.Where(a => a.EndUtc > after).ToList();
        var active = acts.Where(a => a.State == "active").ToList();
        if (active.Count == 0) return Results.NoContent();
        var first = active.First().StartUtc; if (after is not null && first < after) first = after.Value;
        var last = acts.Max(a => a.EndUtc);
        // Still at the computer (it reported in the last few minutes): the entry runs until now, not the last upload.
        var now = clock.UtcNow;
        var stillWorking = d == clock.TodayIn(tz) && active.Max(a => a.EndUtc) > now.AddMinutes(-3);
        if (stillWorking) last = now;
        DateTime Local(DateTime u) => TimeZoneInfo.ConvertTimeFromUtc(u, tz);
        var activeSec = DayClock.UnionSeconds(acts.Where(a => a.State == "active").Select(a => (a.StartUtc, a.EndUtc)), first, last);
        if (stillWorking) activeSec += (int)Math.Max(0, (now - active.Max(a => a.EndUtc)).TotalSeconds); // working right now
        var idleSec = DayClock.UnionSeconds(acts.Where(a => a.State == "idle").Select(a => (a.StartUtc, a.EndUtc)), first, last);
        var span = (int)(last - first).TotalSeconds;
        var away = Math.Max(0, span - activeSec - idleSec);
        var brk = (int)Math.Round((span - activeSec) / 60.0 / 5) * 5; // nearest 5 minutes
        var start = TimeOnly.FromDateTime(Local(first)); var end = TimeOnly.FromDateTime(Local(last));
        // The whole day, so the form can say how the numbers add up: "1h 03m today = 37m already in your PRS + 26m here".
        var all = await db.Activities.AsNoTracking().Where(a => a.EmployeeId == emp && a.LocalDate == d && a.State == "active" && a.Device.Status == "approved")
            .Select(a => new { a.StartUtc, a.EndUtc }).ToListAsync();
        var spans = all.Select(a => (a.StartUtc, a.EndUtc)).ToList();
        if (stillWorking) spans.Add((all.Max(a => a.EndUtc), now));
        var brks = await db.Breaks.AsNoTracking().Where(b => b.EmployeeId == emp && b.LocalDate == d).ToListAsync();
        var (offSpans, workedSpans) = Breaks.Spans(brks, now);
        var todayWorked = DayClock.WorkedSeconds(spans, offSpans, workedSpans) / 60;
        var inPrs = await db.Entries.Where(e => e.EmployeeId == emp && e.WorkDate == d && e.Status != EntryStatus.Rejected).SumAsync(e => e.WorkMinutes);
        return Results.Ok(new EntrySuggestion(d, new TimeOnly(start.Hour, start.Minute), new TimeOnly(end.Hour, end.Minute),
            activeSec / 60, idleSec / 60, away / 60, Math.Max(0, brk), after is not null,
            acts.Where(a => a.State == "active" && a.Process != null).GroupBy(a => a.Process).OrderByDescending(g => g.Sum(x => x.Seconds)).Select(g => g.Key).FirstOrDefault(),
            todayWorked, inPrs, stillWorking));
    }

    /// <summary>The "today" number the website shows; the desktop agent reports the same one.</summary>
    /// <summary>Upload interval (~1 min) + the app's 30 s save step + slack.</summary>
    private static readonly TimeSpan AgentLiveWindow = TimeSpan.FromMinutes(3);

    internal static async Task<TodayMeDto> MeAsync(PrsDbContext db, int empId, Clock clock)
    {
        var today = clock.Today; var now = clock.UtcNow;
        // (Break questions are found when the app uploads, not here: this runs every few seconds per person.)
        // The desktop app is the only clock: the website shows exactly what the app recorded for this person today,
        // minus breaks, plus stretches they said they were working.
        var agentSpans = await db.Activities.Where(a => a.EmployeeId == empId && a.LocalDate == today && a.Device.Status == "approved")
            .Select(a => new { a.StartUtc, a.EndUtc, a.State }).ToListAsync();
        var breaks = await db.Breaks.AsNoTracking().Where(b => b.EmployeeId == empId && b.LocalDate == today).ToListAsync();
        var open = breaks.FirstOrDefault(b => b.Status == "open");
        // The desktop app uploads about once a minute. If its latest segment is "working" and recent, the person is
        // working right now: count up to now and report "running", so the website ticks live like the app does.
        var latest = agentSpans.OrderByDescending(a => a.EndUtc).FirstOrDefault();
        var agentLive = latest is { State: "active" } && now - latest.EndUtc < AgentLiveWindow;
        var active = agentSpans.Where(a => a.State == "active").Select(a => (a.StartUtc, a.EndUtc)).ToList();
        if (agentLive) active.Add((latest!.EndUtc, now));
        var (off, worked) = Breaks.Spans(breaks, now);
        var exact = DayClock.WorkedExact(active, off, worked);
        var running = agentLive && open is null;
        var since = running ? agentSpans.Where(a => a.State == "active").Min(a => a.StartUtc) : (DateTime?)null;
        // While counting, today's time is exactly (now - countingFrom). Every screen (website, Windows app, Linux app)
        // shows now - countingFrom, so they change second at the same instant instead of each adding its own delay.
        DateTime? from = running ? now.AddSeconds(-exact) : null;
        return new TodayMeDto(today, running, since, (int)exact, DayClock.StandardDaySeconds, now, true,
            open is not null, open?.StartUtc, DayClock.UnionSeconds(off), from);
    }
}
