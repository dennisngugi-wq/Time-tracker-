using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Prs.Contracts;

namespace TimeTracker.UI;

/// <summary>
/// "Break 45 min, 12:30 - 13:15": Record break (not counted) or I was working (counted), with a reason (Lunch...).
/// The same question as the website's; answering in either place closes it in both. No answer in time = recorded
/// as a break by the server. Closing the window = Record break.
/// </summary>
public sealed class BreakWindow : Window
{
    private readonly AppServices _s;
    private readonly BreakDto _q;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock _countdown;
    private string _reason;
    private Button _record = null!, _worked = null!;
    private bool _answered;

    public BreakWindow(AppServices s, BreaksMeDto data, BreakDto q)
    {
        _s = s; _q = q;
        _reason = q.Reason ?? "Lunch";
        Title = "DDD Time Tracker";
        Width = 380; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true; ShowInTaskbar = true; Background = Brushes.White;

        var mins = (int)Math.Round(q.Seconds / 60.0);
        var length = mins >= 60 ? $"{mins / 60}h {mins % 60}m" : $"{mins} min";
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = $"Break {length}", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Res("InkBrush") });
        root.Children.Add(new TextBlock
        {
            Text = $"{q.StartUtc.ToLocalTime():HH:mm} – {(q.EndUtc ?? DateTime.UtcNow).ToLocalTime():HH:mm}",
            Foreground = Res("MutedBrush"), Margin = new Thickness(0, 2, 0, 14),
        });

        var chips = new WrapPanel();
        foreach (var r in data.Reasons)
        {
            var c = new RadioButton { Content = r, GroupName = "reason", IsChecked = r == _reason, Margin = new Thickness(0, 0, 6, 6) };
            if (TryFindResource("Chip") is Style st) c.Style = st;
            c.Checked += (_, _) => _reason = r;
            chips.Children.Add(c);
        }
        root.Children.Add(chips);

        var buttons = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var rec = new Button { Content = "Record break", IsDefault = true };
        if (TryFindResource("PrimaryButton") is Style ps) rec.Style = ps;
        rec.Click += async (_, _) => await AnswerAsync(true);
        _record = rec;
        var worked = new Button { Content = "I was working" };
        if (TryFindResource("SecondaryButton") is Style ss) worked.Style = ss;
        worked.Click += async (_, _) => await AnswerAsync(false);
        _worked = worked;
        Grid.SetColumn(worked, 2);
        buttons.Children.Add(rec); buttons.Children.Add(worked);
        root.Children.Add(buttons);

        _countdown = new TextBlock { Foreground = Res("MutedBrush"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(_countdown);
        Content = root;

        _timer.Tick += (_, _) => UpdateCountdown();
        _timer.Start();
        UpdateCountdown();
        Closing += async (_, _) => { _timer.Stop(); if (!_answered) { _answered = true; await AnswerAsync(true, close: false); } };
    }

    public int BreakId => _q.Id;

    private Brush Res(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    private void UpdateCountdown()
    {
        if (_q.AutoAtUtc is not { } at) { _countdown.Text = ""; return; }
        var left = (int)(at - DateTime.UtcNow).TotalSeconds;
        if (left <= 0) { _answered = true; Close(); _ = _s.RefreshStatusAsync(); return; } // the server records it as a break
        _countdown.Text = $"Recorded as a break in {left / 60}:{left % 60:00}";
    }

    private async Task AnswerAsync(bool isBreak, bool close = true)
    {
        _answered = true;
        IsEnabled = false;
        var b = isBreak ? _record : _worked;
        b.Content = Spinner.Busy(isBreak ? "Record break" : "I was working", isBreak ? Brushes.White : Res("InkBrush"));
        await _s.Api.DecideBreakAsync(_q.Id, new BreakDecision(isBreak, isBreak ? _reason : null));
        if (close) Close();
        await _s.RefreshStatusAsync();
    }
}
