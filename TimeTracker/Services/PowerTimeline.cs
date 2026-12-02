using TimeTracker.Models;

namespace TimeTracker.Services;

/// <summary>
/// Notes when the computer was turned off and on, so the day's timeline shows it and the
/// day counter simply carries on from the stored total when the computer is back on the same day.
///
/// How: the tracker writes a heartbeat every 30 s. On an orderly shutdown/sign-out it records
/// "turned off" straight away. If the tracker starts and finds an old heartbeat with no orderly stop,
/// the computer lost power or was forced off: "turned off" is recorded at the last heartbeat.
/// Shared by the Windows and Linux builds.
/// </summary>
public sealed class PowerTimeline(LocalStorageService storage)
{
    private const string BeatKey = "heartbeat_utc";
    private const string StopKey = "last_stop";   // "os" = shutdown/sign-out recorded, "app" = tracker quit, "" = running
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(2);

    /// <summary>Call once when the tracker starts. <paramref name="bootUtc"/> = when the OS started, if known.</summary>
    public void OnStartup(DateTime? bootUtc)
    {
        var now = DateTime.UtcNow;
        var last = storage.GetState(BeatKey) is { } s ? LocalStorageService.ParseUtc(s) : (DateTime?)null;
        var stop = storage.GetState(StopKey) ?? "";

        if (last is { } beat)
        {
            var rebooted = bootUtc is { } b && b > beat && b <= now;
            var onAt = rebooted ? bootUtc!.Value : now;
            if (stop == "os")
            {
                storage.RecordEvent(EventKinds.PowerOn, onAt, "Computer turned on");
            }
            else if (now - beat > Gap)
            {
                if (stop == "")   // no orderly stop: power cut, forced power-off, crash or kill
                    storage.RecordEvent(EventKinds.PowerOff, beat, rebooted ? "Turned off without shutting down (power cut or power button)" : "Tracker stopped unexpectedly");
                if (rebooted) storage.RecordEvent(EventKinds.PowerOn, onAt, "Computer turned on");
            }
        }
        storage.RecordEvent(EventKinds.Started, now, null);
        storage.SetState(StopKey, "");
        Beat();
    }

    public void Beat() => storage.SetState(BeatKey, DateTime.UtcNow.ToString("O"));

    /// <summary>Windows is shutting down / restarting / the user is signing out.</summary>
    public void OnShutdown(string detail)
    {
        if (storage.GetState(StopKey) == "os") return;
        storage.RecordEvent(EventKinds.PowerOff, DateTime.UtcNow, detail);
        storage.SetState(StopKey, "os");
        Beat();
    }

    /// <summary>The tracker itself is closing (update, explicit exit, service stop).</summary>
    public void OnAppStop()
    {
        if (storage.GetState(StopKey) != "os") storage.SetState(StopKey, "app");
        Beat();
    }
}
