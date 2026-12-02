using System.Diagnostics;
using System.Windows;
using TimeTracker.Models;
using TimeTracker.UI;
using Forms = System.Windows.Forms;

namespace TimeTracker;

/// <summary>
/// The always-there surface: a tray icon whose tooltip shows status and today's time.
/// Double-click opens My Hours. There is deliberately no "Exit": tracking runs for as long as
/// Windows does, and closing or minimizing the window never stops it.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly AppServices _s;
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.Timer _tooltipTimer;
    private readonly System.Drawing.Icon _activeIcon, _pausedIcon;
    private readonly Forms.ToolStripMenuItem _signIn, _signOut;
    private MainWindow? _window;
    private LoginWindow? _login;
    private BreakWindow? _break;
    private bool _toldAboutBackground;

    public TrayIcon(AppServices services)
    {
        _s = services;
        _activeIcon = LoadIcon("icon_active.ico");
        _pausedIcon = LoadIcon("icon_paused.ico");

        var font = new System.Drawing.Font("Segoe UI", 9.5f);
        var menu = new Forms.ContextMenuStrip { Font = font };
        var open = new Forms.ToolStripMenuItem("Open My Hours") { Font = new System.Drawing.Font(font, System.Drawing.FontStyle.Bold) };
        open.Click += (_, _) => ShowWindow("today");
        var prs = new Forms.ToolStripMenuItem("Fill my PRS");
        prs.Click += (_, _) => ShowWindow("prs");
        _signIn = new Forms.ToolStripMenuItem("Sign in...");
        _signIn.Click += (_, _) => ShowSignIn();
        var site = new Forms.ToolStripMenuItem("Open the PRS website");
        site.Click += (_, _) => OpenWebsite(_s.Config.ServerBaseUrl);
        var sync = new Forms.ToolStripMenuItem("Send hours now");
        sync.Click += async (_, _) => await _s.Sync.SyncNowAsync();
        _signOut = new Forms.ToolStripMenuItem("Sign out...");
        _signOut.Click += async (_, _) => await SignOutAsync();
        menu.Items.AddRange(new Forms.ToolStripItem[] { open, prs, _signIn, site, new Forms.ToolStripSeparator(), sync, _signOut });

        _icon = new Forms.NotifyIcon { Icon = _activeIcon, Visible = true, ContextMenuStrip = menu, Text = "DDD Time Tracker" };
        _icon.DoubleClick += (_, _) => { if (_s.Api.HasToken) ShowWindow("today"); else ShowSignIn(); };
        _icon.BalloonTipClicked += (_, _) => ShowWindow("today");

        _s.Tracker.StateChanged += (_, _) => UpdateTray();
        _s.StatusChanged += (_, _) => UpdateTray();
        _s.BreakQuestion += (_, _) => System.Windows.Application.Current.Dispatcher.BeginInvoke(async () => await AskBreakAsync());
        _s.SignInRequired += (_, _) =>
        {
            _toldAboutBackground = true;
            _window?.Close();
            UpdateTray();
            ShowSignIn();
        };
        _tooltipTimer = new Forms.Timer { Interval = 30_000 };
        _tooltipTimer.Tick += (_, _) => UpdateTray();
        _tooltipTimer.Start();
        UpdateTray();
    }

    public void ShowWindow(string page)
    {
        if (!_s.Api.HasToken) { ShowSignIn(); return; }
        if (_window is null)
        {
            _window = new MainWindow(_s);
            _window.SignOutRequested += async (_, _) => await SignOutAsync();
            _window.Closed += (_, _) =>
            {
                _window = null;
                if (_toldAboutBackground) return;
                _toldAboutBackground = true;
                _icon.ShowBalloonTip(6000, "Still counting your time",
                    "Time Tracker keeps working in the background. Double-click this icon to open it again.", Forms.ToolTipIcon.Info);
            };
        }
        _window.ShowPage(page);
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>They are back: "you were on a break for 45 min, record it?" (once at a time).</summary>
    private async Task AskBreakAsync()
    {
        if (_break is not null) return;
        var data = await _s.Api.BreaksAsync();
        if (_break is not null || data?.Pending is not { Count: > 0 } || data.Pending[0].EndUtc is null) return;
        _break = new BreakWindow(_s, data, data.Pending[0]);
        _break.Closed += (_, _) => _break = null;
        _break.Show();
        _break.Activate();
    }

    public void ShowSignIn()
    {
        if (_s.Api.HasToken) { ShowWindow("today"); return; }
        if (_login is not null) { _login.Activate(); return; }
        _login = new LoginWindow(_s.Api);
        var ok = _login.ShowDialog() == true;
        var login = _login;
        _login = null;
        if (!ok) { UpdateTray(); return; }
        _s.SaveEmployee(login.EmployeeCode ?? "", login.EmployeeName ?? "", login.Tracked);
        UpdateTray();
        _ = _s.Sync.SyncNowAsync();
        ShowWindow("today");
    }

    /// <summary>Sign out so someone else can use this computer: upload this person's time, then show the sign-in window.</summary>
    public async Task SignOutAsync()
    {
        if (!_s.Api.HasToken) { ShowSignIn(); return; }
        var name = _s.EmployeeName.Length > 0 ? _s.EmployeeName : "this person";
        var owner = _window is { IsVisible: true } ? _window : null;
        var ask = owner is null
            ? MessageBox.Show($"Sign out {name}?\n\nTheir time is sent to the website first.", "DDD Time Tracker", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel)
            : MessageBox.Show(owner, $"Sign out {name}?\n\nTheir time is sent to the website first.", "DDD Time Tracker", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (ask != MessageBoxResult.OK) return;

        var problem = await _s.SignOutAsync();
        if (problem is not null)
        {
            MessageBox.Show(problem, "DDD Time Tracker", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _toldAboutBackground = true; // closing the window here is part of signing out, not "still counting"
        _window?.Close();
        UpdateTray();
        ShowSignIn();
    }

    private void UpdateTray()
    {
        _signIn.Visible = !_s.Api.HasToken;
        _signOut.Visible = _s.Api.HasToken;
        var t = TimeSpan.FromSeconds(_s.TodaySeconds());
        var state = !_s.Api.HasToken ? "Not signed in" : !_s.Tracked ? "Admin - time not tracked"
            : _s.OnBreak ? "On break"
            : _s.Tracker.State switch { TrackerState.Active => "Working", TrackerState.Idle => "Idle", _ => "Away (locked / screen off)" };
        _icon.Icon = _s.Tracker.State == TrackerState.Active ? _activeIcon : _pausedIcon;
        var text = $"DDD Time Tracker - {state}\nToday {(int)t.TotalHours}:{t.Minutes:00} of 8h";
        _icon.Text = text.Length > 127 ? text[..127] : text; // Windows caps NotifyIcon.Text at 127 characters
    }

    public static void OpenWebsite(string url)
    {
        try { Process.Start(new ProcessStartInfo(url.TrimEnd('/') + "/") { UseShellExecute = true }); } catch { }
    }

    private static System.Drawing.Icon LoadIcon(string file)
    {
        using var s = typeof(TrayIcon).Assembly.GetManifestResourceStream($"TimeTracker.Resources.{file}");
        return s is not null ? new System.Drawing.Icon(s) : System.Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _tooltipTimer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _window?.Close();
    }
}
