using Prs.Contracts;
using TimeTracker.Config;

namespace TimeTracker.Services;

/// <summary>
/// Uploads changed segments in batches of 200 (idempotent on the server by segment id), with
/// jittered start, exponential backoff on failure, and nothing lost while offline.
/// </summary>
public sealed class SyncWorker : IDisposable
{
    private readonly LocalStorageService _storage;
    private readonly ApiClient _api;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly int _baseInterval;
    private int _failures;

    public DateTime? LastSuccessUtc { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>Raised on the UI thread after each attempt (success or failure).</summary>
    public event EventHandler? Finished;

    public SyncWorker(LocalStorageService storage, ApiClient api, AppConfig config)
    {
        _storage = storage; _api = api;
        _baseInterval = Math.Max(30, config.SyncIntervalSeconds) * 1000;
        _timer = new System.Windows.Forms.Timer { Interval = Random.Shared.Next(5_000, 30_000) }; // spread 1,200 laptops out
        _timer.Tick += async (_, _) => await SyncNowAsync();
        _timer.Start();
    }

    /// <summary>Upload now and reschedule (UI thread).</summary>
    public async Task SyncNowAsync()
    {
        var ok = await UploadAsync();
        if (ok is null) return; // another upload was already running
        _timer.Interval = ok.Value ? _baseInterval
            : (int)Math.Min(_baseInterval * Math.Pow(2, _failures), 30 * 60_000) + Random.Shared.Next(0, 10_000);
        Finished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Last chance before Windows shuts down or sleeps: upload, waiting at most <paramref name="max"/>.</summary>
    public void SyncBlocking(TimeSpan max)
    {
        try { Task.Run(UploadAsync).Wait(max); } catch { /* the next start uploads it */ }
    }

    /// <summary>true = uploaded, false = failed (kept for later), null = busy.</summary>
    private async Task<bool?> UploadAsync()
    {
        if (!_api.HasToken || !await _lock.WaitAsync(0)) return null;
        try
        {
            for (var round = 0; round < 20; round++)
            {
                var batch = _storage.GetDirty(200);
                if (batch.Count == 0) break;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var res = await _api.SendAsync(new ActivityBatch(batch.Select(s => new ActivitySegment(
                    s.Id, DateOnly.Parse(s.LocalDate), s.StartUtc, s.EndUtc, s.State, s.Process, s.Title, s.InputSeconds)).ToList()), cts.Token);
                var accepted = res?.AcceptedClientIds.ToHashSet() ?? [];
                // rejected segments are marked synced too, so they don't block the queue forever
                _storage.MarkSynced(batch.Where(s => accepted.Contains(s.Id) || res!.Rejected.Any(r => r.StartsWith(s.Id + ":"))));
                if (batch.Count < 200) break;
            }
            // The computer's timeline (turned on/off, locked...), so the website knows when someone went home.
            for (var round = 0; round < 10; round++)
            {
                var evs = _storage.GetUnsentEvents(200);
                if (evs.Count == 0) break;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await _api.SendEventsAsync(new AgentEventBatch(evs.Select(e => new AgentEventDto(e.Id, e.AtUtc, e.Kind, e.Detail)).ToList()), cts.Token);
                _storage.MarkEventsSent(evs[^1].Id);
                if (evs.Count < 200) break;
            }
            _storage.Prune();
            _failures = 0; LastSuccessUtc = DateTime.UtcNow; LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            _failures++; LastError = ex.Message;
            return false;
        }
        finally { _lock.Release(); }
    }

    public void Dispose() { _timer.Stop(); _timer.Dispose(); }
}
