namespace TimeTracker.Models;

/// <summary>
/// One continuous stretch with the same state and foreground app/window. Stored locally first
/// (offline-safe), then synced to the server, which upserts it by (device, Id).
/// </summary>
public sealed class Segment
{
    public long Id { get; set; }
    public string LocalDate { get; set; } = "";       // yyyy-MM-dd
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string State { get; set; } = "active";     // active | idle
    public string? Process { get; set; }
    public string? Title { get; set; }
    /// <summary>Seconds with keyboard/mouse use (a count only, never what was typed).</summary>
    public int InputSeconds { get; set; }
    public bool Synced { get; set; }
}

/// <summary>Something that happened on this computer (turned on/off, locked, idle...). Kept locally for the timeline.</summary>
public sealed record TrackerEvent(string Kind, DateTime AtUtc, string? Detail, long Id = 0);

/// <summary>One day on this computer, built from its segments.</summary>
public sealed record DaySummary(DateOnly Date, DateTime FirstUtc, DateTime LastUtc, int ActiveSeconds, int IdleSeconds, bool Synced);

public static class EventKinds
{
    public const string PowerOn = "power_on";     // computer turned on / woke from a full shutdown
    public const string PowerOff = "power_off";   // computer shut down, signed out, or lost power
    public const string Started = "started";      // tracker started
    public const string Locked = "locked";
    public const string Unlocked = "unlocked";
    public const string Sleep = "sleep";
    public const string Wake = "wake";
    public const string Idle = "idle";
    public const string Back = "back";
}

public enum TrackerState
{
    Active,
    Idle,
    Paused // screen locked / display off / asleep / logged off: no time recorded (= away)
}
