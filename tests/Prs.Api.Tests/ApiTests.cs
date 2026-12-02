using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Prs.Contracts;
using Xunit;

namespace Prs.Api.Tests;

public sealed class AppFixture : IDisposable
{
    public readonly WebApplicationFactory<Program> Factory;
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"prs-test-{Guid.NewGuid():N}.db");

    public AppFixture()
    {
        // PRS_TEST_PG=<empty PostgreSQL URL> runs the same tests against PostgreSQL (e.g. before using Supabase).
        var pg = Environment.GetEnvironmentVariable("PRS_TEST_PG");
        Environment.SetEnvironmentVariable("Database__Provider", string.IsNullOrEmpty(pg) ? "sqlite" : "postgres");
        Environment.SetEnvironmentVariable("ConnectionStrings__Prs", string.IsNullOrEmpty(pg) ? $"Data Source={_dbFile}" : pg);
        Environment.SetEnvironmentVariable("Auth__BootstrapAdminCode", "ADMIN001");
        Environment.SetEnvironmentVariable("Auth__BootstrapAdminPassword", "Start1234");
        Environment.SetEnvironmentVariable("Auth__CookieSecure", "false");
        Environment.SetEnvironmentVariable("Seed__Demo", "false");
        Environment.SetEnvironmentVariable("Agent__EnrollKey", "test-enroll-key");
        Environment.SetEnvironmentVariable("Agent__AutoApprove", "true");
        Environment.SetEnvironmentVariable("Tasks__AutoSaveJob", "false");
        Factory = new WebApplicationFactory<Program>();
    }

    public HttpClient Client() => Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

    public void Dispose() { Factory.Dispose(); try { File.Delete(_dbFile); } catch { } }
}

[CollectionDefinition("api")] public class ApiCollection : ICollectionFixture<AppFixture>;

[Collection("api")]
public class ApiTests(AppFixture fx)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly DateOnly Yesterday = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)).AddDays(-1);

    private async Task<HttpClient> Admin()
    {
        var c = fx.Client();
        var r = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest("ADMIN001", "Start1234"));
        if (r.StatusCode == HttpStatusCode.Unauthorized)
            r = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest("ADMIN001", "NewPass2026"));
        r.EnsureSuccessStatusCode();
        var me = await r.Content.ReadFromJsonAsync<MeDto>(Json);
        if (me!.MustChangePassword)
            (await c.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest("Start1234", "NewPass2026"))).EnsureSuccessStatusCode();
        return c;
    }

    private static async Task<HttpClient> Login(AppFixture fx, string code, string tempPw)
    {
        var c = fx.Client();
        (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(code, tempPw))).EnsureSuccessStatusCode();
        return c;
    }

    private record World(HttpClient Admin, int SupId, string SupPw, int EmpA, string EmpAPw, int EmpB, string EmpBPw,
        int OtherEmp, int ProjectId, int TaskId, int SubtaskId, int HourTaskId, int HourSubId);

    private static int _n;
    private async Task<World> Build()
    {
        var a = await Admin();
        var n = Interlocked.Increment(ref _n);
        async Task<(int, string)> Emp(string code, Role role, int? sup)
        {
            var r = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert(code, $"Person {code}", null, "Ops", null, role, sup), Json);
            r.EnsureSuccessStatusCode();
            var c = await r.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json);
            return (c!.Employee.Id, c.TemporaryPassword);
        }
        var (sup, supPw) = await Emp($"SUP{n}0", Role.Supervisor, null);
        var (ea, eaPw) = await Emp($"NBO{n}1", Role.Employee, sup);
        var (eb, ebPw) = await Emp($"NBO{n}2", Role.Employee, sup);
        var (other, _) = await Emp($"NBO{n}3", Role.Employee, null);

        var pr = await a.PostAsJsonAsync("/api/projects", new ProjectUpsert($"9{n}", $"Project {n}", "Client", null, false, true), Json);
        pr.EnsureSuccessStatusCode();
        var pid = (await pr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await a.PostAsJsonAsync($"/api/projects/{pid}/tasks", new TaskUpsert("Records", UnitType.Record, 40, true), Json)).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync($"/api/projects/{pid}/tasks", new TaskUpsert("Hours", UnitType.Hour, null, true), Json)).EnsureSuccessStatusCode();
        var detail = await a.GetFromJsonAsync<ProjectDetailDto>($"/api/projects/{pid}", Json);
        var rec = detail!.Tasks.First(t => t.Name == "Records");
        var hrs = detail.Tasks.First(t => t.Name == "Hours");
        (await a.PostAsJsonAsync("/api/assignments", new AssignRequest([ea, eb, other], pid, null, Yesterday.AddDays(-30), null), Json)).EnsureSuccessStatusCode();
        return new World(a, sup, supPw, ea, eaPw, eb, ebPw, other, pid, rec.Id, rec.Subtasks[0].Id, hrs.Id, hrs.Subtasks[0].Id);
    }

    private static EntryUpsert Entry(World w, int emp, double units = 300, DateOnly? date = null, string start = "08:00", string end = "16:00", string? reason = null)
        => new([emp], w.ProjectId, w.TaskId, w.SubtaskId, date ?? Yesterday, TimeOnly.Parse(start), TimeOnly.Parse(end), 60, 0, units, reason);

    [Fact]
    public async Task A_typed_target_is_used_only_when_the_system_has_none()
    {
        var w = await Build();
        // "Hours" subtask has no target: the person's 100/h is used, so 10 units in 8 h is far below target.
        var noTarget = new EntryUpsert([w.EmpA], w.ProjectId, w.HourTaskId, w.HourSubId, Yesterday.AddDays(-2),
            TimeOnly.Parse("08:00"), TimeOnly.Parse("16:00"), 0, 0, 10, null, TargetPerHour: 100);
        var r = await w.Admin.PostAsJsonAsync("/api/entries", noTarget, Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Contains("reason", (await r.Content.ReadAsStringAsync()).ToLowerInvariant());
        (await w.Admin.PostAsJsonAsync("/api/entries", noTarget with { LowReason = "Training" }, Json)).EnsureSuccessStatusCode();

        // "Records" has 40/h in the system: a typed 1000/h is ignored, 300 units in 8 h stays near target.
        (await w.Admin.PostAsJsonAsync("/api/entries", new EntryUpsert([w.EmpB], w.ProjectId, w.TaskId, w.SubtaskId, Yesterday.AddDays(-2),
            TimeOnly.Parse("08:00"), TimeOnly.Parse("16:00"), 0, 0, 300, null, TargetPerHour: 1000), Json)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Only_admins_can_register_promote_or_remove_admins()
    {
        var w = await Build();
        var n = Interlocked.Increment(ref _n);
        // An admin registers a new admin from the admin panel.
        var r = await w.Admin.PostAsJsonAsync("/api/employees", new EmployeeUpsert($"ADM{n}9", "New Admin", null, null, null, Role.Admin, null), Json);
        r.EnsureSuccessStatusCode();
        var newAdmin = (await r.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json))!.Employee;
        Assert.Equal(Role.Admin, newAdmin.Role);
        var counts = await w.Admin.GetFromJsonAsync<RoleCounts>("/api/employees/role-counts", Json);
        Assert.True(counts!.Admins >= 2);

        // ...and promotes / demotes people in one click.
        var up = await w.Admin.PutAsJsonAsync($"/api/employees/{w.EmpA}/role", new RoleChange(Role.Supervisor), Json);
        up.EnsureSuccessStatusCode();
        Assert.Equal(Role.Supervisor, (await up.Content.ReadFromJsonAsync<EmployeeDto>(Json))!.Role);
        (await w.Admin.PutAsJsonAsync($"/api/employees/{newAdmin.Id}/role", new RoleChange(Role.Employee), Json)).EnsureSuccessStatusCode();

        // Admins cannot change their own role (no locking themselves out).
        var me = await w.Admin.GetFromJsonAsync<MeDto>("/api/auth/me", Json);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PutAsJsonAsync($"/api/employees/{me!.Id}/role", new RoleChange(Role.Employee), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PostAsJsonAsync($"/api/employees/{me.Id}/lock", new LockRequest(true), Json)).StatusCode);

        // Several people at once; yourself is skipped with a reason.
        var bulk = await w.Admin.PostAsJsonAsync("/api/employees/roles", new BulkRoleChange([w.EmpA, w.EmpB, me.Id], Role.Supervisor), Json);
        bulk.EnsureSuccessStatusCode();
        var br = (await bulk.Content.ReadFromJsonAsync<BulkRoleResult>(Json))!;
        Assert.Equal(1, br.Updated); // EmpA already was a supervisor
        Assert.Single(br.Skipped, x => x.Id == me.Id);

        // Search ignores case; last sign-in is known for people who signed in.
        var codeLower = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.FullName.ToLowerInvariant();
        var found = await w.Admin.GetFromJsonAsync<PagedResult<EmployeeDto>>($"/api/employees?q={Uri.EscapeDataString(codeLower)}", Json);
        Assert.Contains(found!.Items, e => e.Id == w.EmpB);
        var seen = await w.Admin.GetFromJsonAsync<List<LastSeen>>($"/api/employees/last-seen?ids={me.Id},{w.EmpB}", Json);
        Assert.NotNull(seen!.Single(x => x.EmployeeId == me.Id).WebSignIn);

        // A supervisor who was given "Manage rights" still cannot make admins.
        (await w.Admin.PutAsJsonAsync($"/api/employees/{w.SupId}/rights", new RightsUpdate(Role.Supervisor, false,
            [Permission.ManageEmployees, Permission.ManageRights], []), Json)).EnsureSuccessStatusCode();
        var supCode = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.SupId}", Json))!.Code;
        var sup = await Login(fx, supCode, w.SupPw);
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.PostAsJsonAsync("/api/employees", new EmployeeUpsert($"ADM{n}8", "Sneaky", null, null, null, Role.Admin, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.PutAsJsonAsync($"/api/employees/{w.EmpB}/rights", new RightsUpdate(Role.Admin, true, [], []), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.PutAsJsonAsync($"/api/employees/{w.EmpB}/role", new RoleChange(Role.Supervisor), Json)).StatusCode);
    }

    [Fact]
    public async Task Admin_can_add_a_new_unit_type_and_set_subtask_targets()
    {
        var w = await Build();
        // A unit type that is not built in, typed by the admin
        var r = await w.Admin.PostAsJsonAsync($"/api/projects/{w.ProjectId}/tasks", new TaskUpsert("Clips", UnitType.From(" Video "), 4, true), Json);
        r.EnsureSuccessStatusCode();
        var task = (await w.Admin.GetFromJsonAsync<ProjectDetailDto>($"/api/projects/{w.ProjectId}", Json))!.Tasks.First(t => t.Name == "Clips");
        Assert.Equal("Video", task.UnitType.Value);
        Assert.Contains("Video", (await w.Admin.GetFromJsonAsync<List<string>>("/api/projects/unit-types", Json))!);
        Assert.Equal(UnitType.Hour, UnitType.From("hour")); // built-in names keep their spelling

        // Subtask target: set, change, clear
        var sub = task.Subtasks[0];
        (await w.Admin.PutAsJsonAsync($"/api/projects/subtasks/{sub.Id}", new SubtaskUpsert(sub.Name, true, 6.5), Json)).EnsureSuccessStatusCode();
        var lookups = (await w.Admin.GetFromJsonAsync<LookupsDto>("/api/lookups", Json))!;
        var lt = lookups.Projects.First(p => p.Id == w.ProjectId).Tasks.First(t => t.Id == task.Id);
        Assert.Equal("Video", lt.UnitType.Value);
        Assert.Equal(6.5, lt.Subtasks.First(s => s.Id == sub.Id).TargetPerHour);
        (await w.Admin.PostAsJsonAsync($"/api/projects/tasks/{task.Id}/subtasks", new SubtaskUpsert("QC", true, 10), Json)).EnsureSuccessStatusCode();
        (await w.Admin.PutAsJsonAsync($"/api/projects/subtasks/{sub.Id}", new SubtaskUpsert(sub.Name, true, null), Json)).EnsureSuccessStatusCode();
        var subs = (await w.Admin.GetFromJsonAsync<ProjectDetailDto>($"/api/projects/{w.ProjectId}", Json))!.Tasks.First(t => t.Id == task.Id).Subtasks;
        Assert.Null(subs.First(s => s.Id == sub.Id).TargetPerHour);
        Assert.Equal(10, subs.First(s => s.Name == "QC").TargetPerHour);

        // Delete: an unused subtask goes; the last one of a task and one with logged work stay.
        var qc = subs.First(s => s.Name == "QC");
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteAsync($"/api/projects/subtasks/{qc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.DeleteAsync($"/api/projects/subtasks/{sub.Id}")).StatusCode);
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpA), Json)).EnsureSuccessStatusCode();
        (await w.Admin.PostAsJsonAsync($"/api/projects/tasks/{w.TaskId}/subtasks", new SubtaskUpsert("Spare", true), Json)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.DeleteAsync($"/api/projects/subtasks/{w.SubtaskId}")).StatusCode);
    }

    [Fact]
    public async Task Employment_type_can_be_set_per_person_and_in_bulk()
    {
        var w = await Build();
        async Task<EmploymentType?> TypeOf(int id) => (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{id}", Json))!.EmploymentType;
        Assert.Null(await TypeOf(w.EmpA)); // empty until an admin or the person sets it
        var codeA = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpA}", Json))!.Code;

        // "Only these are FTE, everyone else is a consultant"
        var r = await w.Admin.PostAsJsonAsync("/api/employees/employment-type", new EmploymentTypeBulk([codeA.ToLowerInvariant(), "NOPE999"], EmploymentType.FTE, EmploymentType.Consultant), Json);
        r.EnsureSuccessStatusCode();
        var res = (await r.Content.ReadFromJsonAsync<EmploymentTypeBulkResult>(Json))!;
        Assert.Equal(["NOPE999"], res.UnknownCodes);
        Assert.Equal(EmploymentType.FTE, await TypeOf(w.EmpA));
        Assert.Equal(EmploymentType.Consultant, await TypeOf(w.EmpB));
        Assert.Contains((await w.Admin.GetFromJsonAsync<List<AssignmentDto>>($"/api/assignments?projectId={w.ProjectId}", Json))!,
            a => a.EmployeeId == w.EmpB && a.EmploymentType == EmploymentType.Consultant);

        // and one person by hand
        var b = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!;
        (await w.Admin.PutAsJsonAsync($"/api/employees/{w.EmpB}", new EmployeeUpsert(b.Code, b.FullName, b.Email, b.Department, b.Position,
            b.Role, b.SupervisorId, EmploymentType: EmploymentType.FTE), Json)).EnsureSuccessStatusCode();
        Assert.Equal(EmploymentType.FTE, await TypeOf(w.EmpB));

        // people cannot change their own type, but can edit their own name
        var self = await Login(fx, b.Code, w.EmpBPw);
        Assert.False((await self.PutAsJsonAsync("/api/auth/me/employment-type", new { type = "Contractor" }, Json)).IsSuccessStatusCode);
        var prof = await self.PutAsJsonAsync("/api/auth/me/profile", new MyProfile("New Name", "new@x.com"), Json);
        prof.EnsureSuccessStatusCode();
        Assert.Equal("New Name", (await prof.Content.ReadFromJsonAsync<MeDto>(Json))!.FullName);
        Assert.Equal(EmploymentType.FTE, await TypeOf(w.EmpB));
    }

    [Fact]
    public async Task Forgot_password_request_reaches_admin_who_sets_a_new_password()
    {
        var a = await Admin();
        var r = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("NBO7456", "Forgetful Person", "forgetful@x.com", null, null, Role.Employee, null), Json);
        var created = await r.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json);
        var anon = fx.Client();
        // unknown people are refused, known ones (by ID or by email) can ask
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/reset-request", new PasswordResetAsk("NOBODY1", "help"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/reset-request", new PasswordResetAsk("NBO7456", ""), Json)).StatusCode);
        (await anon.PostAsJsonAsync("/api/auth/reset-request", new PasswordResetAsk("forgetful@x.com", "I forgot it"), Json)).EnsureSuccessStatusCode();
        var open = (await a.GetFromJsonAsync<List<PasswordRequestDto>>("/api/password-requests?status=open", Json))!;
        var req = Assert.Single(open, x => x.Code == "NBO7456");
        Assert.Equal("I forgot it", req.Message);
        // not visible without being an admin
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/password-requests")).StatusCode);
        (await a.PostAsJsonAsync($"/api/password-requests/{req.Id}/reset", new SetPasswordRequest("Brand-New-Pass-77"), Json)).EnsureSuccessStatusCode();
        Assert.DoesNotContain((await a.GetFromJsonAsync<List<PasswordRequestDto>>("/api/password-requests?status=open", Json))!, x => x.Code == "NBO7456");
        (await fx.Client().PostAsJsonAsync("/api/auth/login", new LoginRequest("NBO7456", "Brand-New-Pass-77"))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task New_employee_signs_in_with_id_digits_and_admin_can_set_password()
    {
        var a = await Admin();
        var r = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("NBO7123", "Pw Test", null, null, null, Role.Employee, null), Json);
        var created = await r.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json);
        Assert.Equal("7123", created!.TemporaryPassword);
        var c = fx.Client();
        (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest("nbo7123", "7123"))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/entries")).StatusCode);
        // supervisor/admin sets a new password without knowing the old one
        (await a.PostAsJsonAsync($"/api/employees/{created.Employee.Id}/password", new SetPasswordRequest("4455"), Json)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().PostAsJsonAsync("/api/auth/login", new LoginRequest("NBO7123", "7123"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fx.Client().PostAsJsonAsync("/api/auth/login", new LoginRequest("NBO7123", "4455"))).StatusCode);
    }

    [Fact]
    public async Task Rights_control_what_an_upgraded_employee_can_do_and_see()
    {
        var w = await Build();
        var codeA = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpA}", Json))!.Code;
        var codeB = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code;
        var empA = await Login(fx, codeA, w.EmpAPw);
        // B logs own work (pending)
        var empB = await Login(fx, codeB, w.EmpBPw);
        var pending = (await (await empB.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).Content.ReadFromJsonAsync<EntrySaveResult>(Json))!.Saved.Single();

        // plain employee: cannot approve, cannot see the employee list
        Assert.Equal(HttpStatusCode.Forbidden, (await empA.PostAsJsonAsync("/api/entries/review", new ReviewRequest([pending.Id], ReviewAction.Approve, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await empA.GetAsync("/api/employees")).StatusCode);

        // admin upgrades A: approve only, limited to this project
        var up = await w.Admin.PutAsJsonAsync($"/api/employees/{w.EmpA}/rights",
            new RightsUpdate(Role.Employee, false, [Permission.CreateProductivity, Permission.ApproveProductivity, Permission.ViewReports], [w.ProjectId]), Json);
        up.EnsureSuccessStatusCode();
        var me = await empA.GetFromJsonAsync<MeDto>("/api/auth/me", Json);
        Assert.Contains(Permission.ApproveProductivity, me!.Permissions);
        Assert.Equal([w.ProjectId], me.ProjectIds);

        // A now sees B's entry on that project and can approve it, but still cannot manage employees
        var list = await empA.GetFromJsonAsync<EntryListDto>("/api/entries?pageSize=200", Json);
        Assert.Contains(list!.Page.Items, e => e.Id == pending.Id);
        (await empA.PostAsJsonAsync("/api/entries/review", new ReviewRequest([pending.Id], ReviewAction.Approve, null), Json)).EnsureSuccessStatusCode();
        Assert.Equal(EntryStatus.Approved, (await w.Admin.GetFromJsonAsync<EntryDto>($"/api/entries/{pending.Id}", Json))!.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await empA.GetAsync("/api/employees")).StatusCode);

        // nobody can change their own rights
        var self = (await w.Admin.GetFromJsonAsync<MeDto>("/api/auth/me", Json))!.Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PutAsJsonAsync($"/api/employees/{self}/rights", new RightsUpdate(Role.Employee, true, [], []), Json)).StatusCode);
    }

    [Fact]
    public async Task Desktop_app_counts_attendance_for_everyone_except_admins()
    {
        var a = await Admin();
        foreach (var (code, role) in new[] { ("NBO8101", Role.Employee), ("NBO8102", Role.Admin) })
            (await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert(code, "Agent " + role, null, null, null, role, null), Json)).EnsureSuccessStatusCode();

        async Task<(AgentEnrollResponse Enroll, AgentStatusDto Status)> WorkAnHour(string code, string pw)
        {
            var c = fx.Client();
            var r = await c.PostAsJsonAsync("/api/agent/enroll", new AgentEnrollRequest("test-enroll-key", code, pw, "PC-" + code, "user", "test"), Json);
            r.EnsureSuccessStatusCode();
            var en = (await r.Content.ReadFromJsonAsync<AgentEnrollResponse>(Json))!;
            c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", en.Token);
            var end = DateTime.UtcNow.AddMinutes(-1);
            var seg = new ActivitySegment(1, DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)), end.AddHours(-1), end, "active", "excel", null);
            var up = await c.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([seg]), Json);
            up.EnsureSuccessStatusCode();
            Assert.Contains(1L, (await up.Content.ReadFromJsonAsync<ActivityAccepted>(Json))!.AcceptedClientIds); // acknowledged either way
            return (en, (await c.GetFromJsonAsync<AgentStatusDto>("/api/agent/status", Json))!);
        }

        var emp = await WorkAnHour("NBO8101", "8101");
        Assert.True(emp.Enroll.Tracked);
        Assert.True(emp.Status.Tracked);
        // Same number as the website: the uploaded hour, counted on live up to now while the app reports "working".
        Assert.InRange(emp.Status.TodayActiveSeconds, 3600 + 50, 3600 + 120);
        Assert.True(emp.Status.Running);    // the app ticks along with the website

        var adm = await WorkAnHour("NBO8102", "8102");
        Assert.False(adm.Enroll.Tracked);   // admins can sign in to the app...
        Assert.False(adm.Status.Tracked);
        Assert.Equal(0, adm.Status.TodayActiveSeconds); // ...but their time is never counted
    }

    [Fact]
    public async Task Activity_day_shows_websites_gaps_and_prs_comparison()
    {
        var a = await Admin();
        var cr = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("NBO8103", "Agent Analysis", null, null, null, Role.Employee, null), Json);
        cr.EnsureSuccessStatusCode();
        var empId = (await cr.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json))!.Employee.Id;
        var c = fx.Client();
        var en = (await (await c.PostAsJsonAsync("/api/agent/enroll", new AgentEnrollRequest("test-enroll-key", "NBO8103", "8103", "PC", "u", "t"), Json)).Content.ReadFromJsonAsync<AgentEnrollResponse>(Json))!;
        c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", en.Token);

        var day = Yesterday; // Nairobi (UTC+3): 09:00 local = 06:00 UTC
        var t0 = DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(6, 0)), DateTimeKind.Utc);
        var segs = new List<ActivitySegment>
        {
            new(1, day, t0, t0.AddMinutes(30), "active", "chrome", "Lofi beats - YouTube - Google Chrome", 600),
            new(2, day, t0.AddMinutes(50), t0.AddMinutes(110), "active", "EXCEL", "Book1 - Excel", 1800),
            new(3, day, t0.AddMinutes(110), t0.AddMinutes(130), "idle", null, null),
        };
        (await c.PostAsJsonAsync("/api/agent/activity", new ActivityBatch(segs), Json)).EnsureSuccessStatusCode();
        var ev = await c.PostAsJsonAsync("/api/agent/events", new AgentEventBatch([
            new(1, t0.AddMinutes(31), "power_off", "Shut down"), new(2, t0.AddMinutes(49), "power_on", null)]), Json);
        ev.EnsureSuccessStatusCode();
        Assert.Equal(2, (await ev.Content.ReadFromJsonAsync<ActivityAccepted>(Json))!.AcceptedClientIds.Count);

        var d = (await a.GetFromJsonAsync<DayAnalysisDto>($"/api/activity/{empId}/{day:yyyy-MM-dd}", Json))!;
        Assert.Equal(90 * 60, d.ActiveSeconds);
        Assert.Equal(2400, d.InputSeconds);
        var yt = Assert.Single(d.Sites);
        Assert.Equal(("YouTube", "Video"), (yt.Name, yt.Category));
        Assert.Contains(d.Apps, x => x.Name == "EXCEL" && x.Category == "Work");
        Assert.Contains(d.Gaps, g => g.Kind == "off" && g.Detail == "Shut down");   // 09:30-09:50 computer off
        Assert.Contains(d.Gaps, g => g.Kind == "idle");                              // 20 min without keyboard/mouse
        Assert.Equal(2, d.Events.Count);
        Assert.Equal(40, d.Hours[9].ActiveSeconds / 60);                             // 09:00-09:30 + 09:50-10:00 local

        var rows = await a.GetFromJsonAsync<List<ShiftRow>>($"/api/shifts?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&employeeId={empId}", Json);
        var row = Assert.Single(rows!);
        Assert.Equal(90 * 60, row.ActiveSeconds);
        Assert.Equal(0, row.PrsWorkMinutes);
    }

    [Fact]
    public async Task Website_shows_the_desktop_app_time_and_never_starts_its_own()
    {
        var a = await Admin();
        var cr = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("NBO8104", "One Clock", null, null, null, Role.Employee, null), Json);
        cr.EnsureSuccessStatusCode();
        var pw = (await cr.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json))!.TemporaryPassword;
        var app = fx.Client();
        var en = (await (await app.PostAsJsonAsync("/api/agent/enroll", new AgentEnrollRequest("test-enroll-key", "NBO8104", "8104", "PC", "u", "t"), Json)).Content.ReadFromJsonAsync<AgentEnrollResponse>(Json))!;
        app.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", en.Token);

        // The desktop app has been counting for 40 minutes and is still running.
        var now = DateTime.UtcNow; var today = DateOnly.FromDateTime(now.AddHours(3));
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-40), now.AddSeconds(-5), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();

        var web = await Login(fx, "NBO8104", pw);
        Assert.Equal(HttpStatusCode.Conflict, (await web.PostAsync("/api/today/start", null)).StatusCode);
        var me = (await web.GetFromJsonAsync<TodayMeDto>("/api/today/me", Json))!;
        Assert.True(me.Running);
        Assert.True(me.FromApp);
        Assert.InRange(me.SecondsToday, 40 * 60 - 5, 40 * 60 + 60);   // the app's time, not a fresh count from 0
        // Every screen shows now - countingFrom: the same moment for the website and the app.
        Assert.NotNull(me.CountingFromUtc);
        Assert.InRange((me.ServerUtc - me.CountingFromUtc!.Value).TotalSeconds - me.SecondsToday, 0, 1);
        var again = (await app.GetFromJsonAsync<AgentStatusDto>("/api/agent/status", Json))!;
        Assert.InRange(Math.Abs((again.CountingFromUtc!.Value - me.CountingFromUtc.Value).TotalMilliseconds), 0, 5);
    }

    [Fact]
    public async Task Breaks_are_asked_about_and_shared_by_website_and_app()
    {
        var a = await Admin();
        var cr = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("NBO8105", "Lunch Break", null, null, null, Role.Employee, null), Json);
        cr.EnsureSuccessStatusCode();
        var pw = (await cr.Content.ReadFromJsonAsync<CreatedEmployeeDto>(Json))!.TemporaryPassword;
        var app = fx.Client();
        var en = (await (await app.PostAsJsonAsync("/api/agent/enroll", new AgentEnrollRequest("test-enroll-key", "NBO8105", "8105", "PC", "u", "t"), Json)).Content.ReadFromJsonAsync<AgentEnrollResponse>(Json))!;
        app.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", en.Token);
        var web = await Login(fx, "NBO8105", pw);

        // Worked 30 min, nothing for 30 min (lunch), back at work for 30 min.
        var now = DateTime.UtcNow; var today = DateOnly.FromDateTime(now.AddHours(3));
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([
            new(1, today, now.AddMinutes(-90), now.AddMinutes(-60), "active", "EXCEL", "Book1", 600),
            new(2, today, now.AddMinutes(-30), now.AddMinutes(-10), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();

        // The website asks: "you were on a break for 30 min, record it?"
        var b = (await web.GetFromJsonAsync<BreaksMeDto>("/api/breaks/me", Json))!;
        var q = Assert.Single(b.Pending);
        Assert.Equal(("detected", 30 * 60), (q.Source, q.Seconds));
        Assert.NotNull(q.AutoAtUtc);
        Assert.Contains("Lunch", b.Reasons);
        // ...and so does the app (same question).
        Assert.Equal(q.Id, Assert.Single((await app.GetFromJsonAsync<BreaksMeDto>("/api/agent/breaks", Json))!.Pending).Id);
        int Today(TodayMeDto m) => m.SecondsToday / 60;
        Assert.Equal(50, Today((await web.GetFromJsonAsync<TodayMeDto>("/api/today/me", Json))!));

        // "I was working" (from the app): the 30 minutes count. Then changed to a lunch break on the website: they don't.
        (await app.PostAsJsonAsync($"/api/agent/breaks/{q.Id}/decide", new BreakDecision(false, null), Json)).EnsureSuccessStatusCode();
        Assert.Equal(80, Today((await web.GetFromJsonAsync<TodayMeDto>("/api/today/me", Json))!));
        var after = (await (await web.PostAsJsonAsync($"/api/breaks/{q.Id}/decide", new BreakDecision(true, "Lunch"), Json)).Content.ReadFromJsonAsync<BreaksMeDto>(Json))!;
        Assert.Empty(after.Pending);
        Assert.Equal(("break", "Lunch"), (after.Today[0].Status, after.Today[0].Reason));
        Assert.Equal(50, Today((await web.GetFromJsonAsync<TodayMeDto>("/api/today/me", Json))!));

        // Pause in the app: the website shows the break too, and the clock stops.
        (await app.PostAsJsonAsync("/api/agent/breaks/pause", new PauseRequest("Tea break"), Json)).EnsureSuccessStatusCode();
        var me = (await web.GetFromJsonAsync<TodayMeDto>("/api/today/me", Json))!;
        Assert.True(me.OnBreak); Assert.False(me.Running);
        Assert.True((await app.GetFromJsonAsync<AgentStatusDto>("/api/agent/status", Json))!.OnBreak);
        // Resumed on the website straight away: a pause under a minute is treated as a mistake and dropped.
        var r = (await (await web.PostAsync("/api/breaks/resume", null)).Content.ReadFromJsonAsync<BreaksMeDto>(Json))!;
        Assert.Null(r.Open);
        Assert.Single(r.Today);

        // Nobody answers a question for 10 minutes: it is recorded as a break automatically.
        using (var scope = fx.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Prs.Api.Data.PrsDbContext>();
            var empId = db.Employees.Single(e => e.Code == "NBO8105").Id;
            db.Breaks.Add(new Prs.Api.Data.WorkBreak { EmployeeId = empId, LocalDate = today, StartUtc = now.AddMinutes(-9), EndUtc = now.AddMinutes(-8),
                Source = "website", Status = "pending", CreatedUtc = now.AddMinutes(-20), AskedUtc = now.AddMinutes(-11) });
            db.SaveChanges();
        }
        var auto = (await web.GetFromJsonAsync<BreaksMeDto>("/api/breaks/me", Json))!;
        Assert.Empty(auto.Pending);
        Assert.Contains(auto.Today, x => x.Status == "auto");
    }

    [Fact]
    public async Task Duplicate_employee_code_is_rejected()
    {
        var a = await Admin();
        (await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("DUP8858", "First Person", null, null, null, Role.Employee, null), Json)).EnsureSuccessStatusCode();
        var r = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("dup8858", "Second Person", null, null, null, Role.Employee, null), Json);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }

    [Fact]
    public async Task New_entry_is_prefilled_from_last_entry_or_assignment()
    {
        var w = await Build();
        // No entries yet: the assigned project (it has two tasks, so the task is left for the person to pick).
        var d = (await w.Admin.GetFromJsonAsync<EntryDefaults>($"/api/entries/defaults?employeeId={w.EmpB}", Json))!;
        Assert.Equal((w.ProjectId, (int?)null, "assignment"), (d.ProjectId!.Value, d.TaskId, d.Source));
        // After an entry: the same project, task and subtask as last time.
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).EnsureSuccessStatusCode();
        d = (await w.Admin.GetFromJsonAsync<EntryDefaults>($"/api/entries/defaults?employeeId={w.EmpB}", Json))!;
        Assert.Equal((w.ProjectId, w.TaskId, w.SubtaskId, "last"), (d.ProjectId!.Value, d.TaskId!.Value, d.SubtaskId!.Value, d.Source));
    }

    [Fact]
    public async Task Everyone_sees_every_project_like_PMP_with_their_own_first()
    {
        var w = await Build();
        // A second project nobody is assigned to.
        var other = await w.Admin.PostAsJsonAsync("/api/projects", new ProjectUpsert(null, "AAA Unassigned Project", null, null, false, true), Json);
        other.EnsureSuccessStatusCode();
        var all = (await w.Admin.GetFromJsonAsync<LookupsDto>("/api/lookups", Json))!.Projects.Select(p => p.Id).ToHashSet();
        var c = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code, w.EmpBPw);
        var seen = (await c.GetFromJsonAsync<LookupsDto>("/api/lookups", Json))!.Projects;
        Assert.Equal(all, seen.Select(p => p.Id).ToHashSet());   // not only the assigned one
        Assert.Equal(w.ProjectId, seen[0].Id);                     // their own project first, though "AAA..." sorts earlier
    }

    private async Task<HttpClient> AppFor(World w, int emp, string pw)
    {
        var code = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{emp}", Json))!.Code;
        var app = fx.Client();
        var en = (await (await app.PostAsJsonAsync("/api/agent/enroll", new AgentEnrollRequest("test-enroll-key", code, pw, "PC", "u", "t"), Json))
            .Content.ReadFromJsonAsync<AgentEnrollResponse>(Json))!;
        app.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", en.Token);
        return app;
    }

    [Fact]
    public async Task The_day_runs_on_a_current_task_carried_over_from_yesterday_and_switching_saves_each_part()
    {
        var w = await Build();
        // Yesterday's PRS: Records. Today the laptop is used: a task opens with the same project / task / subtask.
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).EnsureSuccessStatusCode();
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var now = DateTime.UtcNow; var today = DateOnly.FromDateTime(now.AddHours(3));
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-90), now.AddMinutes(-1), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        var cur = (await app.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!;
        Assert.Equal((w.ProjectId, w.TaskId, w.SubtaskId), (cur.Open!.ProjectId!.Value, cur.Open.TaskId!.Value, cur.Open.SubtaskId!.Value));
        Assert.InRange(cur.Open.WorkedSeconds, 88 * 60, 90 * 60);

        // Switching to "Hours": the Records part is saved now (with the units typed), the new part starts.
        var sw = (await (await app.PostAsJsonAsync($"/api/agent/task/start?units=60", new TaskStartRequest(w.ProjectId, w.HourTaskId, w.HourSubId), Json))
            .Content.ReadFromJsonAsync<TaskEndResult>(Json))!;
        Assert.Empty(sw.Errors);
        Assert.Equal(w.HourSubId, sw.Current.Open!.SubtaskId);
        var first = Assert.Single(sw.Current.Today, x => x.Status == "saved");
        Assert.Equal("switch", first.EndedBy);
        var entry = (await w.Admin.GetFromJsonAsync<EntryDto>($"/api/entries/{first.EntryId}", Json))!;
        Assert.Equal((60d, EntryStatus.Pending), (entry.UnitsCompleted, entry.Status));
        Assert.InRange(entry.WorkMinutes, 87, 90);            // the time the app recorded, not the whole span

        // End task: the "Hours" part is saved too, and nothing opens again by itself today.
        var end = (await (await app.PostAsJsonAsync("/api/agent/task/end", new TaskEndRequest(null, null), Json)).Content.ReadFromJsonAsync<TaskEndResult>(Json))!;
        Assert.Empty(end.Errors);
        Assert.Null(end.Current.Open);
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(2, today, now.AddSeconds(-50), now.AddSeconds(-5), "active", "EXCEL", "Book1", 30)]), Json)).EnsureSuccessStatusCode();
        Assert.Null((await app.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!.Open);
    }

    private async Task SetNightShift(World w, int emp)
    {
        var e = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{emp}", Json))!;
        (await w.Admin.PutAsJsonAsync($"/api/employees/{emp}", new EmployeeUpsert(e.Code, e.FullName, e.Email, e.Department, e.Position, e.Role, e.SupervisorId, e.TimeZone, true), Json)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Switched_off_after_a_full_shift_the_server_saves_it_but_a_short_shutdown_is_not_the_end_of_the_day()
    {
        var w = await Build();
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpA), Json)).EnsureSuccessStatusCode();
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).EnsureSuccessStatusCode();
        await SetNightShift(w, w.EmpA); // night shift: 3h+ then off = done, whatever the hour
        var night = await AppFor(w, w.EmpA, w.EmpAPw);
        var day = await AppFor(w, w.EmpB, w.EmpBPw);
        var now = DateTime.UtcNow; var today = DateOnly.FromDateTime(now.AddHours(3));
        (await night.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-260), now.AddMinutes(-40), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        (await day.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-100), now.AddMinutes(-40), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        var closer = fx.Factory.Services.GetRequiredService<Prs.Api.Services.WorkTaskCloser>();
        await closer.RunOnceAsync();
        Assert.NotNull((await night.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!.Open); // still on: nothing saved yet

        // Both shut down 39 minutes ago and stayed off.
        foreach (var c in new[] { night, day })
            (await c.PostAsJsonAsync("/api/agent/events", new AgentEventBatch([new(1, now.AddMinutes(-39), "power_off", "Shut down")]), Json)).EnsureSuccessStatusCode();
        await closer.RunOnceAsync();

        var cur = (await night.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!;
        Assert.Null(cur.Open);
        var t = Assert.Single(cur.Today);
        Assert.Equal(("saved", "shutdown"), (t.Status, t.EndedBy));
        var e = (await w.Admin.GetFromJsonAsync<EntryDto>($"/api/entries/{t.EntryId}", Json))!;
        Assert.InRange(e.WorkMinutes, 219, 221);
        Assert.Equal(EntryStatus.Pending, e.Status);           // waits for the supervisor; units can be added meanwhile
        Assert.Contains("automatically", e.LowReason);
        var dayView = (await w.Admin.GetFromJsonAsync<DayAnalysisDto>($"/api/activity/{w.EmpA}/{today:yyyy-MM-dd}", Json))!;
        Assert.Equal("automatic", Assert.Single(dayView.Entries, x => x.Id == e.Id).Via);

        // Day shift with only 1 hour worked: a shutdown is lunch or an update, not home time. Still in progress.
        Assert.NotNull((await day.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!.Open);
    }

    [Fact]
    public async Task Prs_filled_on_the_website_for_work_going_on_is_in_progress_and_identical_in_the_app()
    {
        var w = await Build();
        var web = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code, w.EmpBPw);
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var now = DateTime.UtcNow; var local = now.AddHours(3); var today = DateOnly.FromDateTime(local);
        var start = TimeOnly.FromDateTime(local.AddMinutes(-60)); var end = TimeOnly.FromDateTime(local.AddMinutes(5));
        if (start > end) return; // too close to midnight to test this
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-60), now.AddSeconds(-5), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();

        // Morning: "I'm on Hours since an hour ago" on the website.
        var r = await web.PostAsJsonAsync("/api/entries", new EntryUpsert([w.EmpB], w.ProjectId, w.HourTaskId, w.HourSubId, today, start, end, 0, 0, 0, null), Json);
        r.EnsureSuccessStatusCode();
        var saved = (await r.Content.ReadFromJsonAsync<EntrySaveResult>(Json))!;
        Assert.Equal(EntryStatus.InProgress, Assert.Single(saved.Saved).Status);

        // Website list and app list show the same single row: In progress, ending now.
        var list = (await web.GetFromJsonAsync<EntryListDto>($"/api/entries?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}", Json))!.Page.Items;
        var prs = (await app.GetFromJsonAsync<AgentPrsDto>($"/api/agent/prs?date={today:yyyy-MM-dd}", Json))!.Entries;
        var a = Assert.Single(list); var b = Assert.Single(prs);
        Assert.Equal((a.Id, a.SubtaskId, a.Status, a.StartTime), (b.Id, b.SubtaskId, b.Status, b.StartTime));
        Assert.Equal(w.HourSubId, (await app.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!.Open!.SubtaskId);

        // End day in the app: one real entry (no double time), the same in both places.
        var done = (await (await app.PostAsJsonAsync("/api/agent/task/end", new TaskEndRequest(null, null), Json)).Content.ReadFromJsonAsync<TaskEndResult>(Json))!;
        Assert.Empty(done.Errors);
        list = (await web.GetFromJsonAsync<EntryListDto>($"/api/entries?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}", Json))!.Page.Items;
        prs = (await app.GetFromJsonAsync<AgentPrsDto>($"/api/agent/prs?date={today:yyyy-MM-dd}", Json))!.Entries;
        Assert.Equal(Assert.Single(list).Id, Assert.Single(prs).Id);
        Assert.Equal(EntryStatus.Pending, list[0].Status);
    }

    [Fact]
    public async Task Ending_the_day_never_doubles_time_already_filled_by_hand()
    {
        var w = await Build();
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var now = DateTime.UtcNow; var local = now.AddHours(3); var today = DateOnly.FromDateTime(local);
        if (local.Hour < 4) return; // needs 3 hours of today
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-180), now.AddSeconds(-5), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        // Filled by hand in the app: the first 30 minutes, and an hour in the middle.
        TimeOnly T(int minsAgo) { var x = local.AddMinutes(-minsAgo); return new TimeOnly(x.Hour, x.Minute); }
        foreach (var (a, b) in new[] { (180, 150), (100, 40) })
            (await app.PostAsJsonAsync("/api/agent/prs", new EntryUpsert([0], w.ProjectId, w.TaskId, w.SubtaskId, today, T(a), T(b), 0, 0, 40, null), Json)).EnsureSuccessStatusCode();
        var cur = (await app.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!;
        Assert.Equal(T(150), TimeOnly.FromDateTime(cur.Open!.StartUtc.AddHours(3)));   // starts after the first filled block

        var end = (await (await app.PostAsJsonAsync("/api/agent/task/end", new TaskEndRequest(10, "test"), Json)).Content.ReadFromJsonAsync<TaskEndResult>(Json))!;
        Assert.True(end.Errors.Count == 0, string.Join(" | ", end.Errors));
        var all = (await app.GetFromJsonAsync<AgentPrsDto>($"/api/agent/prs?date={today:yyyy-MM-dd}", Json))!.Entries.OrderBy(e => e.StartTime).ToList();
        // 2 by hand + 2 saved parts around the middle block; together they cover the 3 hours once, no overlaps.
        Assert.Equal(4, all.Count);
        for (var i = 1; i < all.Count; i++) Assert.True(all[i].StartTime >= all[i - 1].EndTime);
        Assert.InRange(all.Sum(e => e.DurationMinutes), 178, 181);
    }

    [Fact]
    public async Task A_running_task_set_wrongly_can_be_corrected_without_splitting_it()
    {
        var w = await Build();
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).EnsureSuccessStatusCode();
        var web = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code, w.EmpBPw);
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var now = DateTime.UtcNow; var local = now.AddHours(3); var today = DateOnly.FromDateTime(local);
        if (local.Hour < 2) return;
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-90), now.AddSeconds(-5), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        var open = (await web.GetFromJsonAsync<CurrentTaskDto>("/api/task", Json))!.Open!;
        Assert.Equal(w.SubtaskId, open.SubtaskId);

        // Wrong subtask: fixed on the website. Still one running task, In progress, now on "Hours". A start time sent is ignored (read-only).
        var startFix = TimeOnly.FromDateTime(local.AddMinutes(-60));
        var startBefore = TimeOnly.FromDateTime(open.StartUtc.AddHours(3));
        var r = (await (await web.PutAsJsonAsync($"/api/task/{open.Id}", new TaskEditRequest(w.ProjectId, w.HourTaskId, w.HourSubId, startFix), Json))
            .Content.ReadFromJsonAsync<TaskEndResult>(Json))!;
        Assert.Empty(r.Errors);
        Assert.Equal((open.Id, w.HourSubId), (r.Current.Open!.Id, r.Current.Open.SubtaskId));
        Assert.Single(r.Current.Today);                                         // not split
        var row = Assert.Single((await app.GetFromJsonAsync<AgentPrsDto>($"/api/agent/prs?date={today:yyyy-MM-dd}", Json))!.Entries);
        Assert.Equal((EntryStatus.InProgress, w.HourSubId, new TimeOnly(startBefore.Hour, startBefore.Minute)), (row.Status, row.SubtaskId, row.StartTime));

        // Someone else's task can't be touched.
        var other = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpA}", Json))!.Code, w.EmpAPw);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/task/{open.Id}", new TaskEditRequest(w.ProjectId, w.TaskId, w.SubtaskId, null), Json)).StatusCode);
    }

    [Fact]
    public async Task The_desktop_app_reads_the_same_pages_as_the_website_but_cannot_change_through_them()
    {
        var w = await Build();
        (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).EnsureSuccessStatusCode();
        var web = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code, w.EmpBPw);
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var q = $"/api/entries?from={Yesterday.AddDays(-7):yyyy-MM-dd}&to={Yesterday:yyyy-MM-dd}";
        var a = (await web.GetFromJsonAsync<EntryListDto>(q, Json))!; var b = (await app.GetFromJsonAsync<EntryListDto>(q, Json))!;
        Assert.Equal(a.Page.Items.Select(x => x.Id), b.Page.Items.Select(x => x.Id));
        Assert.Equal(a.Totals, b.Totals);
        var r = $"/api/reports/summary?groupBy=Date&from={Yesterday.AddDays(-7):yyyy-MM-dd}&to={Yesterday:yyyy-MM-dd}";
        Assert.Equal(await (await web.GetAsync(r)).Content.ReadAsStringAsync(), await (await app.GetAsync(r)).Content.ReadAsStringAsync());
        // Only reading: changes through the website routes are refused for the app.
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB, date: Yesterday.AddDays(-1)), Json)).StatusCode);
        // And it sees only what the person may see (not the admin's list of employees).
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_hand_filled_entry_gives_its_time_back_to_the_running_task()
    {
        var w = await Build();
        var web = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code, w.EmpBPw);
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var now = DateTime.UtcNow; var local = now.AddHours(3); var today = DateOnly.FromDateTime(local);
        if (local.Hour < 2) return;
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, today, now.AddMinutes(-90), now.AddSeconds(-5), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        TimeOnly T(int minsAgo) { var x = local.AddMinutes(-minsAgo); return new TimeOnly(x.Hour, x.Minute); }
        var saved = await web.PostAsJsonAsync("/api/entries", new EntryUpsert([w.EmpB], w.ProjectId, w.TaskId, w.SubtaskId, today, T(90), T(60), 0, 0, 20, null), Json);
        saved.EnsureSuccessStatusCode();
        var id = (await saved.Content.ReadFromJsonAsync<EntrySaveResult>(Json))!.Saved[0].Id;
        Assert.Equal(T(60), TimeOnly.FromDateTime((await app.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!.Open!.StartUtc.AddHours(3)));

        // Only admins may delete productivity; the employee is refused.
        Assert.False((await web.DeleteAsync($"/api/entries/{id}")).IsSuccessStatusCode);
        (await w.Admin.DeleteAsync($"/api/entries/{id}")).EnsureSuccessStatusCode();
        var open = (await app.GetFromJsonAsync<CurrentTaskDto>("/api/agent/task", Json))!.Open!;
        Assert.InRange((open.StartUtc - now.AddMinutes(-90)).TotalSeconds, -1, 1);   // back to the first activity: nothing lost

        // Times may be sent as "09:30" (no seconds), as forms do; the start itself stays read-only.
        var body = new StringContent($$"""{"projectId":{{w.ProjectId}},"taskId":{{w.HourTaskId}},"subtaskId":{{w.HourSubId}},"startTime":"{{T(45):HH\:mm}}"}""", System.Text.Encoding.UTF8, "application/json");
        var r = (await (await web.PutAsync($"/api/task/{open.Id}", body)).Content.ReadFromJsonAsync<TaskEndResult>(Json))!;
        Assert.Empty(r.Errors);
        Assert.Equal((w.HourSubId, open.StartUtc), (r.Current.Open!.SubtaskId, r.Current.Open.StartUtc));
    }

    [Fact]
    public async Task An_entry_claiming_more_than_the_computer_recorded_gets_a_warning()
    {
        var w = await Build();
        var app = await AppFor(w, w.EmpB, w.EmpBPw);
        var day = Yesterday; var t0 = DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(6, 0)), DateTimeKind.Utc); // 09:00 Nairobi
        (await app.PostAsJsonAsync("/api/agent/activity", new ActivityBatch([new(1, day, t0, t0.AddHours(3), "active", "EXCEL", "Book1", 600)]), Json)).EnsureSuccessStatusCode();
        // 08:00-17:00 with no break = 9h, but the computer recorded 3h.
        var r = (await (await w.Admin.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB, units: 360, date: day, start: "08:00", end: "17:00"), Json))
            .Content.ReadFromJsonAsync<EntrySaveResult>(Json))!;
        Assert.Contains(r.Warnings, x => x.Contains("recorded 3h 00m") && x.Contains("lunch"));
    }

    [Fact]
    public async Task Entry_made_in_the_desktop_app_is_the_same_entry_on_the_website()
    {
        var w = await Build();
        var code = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpA}", Json))!.Code;
        var app = fx.Client();
        var en = (await (await app.PostAsJsonAsync("/api/agent/enroll", new AgentEnrollRequest("test-enroll-key", code, w.EmpAPw, "PC", "u", "t"), Json))
            .Content.ReadFromJsonAsync<AgentEnrollResponse>(Json))!;
        app.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", en.Token);

        var page = (await app.GetFromJsonAsync<AgentPrsDto>($"/api/agent/prs?date={Yesterday:yyyy-MM-dd}", Json))!;
        Assert.True(page.CanCreate);
        Assert.Contains(page.Lookups.Projects, p => p.Id == w.ProjectId);         // assigned project offered
        Assert.Equal(w.ProjectId, page.Defaults.ProjectId);                        // and pre-filled

        // The app always saves for the person signed in, whatever employee id is sent.
        var r = await app.PostAsJsonAsync("/api/agent/prs", Entry(w, w.EmpB), Json);
        r.EnsureSuccessStatusCode();
        var saved = (await r.Content.ReadFromJsonAsync<EntrySaveResult>(Json))!.Saved.Single();
        Assert.Equal(w.EmpA, saved.EmployeeId);
        Assert.Equal(EntryStatus.Pending, saved.Status);                           // same rule as the website: waits for approval

        // Same checks as the website (overlap with the entry just made).
        var dup = await app.PostAsJsonAsync("/api/agent/prs", Entry(w, w.EmpA), Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, dup.StatusCode);

        // The website shows the same entry; the app shows it too; the activity page says where it came from.
        var web = await w.Admin.GetFromJsonAsync<EntryListDto>($"/api/entries?employeeId={w.EmpA}&from={Yesterday:yyyy-MM-dd}&to={Yesterday:yyyy-MM-dd}", Json);
        Assert.Contains(web!.Page.Items, e => e.Id == saved.Id);
        Assert.Contains((await app.GetFromJsonAsync<AgentPrsDto>($"/api/agent/prs?date={Yesterday:yyyy-MM-dd}", Json))!.Entries, e => e.Id == saved.Id);
        var day = (await w.Admin.GetFromJsonAsync<DayAnalysisDto>($"/api/activity/{w.EmpA}/{Yesterday:yyyy-MM-dd}", Json))!;
        Assert.Equal("desktop app", day.Entries.Single(e => e.Id == saved.Id).Via);
        Assert.Equal(420, day.PrsWorkMinutes);
    }

    [Fact]
    public async Task Supervisor_creates_approved_entry_and_validation_blocks_bad_data()
    {
        var w = await Build();
        var sup = await Login(fx, (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.SupId}", Json))!.Code, w.SupPw);

        var ok = await sup.PostAsJsonAsync("/api/entries", Entry(w, w.EmpA), Json);
        ok.EnsureSuccessStatusCode();
        var saved = (await ok.Content.ReadFromJsonAsync<EntrySaveResult>(Json))!.Saved.Single();
        Assert.Equal(EntryStatus.Approved, saved.Status);
        Assert.Equal(420, saved.WorkMinutes);
        Assert.Equal(107.1, saved.PercentOfTarget); // 300 / (40 * 7h)

        async Task<string> Fails(EntryUpsert e)
        {
            var r = await sup.PostAsJsonAsync("/api/entries", e, Json);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
            return string.Join(" | ", (await r.Content.ReadFromJsonAsync<ValidationProblem>(Json))!.Errors);
        }
        Assert.Contains("future", await Fails(Entry(w, w.EmpB, date: Yesterday.AddDays(400))));
        Assert.Contains("overlaps", await Fails(Entry(w, w.EmpA, start: "15:00", end: "18:00")));
        Assert.Contains("reason", await Fails(Entry(w, w.EmpB, units: 10)));
        // Like PMP, "Hour" units above the hours worked are allowed but flagged with a warning
        var hourRes = await sup.PostAsJsonAsync("/api/entries", new EntryUpsert([w.EmpB], w.ProjectId, w.HourTaskId, w.HourSubId, Yesterday.AddDays(-1),
            new TimeOnly(8, 0), new TimeOnly(16, 0), 0, 0, 636, null), Json);
        hourRes.EnsureSuccessStatusCode();
        Assert.Contains((await hourRes.Content.ReadFromJsonAsync<EntrySaveResult>(Json))!.Warnings, x => x.Contains("Hour"));
        Assert.Contains("not belong", await Fails(new EntryUpsert([w.EmpB], w.ProjectId, w.TaskId, w.HourSubId, Yesterday,
            new TimeOnly(8, 0), new TimeOnly(16, 0), 0, 0, 1, null)));
        // supervisor cannot log for someone outside the team
        Assert.Contains("cannot log", await Fails(Entry(w, w.OtherEmp)));
    }

    [Fact]
    public async Task Employee_self_entry_is_pending_until_supervisor_approves_and_scoping_holds()
    {
        var w = await Build();
        var codeA = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpA}", Json))!.Code;
        var codeB = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code;
        var supCode = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.SupId}", Json))!.Code;
        var empA = await Login(fx, codeA, w.EmpAPw);
        var empB = await Login(fx, codeB, w.EmpBPw);
        var sup = await Login(fx, supCode, w.SupPw);

        var r = await empA.PostAsJsonAsync("/api/entries", Entry(w, w.EmpA), Json);
        r.EnsureSuccessStatusCode();
        var entry = (await r.Content.ReadFromJsonAsync<EntrySaveResult>(Json))!.Saved.Single();
        Assert.Equal(EntryStatus.Pending, entry.Status);

        // employee cannot log for a colleague, cannot see their entries, cannot approve
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await empA.PostAsJsonAsync("/api/entries", Entry(w, w.EmpB), Json)).StatusCode);
        var bList = await empB.GetFromJsonAsync<EntryListDto>("/api/entries", Json);
        Assert.DoesNotContain(bList!.Page.Items, e => e.EmployeeId == w.EmpA);
        Assert.Equal(HttpStatusCode.NotFound, (await empB.GetAsync($"/api/entries/{entry.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await empA.PostAsJsonAsync("/api/entries/review", new ReviewRequest([entry.Id], ReviewAction.Approve, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await empA.GetAsync("/api/employees")).StatusCode);

        // supervisor sees team only, approves
        var supList = await sup.GetFromJsonAsync<EntryListDto>("/api/entries?pageSize=200", Json);
        Assert.All(supList!.Page.Items, e => Assert.Contains(e.EmployeeId, new[] { w.EmpA, w.EmpB }));
        var rv = await sup.PostAsJsonAsync("/api/entries/review", new ReviewRequest([entry.Id], ReviewAction.Approve, null), Json);
        rv.EnsureSuccessStatusCode();
        var after = await sup.GetFromJsonAsync<EntryDto>($"/api/entries/{entry.Id}", Json);
        Assert.Equal(EntryStatus.Approved, after!.Status);

        // approved entries are locked for the employee
        Assert.Equal(HttpStatusCode.Forbidden, (await empA.DeleteAsync($"/api/entries/{entry.Id}")).StatusCode);

        // exports work and are scoped
        var csv = await empB.GetStringAsync("/api/entries?format=csv");
        Assert.DoesNotContain(codeA, csv);
        var report = await sup.GetFromJsonAsync<List<ReportRow>>("/api/reports/summary?groupBy=Employee", Json);
        Assert.Contains(report!, x => x.Key == w.EmpA.ToString());
        Assert.DoesNotContain(report!, x => x.Key == w.OtherEmp.ToString());
    }

    [Fact]
    public async Task Locked_employee_cannot_sign_in()
    {
        var w = await Build();
        var code = (await w.Admin.GetFromJsonAsync<EmployeeDto>($"/api/employees/{w.EmpB}", Json))!.Code;
        (await w.Admin.PostAsJsonAsync($"/api/employees/{w.EmpB}/lock", new LockRequest(true), Json)).EnsureSuccessStatusCode();
        var c = fx.Client();
        var r = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(code, w.EmpBPw));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Login_remembers_the_persons_time_zone()
    {
        var a = await Admin();
        var r = await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("KHM0101", "Sokha Test", null, "Phnom Penh", null, Role.Employee, null), Json);
        r.EnsureSuccessStatusCode();
        var c = fx.Client();
        c.DefaultRequestHeaders.Add("X-Time-Zone", "Asia/Phnom_Penh");
        var me = await (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest("KHM0101", "0101"))).Content.ReadFromJsonAsync<MeDto>(Json);
        Assert.Equal("Asia/Phnom_Penh", me!.TimeZone);
        // an unknown zone is ignored, the saved one is kept
        var c2 = fx.Client();
        c2.DefaultRequestHeaders.Add("X-Time-Zone", "Mars/Olympus");
        var me2 = await (await c2.PostAsJsonAsync("/api/auth/login", new LoginRequest("KHM0101", "0101"))).Content.ReadFromJsonAsync<MeDto>(Json);
        Assert.Equal("Asia/Phnom_Penh", me2!.TimeZone);
    }

    [Fact]
    public async Task Login_forgives_zero_for_letter_O_and_digits_only()
    {
        var a = await Admin();
        (await a.PostAsJsonAsync("/api/employees", new EmployeeUpsert("NBO6123", "Zero Test", null, null, null, Role.Employee, null), Json)).EnsureSuccessStatusCode();
        foreach (var typed in new[] { "NBO6123", "nbo6123", "NB06123", "6123" })
            Assert.Equal(HttpStatusCode.OK, (await fx.Client().PostAsJsonAsync("/api/auth/login", new LoginRequest(typed, "6123"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().PostAsJsonAsync("/api/auth/login", new LoginRequest("NB06123", "wrong"))).StatusCode);
    }

    [Fact]
    public void Shared_math_handles_overnight_shift()
    {
        Assert.Equal(8 * 60, ProductivityMath.DurationMinutes(new TimeOnly(22, 0), new TimeOnly(6, 0)));
        Assert.Equal(100, ProductivityMath.PercentOfTarget(40, 40, 60));
    }
}
