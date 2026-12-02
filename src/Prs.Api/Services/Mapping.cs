using System.Linq.Expressions;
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
        x.CreatedBy == null ? null : x.CreatedBy.FullName, x.CreatedAt);

    /// <summary>Fill in derived numbers with the shared ProductivityMath (after the DB query).</summary>
    public static EntryDto WithMath(this EntryDto d) => d with
    {
        UnitsPerHour = Round(ProductivityMath.UnitsPerHour(d.UnitsCompleted, d.WorkMinutes)),
        PercentOfTarget = Round(ProductivityMath.PercentOfTarget(d.UnitsCompleted, d.TargetPerHour, d.WorkMinutes)),
    };

    public static double? Round(double? v, int digits = 1) => v is null ? null : Math.Round(v.Value, digits);
    public static double Round(double v, int digits = 2) => Math.Round(v, digits);
}
