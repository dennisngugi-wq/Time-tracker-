using System.Globalization;
using Microsoft.Data.Sqlite;
using Prs.Contracts;
using TimeTracker.Models;

namespace TimeTracker.Services;

/// <summary>
/// Offline buffer: every segment is written here first, then synced. One row per segment;
/// a growing segment's end time is updated in place (no row explosion).
/// Also keeps the local timeline (turned on/off, locked, idle...) and a heartbeat, so a power cut
/// or shutdown shows up with its time and the day's total carries on after the computer is back on.
/// Windows: %LOCALAPPDATA%\TimeTracker\tracker.db   Linux: ~/.local/share/TimeTracker/tracker.db
/// Shared by the Windows and Linux builds.
/// </summary>
public sealed class LocalStorageService
{
    private const int KeepDays = 62; // two full months for the timesheet, then pruned once synced
    private readonly string _cs;

    public LocalStorageService()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeTracker");
        Directory.CreateDirectory(dir);
        _cs = $"Data Source={Path.Combine(dir, "tracker.db")}";
        Exec("""
            CREATE TABLE IF NOT EXISTS segments (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                local_date TEXT NOT NULL,
                start_utc  TEXT NOT NULL,
                end_utc    TEXT NOT NULL,
                state      TEXT NOT NULL,
                process    TEXT NULL,
                title      TEXT NULL,
                dirty      INTEGER NOT NULL DEFAULT 1   -- 1 = changed since last successful sync
            );
            CREATE INDEX IF NOT EXISTS idx_segments_dirty ON segments(dirty);
            CREATE INDEX IF NOT EXISTS idx_segments_date ON segments(local_date);
            CREATE TABLE IF NOT EXISTS events (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                local_date TEXT NOT NULL,
                at_utc     TEXT NOT NULL,
                kind       TEXT NOT NULL,
                detail     TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_events_date ON events(local_date);
            CREATE TABLE IF NOT EXISTS kv (k TEXT PRIMARY KEY, v TEXT NOT NULL);
            """);
        // Newer versions also count keyboard/mouse seconds per segment.
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('segments') WHERE name='inputs'";
            if (Convert.ToInt32(cmd.ExecuteScalar()) == 0) Exec("ALTER TABLE segments ADD COLUMN inputs INTEGER NOT NULL DEFAULT 0");
        }
    }

    // ------------------------------------------------------------------ segments

    public long Insert(Segment s)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO segments(local_date,start_utc,end_utc,state,process,title,dirty) VALUES($d,$s,$e,$st,$p,$t,1); SELECT last_insert_rowid();";
        Bind(cmd, s);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>Extend a growing segment and mark it for re-sync.</summary>
    public void UpdateEnd(long id, DateTime endUtc, int? inputSeconds = null)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = inputSeconds is null ? "UPDATE segments SET end_utc=$e, dirty=1 WHERE id=$id"
            : "UPDATE segments SET end_utc=$e, inputs=$i, dirty=1 WHERE id=$id";
        cmd.Parameters.AddWithValue("$e", endUtc.ToString("O"));
        if (inputSeconds is not null) cmd.Parameters.AddWithValue("$i", inputSeconds.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public List<Segment> GetDirty(int max) =>
        Query("SELECT id,local_date,start_utc,end_utc,state,process,title,dirty,inputs FROM segments WHERE dirty=1 ORDER BY id LIMIT $n", ("$n", max));

    /// <summary>All segments for local dates from..to (inclusive), oldest first.</summary>
    public List<Segment> GetSegments(DateOnly from, DateOnly to) =>
        Query("SELECT id,local_date,start_utc,end_utc,state,process,title,dirty,inputs FROM segments WHERE local_date BETWEEN $f AND $t ORDER BY start_utc",
            ("$f", from.ToString("yyyy-MM-dd")), ("$t", to.ToString("yyyy-MM-dd")));

    /// <summary>Clear the dirty flag only if the row was not extended again while the upload was in flight.</summary>
    public void MarkSynced(IEnumerable<Segment> sent)
    {
        using var c = Open(); using var tx = c.BeginTransaction();
        foreach (var s in sent)
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "UPDATE segments SET dirty=0 WHERE id=$id AND end_utc=$e";
            cmd.Parameters.AddWithValue("$id", s.Id);
            cmd.Parameters.AddWithValue("$e", s.EndUtc.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Active seconds on a local day. Overlaps count once (same rule as the server and website).</summary>
    public int ActiveSecondsOn(string localDate)
    {
        var d = DateOnly.ParseExact(localDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return DayClock.UnionSeconds(GetSegments(d, d).Where(s => s.State == "active").Select(s => (s.StartUtc, s.EndUtc)));
    }

    /// <summary>One row per day that has any recorded time, newest first.</summary>
    public List<DaySummary> GetDays(DateOnly from, DateOnly to) =>
        GetSegments(from, to)
            .GroupBy(s => s.LocalDate)
            .Select(g => new DaySummary(
                DateOnly.ParseExact(g.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                g.Min(s => s.StartUtc), g.Max(s => s.EndUtc),
                DayClock.UnionSeconds(g.Where(s => s.State == "active").Select(s => (s.StartUtc, s.EndUtc))),
                DayClock.UnionSeconds(g.Where(s => s.State == "idle").Select(s => (s.StartUtc, s.EndUtc))),
                g.All(s => s.Synced)))
            .Where(d => d.ActiveSeconds > 0 || d.IdleSeconds > 0)
            .OrderByDescending(d => d.Date)
            .ToList();

    /// <summary>Keep the local buffer small: delete synced rows older than two months.</summary>
    public void Prune()
    {
        var cut = DateTime.Now.AddDays(-KeepDays).ToString("yyyy-MM-dd");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM segments WHERE dirty=0 AND local_date < $c; DELETE FROM events WHERE local_date < $c;";
        cmd.Parameters.AddWithValue("$c", cut);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Segments not yet accepted by the server.</summary>
    public int PendingCount()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM segments WHERE dirty=1";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>
    /// Sign-out: forget the signed-in person's time on this computer (only after it has been uploaded),
    /// so the next person starts from 0 and never sees or inherits someone else's hours.
    /// The computer's own timeline (turned on/off) is kept.
    /// </summary>
    public void ClearPersonData() =>
        Exec("""
            DELETE FROM segments; DELETE FROM kv WHERE k IN ('tracked','employee_code','employee_name');
            INSERT INTO kv(k,v) VALUES('events_sent', (SELECT COALESCE(MAX(id),0) FROM events)) ON CONFLICT(k) DO UPDATE SET v=excluded.v;
            """);

    /// <summary>Timeline events not uploaded yet (oldest first).</summary>
    public List<TrackerEvent> GetUnsentEvents(int max)
    {
        var after = long.TryParse(GetState("events_sent"), out var a) ? a : 0;
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT kind,at_utc,detail,id FROM events WHERE id > $a ORDER BY id LIMIT $n";
        cmd.Parameters.AddWithValue("$a", after);
        cmd.Parameters.AddWithValue("$n", max);
        var list = new List<TrackerEvent>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new TrackerEvent(r.GetString(0), ParseUtc(r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3)));
        return list;
    }

    public void MarkEventsSent(long upToId) => SetState("events_sent", upToId.ToString(CultureInfo.InvariantCulture));

    // ------------------------------------------------------------------ timeline events

    public void RecordEvent(string kind, DateTime atUtc, string? detail = null)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO events(local_date,at_utc,kind,detail) VALUES($d,$a,$k,$x)";
        cmd.Parameters.AddWithValue("$d", atUtc.ToLocalTime().ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$a", atUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$x", (object?)detail ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public List<TrackerEvent> GetEvents(DateOnly localDate)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT kind,at_utc,detail FROM events WHERE local_date=$d ORDER BY at_utc";
        cmd.Parameters.AddWithValue("$d", localDate.ToString("yyyy-MM-dd"));
        var list = new List<TrackerEvent>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new TrackerEvent(r.GetString(0), ParseUtc(r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2)));
        return list;
    }

    // ------------------------------------------------------------------ small key/value state (heartbeat etc.)

    public string? GetState(string key)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT v FROM kv WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetState(string key, string value)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO kv(k,v) VALUES($k,$v) ON CONFLICT(k) DO UPDATE SET v=excluded.v";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    public static DateTime ParseUtc(string s) =>
        DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    // ------------------------------------------------------------------ helpers

    private List<Segment> Query(string sql, params (string Name, object Value)[] args)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        var list = new List<Segment>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Segment
            {
                Id = r.GetInt64(0), LocalDate = r.GetString(1),
                StartUtc = ParseUtc(r.GetString(2)), EndUtc = ParseUtc(r.GetString(3)),
                State = r.GetString(4), Process = r.IsDBNull(5) ? null : r.GetString(5), Title = r.IsDBNull(6) ? null : r.GetString(6),
                Synced = r.GetInt64(7) == 0, InputSeconds = (int)r.GetInt64(8),
            });
        return list;
    }

    private static void Bind(SqliteCommand cmd, Segment s)
    {
        cmd.Parameters.AddWithValue("$d", s.LocalDate);
        cmd.Parameters.AddWithValue("$s", s.StartUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$e", s.EndUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$st", s.State);
        cmd.Parameters.AddWithValue("$p", (object?)s.Process ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", (object?)s.Title ?? DBNull.Value);
    }

    private SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }
    private void Exec(string sql) { using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
}
