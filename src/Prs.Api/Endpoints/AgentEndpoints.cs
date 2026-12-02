using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>
/// API for the Windows TimeTracker agent, plus the "Shifts" and "Devices" screens built on its data.
/// The agent authenticates with a per-device token (Authorization: Bearer ...), never with a user password.
/// </summary>
public static class AgentEndpoints
{
    public static void MapAgent(this IEndpointRouteBuilder app)
    {
        var agent = app.MapGroup("/api/agent").WithTags("Agent").AllowAnonymous().RequireRateLimiting("per-laptop");

        agent.MapPost("/enroll", async (AgentEnrollRequest req, PrsDbContext db, IConfiguration cfg, Audit audit, HttpContext http) =>
        {
            var key = cfg["Agent:EnrollKey"];
            if (string.IsNullOrEmpty(key) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(req.EnrollKey ?? ""), Encoding.UTF8.GetBytes(key)))
                return Results.Problem("Invalid enrolment key.", statusCode: 403);
            var emp = await EmployeeIds.FindForLoginAsync(db, req.EmployeeCode);
            var pwOk = emp is not null && (emp.PasswordHash is null ? req.Password == Passwords.IdDigits(emp.Code) : Passwords.Verify(req.Password ?? "", emp.PasswordHash));
            if (emp is null || !pwOk) return Results.Problem("Wrong Employee ID or password.", statusCode: 401);
            if (!emp.IsActive) return Results.Problem("This account is locked. Contact your supervisor.", statusCode: 403);
            var laptopTz = http.Request.Headers[Clock.Header].ToString();
            if (Clock.Find(laptopTz) is not null) emp.TimeZone = laptopTz.Trim();
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var device = new Device
            {
                EmployeeId = emp.Id, Hostname = Trim(req.Hostname, 120), OsUser = Trim(req.OsUser, 120), AgentVersion = Trim(req.AgentVersion, 30),
                TokenHash = Hash(token), Status = cfg.GetValue("Agent:AutoApprove", false) ? "approved" : "pending",
            };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            audit.Log("enroll", "device", device.Id, new { emp.Code, device.Hostname, device.Status });
            await db.SaveChangesAsync();
            return Results.Ok(new AgentEnrollResponse(device.Id, token, device.Status, emp.FullName, IsTracked(emp.Role)));
        });

        agent.MapGet("/status", async (HttpContext http, PrsDbContext db, Clock clock) =>
        {
            var d = await DeviceFrom(http, db);
            if (d is null) return Results.Unauthorized();
            d.LastSeenAt = clock.UtcNow;
            await db.SaveChangesAsync();
            var me = await TodayEndpoints.MeAsync(db, d.EmployeeId, clock); // same number as the website
            var pending = await db.Breaks.CountAsync(b => b.EmployeeId == d.EmployeeId && b.Status == "pending");
            return Results.Ok(new AgentStatusDto(d.Status, d.Employee.FullName, me.SecondsToday, DayClock.StandardDaySeconds, clock.UtcNow, IsTracked(d.Employee.Role), me.Running,
                me.OnBreak, me.BreakSinceUtc, pending, me.CountingFromUtc));
        });

        agent.MapPost("/activity", async (ActivityBatch batch, HttpContext http, PrsDbContext db, Clock clock) =>
        {
            var d = await DeviceFrom(http, db);
            if (d is null) return Results.Unauthorized();
            if (d.Status == "revoked") return Results.Problem("This device has been revoked.", statusCode: 403);
            d.LastSeenAt = clock.UtcNow;
            if (!IsTracked(d.Employee.Role))
            {
                // Admins' time is never counted: acknowledge the upload (so the app stops resending) but store nothing.
                await db.SaveChangesAsync();
                return Results.Ok(new ActivityAccepted(batch.Segments.Select(s => s.ClientId).ToList(), []));
            }
            var accepted = new List<long>(); var rejected = new List<string>();
            var segs = batch.Segments.Take(500).ToList();
            var ids = segs.Select(s => s.ClientId).ToList();
            var existing = await db.Activities.Where(a => a.DeviceId == d.Id && ids.Contains(a.ClientId)).ToDictionaryAsync(a => a.ClientId);
            var tomorrow = DateOnly.FromDateTime(clock.UtcNow).AddDays(1); // furthest ahead any zone can be
            foreach (var s in segs)
            {
                var start = DateTime.SpecifyKind(s.StartUtc, DateTimeKind.Utc); var end = DateTime.SpecifyKind(s.EndUtc, DateTimeKind.Utc);
                string? why = end < start ? "end before start"
                    : (end - start) > TimeSpan.FromHours(24) ? "longer than 24h"
                    : s.LocalDate > tomorrow || end > clock.UtcNow.AddMinutes(10) ? "in the future"
                    : s.State is not ("active" or "idle") ? "unknown state" : null;
                if (why is not null) { rejected.Add($"{s.ClientId}: {why}"); continue; }
                if (!existing.TryGetValue(s.ClientId, out var a))
                {
                    a = new Activity { DeviceId = d.Id, EmployeeId = d.EmployeeId, ClientId = s.ClientId };
                    db.Activities.Add(a); existing[s.ClientId] = a;
                }
                a.LocalDate = s.LocalDate; a.StartUtc = start; a.EndUtc = end; a.Seconds = (int)(end - start).TotalSeconds;
                a.State = s.State; a.Process = Trim(s.Process, 120); a.Title = Trim(s.Title, 200);
                a.InputSeconds = Math.Clamp(s.InputSeconds, 0, a.Seconds);
                accepted.Add(s.ClientId);
            }
            await db.SaveChangesAsync();
            // While the computer is in use there is always a current task (yesterday's choice to start with), and stops
            // of 10+ minutes become "were you on a break?" questions. Done here, about every 2 minutes per laptop,
            // rather than on the frequent status checks.
            if (accepted.Count > 0)
            {
                var tz = clock.TzOf(d.Employee.TimeZone);
                var today = clock.TodayIn(tz);
                await WorkTasks.EnsureOpenAsync(db, d.EmployeeId, today, clock.UtcNow);
                await WorkTasks.AlignOpenAsync(db, d.EmployeeId, tz);
                await Breaks.RefreshAsync(db, d.EmployeeId, today, tz, clock.UtcNow);
            }
            return Results.Ok(new ActivityAccepted(accepted, rejected));
        });

        // The computer's timeline (turned on/off, locked, asleep...): shows when someone went home vs a short restart.
        agent.MapPost("/events", async (AgentEventBatch batch, HttpContext http, PrsDbContext db, Clock clock) =>
        {
            var d = await DeviceFrom(http, db);
            if (d is null) return Results.Unauthorized();
            if (d.Status == "revoked") return Results.Problem("This device has been revoked.", statusCode: 403);
            var evs = batch.Events.Take(500).ToList();
            if (!IsTracked(d.Employee.Role)) return Results.Ok(new ActivityAccepted(evs.Select(e => e.ClientId).ToList(), []));
            var ids = evs.Select(e => e.ClientId).ToList();
            var have = (await db.AgentEvents.Where(x => x.DeviceId == d.Id && ids.Contains(x.ClientId)).Select(x => x.ClientId).ToListAsync()).ToHashSet();
            var tz = clock.TzOf(d.Employee.TimeZone);
            var accepted = new List<long>(); var rejected = new List<string>();
            foreach (var e in evs)
            {
                var at = DateTime.SpecifyKind(e.AtUtc, DateTimeKind.Utc);
                if (at > clock.UtcNow.AddMinutes(10) || string.IsNullOrWhiteSpace(e.Kind)) { rejected.Add($"{e.ClientId}: invalid"); continue; }
                if (have.Add(e.ClientId))
                    db.AgentEvents.Add(new AgentEvent
                    {
                        DeviceId = d.Id, EmployeeId = d.EmployeeId, ClientId = e.ClientId, AtUtc = at,
                        LocalDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(at, tz)), Kind = Trim(e.Kind, 20), Detail = NullIfEmpty(Trim(e.Detail, 200)),
                    });
                accepted.Add(e.ClientId);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new ActivityAccepted(accepted, rejected));
        });

        // ---------- PRS from the desktop app: the same entries, rules and checks as the website ----------
        agent.MapGet("/prs", async (HttpContext http, PrsDbContext db, CurrentUser me, Clock clock, IOptions<PrsOptions> opts, DateOnly? date) =>
        {
            var d = await DeviceFrom(http, db);
            if (d is null) return Results.Unauthorized();
            if (d.Status == "revoked") return Results.Problem("This device has been revoked.", statusCode: 403);
            ActAs(http, d);
            var tz = clock.TzOf(d.Employee.TimeZone);
            var day = date ?? clock.TodayIn(tz);
            var lookups = await EntryEndpoints.LookupsAsync(db, me, clock);
            var defaults = await TodayEndpoints.DefaultsAsync(db, me, clock, d.EmployeeId) is Ok<EntryDefaults> od ? od.Value! : new EntryDefaults(null, null, null, null);
            var suggestion = await TodayEndpoints.SuggestionAsync(db, me, clock, d.EmployeeId, day) is Ok<EntrySuggestion> os ? os.Value : null;
            var entries = (await db.Entries.AsNoTracking().Where(e => e.EmployeeId == d.EmployeeId && e.WorkDate == day)
                .OrderBy(e => e.StartTime).Select(Mapping.EntryProjection).ToListAsync()).Select(x => x.WithMath()).ToList();
            // Today's running work, exactly as the website shows it: In progress, ending now.
            entries.AddRange(await WorkTasks.InProgressAsync(db, db.TaskSessions.Where(t => t.EmployeeId == d.EmployeeId && t.LocalDate == day), clock));
            var spans = await db.Activities.AsNoTracking().Where(a => a.EmployeeId == d.EmployeeId && a.LocalDate == day && a.State == "active" && a.Device.Status == "approved")
                .Select(a => new { a.StartUtc, a.EndUtc }).ToListAsync();
            var canCreate = d.Employee.Role == Role.Admin || (opts.Value.AllowSelfEntry && await me.HasAsync(Permission.CreateProductivity));
            return Results.Ok(new AgentPrsDto(day, canCreate, DayClock.UnionSeconds(spans.Select(a => (a.StartUtc, a.EndUtc))), lookups, defaults, suggestion, entries));
        });

        agent.MapPost("/prs", async (EntryUpsert req, HttpContext http, PrsDbContext db, EntryService svc) =>
        {
            var d = await DeviceFrom(http, db);
            if (d is null) return Results.Unauthorized();
            if (d.Status == "revoked") return Results.Problem("This device has been revoked.", statusCode: 403);
            ActAs(http, d);
            // Always for the person signed in on this computer.
            return Results.Ok(await svc.CreateAsync(req with { EmployeeIds = [d.EmployeeId] }));
        });

        // ---------- Breaks from the desktop app: the same breaks as the website ----------
        agent.MapGet("/breaks", async (HttpContext http, PrsDbContext db, Clock clock) =>
            await DeviceFrom(http, db) is { } d ? await BreakEndpoints.MeAsync(db, d.EmployeeId, clock) : Results.Unauthorized());
        agent.MapPost("/breaks/pause", async (PauseRequest? req, HttpContext http, PrsDbContext db, Clock clock, Audit audit) =>
        {
            if (await DeviceFrom(http, db) is not { } d) return Results.Unauthorized();
            ActAs(http, d);
            return await BreakEndpoints.PauseAsync(db, d.EmployeeId, clock, audit, "app", req?.Reason);
        });
        agent.MapPost("/breaks/resume", async (HttpContext http, PrsDbContext db, Clock clock, Audit audit) =>
        {
            if (await DeviceFrom(http, db) is not { } d) return Results.Unauthorized();
            ActAs(http, d);
            return await BreakEndpoints.ResumeAsync(db, d.EmployeeId, clock, audit);
        });
        agent.MapPost("/breaks/{id:int}/decide", async (int id, BreakDecision req, HttpContext http, PrsDbContext db, Clock clock, Audit audit) =>
        {
            if (await DeviceFrom(http, db) is not { } d) return Results.Unauthorized();
            ActAs(http, d);
            return await BreakEndpoints.DecideAsync(db, d.EmployeeId, id, req, clock, audit, "app");
        });

        // ---------- Current task from the desktop app: the same task as the website ----------
        agent.MapGet("/task", async (HttpContext http, PrsDbContext db, Clock clock) =>
            await DeviceFrom(http, db) is { } d ? await TaskEndpoints.CurrentAsync(db, d.EmployeeId, clock) : Results.Unauthorized());
        agent.MapPost("/task/start", async (TaskStartRequest req, HttpContext http, PrsDbContext db, Clock clock, Audit audit, double? units, string? reason) =>
        {
            if (await DeviceFrom(http, db) is not { } d) return Results.Unauthorized();
            ActAs(http, d);
            return await TaskEndpoints.StartAsync(db, http.RequestServices.GetRequiredService<EntryService>(), clock, audit, d.EmployeeId, req, "app", units, reason);
        });
        agent.MapPut("/task/{id:int}", async (int id, TaskEditRequest req, HttpContext http, PrsDbContext db, Clock clock, Audit audit) =>
        {
            if (await DeviceFrom(http, db) is not { } d) return Results.Unauthorized();
            ActAs(http, d);
            return await TaskEndpoints.EditAsync(db, clock, audit, d.EmployeeId, id, req);
        });
        agent.MapPost("/task/end", async (TaskEndRequest req, HttpContext http, PrsDbContext db, Clock clock, Audit audit) =>
        {
            if (await DeviceFrom(http, db) is not { } d) return Results.Unauthorized();
            ActAs(http, d);
            return await TaskEndpoints.EndAsync(db, http.RequestServices.GetRequiredService<EntryService>(), clock, audit, d.EmployeeId, req);
        });

        // ---------- Shifts: per employee per day, from agent data (pending devices excluded) ----------
        app.MapGet("/api/shifts", async (PrsDbContext db, CurrentUser me, Clock clock, DateOnly? from, DateOnly? to, int? employeeId, string? q, string? format) =>
        {
            var t = to ?? clock.Today; var f = from ?? t.AddDays(-13);
            var ids = await me.VisibleIdsAsync();
            var acts = db.Activities.AsNoTracking().Where(a => a.LocalDate >= f && a.LocalDate <= t && a.Device.Status == "approved");
            if (ids is not null) acts = acts.Where(a => ids.Contains(a.EmployeeId));
            if (employeeId is not null) acts = acts.Where(a => a.EmployeeId == employeeId);
            var rows = await acts.Select(a => new { a.EmployeeId, a.LocalDate, a.StartUtc, a.EndUtc, a.Seconds, a.State, a.Process }).ToListAsync();
            // What people wrote in their PRS for the same days (rejected entries don't count).
            var ents = db.Entries.AsNoTracking().Where(e => e.WorkDate >= f && e.WorkDate <= t && e.Status != EntryStatus.Rejected);
            if (ids is not null) ents = ents.Where(e => ids.Contains(e.EmployeeId));
            if (employeeId is not null) ents = ents.Where(e => e.EmployeeId == employeeId);
            var prs = (await ents.GroupBy(e => new { e.EmployeeId, e.WorkDate }).Select(g => new { g.Key.EmployeeId, g.Key.WorkDate, Minutes = g.Sum(e => e.WorkMinutes) }).ToListAsync())
                .ToDictionary(x => (x.EmployeeId, x.WorkDate), x => x.Minutes);
            var bq = db.Breaks.AsNoTracking().Where(b => b.LocalDate >= f && b.LocalDate <= t);
            if (ids is not null) bq = bq.Where(b => ids.Contains(b.EmployeeId));
            if (employeeId is not null) bq = bq.Where(b => b.EmployeeId == employeeId);
            var brk = (await bq.ToListAsync()).ToLookup(b => (b.EmployeeId, b.LocalDate));
            var empIds = rows.Select(r => r.EmployeeId).Concat(prs.Keys.Select(k => k.EmployeeId)).Distinct().ToList();
            var emps = await db.Employees.Where(e => empIds.Contains(e.Id))
                .Select(e => new { e.Id, e.Code, e.FullName }).ToDictionaryAsync(e => e.Id);
            var withActivity = rows.Select(r => (r.EmployeeId, r.LocalDate)).ToHashSet();
            var prsOnly = prs.Keys.Where(k => !withActivity.Contains(k)).Select(k =>
                new ShiftRow(k.EmployeeId, emps[k.EmployeeId].Code, emps[k.EmployeeId].FullName, k.WorkDate, null, null, 0, 0, 0, 0, null, prs[k]));
            var result = rows.GroupBy(r => (r.EmployeeId, r.LocalDate)).Select(g =>
            {
                var first = g.Min(x => x.StartUtc); var last = g.Max(x => x.EndUtc);
                var (off, worked) = Breaks.Spans(brk[g.Key], clock.UtcNow);
                var active = DayClock.WorkedSeconds(g.Where(x => x.State == "active").Select(x => (x.StartUtc, x.EndUtc)), off, worked);
                var idle = DayClock.UnionSeconds(g.Where(x => x.State == "idle").Select(x => (x.StartUtc, x.EndUtc)));
                var span = (int)(last - first).TotalSeconds;
                var e = emps[g.Key.EmployeeId];
                return new ShiftRow(e.Id, e.Code, e.FullName, g.Key.LocalDate, first, last, active, idle, Math.Max(0, span - active - idle), g.Count(),
                    g.Where(x => x.State == "active" && x.Process != null).GroupBy(x => x.Process).OrderByDescending(x => x.Sum(y => y.Seconds)).Select(x => x.Key).FirstOrDefault(),
                    prs.GetValueOrDefault(g.Key), DayClock.UnionSeconds(off));
            }).Concat(prsOnly).Where(r => string.IsNullOrWhiteSpace(q) || r.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Code.Contains(q, StringComparison.OrdinalIgnoreCase))
              .OrderByDescending(r => r.Date).ThenBy(r => r.FullName).ToList();

            if (Export.IsExport(format))
            {
                string Local(DateTime? u) => u is null ? "" : TimeZoneInfo.ConvertTimeFromUtc(u.Value, clock.Tz).ToString("HH:mm:ss");
                string H(int s) => $"{s / 3600:00}:{s % 3600 / 60:00}:{s % 60:00}";
                return Export.File("attendance", ["Date", "Employee ID", "Employee Name", "In", "Out (went home)", "Recorded (active)", "Idle", "Away (off/lock)", "Recorded hours", "PRS hours", "Difference (h)", "Main app"],
                    result.Select(r => new object?[] { r.Date, r.Code, r.FullName, Local(r.FirstActivityUtc), Local(r.LastActivityUtc), H(r.ActiveSeconds), H(r.IdleSeconds), H(r.AwaySeconds),
                        Math.Round(r.ActiveSeconds / 3600.0, 2), Math.Round(r.PrsWorkMinutes / 60.0, 2), Math.Round((r.PrsWorkMinutes * 60 - r.ActiveSeconds) / 3600.0, 2), r.TopApp }), format!);
            }
            return Results.Ok(result);
        }).WithTags("Shifts");

        app.MapGet("/api/shifts/{employeeId:int}/{date}", async (int employeeId, DateOnly date, PrsDbContext db, CurrentUser me) =>
        {
            if (!await me.CanSeeAsync(employeeId)) return Results.NotFound();
            var segs = await db.Activities.AsNoTracking().Where(a => a.EmployeeId == employeeId && a.LocalDate == date && a.Device.Status == "approved")
                .OrderBy(a => a.StartUtc).Select(a => new ShiftSegmentDto(a.StartUtc, a.EndUtc, a.State, a.Process, a.Title, a.InputSeconds, null)).ToListAsync();
            return Results.Ok(segs);
        }).WithTags("Shifts");

        // ---------- Devices (supervisor approves team laptops) ----------
        var dev = app.MapGroup("/api/devices").WithTags("Devices").RequireAuthorization(Policies.Any(Permission.ManageEmployees));
        dev.MapGet("/", async (PrsDbContext db, CurrentUser me, Clock clock) =>
        {
            var ids = await me.VisibleIdsAsync();
            var q = db.Devices.AsNoTracking();
            if (ids is not null) q = q.Where(d => ids.Contains(d.EmployeeId));
            var online = clock.UtcNow.AddMinutes(-10);
            return await q.OrderBy(d => d.Status == "pending" ? 0 : 1).ThenByDescending(d => d.LastSeenAt)
                .Select(d => new DeviceDto(d.Id, d.EmployeeId, d.Employee.Code, d.Employee.FullName, d.Hostname, d.OsUser, d.Status,
                    d.AgentVersion, d.EnrolledAt, d.LastSeenAt, d.LastSeenAt != null && d.LastSeenAt > online)).ToListAsync();
        });
        dev.MapPost("/{id:int}/{action:regex(^(approve|revoke)$)}", async (int id, string action, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            var d = await db.Devices.FirstOrDefaultAsync(x => x.Id == id);
            if (d is null) return Results.NotFound();
            if (!await me.CanManageAsync(d.EmployeeId)) return Results.Forbid();
            d.Status = action == "approve" ? "approved" : "revoked";
            audit.Log(action, "device", id);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    private static async Task<Device?> DeviceFrom(HttpContext http, PrsDbContext db)
    {
        var h = http.Request.Headers.Authorization.ToString();
        if (!h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var hash = Hash(h[7..].Trim());
        return await db.Devices.Include(d => d.Employee).FirstOrDefaultAsync(d => d.TokenHash == hash);
    }

    /// <summary>The desktop app acts as the person signed in on it: same permissions, and the audit log shows "desktop app".</summary>
    private static void ActAs(HttpContext http, Device d) =>
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, d.EmployeeId.ToString())], AgentAuth));

    public const string AgentAuth = "desktop-app";

    /// <summary>Attendance is counted for everyone except admins (the highest privilege).</summary>
    public static bool IsTracked(Role role) => role != Role.Admin;

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
    private static string Trim(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max];
}
