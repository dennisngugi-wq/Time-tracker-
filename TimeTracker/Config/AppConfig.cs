using System.Text.Json;

namespace TimeTracker.Config;

/// <summary>Baked-in company configuration (embedded resource). No settings UI by design.</summary>
public sealed class AppConfig
{
    public int IdleThresholdSeconds { get; set; } = 180;
    public int SyncIntervalSeconds { get; set; } = 120;
    public int ForegroundPollSeconds { get; set; } = 2;
    public string ServerBaseUrl { get; set; } = "";
    public string EnrollKey { get; set; } = "";
    public string AppVersion { get; set; } = "2.0.0";
    public string? UpdateCheckUrl { get; set; }

    private static AppConfig? _instance;
    public static AppConfig Instance => _instance ??= Load();

    private static AppConfig Load()
    {
        using var stream = typeof(AppConfig).Assembly.GetManifestResourceStream("TimeTracker.Config.appsettings.json")
            ?? throw new InvalidOperationException("Embedded resource 'TimeTracker.Config.appsettings.json' not found.");
        using var reader = new StreamReader(stream);
        var config = JsonSerializer.Deserialize<AppConfig>(reader.ReadToEnd(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AppConfig();
        // Allow IT to point a test build at another server without rebuilding.
        var env = Environment.GetEnvironmentVariable("PRS_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(env)) config.ServerBaseUrl = env;
        return config;
    }
}
