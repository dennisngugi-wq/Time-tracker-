using System.Diagnostics;
using System.Text.Json;
using TimeTracker.Config;

namespace TimeTracker.Services;

/// <summary>
/// Lets you ship fixes to all 1200 machines without re-sending anyone an
/// email. Each client periodically GETs a tiny static JSON file you host
/// (e.g. a file on your website, a public S3/Blob object, or a GitHub raw
/// URL) describing the latest version and a download link; if it's newer
/// than this build, downloads it and self-replaces.
///
/// version.json shape:
///   { "version": "1.0.1", "url": "https://.../TimeTracker-1.0.1.exe" }
///
/// Self-replace trick: Windows allows renaming/moving a .exe file while it
/// is running (the OS just keeps the open handle attached to the renamed
/// file), it just won't let you overwrite its bytes in place. So: rename
/// the running exe aside, drop the new one in its place, launch it, exit.
/// </summary>
public sealed class UpdateChecker : IDisposable
{
    private readonly AppConfig _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly System.Windows.Forms.Timer _dailyTimer;

    public UpdateChecker(AppConfig config)
    {
        _config = config;

        // Check once per day - this is a static file check, not worth doing
        // every sync cycle.
        _dailyTimer = new System.Windows.Forms.Timer { Interval = 24 * 60 * 60 * 1000 };
        _dailyTimer.Tick += async (_, _) => await CheckAndApplyAsync();
        _dailyTimer.Start();
    }

    /// <summary>Call once a few minutes after startup too, not just on the daily timer.</summary>
    public async Task CheckAndApplyAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.UpdateCheckUrl)) return;

        try
        {
            var json = await _http.GetStringAsync(_config.UpdateCheckUrl);
            var info = JsonSerializer.Deserialize<VersionInfo>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (info is null || string.IsNullOrWhiteSpace(info.Version) || string.IsNullOrWhiteSpace(info.Url))
            {
                return;
            }

            if (!Version.TryParse(info.Version, out var remoteVersion) ||
                !Version.TryParse(_config.AppVersion, out var currentVersion) ||
                remoteVersion <= currentVersion)
            {
                return; // up to date, or remote info malformed - do nothing either way
            }

            await DownloadAndApplyAsync(info.Url);
        }
        catch
        {
            // Any failure here (offline, server down, bad JSON) just means
            // "try again tomorrow" - never crash the tray app over this.
        }
    }

    private async Task DownloadAndApplyAsync(string downloadUrl)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"TimeTracker_update_{Guid.NewGuid():N}.exe");

        using (var response = await _http.GetAsync(downloadUrl))
        {
            response.EnsureSuccessStatusCode();
            await using var fs = File.Create(tempPath);
            await response.Content.CopyToAsync(fs);
        }

        if (new FileInfo(tempPath).Length < 1024)
        {
            File.Delete(tempPath); // obviously not a real exe, bail out safely
            return;
        }

        var installedPath = SelfInstaller.InstalledExePath;
        var backupPath = installedPath + ".old";

        if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }

        File.Move(installedPath, backupPath);   // safe while this process is running from it
        File.Move(tempPath, installedPath);      // new version now sits at the real path

        Process.Start(new ProcessStartInfo
        {
            FileName = installedPath,
            Arguments = $"{SelfInstaller.BackgroundArg} {Program.AfterUpdateArg}", // new copy waits for this one to exit
            UseShellExecute = true
        });

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => System.Windows.Application.Current.Shutdown());
    }

    public void Dispose()
    {
        _dailyTimer.Stop();
        _dailyTimer.Dispose();
        _http.Dispose();
    }

    private sealed class VersionInfo
    {
        public string Version { get; set; } = "";
        public string Url { get; set; } = "";
    }
}
