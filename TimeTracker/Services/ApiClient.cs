using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Prs.Contracts;
using TimeTracker.Config;

namespace TimeTracker.Services;

/// <summary>Talks to the PRS web API over HTTPS using the shared Prs.Contracts types.</summary>
public sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly AppConfig _config;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public ApiClient(AppConfig config)
    {
        _config = config;
        _http = new HttpClient { BaseAddress = new Uri(config.ServerBaseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DDD-TimeTracker/{config.AppVersion}");
        // The laptop's time zone (as an IANA id like Asia/Phnom_Penh), so "today" is this person's own day.
        var tz = TimeZoneInfo.Local.Id;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(tz, out var iana)) tz = iana;
        _http.DefaultRequestHeaders.Add("X-Time-Zone", tz);
        if (TokenStore.Load() is { } token) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public bool HasToken => _http.DefaultRequestHeaders.Authorization is not null;

    /// <summary>Forget this computer's sign-in (the next person signs in with their own ID).</summary>
    public void SignOut()
    {
        TokenStore.Clear();
        _http.DefaultRequestHeaders.Authorization = null;
    }

    public async Task<(AgentEnrollResponse? Ok, string? Error)> EnrollAsync(string employeeCode, string password, CancellationToken ct = default)
    {
        var req = new AgentEnrollRequest(_config.EnrollKey, employeeCode.Trim().ToUpperInvariant(), password, Environment.MachineName,
            Environment.UserDomainName + "\\" + Environment.UserName, _config.AppVersion);
        try
        {
            var res = await _http.PostAsJsonAsync("api/agent/enroll", req, Json, ct);
            if (!res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadAsStringAsync(ct);
                var msg = body.Contains("\"detail\"") ? JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString() : $"Server returned {(int)res.StatusCode}";
                return (null, msg);
            }
            var ok = await res.Content.ReadFromJsonAsync<AgentEnrollResponse>(Json, ct);
            TokenStore.Save(ok!.Token);
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ok.Token);
            return (ok, null);
        }
        catch (Exception ex) { return (null, "Cannot reach the server: " + ex.Message); }
    }

    public async Task<AgentStatusDto?> StatusAsync(CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<AgentStatusDto>("api/agent/status", Json, ct); } catch { return null; }
    }

    public async Task<ActivityAccepted?> SendAsync(ActivityBatch batch, CancellationToken ct = default)
    {
        var res = await _http.PostAsJsonAsync("api/agent/activity", batch, Json, ct);
        if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized) { TokenStore.Clear(); _http.DefaultRequestHeaders.Authorization = null; }
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<ActivityAccepted>(Json, ct);
    }

    /// <summary>Read one of the website's own pages (My Productivity, reports...) as the person signed in here.</summary>
    public async Task<T?> ReadAsync<T>(string url, CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<T>(url, Json, ct); } catch { return default; }
    }

    // ---------- Current task: what this person is working on; each part of the day becomes a PRS entry ----------
    public async Task<CurrentTaskDto?> TaskAsync(CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<CurrentTaskDto>("api/agent/task", Json, ct); } catch { return null; }
    }

    /// <summary>Work on this from now on. The part before is saved with these units / reason (errors come back, nothing changes).</summary>
    public async Task<TaskEndResult?> StartTaskAsync(TaskStartRequest req, double? units, string? reason)
    {
        var q = new List<string>();
        if (units is not null) q.Add("units=" + units.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(reason)) q.Add("reason=" + Uri.EscapeDataString(reason));
        return await PostTaskAsync("api/agent/task/start" + (q.Count > 0 ? "?" + string.Join("&", q) : ""), req);
    }

    /// <summary>Fix the running task (wrong project / task / subtask or start time) without splitting it.</summary>
    public async Task<TaskEndResult?> EditTaskAsync(int id, TaskEditRequest req)
    {
        try
        {
            var res = await _http.PutAsJsonAsync($"api/agent/task/{id}", req, Json);
            return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<TaskEndResult>(Json) : new TaskEndResult(new CurrentTaskDto(null, []), ["The server could not do that right now."]);
        }
        catch { return null; }
    }

    /// <summary>End task: save it as a PRS entry now.</summary>
    public Task<TaskEndResult?> EndTaskAsync(TaskEndRequest req) => PostTaskAsync("api/agent/task/end", req);

    private async Task<TaskEndResult?> PostTaskAsync(string url, object body)
    {
        try
        {
            var res = await _http.PostAsJsonAsync(url, body, Json);
            if (res.IsSuccessStatusCode) return await res.Content.ReadFromJsonAsync<TaskEndResult>(Json);
            var text = await res.Content.ReadAsStringAsync();
            try
            {
                using var doc = JsonDocument.Parse(text);
                foreach (var k in new[] { "detail", "title", "message" })
                    if (doc.RootElement.TryGetProperty(k, out var v) && v.GetString() is { Length: > 0 } m) return new TaskEndResult(new CurrentTaskDto(null, []), [m]);
            }
            catch (JsonException) { }
            return new TaskEndResult(new CurrentTaskDto(null, []), ["The server could not do that right now."]);
        }
        catch { return null; }
    }

    // ---------- Breaks: the same breaks as the website (Break / Resume, "were you on a break?") ----------
    public async Task<BreaksMeDto?> BreaksAsync(CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<BreaksMeDto>("api/agent/breaks", Json, ct); } catch { return null; }
    }

    public Task<BreaksMeDto?> PauseAsync() => PostBreaksAsync("api/agent/breaks/pause", new PauseRequest(null));
    public Task<BreaksMeDto?> ResumeAsync() => PostBreaksAsync("api/agent/breaks/resume", null);
    public Task<BreaksMeDto?> DecideBreakAsync(int id, BreakDecision d) => PostBreaksAsync($"api/agent/breaks/{id}/decide", d);

    private async Task<BreaksMeDto?> PostBreaksAsync(string url, object? body)
    {
        try
        {
            var res = body is null ? await _http.PostAsync(url, null) : await _http.PostAsJsonAsync(url, body, Json);
            return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<BreaksMeDto>(Json) : null;
        }
        catch { return null; }
    }

    /// <summary>The PRS page for one day: what they may log on, pre-filled values and the day's entries (same as the website).</summary>
    public async Task<AgentPrsDto?> GetPrsAsync(DateOnly date, CancellationToken ct = default)
    {
        try { return await _http.GetFromJsonAsync<AgentPrsDto>($"api/agent/prs?date={date:yyyy-MM-dd}", Json, ct); } catch { return null; }
    }

    /// <summary>Save a PRS entry for the person signed in. Errors are the same messages the website shows.</summary>
    public async Task<(EntrySaveResult? Ok, IReadOnlyList<string> Errors)> CreatePrsAsync(EntryUpsert entry, CancellationToken ct = default)
    {
        try
        {
            var res = await _http.PostAsJsonAsync("api/agent/prs", entry, Json, ct);
            if (res.IsSuccessStatusCode) return (await res.Content.ReadFromJsonAsync<EntrySaveResult>(Json, ct), []);
            var body = await res.Content.ReadAsStringAsync(ct);
            try
            {
                var v = JsonSerializer.Deserialize<ValidationProblem>(body, Json);
                if (v?.Errors is { Count: > 0 }) return (null, v.Errors);
                using var doc = JsonDocument.Parse(body);
                foreach (var k in new[] { "message", "detail", "title" })
                    if (doc.RootElement.TryGetProperty(k, out var m) && m.GetString() is { Length: > 0 } msg) return (null, [msg]);
            }
            catch (JsonException) { }
            return (null, [$"The website answered {(int)res.StatusCode}. Please try again."]);
        }
        catch (Exception ex) { return (null, ["Cannot reach the website: " + ex.Message]); }
    }

    public async Task SendEventsAsync(AgentEventBatch batch, CancellationToken ct = default)
    {
        var res = await _http.PostAsJsonAsync("api/agent/events", batch, Json, ct);
        res.EnsureSuccessStatusCode();
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>The device token, encrypted for the current Windows user (DPAPI). Never stored in plain text.</summary>
public static class TokenStore
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeTracker", "device.token");

    public static string? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }

    public static void Save(string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    public static void Clear() { try { File.Delete(FilePath); } catch { } }
}
