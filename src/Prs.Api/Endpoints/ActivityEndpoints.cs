using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>
/// One person's day, from the desktop app: in / out, recorded vs PRS, apps and websites used,
/// keyboard/mouse activity per hour, idle stretches, and when the computer was off.
/// </summary>
public static class ActivityEndpoints
{
    private static readonly TimeSpan MinGap = TimeSpan.FromMinutes(3), MinIdle = TimeSpan.FromMinutes(10);

    public static void MapActivity(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/activity/{employeeId:int}/{date}", async (int employeeId, DateOnly date, PrsDbContext db, CurrentUser me, Clock clock) =>
        {
            if (employeeId != me.Id && !await me.CanSeeAsync(employeeId)) return Results.NotFound();
            var emp = await db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => new { e.Id, e.Code, e.FullName, e.TimeZone }).FirstOrDefaultAsync();
            if (emp is null) return Results.NotFound();
            var tz = clock.TzOf(emp.TimeZone);

            var segs = await db.Activities.AsNoTracking()
                .Where(a => a.EmployeeId == employeeId && a.LocalDate == date && a.Device.Status == "approved")
                .OrderBy(a => a.StartUtc)
                .Select(a => new { a.StartUtc, a.EndUtc, a.Seconds, a.State, a.Process, a.Title, a.InputSeconds }).ToListAsync();
            var events = await db.AgentEvents.AsNoTracking()
                .Where(e => e.EmployeeId == employeeId && e.LocalDate == date)
                .OrderBy(e => e.AtUtc).Select(e => new TimelineEventDto(e.AtUtc, e.Kind, e.Detail)).ToListAsync();
            var entries = await db.Entries.AsNoTracking()
                .Where(e => e.EmployeeId == employeeId && e.WorkDate == date)
                .OrderBy(e => e.StartTime)
                .Select(e => new PrsEntryBrief(e.Id, e.StartTime, e.EndTime, e.WorkMinutes, e.Project.Name, e.Task.Name, e.Subtask.Name, e.Status, null)).ToListAsync();
            // Where each entry was created: the audit log notes "desktop app" for entries made in the app.
            var entryIds = entries.Select(e => (int?)e.Id).ToList();
            var created = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Entity == "entry" && a.Action == "create" && entryIds.Contains(a.EntityId))
                .Select(a => new { a.EntityId, a.Detail }).ToListAsync();
            entries = entries.Select(e => e with
            {
                Via = created.FirstOrDefault(c => c.EntityId == e.Id) is { } c
                    ? (c.Detail != null && c.Detail.Contains("desktop app") ? "desktop app"
                       : c.Detail != null && c.Detail.Contains("automatic") ? "automatic" : "website") : null,
            }).ToList();

            var brk = await db.Breaks.AsNoTracking().Where(b => b.EmployeeId == employeeId && b.LocalDate == date).OrderBy(b => b.StartUtc).ToListAsync();
            var (offSpans, workedSpans) = Breaks.Spans(brk, clock.UtcNow);
            var active = segs.Where(s => s.State == "active").ToList();
            var idle = segs.Where(s => s.State == "idle").ToList();
            DateTime? first = segs.Count > 0 ? segs.Min(s => s.StartUtc) : null;
            DateTime? last = segs.Count > 0 ? segs.Max(s => s.EndUtc) : null;
            var activeSec = DayClock.UnionSeconds(active.Select(s => (s.StartUtc, s.EndUtc)));
            var idleSec = DayClock.UnionSeconds(idle.Select(s => (s.StartUtc, s.EndUtc)));
            var awaySec = first is null ? 0 : Math.Max(0, (int)(last!.Value - first.Value).TotalSeconds - activeSec - idleSec);

            // ---- usage: apps, websites, categories (active time only) ----
            var withSite = active.Select(s => new { s, Site = ActivityInsights.SiteOf(s.Process, s.Title) }).ToList();
            var apps = active.GroupBy(s => s.Process ?? "(unknown)")
                .Select(g => new UsageRow(g.Key, ActivityInsights.CategoryOfApp(g.Key), g.Sum(x => x.Seconds), g.Sum(x => x.InputSeconds)))
                .OrderByDescending(r => r.Seconds).ToList();
            var sites = withSite.Where(x => x.Site is not null).GroupBy(x => x.Site!.Value)
                .Select(g => new UsageRow(g.Key.Site, g.Key.Category, g.Sum(x => x.s.Seconds), g.Sum(x => x.s.InputSeconds)))
                .OrderByDescending(r => r.Seconds).ToList();
            var cats = withSite.GroupBy(x => x.Site?.Category ?? ActivityInsights.CategoryOfApp(x.s.Process))
                .Select(g => new UsageRow(g.Key, g.Key, g.Sum(x => x.s.Seconds), g.Sum(x => x.s.InputSeconds)))
                .OrderByDescending(r => r.Seconds).ToList();

            // ---- gaps: computer off / away between first and last activity, and long idle stretches ----
            var gaps = new List<DayGap>();
            DateTime? coveredTo = null;
            foreach (var s in segs.OrderBy(s => s.StartUtc))
            {
                if (coveredTo is { } c && s.StartUtc - c >= MinGap) gaps.Add(Classify(c, s.StartUtc, events));
                if (coveredTo is null || s.EndUtc > coveredTo) coveredTo = s.EndUtc;
            }
            foreach (var (from, to) in Merge(idle.Select(s => (s.StartUtc, s.EndUtc))))
                if (to - from >= MinIdle) gaps.Add(new DayGap(from, to, "idle", "No keyboard or mouse"));
            gaps = gaps.OrderBy(g => g.StartUtc).ToList();

            // ---- per local hour: active, idle and keyboard/mouse seconds ----
            var hours = Enumerable.Range(0, 24).Select(h => new int[3]).ToArray();
            foreach (var s in segs)
            {
                var len = (s.EndUtc - s.StartUtc).TotalSeconds;
                if (len <= 0) continue;
                for (var t = s.StartUtc; t < s.EndUtc;)
                {
                    var local = TimeZoneInfo.ConvertTimeFromUtc(t, tz);
                    var nextLocal = local.Date.AddHours(local.Hour + 1);
                    var next = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(nextLocal, DateTimeKind.Unspecified), tz);
                    if (next <= t) next = t.AddHours(1);
                    var end = next < s.EndUtc ? next : s.EndUtc;
                    var part = (end - t).TotalSeconds;
                    var b = hours[local.Hour];
                    if (s.State == "active") { b[0] += (int)part; b[2] += (int)(s.InputSeconds * part / len); }
                    else b[1] += (int)part;
                    t = end;
                }
            }

            var dto = new DayAnalysisDto(emp.Id, emp.Code, emp.FullName, date, first, last, activeSec, idleSec, awaySec,
                active.Sum(s => s.InputSeconds), entries.Where(e => e.Status != EntryStatus.Rejected).Sum(e => e.WorkMinutes),
                apps, sites, cats, gaps, events,
                Enumerable.Range(0, 24).Select(h => new HourBucket(h, hours[h][0], hours[h][1], hours[h][2])).ToList(),
                segs.Select(s => new ShiftSegmentDto(s.StartUtc, s.EndUtc, s.State, s.Process, s.Title, s.InputSeconds,
                    ActivityInsights.SiteOf(s.Process, s.Title)?.Site)).ToList(),
                entries, brk.Select(b => Breaks.ToDto(b, clock.UtcNow)).ToList(),
                DayClock.WorkedSeconds(active.Select(s => (s.StartUtc, s.EndUtc)), offSpans, workedSpans));
            return Results.Ok(dto);
        }).WithTags("Shifts");
    }

    /// <summary>Why nothing was recorded between two periods: turned off, locked/asleep, or unknown.</summary>
    private static DayGap Classify(DateTime from, DateTime to, List<TimelineEventDto> events)
    {
        var inGap = events.Where(e => e.AtUtc >= from.AddMinutes(-2) && e.AtUtc <= to.AddMinutes(2)).ToList();
        var off = inGap.FirstOrDefault(e => e.Kind is "power_off" or "power_on");
        if (off is not null)
            return new DayGap(from, to, "off", inGap.FirstOrDefault(e => e.Kind == "power_off")?.Detail ?? "Computer off or restarted");
        var lockEv = inGap.FirstOrDefault(e => e.Kind is "locked" or "sleep");
        if (lockEv is not null) return new DayGap(from, to, "away", lockEv.Kind == "locked" ? "Screen locked" : "Asleep");
        return new DayGap(from, to, "away", "Nothing recorded");
    }

    private static IEnumerable<(DateTime From, DateTime To)> Merge(IEnumerable<(DateTime From, DateTime To)> spans)
    {
        (DateTime From, DateTime To)? cur = null;
        foreach (var s in spans.OrderBy(x => x.From))
        {
            if (cur is null) { cur = s; continue; }
            if (s.From <= cur.Value.To.AddSeconds(5)) cur = (cur.Value.From, s.To > cur.Value.To ? s.To : cur.Value.To);
            else { yield return cur.Value; cur = s; }
        }
        if (cur is not null) yield return cur.Value;
    }
}
