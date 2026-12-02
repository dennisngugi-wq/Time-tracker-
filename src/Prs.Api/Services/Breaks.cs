using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Services;

/// <summary>
/// Breaks, the same on the website and the desktop app:
/// - Pause / Resume (either place) makes a break; on Resume the person is asked to confirm it.
/// - A stop of 10+ minutes between two working periods (idle, locked, turned off) is found automatically and asked about.
/// - The answer: "Record break" (not counted) or "I was working" (counted). No answer in 10 minutes = recorded as a break.
/// </summary>
public static class Breaks
{
    public static readonly TimeSpan MinBreak = TimeSpan.FromMinutes(10), AnswerWithin = TimeSpan.FromMinutes(10);
    public static readonly string[] Reasons = ["Lunch", "Tea break", "Personal", "Other"];

    /// <summary>Everything except "I was working" is break time (including a pause still running and one not yet answered).</summary>
    public static bool IsBreakTime(string status) => status != "worked";

    public static DateTime MidnightUtc(DateOnly day, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), tz);

    /// <summary>
    /// Brings someone's breaks up to date: a pause left running past midnight ends at midnight, unanswered questions
    /// are recorded automatically, and new stops of 10+ minutes today become questions. Safe to call on every read.
    /// </summary>
    public static async Task RefreshAsync(PrsDbContext db, int empId, DateOnly today, TimeZoneInfo tz, DateTime now)
    {
        var list = await db.Breaks.Where(b => b.EmployeeId == empId && b.LocalDate >= today.AddDays(-1)).ToListAsync();
        var changed = false;
        foreach (var b in list.Where(b => b.Status == "open" && b.LocalDate < today))
        {
            b.EndUtc = MidnightUtc(b.LocalDate.AddDays(1), tz); b.Status = "pending"; b.AskedUtc = now; changed = true;
        }
        foreach (var b in list.Where(b => b.Status == "pending" && b.AskedUtc is { } a && now - a >= AnswerWithin))
        {
            b.Status = "auto"; b.DecidedUtc = now; b.DecidedVia = "auto"; b.Reason ??= "Break"; changed = true;
        }

        // Stops between two working periods. Before the first and after the last is not a break (arriving / going home).
        var active = DayClock.Merge(await db.Activities
            .Where(a => a.EmployeeId == empId && a.LocalDate == today && a.State == "active" && a.Device.Status == "approved")
            .Select(a => new ValueTuple<DateTime, DateTime>(a.StartUtc, a.EndUtc)).ToListAsync());
        for (var i = 1; i < active.Count; i++)
        {
            var (from, to) = (active[i - 1].EndUtc, active[i].StartUtc);
            if (to - from < MinBreak) continue;
            if (list.Any(b => b.StartUtc < to && (b.EndUtc ?? now) > from)) continue; // already asked / paused then
            var nb = new WorkBreak
            {
                EmployeeId = empId, LocalDate = today, StartUtc = from, EndUtc = to, Source = "detected", Status = "pending",
                CreatedUtc = now, AskedUtc = now,
            };
            db.Breaks.Add(nb); list.Add(nb); changed = true;
        }
        if (changed) await db.SaveChangesAsync();
    }

    public static BreakDto ToDto(WorkBreak b, DateTime now) =>
        new(b.Id, b.LocalDate, b.StartUtc, b.EndUtc, (int)Math.Max(0, ((b.EndUtc ?? now) - b.StartUtc).TotalSeconds),
            b.Source, b.Status, b.Reason, b.Status == "pending" && b.AskedUtc is { } a ? a + AnswerWithin : null);

    public static (List<(DateTime, DateTime)> Off, List<(DateTime, DateTime)> Worked) Spans(IEnumerable<WorkBreak> breaks, DateTime now) =>
        (breaks.Where(b => IsBreakTime(b.Status)).Select(b => (b.StartUtc, b.EndUtc ?? now)).ToList(),
         breaks.Where(b => !IsBreakTime(b.Status)).Select(b => (b.StartUtc, b.EndUtc ?? now)).ToList());
}
