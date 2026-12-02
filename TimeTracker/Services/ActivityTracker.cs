using TimeTracker.Models;

namespace TimeTracker.Services;

/// <summary>
/// Records what the laptop is doing, automatically, for as long as Windows is running and the user is signed in.
/// It runs in the background process and never depends on the app window: open, minimized, closed to the
/// tray - the counting is the same.
///   active - keyboard/mouse used within the idle threshold (with the foreground app + window title)
///   idle   - powered on and unlocked, but no input for the idle threshold
///   away   - locked, screen off, asleep, logged off, turned off: NO segment is written
/// A segment is one row that grows while the state/app/window stays the same, split at local midnight.
/// The day's total is read back from the local database, so after a restart the same day carries on from
/// where it was; a new day starts at 0.
/// </summary>
public sealed class ActivityTracker : IDisposable
{
    private static readonly TimeSpan SwitchDebounce = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Checkpoint = TimeSpan.FromSeconds(30);
    // Longer than this between two ticks = the PC was suspended/frozen without telling us.
    private static readonly TimeSpan TickGap = TimeSpan.FromSeconds(60);

    private readonly LocalStorageService _storage;
    private readonly PowerTimeline _timeline;
    private readonly PowerSessionListener _power;
    private readonly System.Windows.Forms.Timer _poll;
    private readonly TimeSpan _idleThreshold;

    private TrackerState _state = TrackerState.Paused;
    private long? _segId;
    private string _segState = "active";
    private string? _segProcess, _segTitle;
    private DateTime _segStartUtc, _lastCheckpointUtc, _lastTickUtc, _lastBeatUtc;
    private string _segDate = "";
    private int _segInputs;            // seconds with keyboard/mouse use in the running segment
    private readonly int _pollMs;
    private string _lastDate = DateTime.Now.ToString("yyyy-MM-dd");
    // debounce for app switches shorter than 5 seconds (alt-tab flicker)
    private (string? P, string? T)? _candidate;
    private DateTime _candidateSinceUtc;
    private bool _stopped;
    private bool _disabled; // admins: signed in, but their time is not counted

    public event EventHandler<TrackerState>? StateChanged;
    /// <summary>Windows is shutting down / signing out: last chance to upload.</summary>
    public event EventHandler? ShuttingDown;
    /// <summary>Something new for the timeline (power, lock, idle...).</summary>
    public event EventHandler? TimelineChanged;
    /// <summary>Local midnight passed: yesterday is complete, send it now.</summary>
    public event EventHandler? DayChanged;

    public TrackerState State => _state;
    /// <summary>False for admins: nothing is recorded (attendance is counted for everyone else).</summary>
    public bool Enabled => !_disabled;

    public void SetEnabled(bool enabled)
    {
        if (enabled == !_disabled) return;
        if (!enabled) { Pause(null, null); _disabled = true; }
        else { _disabled = false; Resume(null, null); }
    }
    public string? CurrentApp => _segState == "active" ? _segProcess : null;

    public ActivityTracker(LocalStorageService storage, TimeSpan idleThreshold, int pollSeconds)
    {
        _storage = storage;
        _idleThreshold = idleThreshold;
        _pollMs = Math.Max(1, pollSeconds) * 1000;
        _timeline = new PowerTimeline(storage);
        _timeline.OnStartup(DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
        _lastBeatUtc = _lastTickUtc = DateTime.UtcNow;
        RealInput.Start(); // on the UI thread: the hooks need its message loop

        _power = new PowerSessionListener();
        _power.Paused += (kind, detail) =>
        {
            if (kind == EventKinds.PowerOff) { Pause(null, null); _timeline.OnShutdown(detail ?? "Signed out"); TimelineChanged?.Invoke(this, EventArgs.Empty); }
            else Pause(kind, detail);
        };
        _power.Resumed += (kind, detail) => Resume(kind, detail);
        _power.ShuttingDown += detail =>
        {
            Pause(null, null);
            _timeline.OnShutdown(detail);
            TimelineChanged?.Invoke(this, EventArgs.Empty);
            ShuttingDown?.Invoke(this, EventArgs.Empty);
        };

        _poll = new System.Windows.Forms.Timer { Interval = Math.Max(1, pollSeconds) * 1000 };
        _poll.Tick += (_, _) => Tick();
        Resume(null, null);
        _poll.Start();
    }

    /// <summary>Today's active time on this computer, including the running segment. Overlaps count once.</summary>
    public TimeSpan TodayActiveTime
    {
        get
        {
            var secs = _storage.ActiveSecondsOn(DateTime.Now.ToString("yyyy-MM-dd"));
            if (_segId is not null && _segState == "active") secs += (int)(DateTime.UtcNow - _lastCheckpointUtc).TotalSeconds;
            return TimeSpan.FromSeconds(Math.Max(0, secs));
        }
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var gap = now - _lastTickUtc;
        _lastTickUtc = now;
        if (now - _lastBeatUtc >= Checkpoint) { _timeline.Beat(); _lastBeatUtc = now; }
        var date = DateTime.Now.ToString("yyyy-MM-dd");
        if (date != _lastDate) { _lastDate = date; DayChanged?.Invoke(this, EventArgs.Empty); }
        if (_state == TrackerState.Paused || _disabled) return;

        // Suspended or frozen without a power event: don't count the gap; close at the last tick and start fresh.
        if (gap > TickGap && _segId is not null)
        {
            Close(now - gap);
            Event(EventKinds.Sleep, now - gap, "Computer was asleep or not responding");
            Event(EventKinds.Wake, now, "Back");
            Resume(null, null);
            return;
        }

        // Midnight: close at local midnight and continue on the new date, so each day starts at 0.
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (_segId is not null && today != _segDate)
        {
            var midnightUtc = DateTime.Today.ToUniversalTime();
            Close(midnightUtc);
            Open(_segState, _segProcess, _segTitle, midnightUtc);
        }

        var idleMs = NativeMethods.GetIdleTimeMilliseconds();
        var isIdle = idleMs >= _idleThreshold.TotalMilliseconds;

        if (isIdle && _state == TrackerState.Active)
        {
            // The idle minutes before the threshold fired were NOT work: end active at the last input.
            var lastInput = now.AddMilliseconds(-idleMs);
            if (lastInput < _segStartUtc) lastInput = _segStartUtc;
            Close(lastInput);
            Open("idle", null, null, lastInput);
            Event(EventKinds.Idle, lastInput, null);
            SetState(TrackerState.Idle);
            return;
        }
        if (!isIdle && _state == TrackerState.Idle)
        {
            Close(now);
            var (p, t) = NativeMethods.GetForeground();
            Open("active", p, t, now);
            Event(EventKinds.Back, now, null);
            SetState(TrackerState.Active);
            return;
        }

        if (_state == TrackerState.Active)
        {
            if (idleMs < _pollMs + 500) _segInputs += _pollMs / 1000; // keyboard/mouse used since the last tick
            var (p, t) = NativeMethods.GetForeground();
            if (p != _segProcess || t != _segTitle)
            {
                if (_candidate is null || _candidate.Value.P != p || _candidate.Value.T != t) { _candidate = (p, t); _candidateSinceUtc = now; }
                else if (now - _candidateSinceUtc >= SwitchDebounce)
                {
                    Close(_candidateSinceUtc);
                    Open("active", p, t, _candidateSinceUtc);
                    _candidate = null;
                }
            }
            else _candidate = null;
        }

        if (_segId is not null && now - _lastCheckpointUtc >= Checkpoint)
        {
            _storage.UpdateEnd(_segId.Value, now, _segInputs);
            _lastCheckpointUtc = now;
        }
    }

    private void Pause(string? kind, string? detail)
    {
        if (_state == TrackerState.Paused) return;
        var now = DateTime.UtcNow;
        var at = now;
        if (_segId is not null)
        {
            // If we were active but already idle-ish before the lock, cut at the last input.
            var idleMs = NativeMethods.GetIdleTimeMilliseconds();
            var end = _segState == "active" && idleMs >= _idleThreshold.TotalMilliseconds ? now.AddMilliseconds(-idleMs) : now;
            at = end < _segStartUtc ? _segStartUtc : end;
            Close(at);
        }
        if (kind is not null) Event(kind, now, detail);
        SetState(TrackerState.Paused);
    }

    private void Resume(string? kind, string? detail)
    {
        if (_stopped || _disabled) return;
        var now = DateTime.UtcNow;
        _lastTickUtc = now;
        if (_segId is not null) Close(now);
        if (kind is not null && _state == TrackerState.Paused) Event(kind, now, detail);
        // Typing the password happens on the secure sign-in screen, which the hooks cannot see.
        if (kind == EventKinds.Unlocked && detail == "Unlocked") RealInput.MarkActive();
        var idle = NativeMethods.GetIdleTimeMilliseconds() >= _idleThreshold.TotalMilliseconds;
        var (p, t) = idle ? (null, null) : NativeMethods.GetForeground();
        Open(idle ? "idle" : "active", p, t, now);
        SetState(idle ? TrackerState.Idle : TrackerState.Active);
    }

    private void Open(string state, string? process, string? title, DateTime startUtc)
    {
        _segState = state; _segProcess = process; _segTitle = title;
        _segStartUtc = startUtc; _lastCheckpointUtc = startUtc;
        _segDate = startUtc.ToLocalTime().ToString("yyyy-MM-dd");
        _segInputs = 0;
        _segId = _storage.Insert(new Segment { LocalDate = _segDate, StartUtc = startUtc, EndUtc = startUtc, State = state, Process = process, Title = title });
    }

    private void Close(DateTime endUtc)
    {
        if (_segId is null) return;
        var end = endUtc < _segStartUtc ? _segStartUtc : endUtc;
        _storage.UpdateEnd(_segId.Value, end, Math.Min(_segInputs, (int)(end - _segStartUtc).TotalSeconds));
        _segId = null;
    }

    private void Event(string kind, DateTime atUtc, string? detail)
    {
        try { _storage.RecordEvent(kind, atUtc, detail); } catch { /* never let the timeline break tracking */ }
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetState(TrackerState s)
    {
        if (s == _state) return;
        _state = s;
        StateChanged?.Invoke(this, s);
    }

    /// <summary>Save the running segment (Windows shutting down, app update).</summary>
    public void FlushOnShutdown() => Close(DateTime.UtcNow);

    public void Dispose()
    {
        _stopped = true;
        FlushOnShutdown();
        _timeline.OnAppStop();
        _poll.Stop(); _poll.Dispose();
        _power.Dispose();
        RealInput.Stop();
    }
}
