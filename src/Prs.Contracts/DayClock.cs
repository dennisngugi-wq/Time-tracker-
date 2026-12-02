using System.Linq;
namespace Prs.Contracts;

/// <summary>
/// The live day counter: time is counted per local calendar day, so the counter
/// resets to 0 at midnight. A session still running at midnight counts only up to midnight.
/// Shared by the API and the desktop agent.
/// </summary>
public static class DayClock
{
    public const int StandardDaySeconds = 8 * 3600;

    public static int SecondsOnDay(IEnumerable<(DateTime StartUtc, DateTime? EndUtc)> sessions, DateOnly day,
        TimeZoneInfo tz, DateTime nowUtc)
    {
        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), tz);
        var dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);
        return UnionSeconds(sessions.Select(x => (x.StartUtc, x.EndUtc ?? nowUtc)), dayStartUtc, dayEndUtc);
    }

    /// <summary>
    /// Total seconds covered by the intervals, counting any overlap only once (e.g. two agent copies
    /// or two devices reporting the same minutes). Optionally clipped to [clipFrom, clipTo).
    /// </summary>
    public static int UnionSeconds(IEnumerable<(DateTime StartUtc, DateTime EndUtc)> intervals,
        DateTime? clipFrom = null, DateTime? clipTo = null) => (int)UnionExact(intervals, clipFrom, clipTo);

    /// <summary>Same as UnionSeconds, without rounding (so a live counter can be anchored to the exact moment).</summary>
    public static double UnionExact(IEnumerable<(DateTime StartUtc, DateTime EndUtc)> intervals,
        DateTime? clipFrom = null, DateTime? clipTo = null)
    {
        double total = 0; DateTime? curS = null, curE = null;
        foreach (var (s0, e0) in intervals.OrderBy(i => i.StartUtc))
        {
            var s = clipFrom is { } f && s0 < f ? f : s0;
            var e = clipTo is { } t && e0 > t ? t : e0;
            if (e <= s) continue;
            if (curE is null || s > curE) { if (curE is not null) total += (curE.Value - curS!.Value).TotalSeconds; curS = s; curE = e; }
            else if (e > curE) curE = e;
        }
        if (curE is not null) total += (curE.Value - curS!.Value).TotalSeconds;
        return total;
    }

    /// <summary>Joins overlapping or touching intervals into one sorted list.</summary>
    public static List<(DateTime StartUtc, DateTime EndUtc)> Merge(IEnumerable<(DateTime StartUtc, DateTime EndUtc)> intervals)
    {
        var res = new List<(DateTime StartUtc, DateTime EndUtc)>();
        foreach (var (s, e) in intervals.Where(i => i.EndUtc > i.StartUtc).OrderBy(i => i.StartUtc))
        {
            if (res.Count > 0 && s <= res[^1].EndUtc) { if (e > res[^1].EndUtc) res[^1] = (res[^1].StartUtc, e); }
            else res.Add((s, e));
        }
        return res;
    }

    /// <summary>
    /// Worked time: active time, minus breaks, plus stretches the person said they were working
    /// (e.g. a meeting away from the computer). Overlaps count once.
    /// </summary>
    public static int WorkedSeconds(IEnumerable<(DateTime StartUtc, DateTime EndUtc)> active,
        IEnumerable<(DateTime StartUtc, DateTime EndUtc)> breaks, IEnumerable<(DateTime StartUtc, DateTime EndUtc)> worked) =>
        (int)WorkedExact(active, breaks, worked);

    public static double WorkedExact(IEnumerable<(DateTime StartUtc, DateTime EndUtc)> active,
        IEnumerable<(DateTime StartUtc, DateTime EndUtc)> breaks, IEnumerable<(DateTime StartUtc, DateTime EndUtc)> worked)
    {
        var br = Merge(breaks);
        var kept = new List<(DateTime, DateTime)>();
        foreach (var (s0, e) in Merge(active))
        {
            var s = s0;
            foreach (var (bs, be) in br)
            {
                if (be <= s || bs >= e) continue;
                if (bs > s) kept.Add((s, bs));
                s = be > s ? be : s;
                if (s >= e) break;
            }
            if (s < e) kept.Add((s, e));
        }
        return UnionExact(kept.Concat(worked));
    }
}
