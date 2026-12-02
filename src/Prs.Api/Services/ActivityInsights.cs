namespace Prs.Api.Services;

/// <summary>
/// Turns what the agent saw (app in front + window title) into something a supervisor can read:
/// which website a browser was on (YouTube, Spotify...) and a category (Work, Video, Music, Social...).
/// Only window titles are used; the agent never reads page contents or keystrokes.
/// </summary>
public static class ActivityInsights
{
    public const string Work = "Work", Browsing = "Browsing", Video = "Video", Music = "Music", Social = "Social", Chat = "Chat",
        Games = "Games", Shopping = "Shopping", News = "News", Betting = "Betting", Other = "Other";

    /// <summary>Categories a supervisor usually wants to see first.</summary>
    public static readonly HashSet<string> NonWork = [Video, Music, Social, Games, Shopping, Betting];

    private static readonly string[] Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "chromium", "iexplore", "safari", "google-chrome", "firefox-esr", "microsoft-edge"];

    // keyword in the window title -> (site, category). First match wins, so specific ones come first.
    private static readonly (string Key, string Site, string Cat)[] Sites =
    [
        ("youtube", "YouTube", Video), ("netflix", "Netflix", Video), ("prime video", "Prime Video", Video), ("showmax", "Showmax", Video),
        ("twitch", "Twitch", Video), ("disney+", "Disney+", Video), ("vimeo", "Vimeo", Video), ("dailymotion", "Dailymotion", Video),
        ("spotify", "Spotify", Music), ("boomplay", "Boomplay", Music), ("audiomack", "Audiomack", Music), ("soundcloud", "SoundCloud", Music),
        ("apple music", "Apple Music", Music), ("deezer", "Deezer", Music), ("mdundo", "Mdundo", Music),
        ("tiktok", "TikTok", Social), ("facebook", "Facebook", Social), ("instagram", "Instagram", Social), ("twitter", "X (Twitter)", Social),
        (" / x", "X (Twitter)", Social), ("linkedin", "LinkedIn", Social), ("reddit", "Reddit", Social), ("snapchat", "Snapchat", Social),
        ("pinterest", "Pinterest", Social),
        ("whatsapp", "WhatsApp", Chat), ("telegram", "Telegram", Chat), ("messenger", "Messenger", Chat), ("slack", "Slack", Chat),
        ("microsoft teams", "Microsoft Teams", Chat), ("zoom", "Zoom", Chat), ("google meet", "Google Meet", Chat), ("meet -", "Google Meet", Chat),
        ("sportpesa", "SportPesa", Betting), ("betika", "Betika", Betting), ("odibets", "OdiBets", Betting), ("bet365", "Bet365", Betting),
        ("1xbet", "1xBet", Betting), ("betway", "Betway", Betting), ("mozzart", "Mozzart", Betting), ("22bet", "22Bet", Betting),
        ("poki", "Poki", Games), ("chess.com", "Chess.com", Games), ("lichess", "Lichess", Games), ("miniclip", "Miniclip", Games), ("roblox", "Roblox", Games),
        ("amazon", "Amazon", Shopping), ("jumia", "Jumia", Shopping), ("aliexpress", "AliExpress", Shopping), ("ebay", "eBay", Shopping),
        ("kilimall", "Kilimall", Shopping), ("temu", "Temu", Shopping), ("shein", "Shein", Shopping),
        ("bbc", "BBC", News), ("cnn", "CNN", News), ("al jazeera", "Al Jazeera", News), ("nation.africa", "Nation", News), ("standard media", "The Standard", News),
        ("tuko", "Tuko", News), ("kenyans.co.ke", "Kenyans.co.ke", News),
        ("gmail", "Gmail", Work), ("outlook", "Outlook", Work), ("google docs", "Google Docs", Work), ("google sheets", "Google Sheets", Work),
        ("google drive", "Google Drive", Work), ("google slides", "Google Slides", Work), ("sharepoint", "SharePoint", Work), ("onedrive", "OneDrive", Work),
        ("jira", "Jira", Work), ("confluence", "Confluence", Work), ("productivity report", "PRS", Work),
        ("chatgpt", "ChatGPT", Work), ("claude", "Claude", Work), ("github", "GitHub", Work), ("stack overflow", "Stack Overflow", Work),
    ];

    // desktop apps by process name
    private static readonly (string Key, string Cat)[] Apps =
    [
        ("spotify", Music), ("vlc", Video), ("netflix", Video), ("steam", Games), ("epicgames", Games), ("minecraft", Games), ("solitaire", Games),
        ("whatsapp", Chat), ("telegram", Chat), ("slack", Chat), ("teams", Chat), ("zoom", Chat), ("discord", Social), ("skype", Chat),
        ("excel", Work), ("winword", Work), ("powerpnt", Work), ("outlook", Work), ("onenote", Work), ("acrobat", Work), ("acrord32", Work),
        ("code", Work), ("ptyxis", Work), ("devenv", Work), ("rider", Work), ("notepad", Work), ("explorer", Work), ("nautilus", Work), ("libreoffice", Work),
        ("soffice", Work), ("terminal", Work), ("cmd", Work), ("powershell", Work), ("gnome-terminal", Work), ("timetracker", Work),
    ];

    public static bool IsBrowser(string? process) =>
        process is not null && Browsers.Any(b => process.Equals(b, StringComparison.OrdinalIgnoreCase) || process.StartsWith(b + ".", StringComparison.OrdinalIgnoreCase));

    /// <summary>Website for a browser window, from its title; null for other apps.</summary>
    public static (string Site, string Category)? SiteOf(string? process, string? title)
    {
        if (!IsBrowser(process)) return null;
        var t = StripBrowserName(title ?? "");
        if (t.Length == 0) return ("(browser)", Browsing);
        var low = t.ToLowerInvariant();
        foreach (var (key, site, cat) in Sites)
            if (low.Contains(key)) return (site, cat);
        // Unknown page: most sites put their name last ("Article - Site").
        var parts = t.Split([" - ", " | ", " — ", " · "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var name = parts.Length > 1 ? parts[^1] : parts.FirstOrDefault() ?? t;
        return (name.Length > 40 ? name[..40] : name, Browsing);
    }

    public static string CategoryOfApp(string? process)
    {
        if (string.IsNullOrEmpty(process)) return Other;
        if (IsBrowser(process)) return Browsing;
        var p = process.ToLowerInvariant();
        foreach (var (key, cat) in Apps) if (p.Contains(key)) return cat;
        return Other;
    }

    /// <summary>Category of one active period: the website's category for browsers, else the app's.</summary>
    public static string CategoryOf(string? process, string? title) => SiteOf(process, title)?.Category ?? CategoryOfApp(process);

    private static string StripBrowserName(string title)
    {
        var t = title.Replace("​", "").Trim(); // Edge writes "Microsoft​ Edge"
        string[] suffixes = ["Google Chrome", "Mozilla Firefox", "Microsoft Edge", "Brave", "Opera", "Vivaldi", "Chromium", "Firefox"];
        foreach (var s in suffixes)
        {
            foreach (var sep in new[] { " - ", " — ", " – " })
                if (t.EndsWith(sep + s, StringComparison.OrdinalIgnoreCase)) return t[..^(sep.Length + s.Length)].Trim();
            if (t.Equals(s, StringComparison.OrdinalIgnoreCase)) return "";
        }
        return t;
    }
}
