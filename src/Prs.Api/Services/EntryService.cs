using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Services;

/// <summary>Thrown for input that must be fixed; the UI shows each error.</summary>
public class EntryValidationException(IReadOnlyList<string> errors) : Exception("Please fix the highlighted problems.")
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>
/// Creates and updates productivity entries with the data-quality checks PMP was missing:
/// no future dates, no impossible hours, no overlaps, tasks must belong to the project,
/// reason required when below target, unique employee IDs.
/// </summary>
public class EntryService(PrsDbContext db, CurrentUser me, Clock clock, Audit audit, IOptions<PrsOptions> opts, IHttpContextAccessor http)
{
    private readonly PrsOptions _o = opts.Value;

    /// <param name="fromTask">Saving a finished part of the day (End day, switch, switched off): always a real entry.</param>
    public async Task<EntrySaveResult> CreateAsync(EntryUpsert req, bool fromTask = false)
    {
        if (!fromTask && await AsRunningTaskAsync(req) is { } live) return live;
        var (entries, warnings) = await BuildAsync(req, existing: null);
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync();
        foreach (var e in entries) audit.Log("create", "entry", e.Id, new { e.EmployeeId, e.WorkDate, e.UnitsCompleted });
        await db.SaveChangesAsync();
        if (!fromTask)
            foreach (var empId in entries.Select(e => e.EmployeeId).Distinct())
                await WorkTasks.AlignOpenAsync(db, empId, clock.TzOf(await db.Employees.Where(x => x.Id == empId).Select(x => x.TimeZone).FirstAsync()));
        return new EntrySaveResult(await LoadDtos(entries.Select(e => e.Id)), warnings);
    }

    /// <summary>
    /// Filling today's PRS for work that is still going on (end time now or later) = "this is what I'm working on, since
    /// then". It becomes the running task (shown In progress everywhere, keeping up with the current time) and is saved
    /// as an entry when the day is ended - not a separate entry that would double the time.
    /// </summary>
    private async Task<EntrySaveResult?> AsRunningTaskAsync(EntryUpsert r)
    {
        var user = await me.GetAsync();
        if (user.Role == Role.Admin || r.EmployeeIds.Count != 1 || r.EmployeeIds[0] != user.Id) return null;
        var tz = clock.TzOf(user.TimeZone);
        var nowLocal = clock.LocalNowIn(tz);
        var today = DateOnly.FromDateTime(nowLocal);
        if (r.WorkDate != today) return null;
        var endLocal = today.ToDateTime(r.EndTime);
        if (r.EndTime < r.StartTime) endLocal = endLocal.AddDays(1);
        if (endLocal < nowLocal.AddMinutes(-2)) return null; // finished work: a normal entry
        if (!await WorkTasks.ValidAsync(db, r.ProjectId, r.TaskId, r.SubtaskId)) return null; // the normal checks explain it
        var now = clock.UtcNow;
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(r.StartTime), tz);
        if (startUtc > now) startUtc = now;
        var open = await db.TaskSessions.FirstOrDefaultAsync(t => t.EmployeeId == user.Id && t.Status == "open");
        if (open is { SubtaskId: not null } && open.SubtaskId != r.SubtaskId && startUtc > open.StartUtc.AddMinutes(1))
        {
            // Something else was running before this start time: that part is saved, this one runs from the time given.
            var errs = await WorkTasks.CloseAsync(db, this, open, startUtc, "switch", tz, now, keepOpenOnError: true);
            if (errs.Count > 0) throw new EntryValidationException(errs);
            open = null;
        }
        if (open is null)
        {
            open = new TaskSession { EmployeeId = user.Id, LocalDate = today, StartUtc = startUtc, CreatedUtc = now };
            db.TaskSessions.Add(open);
        }
        else if (startUtc < open.StartUtc) open.StartUtc = startUtc;
        // Never before a part of today that is already saved.
        var lastEnd = await db.TaskSessions.Where(t => t.EmployeeId == user.Id && t.LocalDate == today && t.Status != "open" && t.EndUtc != null)
            .MaxAsync(t => (DateTime?)t.EndUtc);
        if (lastEnd is { } le && le > open.StartUtc) open.StartUtc = le;
        open.ProjectId = r.ProjectId; open.TaskId = r.TaskId; open.SubtaskId = r.SubtaskId;
        open.Source = http.HttpContext?.User.Identity?.AuthenticationType == Endpoints.AgentEndpoints.AgentAuth ? "app" : "website";
        open.UpdatedUtc = now;
        await db.SaveChangesAsync();
        audit.Log("task_start", "task", open.Id, new { r.ProjectId, r.TaskId, r.SubtaskId, from = "prs form" });
        await db.SaveChangesAsync();
        var live = await WorkTasks.InProgressAsync(db, db.TaskSessions.Where(t => t.Id == open.Id), clock);
        return new EntrySaveResult(live, ["In progress: it keeps up with the current time and is saved to your PRS when you end the day."]);
    }

    public async Task<EntrySaveResult> UpdateAsync(int id, EntryUpsert req)
    {
        var existing = await db.Entries.FirstOrDefaultAsync(e => e.Id == id)
                       ?? throw new KeyNotFoundException("Entry not found");
        await EnsureCanEdit(existing);
        if (req.EmployeeIds.Count != 1)
            throw new EntryValidationException(["An existing entry belongs to exactly one employee."]);
        var (built, warnings) = await BuildAsync(req, existing);
        var n = built[0];
        var before = new { existing.WorkDate, existing.StartTime, existing.EndTime, existing.UnitsCompleted, existing.TaskId };
        existing.EmployeeId = n.EmployeeId; existing.ProjectId = n.ProjectId; existing.TaskId = n.TaskId;
        existing.SubtaskId = n.SubtaskId; existing.WorkDate = n.WorkDate; existing.StartTime = n.StartTime;
        existing.EndTime = n.EndTime; existing.BreakMinutes = n.BreakMinutes;
        existing.TypingPracticeMinutes = n.TypingPracticeMinutes; existing.DurationMinutes = n.DurationMinutes;
        existing.WorkMinutes = n.WorkMinutes; existing.UnitType = n.UnitType; existing.TargetPerHour = n.TargetPerHour;
        existing.UnitsCompleted = n.UnitsCompleted; existing.LowReason = n.LowReason; existing.Status = n.Status;
        existing.UpdatedAt = DateTime.UtcNow;
        if (n.Status == EntryStatus.Pending) { existing.ReviewNote = null; existing.ReviewedById = null; }
        audit.Log("update", "entry", id, new { before, after = new { n.WorkDate, n.StartTime, n.EndTime, n.UnitsCompleted, n.TaskId } });
        await db.SaveChangesAsync();
        var tzE = await TzOfAsync(existing.EmployeeId);
        await WorkTasks.RewindOpenAsync(db, existing.EmployeeId, tzE);   // shortened: take the freed time back
        await WorkTasks.AlignOpenAsync(db, existing.EmployeeId, tzE);    // lengthened: start after it
        return new EntrySaveResult(await LoadDtos([id]), warnings);
    }

    public async Task DeleteAsync(int id)
    {
        var e = await db.Entries.FirstOrDefaultAsync(x => x.Id == id) ?? throw new KeyNotFoundException("Entry not found");
        await EnsureCanEdit(e);
        db.Entries.Remove(e);
        audit.Log("delete", "entry", id, new { e.EmployeeId, e.WorkDate, e.ProjectId, e.TaskId, e.UnitsCompleted });
        await db.SaveChangesAsync();
        await WorkTasks.RewindOpenAsync(db, e.EmployeeId, await TzOfAsync(e.EmployeeId)); // the running task takes the time back
    }

    private async Task<TimeZoneInfo> TzOfAsync(int empId) =>
        clock.TzOf(await db.Employees.Where(x => x.Id == empId).Select(x => x.TimeZone).FirstAsync());

    public async Task<int> ReviewAsync(ReviewRequest req)
    {
        var user = await me.GetAsync();
        if (!await me.HasAsync(Permission.ApproveProductivity)) throw new UnauthorizedAccessException();
        if (req.Action == ReviewAction.Reject && string.IsNullOrWhiteSpace(req.Note))
            throw new EntryValidationException(["Give a reason when rejecting entries."]);
        var entries = await db.Entries.Where(e => req.Ids.Contains(e.Id)).ToListAsync();
        var n = 0;
        foreach (var e in entries)
        {
            if (!await me.CanManageEntryAsync(e.EmployeeId, e.ProjectId)) continue; // nobody approves their own work
            e.Status = req.Action == ReviewAction.Approve ? EntryStatus.Approved : EntryStatus.Rejected;
            e.ReviewNote = req.Note; e.ReviewedById = user.Id; e.UpdatedAt = DateTime.UtcNow;
            audit.Log(req.Action == ReviewAction.Approve ? "approve" : "reject", "entry", e.Id, new { req.Note });
            n++;
        }
        await db.SaveChangesAsync();
        if (req.Action == ReviewAction.Reject)
            foreach (var empId in entries.Select(e => e.EmployeeId).Distinct())
                await WorkTasks.RewindOpenAsync(db, empId, await TzOfAsync(empId)); // a rejected entry's time is not lost
        return n;
    }

    private async Task EnsureCanEdit(ProductivityEntry e)
    {
        // Only admins may edit or delete saved productivity.
        var user = await me.GetAsync();
        if (user.Role == Role.Admin) return;
        throw new UnauthorizedAccessException("Only admins can edit or delete productivity.");
    }

    internal async Task<(List<ProductivityEntry> Entries, List<string> Warnings)> BuildAsync(EntryUpsert r, ProductivityEntry? existing)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var user = await me.GetAsync();

        var empIds = r.EmployeeIds.Distinct().ToList();
        if (empIds.Count == 0) errors.Add("Choose at least one employee.");
        if (empIds.Count > 300) errors.Add("At most 300 employees per save.");

        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == r.ProjectId);
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == r.TaskId);
        var subtask = await db.Subtasks.FirstOrDefaultAsync(s => s.Id == r.SubtaskId);
        if (project is null || !project.IsActive) errors.Add("Choose an active project.");
        if (task is null || task.ProjectId != r.ProjectId || !task.IsActive) errors.Add("The task does not belong to this project.");
        if (subtask is null || subtask.TaskId != r.TaskId || !subtask.IsActive) errors.Add("The subtask does not belong to this task.");

        // ---- Date and time (the "today" check is done per employee, in their own time zone, below) ----
        var today = clock.Today;
        if (r.WorkDate > today.AddDays(1)) errors.Add($"Date {r.WorkDate:dd/MM/yyyy} is in the future.");
        else if (r.WorkDate < today.AddDays(-62)) warnings.Add("This date is more than 2 months ago.");

        var duration = ProductivityMath.DurationMinutes(r.StartTime, r.EndTime);
        if (duration > ProductivityMath.MaxShiftMinutes)
            errors.Add($"Shift of {duration / 60.0:0.#} h is longer than 16 h. Check the start and end times.");
        var endsAt = r.WorkDate.ToDateTime(r.StartTime).AddMinutes(duration);

        if (r.BreakMinutes < 0 || r.TypingPracticeMinutes < 0) errors.Add("Break and typing practice cannot be negative.");
        var work = ProductivityMath.WorkMinutes(duration, r.BreakMinutes, r.TypingPracticeMinutes);
        if (work < 0) errors.Add("Break plus typing practice is longer than the shift.");

        // ---- Units ----
        var unitType = task?.UnitType ?? UnitType.Other;
        // The system's target always wins; when the subtask/task has none, the person may give one (optional).
        var dbTarget = subtask?.TargetPerHour ?? task?.TargetPerHour;
        if (dbTarget is null && r.TargetPerHour is < 0 or > 100_000) errors.Add("Target per hour must be between 0 and 100,000.");
        var target = dbTarget ?? (r.TargetPerHour is > 0 and <= 100_000 ? r.TargetPerHour : null);
        if (r.UnitsCompleted < 0) errors.Add("Units completed cannot be negative.");
        if (r.UnitsCompleted > 1_000_000) errors.Add("Units completed is unrealistically large.");
        var workHours = Math.Max(work, 0) / 60.0;
        // Warnings only: some projects record "Hour"/"FTE" units differently (e.g. minutes).
        if (unitType == UnitType.Hour && r.UnitsCompleted > workHours + 0.05)
            warnings.Add($"Unit type is Hour, but {r.UnitsCompleted:0.##} units is more than the {workHours:0.##} hours worked. Please double-check.");
        var pct = ProductivityMath.PercentOfTarget(r.UnitsCompleted, target, Math.Max(work, 0));
        var reason = string.IsNullOrWhiteSpace(r.LowReason) ? null : r.LowReason.Trim();
        if (pct is not null && pct < _o.LowProductivityThreshold && reason is null)
            errors.Add($"Productivity is {pct:0}% of target. Give a reason for low productivity.");
        if (pct is > 300) warnings.Add($"Productivity is {pct:0}% of target. Double-check the units.");

        if (errors.Count > 0) throw new EntryValidationException(errors);

        // ---- Per employee ----
        var employees = await db.Employees.Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
        var assigned = project!.IsInternal ? null : (await db.Assignments
                .Where(a => empIds.Contains(a.EmployeeId) && a.ProjectId == r.ProjectId && a.StartDate <= r.WorkDate
                            && (a.EndDate == null || a.EndDate >= r.WorkDate))
                .Select(a => a.EmployeeId).ToListAsync()).ToHashSet();

        var start = r.WorkDate.ToDateTime(r.StartTime);
        var lo = r.WorkDate.AddDays(-1); var hi = r.WorkDate.AddDays(1);
        var nearby = await db.Entries
            .Where(e => empIds.Contains(e.EmployeeId) && e.WorkDate >= lo && e.WorkDate <= hi
                        && e.Status != EntryStatus.Rejected && (existing == null || e.Id != existing.Id))
            .Select(e => new { e.EmployeeId, e.WorkDate, e.StartTime, e.DurationMinutes }).ToListAsync();

        var result = new List<ProductivityEntry>();
        foreach (var id in empIds)
        {
            if (!employees.TryGetValue(id, out var emp)) { errors.Add($"Employee #{id} does not exist."); continue; }
            var label = $"{emp.Code} {emp.FullName}";
            if (!emp.IsActive) errors.Add($"{label} is locked.");
            var empTz = clock.TzOf(emp.TimeZone);
            var empToday = clock.TodayIn(empTz);
            if (r.WorkDate > empToday) { errors.Add($"Date {r.WorkDate:dd/MM/yyyy} is in the future for {emp.FullName.Split(' ')[0]} ({empTz.Id})."); continue; }
            // Like PMP, staff may fill in today's shift before it ends: allowed, with a reminder.
            if (r.WorkDate == empToday && endsAt > clock.LocalNowIn(empTz).AddMinutes(15) && !warnings.Any(w => w.StartsWith("End time")))
                warnings.Add("End time is later than now; remember to correct it if the shift ends differently.");

            EntryStatus status;
            if (id != user.Id && await me.HasAsync(Permission.CreateForOthers) && await me.CanManageEntryAsync(id, r.ProjectId)) status = EntryStatus.Approved;
            else if (id == user.Id && _o.AllowSelfEntry && await me.HasAsync(Permission.CreateProductivity))
                status = await me.IsAdminAsync() ? EntryStatus.Approved : EntryStatus.Pending;
            else { errors.Add($"You cannot log time for {label}."); continue; }
            if ((await me.AllowedProjectIdsAsync()) is { } allowed && !allowed.Contains(r.ProjectId) && !project.IsInternal)
            { errors.Add("You are not allowed to log on this project."); continue; }

            if (assigned is not null && !assigned.Contains(id))
            {
                var msg = $"{label} is not assigned to this project on {r.WorkDate:dd/MM/yyyy}.";
                if (_o.RequireAssignment) errors.Add(msg); else warnings.Add(msg);
            }

            // More time in the PRS than the computer recorded that day (e.g. 08:00-17:00 with no lunch break): say so.
            var recorded = DayClock.UnionSeconds(await db.Activities
                .Where(a => a.EmployeeId == id && a.LocalDate == r.WorkDate && a.State == "active" && a.Device.Status == "approved")
                .Select(a => new ValueTuple<DateTime, DateTime>(a.StartUtc, a.EndUtc)).ToListAsync()) / 60;
            if (recorded > 0)
            {
                var others = await db.Entries.Where(e => e.EmployeeId == id && e.WorkDate == r.WorkDate && e.Status != EntryStatus.Rejected
                                                         && (existing == null || e.Id != existing.Id)).SumAsync(e => e.WorkMinutes);
                if (others + work > recorded + 30)
                    warnings.Add($"The computer recorded {recorded / 60}h {recorded % 60:00}m on {r.WorkDate:dd/MM/yyyy}; with this entry the PRS says " +
                                 $"{(others + work) / 60}h {(others + work) % 60:00}m. Include breaks (e.g. lunch) or check the times.");
            }

            foreach (var o in nearby.Where(n => n.EmployeeId == id))
            {
                var oStart = o.WorkDate.ToDateTime(o.StartTime);
                if (start < oStart.AddMinutes(o.DurationMinutes) && oStart < endsAt)
                {
                    errors.Add($"{label} already has an entry at {o.StartTime:HH\\:mm} on {o.WorkDate:dd/MM/yyyy} that overlaps this time.");
                    break;
                }
            }

            result.Add(new ProductivityEntry
            {
                EmployeeId = id, ProjectId = r.ProjectId, TaskId = r.TaskId, SubtaskId = r.SubtaskId,
                WorkDate = r.WorkDate, StartTime = r.StartTime, EndTime = r.EndTime,
                BreakMinutes = r.BreakMinutes, TypingPracticeMinutes = r.TypingPracticeMinutes,
                DurationMinutes = duration, WorkMinutes = work, UnitType = unitType, TargetPerHour = target,
                UnitsCompleted = r.UnitsCompleted, LowReason = reason, Status = status,
                CreatedById = user.Id,
            });
        }
        if (errors.Count > 0) throw new EntryValidationException(errors);
        return (result, warnings);
    }

    public async Task<List<EntryDto>> LoadDtos(IEnumerable<int> ids)
    {
        var list = ids.ToList();
        var rows = await db.Entries.Where(e => list.Contains(e.Id)).Select(Mapping.EntryProjection).ToListAsync();
        return rows.Select(r => r.WithMath()).ToList();
    }
}
