using Prs.Contracts;
using TimeTracker.Config;
using TimeTracker.Models;
using TimeTracker.Services;

namespace TimeTracker;

/// <summary>The long-lived pieces of the running app, shared by the tray and the window.</summary>
public sealed class AppServices : IDisposable
{
    private const string CodeKey = "employee_code", NameKey = "employee_name", TrackedKey = "tracked";

    public AppConfig Config { get; } = AppConfig.Instance;
    public LocalStorageService Storage { get; } = new();
    public ApiClient Api { get; }
    public ActivityTracker Tracker { get; }
    public SyncWorker Sync { get; }
    public UpdateChecker Updates { get; }

    /// <summary>Last answer from the server (same "today" number as the website), and when it came.</summary>
    public AgentStatusDto? Server { get; private set; }
    public DateTime ServerAtUtc { get; private set; }
    public event EventHandler? StatusChanged;
    /// <summary>The server has a "were you on a break?" question waiting for this person.</summary>
    public event EventHandler? BreakQuestion;
    /// <summary>The server rejected this computer's sign-in; the app must show the sign-in window.</summary>
    public event EventHandler? SignInRequired;

    /// <summary>
    /// Asks the server every 5 s, so a Break / Resume on the website (or a break question) shows here within
    /// seconds. Uploading the recorded time stays on its own, slower schedule.
    /// </summary>
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 60_000 };

    /// <summary>
    /// The window is open: check every 5 s (Break / Resume on the website shows straight away). In the tray - most of
    /// the day for most people - every 60 s, so 2,000 laptops make ~35 requests a second in total instead of ~400.
    /// </summary>
    public bool WindowOpen
    {
        set
        {
            var ms = value ? 5_000 : 60_000;
            if (_statusTimer.Interval == ms) return;
            _statusTimer.Interval = ms;
            if (value) _ = RefreshStatusAsync();
        }
    }
    private bool _refreshing;

    public AppServices()
    {
        Api = new ApiClient(Config);
        // Tracking starts immediately and runs for as long as this process does - it never depends on a window.
        Tracker = new ActivityTracker(Storage, TimeSpan.FromSeconds(Config.IdleThresholdSeconds), Config.ForegroundPollSeconds);
        // Nothing is counted while nobody is signed in, or for admins (remembered across restarts).
        if (!Api.HasToken || Storage.GetState(TrackedKey) == "0") Tracker.SetEnabled(false);
        Sync = new SyncWorker(Storage, Api, Config);
        Updates = new UpdateChecker(Config);
        // Windows is going away: save and upload what we have (bounded wait).
        Tracker.ShuttingDown += (_, _) => Sync.SyncBlocking(TimeSpan.FromSeconds(4));
        // Midnight: send the finished day straight away; the counter starts the new day at 0.
        Tracker.DayChanged += async (_, _) => { await Task.Delay(TimeSpan.FromSeconds(5)); await Sync.SyncNowAsync(); };
        Sync.Finished += async (_, _) =>
        {
            // The server no longer accepts this computer's sign-in (removed / revoked): stop counting and ask to sign in again.
            if (!Api.HasToken && Storage.GetState(CodeKey) is not null) { SignedOutByServer(); return; }
            await RefreshStatusAsync();
        };
        _statusTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _statusTimer.Start();
    }

    public string EmployeeCode => Storage.GetState(CodeKey) ?? "";
    public string EmployeeName => Server?.EmployeeName ?? Storage.GetState(NameKey) ?? "";
    public string DeviceStatus => Server?.DeviceStatus ?? (Api.HasToken ? "unknown" : "not signed in");

    /// <summary>False for admins: they can use the app but their time is not counted.</summary>
    public bool Tracked => Tracker.Enabled;

    public void SaveEmployee(string code, string name, bool tracked)
    {
        Storage.SetState(CodeKey, code);
        Storage.SetState(NameKey, name);
        SetTracked(tracked);
    }

    private void SetTracked(bool tracked)
    {
        Storage.SetState(TrackedKey, tracked ? "1" : "0");
        Tracker.SetEnabled(tracked);
    }

    /// <summary>
    /// Sign out so someone else can sign in: upload this person's time, then forget it on this computer.
    /// Returns null when done, or why it could not (nothing is lost; the person stays signed in).
    /// </summary>
    public async Task<string?> SignOutAsync()
    {
        var wasTracked = Tracked;
        Tracker.SetEnabled(false);   // closes and saves the running stretch
        await Sync.SyncNowAsync();
        var left = Storage.PendingCount();
        // Still signed in and the server reachable later = keep the time and ask to retry.
        // Sign-in rejected (token cleared) or computer revoked = nothing more can be uploaded, so sign out anyway.
        var cannotUpload = !Api.HasToken || Server?.DeviceStatus == "revoked";
        if (left > 0 && !cannotUpload)
        {
            Tracker.SetEnabled(wasTracked);   // still signed in: carry on counting
            return $"Could not send {left} recorded period(s) to the website yet. Connect to the network and try again.";
        }
        Api.SignOut();
        Storage.ClearPersonData();
        Server = null;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return null;
    }

    private void SignedOutByServer()
    {
        Tracker.SetEnabled(false);
        Storage.ClearPersonData();   // cannot be uploaded any more
        Server = null;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        SignInRequired?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshStatusAsync()
    {
        if (!Api.HasToken || _refreshing) return;
        _refreshing = true;
        try { await RefreshStatusCoreAsync(); } finally { _refreshing = false; }
    }

    private async Task RefreshStatusCoreAsync()
    {
        if (await Api.StatusAsync() is { } s)
        {
            Server = s; ServerAtUtc = DateTime.UtcNow;
            if (s.EmployeeName.Length > 0) Storage.SetState(NameKey, s.EmployeeName);
            if (s.Tracked != Tracker.Enabled) SetTracked(s.Tracked);
            if (s.PendingBreaks > 0 && s.Tracked) BreakQuestion?.Invoke(this, EventArgs.Empty);
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Today's worked seconds for the live counter. The larger of: this computer's own count, and the
    /// website's number (which also includes other devices) moved forward while working.
    /// Both reset at local midnight.
    /// </summary>
    public int TodaySeconds()
    {
        // Exactly the website's number for whoever is signed in, ticking while the website says it is counting
        // (the app's own uploads, or the website's Start button). For people the app counts, this computer's own
        // (possibly not yet uploaded) time is used when it is higher.
        // The server knows about breaks, so while it is reachable its number is the clock. Offline, this computer's own count.
        var server = 0;
        var today = Server is not null && ServerAtUtc.ToLocalTime().Date == DateTime.Today;
        if (today)
        {
            var ticking = !Server!.OnBreak && (Server.Running || (Tracked && Tracker.State == TrackerState.Active));
            server = Server.TodayActiveSeconds + (ticking ? (int)(DateTime.UtcNow - ServerAtUtc).TotalSeconds : 0);
        }
        var fresh = today && DateTime.UtcNow - ServerAtUtc < TimeSpan.FromMinutes(2);
        // Counting: exactly now - countingFrom (the server's fixed moment), the same rule the website uses, so both
        // change second at the same instant.
        if (fresh && Server!.Running && !Server.OnBreak && Server.CountingFromUtc is { } from)
            return Math.Max(0, (int)Math.Floor((DateTime.UtcNow - from).TotalSeconds));
        return Tracked && !fresh ? Math.Max((int)Tracker.TodayActiveTime.TotalSeconds, server) : server;
    }

    /// <summary>On a break right now (paused here or on the website).</summary>
    public bool OnBreak => Server?.OnBreak == true && ServerAtUtc.ToLocalTime().Date == DateTime.Today;
    public DateTime? BreakSinceUtc => OnBreak ? Server!.BreakSinceUtc : null;

    /// <summary>Break / Resume: the same break as the website's button. Returns false when the server can't be reached.</summary>
    public async Task<bool> ToggleBreakAsync()
    {
        var ok = (OnBreak ? await Api.ResumeAsync() : await Api.PauseAsync()) is not null;
        await RefreshStatusAsync();
        return ok;
    }

    /// <summary>The website says this person's time is counting right now.</summary>
    public bool ServerRunning => Server?.Running == true && ServerAtUtc.ToLocalTime().Date == DateTime.Today;

    public int TargetSeconds => Server?.TargetSeconds ?? DayClock.StandardDaySeconds;

    public void Dispose()
    {
        _statusTimer.Dispose();
        Tracker.Dispose();
        Sync.SyncBlocking(TimeSpan.FromSeconds(4));
        Sync.Dispose();
        Updates.Dispose();
        Api.Dispose();
    }
}
