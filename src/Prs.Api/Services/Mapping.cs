using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Services;

public static class Mapping
{
    public static EmployeeDto ToDto(this Employee e) => new(
        e.Id, e.Code, e.FullName, e.Email, e.Department, e.Position, e.Role, e.SupervisorId,
        e.Supervisor?.FullName, e.IsActive, e.CreatedAt, e.TimeZone, e.NightShift, e.EmploymentType);

    public static readonly Expression<Func<ProductivityEntry, EntryDto>> EntryProjection = x => new EntryDto(
        x.Id, x.EmployeeId, x.Employee.Code, x.Employee.FullName,
        x.ProjectId, x.Project.Name, x.TaskId, x.Task.Name, x.SubtaskId, x.Subtask.Name,
        x.WorkDate, x.StartTime, x.EndTime, x.BreakMinutes, x.TypingPracticeMinutes,
        x.DurationMinutes, x.WorkMinutes, x.UnitType, x.TargetPerHour, x.UnitsCompleted,
        null, null, x.LowReason, x.Status, x.ReviewNote,
        x.CreatedBy == null ? null : x.CreatedBy.FullName, x.CreatedAt,
        null, null, null, false, x.Project.IsInternal);

    /// <summary>Fill in derived numbers with the shared ProductivityMath (after the DB query).</summary>
    public static EntryDto WithMath(this EntryDto d) => d with
    {
        UnitsPerHour = Round(ProductivityMath.UnitsPerHour(d.UnitsCompleted, d.WorkMinutes)),
        PercentOfTarget = Round(ProductivityMath.PercentOfTarget(d.UnitsCompleted, d.TargetPerHour, d.WorkMinutes)),
    };

    public static double? Round(double? v, int digits = 1) => v is null ? null : Math.Round(v.Value, digits);
    public static double Round(double v, int digits = 2) => Math.Round(v, digits);

    /// <summary>Idle/active/input seconds the agent recorded during this entry's own start-end window (clipped to it, so a device row only partly inside counts only its overlap).</summary>
    public static async Task<EntryDto> WithActivityAsync(this EntryDto d, PrsDbContext db, Clock clock)
    {
        if (d.ProjectIsInternal) return d; // leave, breaks, meetings... - no computer activity to measure against

        var empTz = await db.Employees.Where(x => x.Id == d.EmployeeId).Select(x => x.TimeZone).FirstOrDefaultAsync();
        var tz = clock.TzOf(empTz);
        var startLocal = d.WorkDate.ToDateTime(d.StartTime);
        var endLocal = d.WorkDate.ToDateTime(d.EndTime);
        if (endLocal <= startLocal) endLocal = endLocal.AddDays(1); // crossed midnight
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), tz);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(endLocal, DateTimeKind.Unspecified), tz);
        var days = new[] { d.WorkDate, d.WorkDate.AddDays(1) };

        var rows = await db.Activities.AsNoTracking()
            .Where(a => a.EmployeeId == d.EmployeeId && days.Contains(a.LocalDate) && a.Device.Status == "approved"
                && a.EndUtc > startUtc && a.StartUtc < endUtc)
            .Select(a => new { a.StartUtc, a.EndUtc, a.State, a.Seconds, a.InputSeconds })
            .ToListAsync();

        int idle = 0, active = 0, input = 0;
        foreach (var a in rows)
        {
            var os = a.StartUtc < startUtc ? startUtc : a.StartUtc;
            var oe = a.EndUtc > endUtc ? endUtc : a.EndUtc;
            var overlap = (oe - os).TotalSeconds;
            if (overlap <= 0) continue;
            if (a.State == "idle") idle += (int)Math.Round(overlap);
            else if (a.State == "active") active += (int)Math.Round(overlap);
            var frac = a.Seconds > 0 ? overlap / a.Seconds : 0;
            input += (int)Math.Round(a.InputSeconds * frac);
        }
        return d with { IdleSeconds = idle, ActiveSeconds = active, InputSeconds = input, HasDeviceData = rows.Count > 0 };
    }
}
