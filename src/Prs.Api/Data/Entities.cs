using Prs.Contracts;

namespace Prs.Api.Data;

public class Employee
{
    public int Id { get; set; }
    public string Code { get; set; } = "";          // UNIQUE - prevents PMP's "one ID, two people"
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Department { get; set; }
    public string? Position { get; set; }
    public Role Role { get; set; } = Role.Employee;
    public int? SupervisorId { get; set; }
    public Employee? Supervisor { get; set; }
    public bool IsActive { get; set; } = true;       // false = locked
    public string? PasswordHash { get; set; }
    public bool MustChangePassword { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Internal id in the old PMP system (for history import).</summary>
    public int? PmpId { get; set; }
    /// <summary>Custom rights (comma list of Permission). null = defaults for the role.</summary>
    public string? Permissions { get; set; }
    /// <summary>IANA time zone where this person works (e.g. Africa/Nairobi, Asia/Phnom_Penh). Set from their browser/laptop.</summary>
    public string? TimeZone { get; set; }
    /// <summary>Works nights: the shift crosses midnight and is one PRS entry dated the night it started.</summary>
    public bool NightShift { get; set; }
    /// <summary>FTE (staff) or Consultant. New people start as FTE.</summary>
    public EmploymentType? EmploymentType { get; set; } // FTE / Consultant; null = not set yet (admin or the person fills it in)
}

/// <summary>Limits a person to specific projects. No rows = no project limit.</summary>
public class ProjectAccess
{
    public int EmployeeId { get; set; }
    public int ProjectId { get; set; }
}

public class Project
{
    public int Id { get; set; }
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    public string? Client { get; set; }
    public string? Description { get; set; }
    /// <summary>Internal projects (e.g. "Company Downtime - NBO") are open to everyone without assignment.</summary>
    public bool IsInternal { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int? PmpId { get; set; }
    public List<TaskItem> Tasks { get; set; } = [];
}

public class TaskItem
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;
    public string Name { get; set; } = "";
    public UnitType UnitType { get; set; } = UnitType.Hour;
    public double? TargetPerHour { get; set; }
    public bool IsActive { get; set; } = true;
    public int? PmpId { get; set; }
    public List<Subtask> Subtasks { get; set; } = [];
}

public class Subtask
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public TaskItem Task { get; set; } = null!;
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public int? PmpId { get; set; }
    /// <summary>PMP sets targets per subtask; overrides the task target when set.</summary>
    public double? TargetPerHour { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
}

public class Assignment
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;
    public int? TaskId { get; set; }
    public TaskItem? Task { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public int? AssignedById { get; set; }
    public Employee? AssignedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ProductivityEntry
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;
    public int TaskId { get; set; }
    public TaskItem Task { get; set; } = null!;
    public int SubtaskId { get; set; }
    public Subtask Subtask { get; set; } = null!;
    public DateOnly WorkDate { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public int BreakMinutes { get; set; }
    public int TypingPracticeMinutes { get; set; }
    public int DurationMinutes { get; set; }
    public int WorkMinutes { get; set; }
    public UnitType UnitType { get; set; }
    public double? TargetPerHour { get; set; }   // snapshot of the task target when saved
    public double UnitsCompleted { get; set; }
    public string? LowReason { get; set; }
    public EntryStatus Status { get; set; } = EntryStatus.Approved;
    public string? ReviewNote { get; set; }
    public int? CreatedById { get; set; }
    public Employee? CreatedBy { get; set; }
    public int? ReviewedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class AuditLog
{
    public int Id { get; set; }
    public int? ActorId { get; set; }
    public Employee? Actor { get; set; }
    public string Action { get; set; } = "";
    public string Entity { get; set; } = "";
    public int? EntityId { get; set; }
    public string? Detail { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

/// <summary>A clock-in period ("Start" to "Stop") feeding the live day counter.</summary>
public class WorkSession
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public DateOnly WorkDate { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string Source { get; set; } = "web";   // web | agent
}

/// <summary>A laptop running the TimeTracker agent, enrolled to one employee.</summary>
public class Device
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public string Hostname { get; set; } = "";
    public string OsUser { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Status { get; set; } = "pending";   // pending | approved | revoked
    public string? AgentVersion { get; set; }
    public DateTime EnrolledAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }
}

/// <summary>Activity recorded automatically by the agent (active / idle). Sleep, lock and shutdown produce no rows (= away).</summary>
public class Activity
{
    public long Id { get; set; }
    public int DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public int EmployeeId { get; set; }
    public long ClientId { get; set; }
    public DateOnly LocalDate { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public int Seconds { get; set; }
    public string State { get; set; } = "active";
    public string? Process { get; set; }
    public string? Title { get; set; }
    /// <summary>Seconds with keyboard/mouse use in this period (counts only).</summary>
    public int InputSeconds { get; set; }
}

/// <summary>The computer's timeline from the agent: turned on/off, locked, asleep, idle... (one row per event).</summary>
public class AgentEvent
{
    public long Id { get; set; }
    public int DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public int EmployeeId { get; set; }
    public long ClientId { get; set; }
    public DateOnly LocalDate { get; set; }
    public DateTime AtUtc { get; set; }
    public string Kind { get; set; } = "";
    public string? Detail { get; set; }
}

/// <summary>Someone who cannot sign in asks an admin to reset their password (from the login page).</summary>
public class PasswordRequest
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public string Message { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string Status { get; set; } = "open";   // open | done
    public int? HandledById { get; set; }
    public DateTime? HandledUtc { get; set; }
}

/// <summary>
/// A break: started with Pause (website or app), or found by the server (no work for 10+ minutes between two working
/// periods). When it ends the person is asked "were you on a break?": yes = not counted, "I was working" = counted.
/// No answer within 10 minutes = recorded as a break automatically.
/// </summary>
public class WorkBreak
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public DateOnly LocalDate { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }          // null while paused
    public string Source { get; set; } = "";       // website | app | detected
    public string Status { get; set; } = "";       // open | pending | break | auto | worked
    public string? Reason { get; set; }            // Lunch, Tea break, Personal, ...
    public DateTime CreatedUtc { get; set; }
    public DateTime? AskedUtc { get; set; }        // when it ended and the question started (auto-record 10 min later)
    public DateTime? DecidedUtc { get; set; }
    public string? DecidedVia { get; set; }        // website | app | auto
}

/// <summary>
/// What someone is working on now (project / task / subtask), from when to when. The desktop app keeps one open
/// while the computer is in use: it starts with yesterday's choice, the person can switch during the day, and each
/// part of the day becomes a PRS entry when they press End task, switch, or switch the computer off (saved by the
/// server, ending at the time it went off).
/// </summary>
public class TaskSession
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public DateOnly LocalDate { get; set; }
    public int? ProjectId { get; set; }
    public int? TaskId { get; set; }
    public int? SubtaskId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string Status { get; set; } = "open";   // open | saved | failed | needs_task
    public string? EndedBy { get; set; }            // user | switch | shutdown | midnight | idle
    public string Source { get; set; } = "auto";   // auto | app | website
    public int? EntryId { get; set; }
    public string? Note { get; set; }               // why it could not be saved
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
