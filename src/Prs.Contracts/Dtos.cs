namespace Prs.Contracts;

// ---------- Common ----------
public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
public record IdName(int Id, string Name);
public record RowResult(int Row, bool Ok, string? Error, IReadOnlyList<string> Warnings);
public record ImportResult(bool DryRun, int Imported, int Failed, IReadOnlyList<RowResult> Rows);

// ---------- Auth ----------
public record LoginRequest(string Code, string Password, bool Remember = false);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record MeDto(int Id, string Code, string FullName, Role Role, bool MustChangePassword, bool AllowSelfEntry,
    IReadOnlyList<Permission> Permissions, IReadOnlyList<int> ProjectIds, string? TimeZone = null, EmploymentType? EmploymentType = null,
    string? Email = null, string? Position = null);  // Position is shown, not editable by the person
/// <summary>What a person may change about themselves. Role, employee type, department and rights stay with an admin.</summary>
public record MyProfile(string FullName, string? Email);

// ---------- Forgot password ----------
public record PasswordResetAsk(string Identifier, string Message);
public record PasswordRequestDto(int Id, int EmployeeId, string Code, string FullName, string? Email, string Message, DateTime CreatedUtc, string Status, string? HandledBy, DateTime? HandledUtc);

// ---------- Employees ----------
public record EmployeeDto(
    int Id, string Code, string FullName, string? Email, string? Department, string? Position,
    Role Role, int? SupervisorId, string? SupervisorName, bool IsActive, DateTime CreatedAt, string? TimeZone = null, bool NightShift = false,
    EmploymentType? EmploymentType = null);

public record EmployeeUpsert(
    string Code, string FullName, string? Email, string? Department, string? Position,
    Role Role, int? SupervisorId, string? TimeZone = null, bool? NightShift = null, EmploymentType? EmploymentType = null);

/// <summary>Set the employment type for many people at once: these codes get Type; with OthersGetOpposite,
/// every other non-admin employee gets the other type (e.g. "these are FTE, everyone else is a consultant").</summary>
/// <summary>Set the listed people to <paramref name="Type"/>; when <paramref name="OthersType"/> is given, everyone not listed gets that type.</summary>
public record EmploymentTypeBulk(IReadOnlyList<string> Codes, EmploymentType Type, EmploymentType? OthersType = null);
public record EmploymentTypeBulkResult(int Updated, int OthersUpdated, IReadOnlyList<string> UnknownCodes);

public record LockRequest(bool Locked);
public record TempPasswordDto(string TemporaryPassword);
public record CreatedEmployeeDto(EmployeeDto Employee, string TemporaryPassword);

// ---------- Projects / tasks / subtasks ----------
public record SubtaskDto(int Id, int TaskId, string Name, bool IsActive, double? TargetPerHour = null);
public record TaskDto(int Id, int ProjectId, string Name, UnitType UnitType, double? TargetPerHour, bool IsActive, IReadOnlyList<SubtaskDto> Subtasks);
public record ProjectDto(
    int Id, string? Code, string Name, string? Client, string? Description, bool IsInternal, bool IsActive,
    int TaskCount, int MemberCount, DateTime CreatedAt);
public record ProjectDetailDto(ProjectDto Project, IReadOnlyList<TaskDto> Tasks);

public record ProjectUpsert(string? Code, string Name, string? Client, string? Description, bool IsInternal, bool IsActive);
public record TaskUpsert(string Name, UnitType UnitType, double? TargetPerHour, bool IsActive);
public record SubtaskUpsert(string Name, bool IsActive, double? TargetPerHour = null);

// ---------- Assignments ----------
public record AssignmentDto(
    int Id, int EmployeeId, string EmployeeCode, string EmployeeName, int ProjectId, string ProjectName,
    int? TaskId, string? TaskName, DateOnly StartDate, DateOnly? EndDate, bool IsCurrent, string? AssignedBy,
    EmploymentType? EmploymentType = null);

public record AssignRequest(IReadOnlyList<int> EmployeeIds, int ProjectId, int? TaskId, DateOnly StartDate, DateOnly? EndDate);
public record EndAssignmentRequest(DateOnly EndDate);

// ---------- Lookups (cascading dropdowns) ----------
public record LookupSubtask(int Id, string Name, double? TargetPerHour = null);
public record LookupTask(int Id, string Name, UnitType UnitType, double? TargetPerHour, IReadOnlyList<LookupSubtask> Subtasks);
public record LookupProject(int Id, string Name, string? Code, bool IsInternal, IReadOnlyList<LookupTask> Tasks, string? Client = null);
public record LookupEmployee(int Id, string Code, string FullName, string? Department, EmploymentType? EmploymentType = null);
public record LookupsDto(IReadOnlyList<LookupProject> Projects, IReadOnlyList<LookupEmployee> Employees, IReadOnlyList<string> Departments);

// ---------- Productivity entries ----------
public record EntryDto(
    int Id, int EmployeeId, string EmployeeCode, string EmployeeName,
    int ProjectId, string ProjectName, int TaskId, string TaskName, int SubtaskId, string SubtaskName,
    DateOnly WorkDate, TimeOnly StartTime, TimeOnly EndTime, int BreakMinutes, int TypingPracticeMinutes,
    int DurationMinutes, int WorkMinutes, UnitType UnitType, double? TargetPerHour, double UnitsCompleted,
    double? UnitsPerHour, double? PercentOfTarget, string? LowReason, EntryStatus Status, string? ReviewNote,
    string? CreatedBy, DateTime CreatedAt,
    /// <summary>Idle/active/keyboard-mouse seconds from the laptop agent during this entry's own time window. Null until a device reported anything for it; only filled in on the single-entry page, not the list.</summary>
    int? IdleSeconds = null, int? ActiveSeconds = null, int? InputSeconds = null, bool HasDeviceData = false,
    /// <summary>True for non-production projects (Company Downtime: leave, breaks, meetings, training...). Target, device idle/active and day logs don't apply to these.</summary>
    bool ProjectIsInternal = false);

public record EntryUpsert(
    IReadOnlyList<int> EmployeeIds, int ProjectId, int TaskId, int SubtaskId, DateOnly WorkDate,
    TimeOnly StartTime, TimeOnly EndTime, int BreakMinutes, int TypingPracticeMinutes,
    double UnitsCompleted, string? LowReason,
    /// <summary>Target per hour typed by the person. Used only when the subtask/task has no target in the system.</summary>
    double? TargetPerHour = null);

public record EntryTotals(int Count, double WorkHours, double Units, double? PercentOfTarget);
public record EntryListDto(PagedResult<EntryDto> Page, EntryTotals Totals);
public record EntrySaveResult(IReadOnlyList<EntryDto> Saved, IReadOnlyList<string> Warnings);
public record ReviewRequest(IReadOnlyList<int> Ids, ReviewAction Action, string? Note);
public record ValidationProblem(string Message, IReadOnlyList<string> Errors);

// ---------- Reports / dashboard ----------
public record ReportRow(
    string Key, string Label, int Entries, int Employees, double WorkHours, double Units,
    string UnitTypes, double? UnitsPerHour, double? PercentOfTarget, int LowCount);

public record TrendPoint(DateOnly Date, double WorkHours, double Units, double? PercentOfTarget, int Entries);
public record Kpis(double WorkHours, int Entries, int ActiveEmployees, double? PercentOfTarget, int PendingApprovals, int LowProductivity);
public record DashboardDto(
    Kpis Kpis, Kpis PreviousKpis, IReadOnlyList<TrendPoint> Trend, IReadOnlyList<ReportRow> ByProject,
    IReadOnlyList<ReportRow> TopEmployees, IReadOnlyList<ReportRow> BottomEmployees, IReadOnlyList<EntryDto> Recent);

// ---------- Audit ----------
public record AuditDto(int Id, DateTime At, string? Actor, string Action, string Entity, int? EntityId, string? Detail);

// ---------- Today / live day counter ----------
/// <summary>FromApp: the time comes from the desktop app (counts by itself; no Start/Stop needed).</summary>
public record TodayMeDto(DateOnly Date, bool Running, DateTime? RunningSinceUtc, int SecondsToday, int TargetSeconds, DateTime ServerUtc, bool FromApp = false,
    bool OnBreak = false, DateTime? BreakSinceUtc = null, int BreakSecondsToday = 0, DateTime? CountingFromUtc = null);
public record TodayTeamRow(int EmployeeId, string Code, string FullName, string? Department, string Status,
    DateTime? RunningSinceUtc, int SecondsToday, int TargetSeconds, double LoggedHours, string? LastTask);
public record TodayTeamDto(DateOnly Date, DateTime ServerUtc, IReadOnlyList<TodayTeamRow> Rows);

// ---------- Desktop agent (TimeTracker.exe) <-> API ----------
public record AgentEnrollRequest(string EnrollKey, string EmployeeCode, string Password, string Hostname, string OsUser, string AgentVersion);
/// <summary>Tracked = false for admins: they can sign in to the app, but their time is not counted.</summary>
public record AgentEnrollResponse(int DeviceId, string Token, string Status, string EmployeeName, bool Tracked = true);
/// <summary>TodayActiveSeconds is the website's number at ServerUtc; Running = it is counting up right now (app or website Start).</summary>
public record AgentStatusDto(string DeviceStatus, string EmployeeName, int TodayActiveSeconds, int TargetSeconds, DateTime ServerUtc, bool Tracked = true, bool Running = false,
    bool OnBreak = false, DateTime? BreakSinceUtc = null, int PendingBreaks = 0, DateTime? CountingFromUtc = null);
/// <summary>One continuous period with the same state and foreground app. State: "active" or "idle".</summary>
/// <summary>InputSeconds: seconds in this period with keyboard/mouse use (counts only, never what was typed).</summary>
public record ActivitySegment(long ClientId, DateOnly LocalDate, DateTime StartUtc, DateTime EndUtc, string State, string? Process, string? Title, int InputSeconds = 0);
public record ActivityBatch(IReadOnlyList<ActivitySegment> Segments);
public record ActivityAccepted(IReadOnlyList<long> AcceptedClientIds, IReadOnlyList<string> Rejected);
/// <summary>The computer's timeline: power_on, power_off, started, locked, unlocked, sleep, wake, idle, back.</summary>
public record AgentEventDto(long ClientId, DateTime AtUtc, string Kind, string? Detail);
public record AgentEventBatch(IReadOnlyList<AgentEventDto> Events);

// ---------- Shifts (built from agent activity) ----------
public record ShiftRow(int EmployeeId, string Code, string FullName, DateOnly Date, DateTime? FirstActivityUtc, DateTime? LastActivityUtc,
    int ActiveSeconds, int IdleSeconds, int AwaySeconds, int Segments, string? TopApp, int PrsWorkMinutes = 0, int BreakSeconds = 0);
public record ShiftSegmentDto(DateTime StartUtc, DateTime EndUtc, string State, string? Process, string? Title, int InputSeconds = 0, string? Site = null);

// ---------- Activity analysis (one person, one day) ----------
/// <summary>Category: Work, Browsing, Video, Music, Social, Chat, Games, Shopping, News or Other.</summary>
public record UsageRow(string Name, string Category, int Seconds, int InputSeconds);
/// <summary>Kind: off (computer off / app stopped), away (locked / asleep), idle (no keyboard or mouse).</summary>
public record DayGap(DateTime StartUtc, DateTime EndUtc, string Kind, string? Detail);
public record TimelineEventDto(DateTime AtUtc, string Kind, string? Detail);
public record HourBucket(int Hour, int ActiveSeconds, int IdleSeconds, int InputSeconds);
/// <summary>Via: "desktop app" or "website" (where the entry was created).</summary>
public record PrsEntryBrief(int Id, TimeOnly Start, TimeOnly End, int WorkMinutes, string Project, string Task, string Subtask, EntryStatus Status, string? Via = null);
/// <summary>
/// FirstOnUtc = first activity; LastOffUtc = last activity (the computer was turned off or left after it: went home).
/// Gaps between them are listed so the person can explain them in their PRS (system update, meeting...).
/// </summary>
public record DayAnalysisDto(int EmployeeId, string Code, string FullName, DateOnly Date, DateTime? FirstOnUtc, DateTime? LastOffUtc,
    int ActiveSeconds, int IdleSeconds, int AwaySeconds, int InputSeconds, int PrsWorkMinutes,
    IReadOnlyList<UsageRow> Apps, IReadOnlyList<UsageRow> Sites, IReadOnlyList<UsageRow> Categories,
    IReadOnlyList<DayGap> Gaps, IReadOnlyList<TimelineEventDto> Events, IReadOnlyList<HourBucket> Hours,
    IReadOnlyList<ShiftSegmentDto> Segments, IReadOnlyList<PrsEntryBrief> Entries, IReadOnlyList<BreakDto>? Breaks = null, int WorkedSeconds = 0);
public record DeviceDto(int Id, int EmployeeId, string EmployeeCode, string EmployeeName, string Hostname, string OsUser, string Status,
    string? AgentVersion, DateTime EnrolledAt, DateTime? LastSeenAt, bool Online);

/// <summary>Supervisor/admin sets an employee's password (they don't need the old one).</summary>
public record SetPasswordRequest(string NewPassword);

// ---------- Rights ----------
/// <summary>ProjectIds empty = all projects in their scope; otherwise only these projects.</summary>
public record RightsDto(int EmployeeId, string Code, string FullName, Role Role, bool UsesRoleDefaults,
    IReadOnlyList<Permission> Permissions, IReadOnlyList<int> ProjectIds, string? TimeZone = null);
/// <summary>Admin panel: change someone's role (their rights go back to that role's defaults).</summary>
public record RoleChange(Role Role);
/// <summary>Admin panel: give several people the same role at once.</summary>
public record BulkRoleChange(IReadOnlyList<int> EmployeeIds, Role Role);
public record SkippedPerson(int Id, string Name, string Reason);
public record BulkRoleResult(int Updated, IReadOnlyList<SkippedPerson> Skipped);
/// <summary>When someone last signed in to the website, and when their desktop app last reported.</summary>
public record LastSeen(int EmployeeId, DateTime? WebSignIn, DateTime? DesktopSeen);
/// <summary>Admin panel header: how many active people have each role, and how many are locked.</summary>
public record RoleCounts(int Admins, int Supervisors, int Employees, int Locked);
public record RightsUpdate(Role Role, bool UseRoleDefaults, IReadOnlyList<Permission> Permissions, IReadOnlyList<int> ProjectIds);

/// <summary>Pre-filled Project / Task / Subtask for a new entry: the person's last entry, else their current assignment. Source: "last" or "assignment".</summary>
public record EntryDefaults(int? ProjectId, int? TaskId, int? SubtaskId, string? Source);

/// <summary>
/// Everything the desktop app's PRS page needs for one day, in one call: what they may log on, the pre-filled
/// project/task and times, the day's entries (the same ones the website shows) and the recorded time to compare.
/// </summary>
public record AgentPrsDto(DateOnly Date, bool CanCreate, int RecordedSeconds, LookupsDto Lookups, EntryDefaults Defaults,
    EntrySuggestion? Suggestion, IReadOnlyList<EntryDto> Entries);

/// <summary>Times suggested from the laptop agent for the entry form ("please confirm").</summary>
public record EntrySuggestion(DateOnly Date, TimeOnly Start, TimeOnly End, int ActiveMinutes, int IdleMinutes, int AwayMinutes,
    int SuggestedBreakMinutes, bool StartsAfterExistingEntry, string? TopApp,
    int TodayWorkedMinutes = 0, int AlreadyInPrsMinutes = 0, bool StillWorking = false);

/// <summary>A break. Status: open (paused now) | pending (waiting for an answer) | break | auto (no answer: recorded as a break) | worked.</summary>
public record BreakDto(int Id, DateOnly Date, DateTime StartUtc, DateTime? EndUtc, int Seconds, string Source, string Status, string? Reason, DateTime? AutoAtUtc);
public record BreaksMeDto(BreakDto? Open, IReadOnlyList<BreakDto> Pending, IReadOnlyList<BreakDto> Today, int BreakSecondsToday, IReadOnlyList<string> Reasons);
/// <summary>IsBreak = true: "yes, record the break" (not counted). False: "I was working" (counted as work).</summary>
public record BreakDecision(bool IsBreak, string? Reason);
public record PauseRequest(string? Reason);

/// <summary>The current task (or a finished part of the day). Status: open | saved | failed | needs_task.</summary>
public record TaskSessionDto(int Id, DateOnly Date, DateTime StartUtc, DateTime? EndUtc, int? ProjectId, string? ProjectName,
    int? TaskId, string? TaskName, int? SubtaskId, string? SubtaskName, UnitType? UnitType, string Status, string? EndedBy,
    int? EntryId, int WorkedSeconds, string? Note);
public record CurrentTaskDto(TaskSessionDto? Open, IReadOnlyList<TaskSessionDto> Today);
/// <summary>Start, or switch to, a project / task / subtask from now on.</summary>
public record TaskStartRequest(int ProjectId, int TaskId, int SubtaskId);
/// <summary>End the current task now and save it as a PRS entry (units and reason as on the PRS form).</summary>
public record TaskEndRequest(double? UnitsCompleted, string? LowReason);
public record TaskEndResult(CurrentTaskDto Current, IReadOnlyList<string> Errors);
/// <summary>Correct the running task (a wrong project / task / subtask) without splitting it. StartTime is ignored: the start is read-only.</summary>
public record TaskEditRequest(int ProjectId, int TaskId, int SubtaskId, TimeOnly? StartTime);
