using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using TimeTracker.Models;

namespace TimeTracker.UI;

/// <summary>
/// "My Hours": the employee's own view. Website header and colours, a sidebar (Operations + the same
/// live day counter as the website) and three pages: Today, Timesheet, My Account.
/// This window only SHOWS the time; the counting happens in the background whether it is open or not.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppServices _s;
    private readonly DispatcherTimer _clock, _refresh, _toastTimer;
    /// <summary>The person clicked Sign out (the tray handles it, the same as its menu item).</summary>
    public event EventHandler? SignOutRequested;

    public MainWindow(AppServices services)
    {
        InitializeComponent();
        // Project / Task / Subtask: type to search (narrows the list on every key press).
        LiveSearch.AttachByName(PrsProject);
        LiveSearch.AttachByName(PrsTask);
        LiveSearch.AttachByName(PrsSubtask);
        LiveSearch.AttachByName(TaskProject);
        LiveSearch.AttachByName(TaskTask);
        LiveSearch.AttachByName(TaskSubtask);
        // Check the server often only while this window is open (see AppServices.WindowOpen).
        IsVisibleChanged += (_, _) => _s.WindowOpen = IsVisible && WindowState != WindowState.Minimized;
        StateChanged += (_, _) => _s.WindowOpen = IsVisible && WindowState != WindowState.Minimized;
        Closed += (_, _) => _s.WindowOpen = false;
        _s = services;
        FooterText.Text = $"Productivity Reporting System\nCopyright © {DateTime.Now.Year} by Digital Divide Data. All Rights Reserved.";

        _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; // the second flips with the website's
        _clock.Tick += (_, _) => Tick();
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _refresh.Tick += (_, _) => RefreshCurrentPage();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) => { Toast.Visibility = Visibility.Collapsed; _toastTimer.Stop(); };

        _s.Tracker.StateChanged += OnTrackerChanged;
        _s.Tracker.TimelineChanged += OnTimelineChanged;
        _s.StatusChanged += OnStatusChanged;
        Closed += (_, _) =>
        {
            _clock.Stop(); _refresh.Stop();
            _s.Tracker.StateChanged -= OnTrackerChanged;
            _s.Tracker.TimelineChanged -= OnTimelineChanged;
            _s.StatusChanged -= OnStatusChanged;
        };

        StartHaloPulse();
        Loaded += async (_, _) =>
        {
            ApplyResponsiveLayout();
            UpdateHeader();
            Tick();
            RefreshCurrentPage();
            _clock.Start(); _refresh.Start();
            await _s.RefreshStatusAsync();
        };
        SizeChanged += (_, _) => ApplyResponsiveLayout();
    }

    private void OnTrackerChanged(object? sender, TrackerState e) => Dispatcher.BeginInvoke(Tick);
    private void OnTimelineChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => { if (NavToday.IsChecked == true) LoadTodayEvents(); });
    private void OnStatusChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => { UpdateHeader(); Tick(); if (NavAccount.IsChecked == true) LoadAccount(); });

    // ================================================================ paging

    public void ShowPage(string page)
    {
        switch (page)
        {
            case "timesheet": NavTimesheet.IsChecked = true; break;
            case "prs": NavPrs.IsChecked = true; break;
            case "entries": NavEntries.IsChecked = true; break;
            case "reports": NavReports.IsChecked = true; break;
            case "account": NavAccount.IsChecked = true; break;
            default: NavToday.IsChecked = true; break;
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageToday is null) return; // during InitializeComponent
        PageToday.Visibility = NavToday.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageTimesheet.Visibility = NavTimesheet.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageAccount.Visibility = NavAccount.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PagePrs.Visibility = NavPrs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageEntries.Visibility = NavEntries.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageReports.Visibility = NavReports.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavPrs.IsChecked == true) _ = LoadPrsAsync(resetForm: true);
        else RefreshCurrentPage();
    }

    private void RefreshCurrentPage()
    {
        if (!IsLoaded) return;
        if (NavToday.IsChecked == true) LoadToday();
        else if (NavTimesheet.IsChecked == true) LoadTimesheet();
        else if (NavPrs.IsChecked == true) _ = LoadPrsAsync(resetForm: false); // keep what they are typing
        else if (NavEntries.IsChecked == true) _ = LoadEntriesAsync();
        else if (NavReports.IsChecked == true) _ = LoadReportsAsync();
        else LoadAccount();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshBtn.IsEnabled = false; RefreshSpin.Visibility = Visibility.Visible; RefreshIcon.Visibility = Visibility.Collapsed;
        try
        {
            await _s.Sync.SyncNowAsync();
            await _s.RefreshStatusAsync();
            RefreshCurrentPage();
        }
        finally { RefreshBtn.IsEnabled = true; RefreshSpin.Visibility = Visibility.Collapsed; RefreshIcon.Visibility = Visibility.Visible; }
    }

    private void Website_Click(object sender, RoutedEventArgs e) => TrayIcon.OpenWebsite(_s.Config.ServerBaseUrl);

    private void SignOut_Click(object sender, RoutedEventArgs e) => SignOutRequested?.Invoke(this, EventArgs.Empty);

    private bool _breakBusy;

    private async void Break_Click(object sender, RoutedEventArgs e)
    {
        BreakBtn.IsEnabled = false;
        _breakBusy = true;
        BreakBtn.Content = Spinner.Busy(_s.OnBreak ? "Resume" : "Break", size: 12);
        var ok = await _s.ToggleBreakAsync();
        _breakBusy = false;
        if (!ok)
            MessageBox.Show(this, "Can't reach the server. Try again in a moment.", "DDD Time Tracker", MessageBoxButton.OK, MessageBoxImage.Warning);
        BreakBtn.IsEnabled = true;
        Tick();
    }

    // ================================================================ every second: the live counter

    private void Tick()
    {
        var secs = _s.TodaySeconds();
        var target = Math.Max(1, _s.TargetSeconds);
        var pct = Math.Min(100, secs * 100.0 / target);
        CounterClock.Text = Clock(secs);
        CounterBar.Value = pct;
        CounterHint.Text = _s.Tracked ? $"{DayPct(secs)} of 8h day · resets at midnight" : "Admin · counted on the website only";

        var (label, dot, text) = !_s.Tracked
            ? (_s.ServerRunning ? ("Working", "GreenBarBrush", "GreenTextBrush") : ("Not tracked", "OnNavyMutedBrush", "OnNavyMutedBrush"))
            : _s.Tracker.State switch
        {
            TrackerState.Active => ("Working", "GreenBarBrush", "GreenTextBrush"),
            TrackerState.Idle => ("Idle", "WarnDotBrush", "WarnTextBrush"),
            _ => ("Away", "OnNavyMutedBrush", "OnNavyMutedBrush"),
        };
        if (_s.Tracked && _s.OnBreak)
        {
            var gone = _s.BreakSinceUtc is { } since ? (int)Math.Max(0, (DateTime.UtcNow - since).TotalSeconds) : 0;
            (label, dot, text) = ($"On break {Clock(gone)}", "WarnDotBrush", "WarnTextBrush");
        }
        BreakBtn.Visibility = _s.Tracked && _s.Server is not null ? Visibility.Visible : Visibility.Collapsed;
        if (!_breakBusy) BreakBtn.Content = _s.OnBreak ? "Resume" : "Break";
        BreakBtn.Background = BreakBtn.BorderBrush = new SolidColorBrush(_s.OnBreak ? Color.FromRgb(0x05, 0x96, 0x69) : Color.FromRgb(0xD9, 0x77, 0x06));
        CounterState.Text = label;
        CounterState.Foreground = (Brush)FindResource(text);
        CounterDot.Fill = CounterHalo.Fill = (Brush)FindResource(dot);
        CounterHalo.Visibility = (_s.Tracked ? _s.Tracker.State == TrackerState.Active : _s.ServerRunning) ? Visibility.Visible : Visibility.Hidden;

        if (NavToday.IsChecked == true)
        {
            StatToday.Text = Clock(secs);
            NowText.Text = _s.Tracker.State switch { TrackerState.Active => "Working", TrackerState.Idle => "Idle", _ => "Away (locked / screen off)" };
            NowDot.Fill = (Brush)FindResource(_s.Tracker.State switch { TrackerState.Active => "GreenBrush", TrackerState.Idle => "WarnDotBrush", _ => "MutedBrush" });
            NowApp.Text = _s.Tracker.CurrentApp is { Length: > 0 } app ? app : "—";
        }
    }

    private void UpdateHeader()
    {
        var code = _s.EmployeeCode;
        var name = _s.EmployeeName;
        WelcomeText.Text = code.Length > 0 && name.Length > 0 ? $"Welcome, {code} - {name}" : name.Length > 0 ? $"Welcome, {name}" : "Welcome";
        PendingBanner.Visibility = _s.Server?.DeviceStatus == "pending" ? Visibility.Visible : Visibility.Collapsed;
        OfflineBanner.Visibility = _s.Api.HasToken && _s.Server is null && _s.Sync.LastError is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================ today

    private void LoadToday()
    {
        _ = LoadTaskAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var from = new[] { monthStart, weekStart, today.AddDays(-6) }.Min();
        var days = _s.Storage.GetDays(from, today);
        var todayRow = days.FirstOrDefault(d => d.Date == today);

        var hour = DateTime.Now.Hour;
        var first = FirstName(_s.EmployeeName);
        GreetingText.Text = $"{(hour < 12 ? "Good morning" : hour < 17 ? "Good afternoon" : "Good evening")}{(first.Length > 0 ? ", " + first : "")}";
        DateText.Text = DateTime.Now.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture);

        var liveToday = _s.TodaySeconds();
        StatToday.Text = Clock(liveToday);
        StatIdle.Text = Clock(todayRow?.IdleSeconds ?? 0);
        // Week / month from this computer, with today replaced by the live number.
        int Sum(DateOnly start) => days.Where(d => d.Date >= start && d.Date != today).Sum(d => d.ActiveSeconds) + liveToday;
        StatWeek.Text = Clock(Sum(weekStart));
        StatMonth.Text = Clock(Sum(monthStart));

        var events = _s.Storage.GetEvents(today);
        var on = events.FirstOrDefault(e => e.Kind is EventKinds.PowerOn or EventKinds.Started)?.AtUtc ?? todayRow?.FirstUtc;
        TodayOn.Text = on?.ToLocalTime().ToString("HH:mm") ?? "--:--";
        TodayLast.Text = _s.Tracker.State == TrackerState.Active ? DateTime.Now.ToString("HH:mm") : todayRow?.LastUtc.ToLocalTime().ToString("HH:mm") ?? "--:--";

        DrawWeekChart(days, today, liveToday);
        LoadTodayEvents();
        UpdateHeader();
    }

    private void DrawWeekChart(List<DaySummary> days, DateOnly today, int liveToday)
    {
        WeekChart.Children.Clear();
        WeekChart.ColumnDefinitions.Clear();
        WeekChart.RowDefinitions.Clear();
        WeekChart.RowDefinitions.Add(new RowDefinition());
        WeekChart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var byDate = days.ToDictionary(d => d.Date, d => d.ActiveSeconds);
        byDate[today] = liveToday;
        var series = Enumerable.Range(0, 7).Select(i => today.AddDays(i - 6)).ToList();
        var target = _s.TargetSeconds;
        var max = Math.Max(target, series.Max(d => byDate.GetValueOrDefault(d)));
        const double plot = 140;

        var targetLine = new Rectangle
        {
            Height = 1.5, Fill = (Brush)FindResource("AccentBrush"), Opacity = 0.45,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, plot * target / max),
            ToolTip = "8h day",
        };

        for (var i = 0; i < series.Count; i++)
        {
            WeekChart.ColumnDefinitions.Add(new ColumnDefinition());
            var date = series[i];
            var secs = byDate.GetValueOrDefault(date);
            var isToday = date == today;

            var cell = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = plot + 20 };
            var bar = new Border
            {
                Width = 28, CornerRadius = new CornerRadius(6, 6, 3, 3),
                Background = isToday ? (Brush)FindResource("GreenBarBrush") : (Brush)FindResource("BrandBrush"),
                VerticalAlignment = VerticalAlignment.Bottom, Height = 0,
                ToolTip = $"{date:dddd d MMM}: {Clock(secs)}",
            };
            var label = new TextBlock
            {
                Text = secs == 0 ? "" : $"{secs / 3600.0:0.#}h", FontSize = 11,
                Foreground = (Brush)FindResource("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, plot * secs / max + 4),
            };
            cell.Children.Add(bar);
            cell.Children.Add(label);
            Grid.SetColumn(cell, i);
            WeekChart.Children.Add(cell);
            bar.BeginAnimation(HeightProperty, new DoubleAnimation(0, Math.Max(secs > 0 ? 4 : 0, plot * secs / max), TimeSpan.FromMilliseconds(400))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, BeginTime = TimeSpan.FromMilliseconds(i * 35),
            });

            var day = new TextBlock
            {
                Text = isToday ? "Today" : date.ToString("ddd d", CultureInfo.CurrentCulture), FontSize = 12,
                FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(isToday ? "InkBrush" : "MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
            };
            Grid.SetColumn(day, i);
            Grid.SetRow(day, 1);
            WeekChart.Children.Add(day);
        }
        Grid.SetColumnSpan(targetLine, 7);
        WeekChart.Children.Insert(0, targetLine);
    }

    private static readonly Dictionary<string, (string Label, string Glyph, string Tone)> EventLook = new()
    {
        [EventKinds.PowerOn] = ("Turned on", "", "green"),
        [EventKinds.Started] = ("Tracking started", "", "brand"),
        [EventKinds.Unlocked] = ("Unlocked", "", "green"),
        [EventKinds.Back] = ("Back at computer", "", "green"),
        [EventKinds.Wake] = ("Woke up", "", "green"),
        [EventKinds.Idle] = ("Idle", "", "warn"),
        [EventKinds.Locked] = ("Locked", "", "grey"),
        [EventKinds.Sleep] = ("Sleep", "", "grey"),
        [EventKinds.PowerOff] = ("Turned off", "", "red"),
    };

    public sealed record EventChip(string Time, string Label, string Glyph, string? Detail, Brush Background, Brush Foreground);

    private void LoadTodayEvents()
    {
        var chips = _s.Storage.GetEvents(DateOnly.FromDateTime(DateTime.Today)).Select(e =>
        {
            var look = EventLook.TryGetValue(e.Kind, out var l) ? l : (Label: e.Kind, Glyph: "", Tone: "grey");
            var label = e.Kind == EventKinds.Locked && e.Detail == "Screen turned off" ? "Screen off"
                : e.Kind == EventKinds.Unlocked && e.Detail == "Screen turned on" ? "Screen on"
                : e.Kind == EventKinds.PowerOff && e.Detail == "Tracker stopped unexpectedly" ? "Tracker stopped" : look.Label;
            var (bg, fg) = look.Tone switch
            {
                "green" => ("GreenLightBrush", "GreenDarkBrush"),
                "warn" => ("WarnLightBrush", "WarnBrush"),
                "red" => ("DangerLightBrush", "DangerBrush"),
                "brand" => ("BrandTintBrush", "BrandBrush"),
                _ => ("SoftBrush", "Ink2Brush"),
            };
            return new EventChip(e.AtUtc.ToLocalTime().ToString("HH:mm"), label, look.Glyph, e.Detail, (Brush)FindResource(bg), (Brush)FindResource(fg));
        }).ToList();
        TodayEvents.ItemsSource = chips;
        TodayEventsEmpty.Visibility = chips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================ timesheet

    private void TsPeriod_Checked(object sender, RoutedEventArgs e) => RefreshCurrentPage();

    private void LoadTimesheet()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateOnly(today.Year, today.Month, 1);
        var (from, to) = TsLastWeek.IsChecked == true ? (week.AddDays(-7), week.AddDays(-1))
            : TsMonth.IsChecked == true ? (month, today)
            : TsLastMonth.IsChecked == true ? (month.AddMonths(-1), month.AddDays(-1))
            : (week, today);

        var days = _s.Storage.GetDays(from, to);
        var liveToday = _s.TodaySeconds();
        var rows = days.Select(d => new DayRow(d, d.Date == today ? Math.Max(liveToday, d.ActiveSeconds) : d.ActiveSeconds, d.Date == today, this)).ToList();
        DaysGrid.ItemsSource = rows;
        TsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DaysGrid.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var total = rows.Sum(r => r.WorkedSeconds);
        TsTotal.Text = Clock(total);
        TsDays.Text = rows.Count(r => r.WorkedSeconds > 0).ToString(CultureInfo.CurrentCulture);
        TsAvg.Text = Clock(rows.Count == 0 ? 0 : total / Math.Max(1, rows.Count(r => r.WorkedSeconds > 0)));
    }

    /// <summary>One read-only timesheet row, pre-formatted for display.</summary>
    public sealed class DayRow(DaySummary d, int worked, bool isToday, FrameworkElement res)
    {
        public int WorkedSeconds { get; } = worked;
        public string DateText { get; } = d.Date.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture);
        public Visibility TodayVisibility { get; } = isToday ? Visibility.Visible : Visibility.Collapsed;
        public string First { get; } = d.FirstUtc.ToLocalTime().ToString("HH:mm");
        public string Last { get; } = isToday ? "In progress" : d.LastUtc.ToLocalTime().ToString("HH:mm");
        public string Worked { get; } = Clock(worked);
        public string Idle { get; } = Clock(d.IdleSeconds);
        public string Status { get; } = d.Synced ? "Sent to website" : "Waiting to send";
        public Brush StatusBackground { get; } = (Brush)res.FindResource(d.Synced ? "GreenLightBrush" : "WarnLightBrush");
        public Brush StatusForeground { get; } = (Brush)res.FindResource(d.Synced ? "GreenDarkBrush" : "WarnBrush");
    }

    // ================================================================ account

    private void LoadAccount()
    {
        var name = _s.EmployeeName;
        AccountInitials.Text = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        AccountName.Text = name.Length > 0 ? name : "—";
        AccountCode.Text = _s.EmployeeCode.Length > 0 ? $"Employee ID {_s.EmployeeCode}" : "Employee ID —";
        AccountComputer.Text = Environment.MachineName;
        AccountAutostart.Text = Services.SelfInstaller.StartsAtSignIn() ? "Yes" : "No";

        var (status, bg, fg) = _s.Server?.DeviceStatus switch
        {
            "approved" => ("Approved", "GreenLightBrush", "GreenDarkBrush"),
            "pending" => ("Waiting for supervisor", "WarnLightBrush", "WarnBrush"),
            "revoked" => ("Revoked", "DangerLightBrush", "DangerBrush"),
            _ => ("Unknown (offline)", "SoftBrush", "Ink2Brush"),
        };
        AccountStatus.Text = status;
        AccountStatusPill.Background = (Brush)FindResource(bg);
        AccountStatus.Foreground = (Brush)FindResource(fg);
        AccountSynced.Text = _s.Sync.LastSuccessUtc is { } t ? Ago(t) : "Not yet";
        AccountSyncDetail.Text = _s.Sync.LastError is { } err
            ? $"Last attempt failed ({err}). Your time is kept and sent automatically."
            : "Your time is sent automatically every couple of minutes.";
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        await _s.Sync.SyncNowAsync();
        LoadAccount();
        ShowToast(_s.Sync.LastError is null ? "Time sent to the website" : "Couldn't reach the server. Your time is kept and will be sent later.", _s.Sync.LastError is not null);
    }

    // ================================================================ layout + helpers

    /// <summary>Adapts the Today page to the window size (maximized, half-screen, small laptop).</summary>
    private void ApplyResponsiveLayout()
    {
        var contentWidth = ActualWidth - 252;
        var narrow = contentWidth < 820;
        StatsGrid.Columns = contentWidth < 600 ? 1 : narrow ? 2 : 4;
        EnStats.Columns = StatsGrid.Columns; // My Productivity cards reflow the same way
        TaskPickGrid.Columns = contentWidth < 640 ? 1 : 3; // project / task / subtask side by side, or stacked
        TodayRow.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(16);
        TodayRow.ColumnDefinitions[2].Width = narrow ? new GridLength(0) : new GridLength(8, GridUnitType.Star);
        Grid.SetRow(WeekCard, narrow ? 1 : 0);
        Grid.SetColumn(WeekCard, narrow ? 0 : 2);
        WeekCard.Margin = narrow ? new Thickness(0, 16, 0, 0) : new Thickness(0);
    }

    private void StartHaloPulse()
    {
        var pulse = new DoubleAnimation(1, 2.4, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever };
        var fade = new DoubleAnimation(0.5, 0, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever };
        HaloScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        HaloScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        CounterHalo.BeginAnimation(OpacityProperty, fade);
    }

    private void ShowToast(string message, bool error = false)
    {
        ToastText.Text = message;
        ToastIcon.Text = error ? "" : "";
        ToastIcon.Foreground = (Brush)FindResource(error ? "WarnTextBrush" : "GreenBarBrush");
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>Same format as the website's day counter: H:MM:SS.</summary>
    public static string Clock(int seconds)
    {
        seconds = Math.Max(0, seconds);
        return $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}";
    }

    private static string FirstName(string full) => full.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    private static string Ago(DateTime utc)
    {
        var mins = (int)(DateTime.UtcNow - utc).TotalMinutes;
        if (mins < 1) return "Just now";
        if (mins < 60) return $"{mins} min ago";
        if (mins < 24 * 60) return $"{mins / 60} h ago";
        return utc.ToLocalTime().ToString("d MMM, HH:mm");
    }
}
