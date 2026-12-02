using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Services;

/// <summary>
/// The current task and how each part of the day becomes a PRS entry:
/// - The desktop app's first activity of the day opens a task with yesterday's project / task / subtask.
/// - The person can switch during the day: the part before the switch is saved, the new part starts now.
/// - End task saves it now. If they never press it, the server saves it once the computer has been switched off
///   (ending when it went off), at midnight, or after a long silence - see <see cref="WorkTaskCloser"/>.
/// Each saved part goes through the same checks as the PRS form (EntryService), as the employee.
/// </summary>
public static class WorkTasks
{
    /// <summary>A restart within this time (updates...) keeps the same task going instead of saving it.</summary>
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromMinutes(20);
    /// <summary>No data at all from the computer for this long (lid closed, battery died): save up to the last activity.</summary>
    public static readonly TimeSpan SilentFor = TimeSpan.FromHours(4);
    public const string AutoReason = "Saved automatically when the computer was switched off. Units not entered yet.";
    /// <summary>Day shift: a shutdown at or after this local time, after <see cref="MinWorkedForDone"/> of work, means done for the day.</summary>
    public static readonly TimeOnly DayDoneAfter = new(17, 30);
    public static readonly TimeSpan MinWorkedForDone = TimeSpan.FromHours(3);
    /// <summary>Night shift: a shift is never longer than this.</summary>
    public static readonly TimeSpan MaxShift = TimeSpan.FromHours(16);

    /// <summary>What to start with: the last task chosen (e.g. yesterday's), else the last PRS entry, else the assignment.</summary>
    public static async Task<(int? P, int? T, int? S)> DefaultsAsync(PrsDbContext db, int empId)
    {
        var last = await db.TaskSessions.AsNoTracking()
            .Where(x => x.EmployeeId == empId && x.SubtaskId != null)
            .OrderByDescending(x => x.StartUtc)
            .Select(x => new { x.ProjectId, x.TaskId, x.SubtaskId }).FirstOrDefaultAsync();
        if (last is not null && await ValidAsync(db, last.ProjectId!.Value, last.TaskId!.Value, last.SubtaskId!.Value))
            return (last.ProjectId, last.TaskId, last.SubtaskId);
        var e = await db.Entries.AsNoTracking()
            .Where(x => x.EmployeeId == empId && x.Status != EntryStatus.Rejected && x.Project.IsActive && x.Task.IsActive && x.Subtask.IsActive)
            .OrderByDescending(x => x.WorkDate).ThenByDescending(x => x.Id)
            .Select(x => new { x.ProjectId, x.TaskId, x.SubtaskId }).FirstOrDefaultAsync();
        if (e is not null) return (e.ProjectId, e.TaskId, e.SubtaskId);
        var a = await db.Assignments.AsNoTracking()
            .Where(x => x.EmployeeId == empId && x.EndDate == null && x.Project.IsActive)
            .OrderByDescending(x => x.StartDate).Select(x => new { x.ProjectId, x.TaskId }).FirstOrDefaultAsync();
        if (a is null) return (null, null, null);
        var tasks = await db.Tasks.Where(t => t.ProjectId == a.ProjectId && t.IsActive && (a.TaskId == null || t.Id == a.TaskId)).Select(t => t.Id).ToListAsync();
        int? task = tasks.Count == 1 ? tasks[0] : null;
        var subs = task is null ? [] : await db.Subtasks.Where(s => s.TaskId == task && s.IsActive).Select(s => s.Id).ToListAsync();
        return (a.ProjectId, task, subs.Count == 1 ? subs[0] : null);
    }

    public static Task<bool> ValidAsync(PrsDbContext db, int p, int t, int s) =>
        db.Subtasks.AnyAsync(x => x.Id == s && x.IsActive && x.TaskId == t && x.Task.IsActive && x.Task.ProjectId == p && x.Task.Project.IsActive);

    /// <summary>
    /// Called when the desktop app uploads activity: make sure a task is open while the computer is in use.
    /// Not after the person pressed End task today (they said they are done) - they can start one again themselves.
    /// </summary>
    public static async Task EnsureOpenAsync(PrsDbContext db, int empId, DateOnly today, DateTime now)
    {
        if (await db.TaskSessions.AnyAsync(x => x.EmployeeId == empId && x.Status == "open")) return; // incl. a night shift from yesterday
        var todays = await db.TaskSessions.Where(x => x.EmployeeId == empId && x.LocalDate == today).ToListAsync();
        if (todays.Any(x => x.EndedBy == "user")) return;
        var after = todays.Select(x => x.EndUtc ?? x.StartUtc).DefaultIfEmpty(DateTime.MinValue).Max();
        var firstActive = await db.Activities
            .Where(a => a.EmployeeId == empId && a.LocalDate == today && a.State == "active" && a.EndUtc > after)
            .OrderBy(a => a.StartUtc).Select(a => (DateTime?)a.StartUtc).FirstOrDefaultAsync();
        if (firstActive is null) return;
        var (p, t, s) = await DefaultsAsync(db, empId);
        db.TaskSessions.Add(new TaskSession
        {
            EmployeeId = empId, LocalDate = today, ProjectId = p, TaskId = t, SubtaskId = s,
            StartUtc = firstActive.Value < after ? after : firstActive.Value, Source = "auto", CreatedUtc = now, UpdatedUtc = now,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A running task never overlaps PRS entries the person filled themselves (website or app): its start moves to the
    /// end of any entry covering it. Keeps the In progress row, the app and the saved entry identical, with no double
    /// time. Returns how many such entries there are (not saved).
    /// </summary>
    public static async Task<int> AlignStartAsync(PrsDbContext db, TaskSession t, TimeZoneInfo tz, DateTime? until = null)
    {
        var end = until ?? DateTime.UtcNow;
        var taskEntries = db.TaskSessions.Where(x => x.EntryId != null).Select(x => x.EntryId);
        var filled = await db.Entries.AsNoTracking()
            .Where(e => e.EmployeeId == t.EmployeeId && e.Status != EntryStatus.Rejected && (e.WorkDate == t.LocalDate || e.WorkDate == t.LocalDate.AddDays(1))
                        && !taskEntries.Contains(e.Id))
            .Select(e => new { e.WorkDate, e.StartTime, e.DurationMinutes }).ToListAsync();
        foreach (var f in filled.OrderBy(f => f.WorkDate).ThenBy(f => f.StartTime))
        {
            var fs = TimeZoneInfo.ConvertTimeToUtc(f.WorkDate.ToDateTime(f.StartTime), tz);
            var fe = fs.AddMinutes(f.DurationMinutes);
            if (fs < end && fe > t.StartUtc && fs <= t.StartUtc.AddMinutes(1)) t.StartUtc = fe < end ? fe : end;
        }
        return filled.Count;
    }

    /// <summary>
    /// A hand-filled entry was deleted, changed or rejected: the running task takes that time back (its start moves
    /// back to the end of whatever is still before it, or the first activity after that) so no recorded time is lost.
    /// </summary>
    public static async Task RewindOpenAsync(PrsDbContext db, int empId, TimeZoneInfo tz)
    {
        var open = await db.TaskSessions.FirstOrDefaultAsync(x => x.EmployeeId == empId && x.Status == "open");
        if (open is null) return;
        var day = open.LocalDate;
        var floor = Breaks.MidnightUtc(day, tz);
        var kept = await db.Entries.AsNoTracking()
            .Where(e => e.EmployeeId == empId && e.Status != EntryStatus.Rejected && e.WorkDate == day)
            .Select(e => new { e.WorkDate, e.StartTime, e.DurationMinutes }).ToListAsync();
        foreach (var e in kept)
        {
            var end = TimeZoneInfo.ConvertTimeToUtc(e.WorkDate.ToDateTime(e.StartTime), tz).AddMinutes(e.DurationMinutes);
            if (end <= open.StartUtc.AddMinutes(1) && end > floor) floor = end;
        }
        var saved = await db.TaskSessions.Where(x => x.EmployeeId == empId && x.LocalDate == day && x.Status != "open" && x.EndUtc != null && x.EndUtc <= open.StartUtc)
            .MaxAsync(x => (DateTime?)x.EndUtc);
        if (saved is { } s && s > floor) floor = s;
        var first = await db.Activities.Where(a => a.EmployeeId == empId && a.LocalDate == day && a.State == "active" && a.EndUtc > floor)
            .OrderBy(a => a.StartUtc).Select(a => (DateTime?)a.StartUtc).FirstOrDefaultAsync();
        if (first is null) return;
        var start = first.Value < floor ? floor : first.Value;
        if (start < open.StartUtc) { open.StartUtc = start; open.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(); }
    }

    /// <summary>After a PRS entry is saved by hand: move the person's running task past it (see AlignStartAsync).</summary>
    public static async Task AlignOpenAsync(PrsDbContext db, int empId, TimeZoneInfo tz)
    {
        var open = await db.TaskSessions.FirstOrDefaultAsync(x => x.EmployeeId == empId && x.Status == "open");
        if (open is null) return;
        var before = (open.StartUtc, open.SubtaskId);
        await AlignStartAsync(db, open, tz);
        // No task chosen yet: take the one they just filled in by hand (remembered for the rest of the day).
        if (open.SubtaskId is null)
        {
            var last = await db.Entries.AsNoTracking().Where(e => e.EmployeeId == empId && e.Status != EntryStatus.Rejected)
                .OrderByDescending(e => e.Id).Select(e => new { e.ProjectId, e.TaskId, e.SubtaskId }).FirstOrDefaultAsync();
            if (last is not null) { open.ProjectId = last.ProjectId; open.TaskId = last.TaskId; open.SubtaskId = last.SubtaskId; }
        }
        if ((open.StartUtc, open.SubtaskId) != before) { open.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(); }
    }

    /// <summary>Time worked inside [from, to]: active time minus breaks, plus stretches confirmed as work.</summary>
    public static async Task<int> WorkedSecondsAsync(PrsDbContext db, int empId, DateOnly day, DateTime from, DateTime to, DateTime now)
    {
        if (to <= from) return 0;
        var next = day.AddDays(1); // a night shift continues into the next day
        var act = await db.Activities.Where(a => a.EmployeeId == empId && (a.LocalDate == day || a.LocalDate == next) && a.State == "active"
                                                 && a.Device.Status == "approved" && a.EndUtc > from && a.StartUtc < to)
            .Select(a => new { a.StartUtc, a.EndUtc }).ToListAsync();
        var brk = await db.Breaks.AsNoTracking().Where(b => b.EmployeeId == empId && (b.LocalDate == day || b.LocalDate == next)).ToListAsync();
        var (off, worked) = Breaks.Spans(brk, now);
        static (DateTime, DateTime) Clip((DateTime S, DateTime E) x, DateTime f, DateTime t) => (x.S < f ? f : x.S, x.E > t ? t : x.E);
        return DayClock.WorkedSeconds(
            act.Select(a => Clip((a.StartUtc, a.EndUtc), from, to)),
            off.Select(b => Clip(b, from, to)),
            worked.Select(b => Clip(b, from, to)).Where(b => b.Item2 > b.Item1));
    }

    /// <summary>
    /// Ends a task at <paramref name="end"/> and saves it as a PRS entry through <paramref name="svc"/> (which must be acting
    /// as the employee). Returns the form's error messages when it could not be saved (the task is then marked failed,
    /// unless <paramref name="keepOpenOnError"/>, e.g. End task pressed with a missing reason: they fix it and press again).
    /// </summary>
    public static async Task<IReadOnlyList<string>> CloseAsync(PrsDbContext db, EntryService svc, TaskSession t, DateTime end, string endedBy,
        TimeZoneInfo tz, DateTime now, double? units = null, string? reason = null, bool keepOpenOnError = false)
    {
        if (end < t.StartUtc) end = t.StartUtc;
        var night = await db.Employees.Where(e => e.Id == t.EmployeeId).Select(e => e.NightShift).FirstAsync();
        // Time the person already filled in their PRS (website or app) is not saved twice: start after it.
        var filledCount = await AlignStartAsync(db, t, tz, end);
        var startLocal = TimeZoneInfo.ConvertTimeFromUtc(t.StartUtc, tz);
        var endLocal = TimeZoneInfo.ConvertTimeFromUtc(end, tz);
        // Day shift: one day per entry. Night shift: the entry runs past midnight (dated the night it started).
        if (!night && endLocal.Date > startLocal.Date) { endLocal = startLocal.Date.AddDays(1).AddMinutes(-1); end = TimeZoneInfo.ConvertTimeToUtc(endLocal, tz); }
        if (night && end - t.StartUtc > MaxShift) { end = t.StartUtc + MaxShift; endLocal = TimeZoneInfo.ConvertTimeFromUtc(end, tz); }
        var start = new TimeOnly(startLocal.Hour, startLocal.Minute);
        var stop = new TimeOnly(endLocal.Hour, endLocal.Minute);

        void Finish(string status, string? note)
        {
            t.EndUtc = end; t.EndedBy = endedBy; t.Status = status; t.Note = note; t.UpdatedUtc = now;
        }

        if (stop == start || (!night && stop < start))
        {
            Finish("saved", filledCount > 0 ? "Already in your PRS." : "Shorter than a minute: nothing to save.");
            if (filledCount == 0) db.TaskSessions.Remove(t);
            await db.SaveChangesAsync();
            return [];
        }
        if (t.SubtaskId is null) { Finish("needs_task", "No project / task / subtask was chosen. Fill this time in My PRS."); await db.SaveChangesAsync(); return []; }

        // Entries filled by hand in the middle of this stretch stay as they are: save the parts around them.
        var taskEntries = db.TaskSessions.Where(x => x.EntryId != null).Select(x => x.EntryId);
        var inside = (await db.Entries.AsNoTracking()
                .Where(e => e.EmployeeId == t.EmployeeId && e.Status != EntryStatus.Rejected && (e.WorkDate == t.LocalDate || e.WorkDate == t.LocalDate.AddDays(1))
                            && !taskEntries.Contains(e.Id))
                .Select(e => new { e.WorkDate, e.StartTime, e.DurationMinutes }).ToListAsync())
            .Select(e => { var fs = TimeZoneInfo.ConvertTimeToUtc(e.WorkDate.ToDateTime(e.StartTime), tz); return (S: fs, E: fs.AddMinutes(e.DurationMinutes)); })
            .Where(x => x.E > t.StartUtc && x.S < end).OrderBy(x => x.S).ToList();
        var parts = new List<(DateTime S, DateTime E)>();
        var cursor = t.StartUtc;
        foreach (var f in inside) { if (f.S > cursor) parts.Add((cursor, f.S)); if (f.E > cursor) cursor = f.E; }
        if (end > cursor) parts.Add((cursor, end));
        parts = parts.Where(p => p.E - p.S >= TimeSpan.FromMinutes(1)).ToList();
        if (parts.Count == 0) { Finish("saved", "Already in your PRS."); await db.SaveChangesAsync(); return []; }

        var unitType = await db.Tasks.Where(x => x.Id == t.TaskId).Select(x => x.UnitType).FirstAsync();
        var longest = parts.OrderByDescending(p => p.E - p.S).First();
        var why = string.IsNullOrWhiteSpace(reason) ? (units is null && unitType != UnitType.Hour ? AutoReason : null) : reason.Trim();
        try
        {
            foreach (var part in parts)
            {
                var ls = TimeZoneInfo.ConvertTimeFromUtc(part.S, tz); var le = TimeZoneInfo.ConvertTimeFromUtc(part.E, tz);
                var ps = new TimeOnly(ls.Hour, ls.Minute); var pe = new TimeOnly(le.Hour, le.Minute);
                if (ps == pe) continue;
                var duration = ProductivityMath.DurationMinutes(ps, pe);
                var work = Math.Min(duration, (int)Math.Round(await WorkedSecondsAsync(db, t.EmployeeId, t.LocalDate, part.S, part.E, now) / 60.0));
                // Units typed at End day go with the main part; Hour tasks count their own hours.
                var u = unitType == UnitType.Hour && units is null ? Math.Round(work / 60.0, 2) : part == longest ? units ?? 0 : 0;
                var r = await svc.CreateAsync(new EntryUpsert([t.EmployeeId], t.ProjectId!.Value, t.TaskId!.Value, t.SubtaskId.Value,
                    DateOnly.FromDateTime(ls) == t.LocalDate || night ? t.LocalDate : DateOnly.FromDateTime(ls),
                    ps, pe, duration - work, 0, u, why), fromTask: true);
                t.EntryId = r.Saved.FirstOrDefault()?.Id;
                t.StartUtc = part.E; // a later failure never saves this part twice
            }
            t.StartUtc = parts[0].S; // shown as from the first saved part
            Finish("saved", parts.Count > 1 ? "Saved around entries already in your PRS." : null);
            await db.SaveChangesAsync();
            return [];
        }
        catch (EntryValidationException ex)
        {
            if (keepOpenOnError) { await db.SaveChangesAsync(); return ex.Errors; }
            Finish("failed", string.Join(" ", ex.Errors)[..Math.Min(300, string.Join(" ", ex.Errors).Length)]);
            await db.SaveChangesAsync();
            return ex.Errors;
        }
    }

    public static async Task<CurrentTaskDto> CurrentAsync(PrsDbContext db, int empId, DateOnly today, DateTime now)
    {
        var list = await db.TaskSessions.AsNoTracking().Where(x => x.EmployeeId == empId && (x.LocalDate == today || x.Status == "open"))
            .OrderBy(x => x.StartUtc).ToListAsync();
        var ids = list.SelectMany(x => new[] { x.SubtaskId }).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var names = await db.Subtasks.Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, Sub = s.Name, Task = s.Task.Name, s.Task.UnitType, Project = s.Task.Project.Name }).ToDictionaryAsync(x => x.Id);
        var pids = list.Where(x => x.ProjectId != null).Select(x => x.ProjectId!.Value).Distinct().ToList();
        var pnames = await db.Projects.Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        var dtos = new List<TaskSessionDto>();
        foreach (var x in list)
        {
            var n = x.SubtaskId is { } sid && names.TryGetValue(sid, out var nn) ? nn : null;
            var worked = await WorkedSecondsAsync(db, empId, x.LocalDate, x.StartUtc, x.EndUtc ?? now, now);
            dtos.Add(new TaskSessionDto(x.Id, x.LocalDate, x.StartUtc, x.EndUtc, x.ProjectId,
                n?.Project ?? (x.ProjectId is { } pid && pnames.TryGetValue(pid, out var pn) ? pn : null),
                x.TaskId, n?.Task, x.SubtaskId, n?.Sub, n?.UnitType, x.Status, x.EndedBy, x.EntryId, worked, x.Note));
        }
        return new CurrentTaskDto(dtos.LastOrDefault(d => d.Status == "open"), dtos.Where(d => d.Date == today).ToList());
    }

    /// <summary>
    /// Today's running tasks as PRS rows with status In progress, ending "now" (so the PRS on the website and in the
    /// app always matches the current time until the day is ended). Id = minus the task id (not an entry yet).
    /// </summary>
    public static async Task<List<EntryDto>> InProgressAsync(PrsDbContext db, IQueryable<TaskSession> open, Clock clock)
    {
        var now = clock.UtcNow;
        var rows = await open.Where(t => t.Status == "open" && t.SubtaskId != null)
            .Select(t => new
            {
                t.Id, t.EmployeeId, t.Employee.Code, t.Employee.FullName, t.Employee.TimeZone, t.LocalDate, t.StartUtc,
                t.ProjectId, t.TaskId, t.SubtaskId,
                Project = db.Projects.Where(p => p.Id == t.ProjectId).Select(p => p.Name).FirstOrDefault(),
                Task = db.Tasks.Where(x => x.Id == t.TaskId).Select(x => new { x.Name, x.UnitType, x.TargetPerHour }).FirstOrDefault(),
                Sub = db.Subtasks.Where(x => x.Id == t.SubtaskId).Select(x => new { x.Name, x.TargetPerHour }).FirstOrDefault(),
            }).ToListAsync();
        var list = new List<EntryDto>();
        foreach (var r in rows)
        {
            var tz = clock.TzOf(r.TimeZone);
            var s = TimeZoneInfo.ConvertTimeFromUtc(r.StartUtc, tz); var e = TimeZoneInfo.ConvertTimeFromUtc(now, tz);
            var duration = Math.Max(0, (int)(e - s).TotalMinutes);
            var work = Math.Min(duration, await WorkedSecondsAsync(db, r.EmployeeId, r.LocalDate, r.StartUtc, now, now) / 60);
            list.Add(new EntryDto(-r.Id, r.EmployeeId, r.Code, r.FullName, r.ProjectId!.Value, r.Project ?? "", r.TaskId!.Value, r.Task?.Name ?? "",
                r.SubtaskId!.Value, r.Sub?.Name ?? "", r.LocalDate, new TimeOnly(s.Hour, s.Minute), new TimeOnly(e.Hour, e.Minute),
                duration - work, 0, duration, work, r.Task?.UnitType ?? UnitType.Other, r.Sub?.TargetPerHour ?? r.Task?.TargetPerHour, 0,
                null, null, null, EntryStatus.InProgress, null, "desktop app", r.StartUtc));
        }
        return list.OrderBy(x => x.EmployeeName).ToList();
    }

    /// <summary>The employee as the signed-in user, for code that runs without a request (the end-of-day job).</summary>
    public static ClaimsPrincipal As(int empId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, empId.ToString())], "server"));
}
