using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Services;

public class PrsOptions
{
    /// <summary>Employees may log their own entries; they land as Pending until a supervisor approves.</summary>
    public bool AllowSelfEntry { get; set; } = true;
    /// <summary>Entries below this % of target must give a reason for low productivity.</summary>
    public double LowProductivityThreshold { get; set; } = 90;
    /// <summary>If true, entries on a non-internal project require an active assignment (otherwise a warning).</summary>
    public bool RequireAssignment { get; set; }
    public string TimeZone { get; set; } = "Africa/Nairobi";
}

/// <summary>
/// Time, in the right time zone. Staff work in several countries (Kenya, Cambodia, ...), so "today",
/// future-date checks and the midnight reset use the person's own zone:
///   the browser/laptop's zone (X-Time-Zone header) → the signed-in person's saved zone → the configured default.
/// </summary>
public class Clock(TimeProvider time, Microsoft.Extensions.Options.IOptions<PrsOptions> opts, IHttpContextAccessor http)
{
    public const string Header = "X-Time-Zone";
    private readonly TimeZoneInfo _default = Find(opts.Value.TimeZone) ?? TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "EAT", "EAT");
    private TimeZoneInfo? _tz;

    /// <summary>Finds an IANA (or Windows) zone id; null when unknown.</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); } catch { return null; }
    }

    /// <summary>The zone of whoever is making this request.</summary>
    public TimeZoneInfo Tz => _tz ??= Find(http.HttpContext?.Request.Headers[Header].ToString())
        ?? Find(http.HttpContext?.User.FindFirstValue("tz")) ?? _default;

    /// <summary>The zone of a given employee (their saved zone), falling back to the requester's.</summary>
    public TimeZoneInfo TzOf(string? employeeTimeZone) => Find(employeeTimeZone) ?? Tz;

    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;
    public DateTime LocalNow => LocalNowIn(Tz);
    public DateOnly Today => TodayIn(Tz);
    public DateTime LocalNowIn(TimeZoneInfo tz) => TimeZoneInfo.ConvertTime(time.GetUtcNow(), tz).DateTime;
    public DateOnly TodayIn(TimeZoneInfo tz) => DateOnly.FromDateTime(LocalNowIn(tz));
}

/// <summary>
/// The signed-in user, their rights, and data scoping. EVERY list and report goes through this.
///  - Admin: everything.
///  - Limited to projects (project_access rows): own data + everything on those projects.
///  - Otherwise: own data + everyone who reports to them (recursive).
/// </summary>
public class CurrentUser(IHttpContextAccessor http, PrsDbContext db)
{
    private Employee? _user;
    private HashSet<int>? _visible; private bool _visibleLoaded;
    private HashSet<int>? _projects; private bool _projectsLoaded;

    public int Id => int.Parse(http.HttpContext!.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public async Task<Employee> GetAsync() => _user ??= await db.Employees.FirstAsync(e => e.Id == Id);

    public async Task<Permission[]> PermissionsAsync() { var u = await GetAsync(); return Rights.Effective(u.Role, u.Permissions); }
    public async Task<bool> HasAsync(Permission p) => (await PermissionsAsync()).Contains(p);
    public async Task<bool> IsAdminAsync() => (await GetAsync()).Role == Role.Admin;

    /// <summary>Projects this person is limited to; null = no project limit.</summary>
    public async Task<HashSet<int>?> AllowedProjectIdsAsync()
    {
        if (_projectsLoaded) return _projects;
        _projectsLoaded = true;
        if (await IsAdminAsync()) return _projects = null;
        var ids = await db.ProjectAccess.Where(a => a.EmployeeId == Id).Select(a => a.ProjectId).ToListAsync();
        return _projects = ids.Count == 0 ? null : ids.ToHashSet();
    }

    /// <summary>Employees in my reporting line (me + everyone under me). null = everyone (admin).</summary>
    public async Task<HashSet<int>?> VisibleIdsAsync()
    {
        if (_visibleLoaded) return _visible;
        _visibleLoaded = true;
        if (await IsAdminAsync()) return _visible = null;
        var ids = new HashSet<int> { Id };
        var links = await db.Employees.Where(e => e.SupervisorId != null).Select(e => new { e.Id, Sup = e.SupervisorId!.Value }).ToListAsync();
        var bySup = links.ToLookup(l => l.Sup, l => l.Id);
        var frontier = new Queue<int>([Id]);
        while (frontier.Count > 0)
            foreach (var child in bySup[frontier.Dequeue()])
                if (ids.Add(child)) frontier.Enqueue(child);
        return _visible = ids;
    }

    /// <summary>Employees assigned (now or before) to any of my allowed projects.</summary>
    private async Task<HashSet<int>> ProjectPeopleAsync(HashSet<int> projects) =>
        (await db.Assignments.Where(a => projects.Contains(a.ProjectId)).Select(a => a.EmployeeId).Distinct().ToListAsync()).ToHashSet();

    public async Task<bool> CanSeeAsync(int employeeId)
    {
        var ids = await VisibleIdsAsync();
        if (ids is null || ids.Contains(employeeId)) return true;
        var projects = await AllowedProjectIdsAsync();
        return projects is not null && (await ProjectPeopleAsync(projects)).Contains(employeeId);
    }

    /// <summary>Can act on someone else's records (not my own): admin, my team, or people on my projects.</summary>
    public async Task<bool> CanManageAsync(int employeeId)
    {
        if (await IsAdminAsync()) return true;
        if (employeeId == Id) return false;
        return await CanSeeAsync(employeeId);
    }

    /// <summary>Can act on a specific entry: as above, and the project must be within my project limit.</summary>
    public async Task<bool> CanManageEntryAsync(int employeeId, int projectId)
    {
        if (await IsAdminAsync()) return true;
        if (employeeId == Id) return false;
        var projects = await AllowedProjectIdsAsync();
        if (projects is not null) return projects.Contains(projectId);
        var ids = await VisibleIdsAsync();
        return ids!.Contains(employeeId);
    }

    public async Task<IQueryable<Employee>> ScopeEmployees(IQueryable<Employee> q)
    {
        var ids = await VisibleIdsAsync();
        if (ids is null) return q;
        var projects = await AllowedProjectIdsAsync();
        if (projects is null) return q.Where(e => ids.Contains(e.Id));
        var people = await ProjectPeopleAsync(projects);
        people.UnionWith(ids);
        return q.Where(e => people.Contains(e.Id));
    }

    public async Task<IQueryable<ProductivityEntry>> ScopeEntries(IQueryable<ProductivityEntry> q)
    {
        var ids = await VisibleIdsAsync();
        if (ids is null) return q;
        var projects = await AllowedProjectIdsAsync();
        var me = Id;
        if (projects is not null) return q.Where(e => e.EmployeeId == me || projects.Contains(e.ProjectId));
        return q.Where(e => ids.Contains(e.EmployeeId));
    }
}

public class Audit(PrsDbContext db, IHttpContextAccessor http)
{
    public void Log(string action, string entity, int? entityId, object? detail = null)
    {
        var idClaim = http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
        // Done from the desktop app: say so, so admins can see where each change came from.
        if (http.HttpContext?.User.Identity?.AuthenticationType == Endpoints.AgentEndpoints.AgentAuth)
            detail = new { via = "desktop app", detail };
        // Saved by the server itself (the computer was switched off without End task): say so too.
        else if (http.HttpContext?.User.Identity?.AuthenticationType == "server")
            detail = new { via = "automatic", detail };
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = idClaim is null ? null : int.Parse(idClaim),
            Action = action, Entity = entity, EntityId = entityId,
            Detail = detail is null ? null : JsonSerializer.Serialize(detail),
        });
    }
}

public static class EmployeeIds
{
    /// <summary>
    /// Finds the employee for what someone typed as their ID, forgiving common slips:
    /// exact (any case) → zero typed for the letter O (NB02041 → NBO2041) → digits only (2041 → NBO2041, if only one match).
    /// </summary>
    public static async Task<Employee?> FindForLoginAsync(PrsDbContext db, string? typed)
    {
        var code = (typed ?? "").Trim().ToUpperInvariant().Replace(" ", "");
        if (code.Length == 0) return null;
        var emp = await db.Employees.FirstOrDefaultAsync(e => e.Code == code);
        if (emp is not null) return emp;
        // zero typed for the letter O in the letter part (NB02041 -> NBO2041; NB00013 -> NBO0013)
        var run = 0;
        while (run < code.Length && (char.IsLetter(code[run]) || code[run] == '0')) run++;
        var candidates = Enumerable.Range(1, run).Select(k => code[..k].Replace('0', 'O') + code[k..]).Where(c => c != code).Distinct().ToList();
        if (candidates.Count > 0)
        {
            var found = await db.Employees.Where(e => candidates.Contains(e.Code)).ToListAsync();
            emp = candidates.Select(c => found.FirstOrDefault(f => f.Code == c)).FirstOrDefault(f => f is not null);
            if (emp is not null) return emp;
        }
        // digits only: 2041 -> the one employee whose ID digits are 2041
        if (code.All(char.IsDigit))
        {
            var matches = await db.Employees.Where(e => e.Code.EndsWith(code)).ToListAsync();
            matches = matches.Where(e => Passwords.IdDigits(e.Code) == code).ToList();
            if (matches.Count == 1) return matches[0];
        }
        return null;
    }
}

public static class Passwords
{
    public static string Hash(string pw) => BCrypt.Net.BCrypt.HashPassword(pw, workFactor: 11);
    public static bool Verify(string pw, string? hash)
    {
        if (string.IsNullOrEmpty(hash)) return false;
        try { return BCrypt.Net.BCrypt.Verify(pw, hash); } catch { return false; }
    }
    public static string Temporary()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
        return string.Create(10, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(alphabet.Length)];
        });
    }
    /// <summary>First-login password for imported staff: the digits of the Employee ID (NBO2041 -> 2041).</summary>
    public static string IdDigits(string code) => new(code.Where(char.IsDigit).ToArray());

    /// <summary>DDD policy: simple passwords are allowed (e.g. 2041); only very short ones are refused.</summary>
    public static string? Weakness(string pw) => pw.Length < 4 ? "Password must be at least 4 characters." : null;
}
