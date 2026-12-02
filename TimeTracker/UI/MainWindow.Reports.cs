using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Prs.Contracts;

namespace TimeTracker.UI;

/// <summary>
/// My Productivity and My Reports: the website's own pages read as the person signed in here, so the app always
/// shows the same entries and numbers as the website (including today's task In progress).
/// </summary>
public partial class MainWindow
{
    private List<EntryDto> _entries = [];
    private string _enPeriod = "Week", _rpPeriod = "Week";
    private bool _enLoading, _rpLoading;

    private sealed record EntryRow(string Date, string Time, string What, string Work, string Units, string Pct, string Status);
    private sealed record ReportLine(string Label, string Entries, string Work, string Units, string PerHour, string Pct, string Low);

    private static (DateOnly From, DateOnly To) Period(string key)
    {
        var t = DateOnly.FromDateTime(DateTime.Today);
        var ws = t.AddDays(-(((int)t.DayOfWeek + 6) % 7));
        var ms = new DateOnly(t.Year, t.Month, 1);
        return key switch
        {
            "Today" => (t, t),
            "Week" => (ws, t),
            "LastWeek" => (ws.AddDays(-7), ws.AddDays(-1)),
            "Month" => (ms, t),
            _ => (ms.AddMonths(-1), ms.AddDays(-1)),
        };
    }

    private static string Hours(double h) { var m = (int)Math.Round(h * 60); return $"{m / 60}:{m % 60:00}"; }
    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ---------------- My Productivity
    private async Task LoadEntriesAsync()
    {
        if (_enLoading || !IsLoaded) return;
        _enLoading = true; EnLoading.Visibility = Visibility.Visible;
        try
        {
            var (from, to) = Period(_enPeriod);
            var status = (EnStatus.SelectedItem as ComboBoxItem)?.Tag as string;
            var url = $"api/entries?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&pageSize=200&sort=-workDate" + (string.IsNullOrEmpty(status) ? "" : $"&status={status}");
            var data = await _s.Api.ReadAsync<EntryListDto>(url);
            if (data is null) { EnGrid.ItemsSource = null; EnEmpty.Text = "Can't reach the website right now."; EnEmpty.Visibility = Visibility.Visible; return; }
            _entries = data.Page.Items.ToList();
            EnCount.Text = data.Totals.Count.ToString(CultureInfo.InvariantCulture);
            EnHours.Text = Hours(data.Totals.WorkHours);
            EnUnits.Text = Num(data.Totals.Units);
            EnPct.Text = data.Totals.PercentOfTarget is { } p ? $"{p:0.0}%" : "—";
            ShowEntries();
        }
        finally { _enLoading = false; EnLoading.Visibility = Visibility.Collapsed; }
    }

    private void ShowEntries()
    {
        var q = EnSearch.Text.Trim();
        var rows = _entries
            .Where(e => q.Length == 0 || $"{e.ProjectName} {e.TaskName} {e.SubtaskName}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(e => new EntryRow(e.WorkDate.ToString("ddd dd MMM", CultureInfo.InvariantCulture), $"{e.StartTime:HH\\:mm}–{e.EndTime:HH\\:mm}",
                $"{e.ProjectName} · {e.TaskName} · {e.SubtaskName}", Hours(e.WorkMinutes / 60.0), Num(e.UnitsCompleted),
                e.PercentOfTarget is { } p ? $"{p:0.0}%" : "—", e.Status == EntryStatus.InProgress ? "In progress" : e.Status.ToString()))
            .ToList();
        EnGrid.ItemsSource = rows;
        EnEmpty.Text = q.Length > 0 ? "Nothing matches the search." : "No entries in this period.";
        EnEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EnPeriod_Checked(object sender, RoutedEventArgs e)
    {
        _enPeriod = ((FrameworkElement)sender).Name[2..];
        _ = LoadEntriesAsync();
    }
    private void EnStatus_Changed(object sender, SelectionChangedEventArgs e) => _ = LoadEntriesAsync();
    private void EnSearch_Changed(object sender, TextChangedEventArgs e) { if (IsLoaded) ShowEntries(); } // filters as you type

    // ---------------- My Reports
    private async Task LoadReportsAsync()
    {
        if (_rpLoading || !IsLoaded) return;
        _rpLoading = true; RpLoading.Visibility = Visibility.Visible;
        try
        {
            var (from, to) = Period(_rpPeriod);
            var group = (RpGroup.SelectedItem as ComboBoxItem)?.Tag as string ?? "Date";
            RpLabelCol.Header = group.ToUpperInvariant();
            var rows = await _s.Api.ReadAsync<List<ReportRow>>($"api/reports/summary?groupBy={group}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
            if (rows is null) { RpGrid.ItemsSource = null; RpEmpty.Text = "Can't reach the website right now."; RpEmpty.Visibility = Visibility.Visible; return; }
            RpGrid.ItemsSource = rows.Select(r => new ReportLine(r.Label, r.Entries.ToString(CultureInfo.InvariantCulture), Hours(r.WorkHours), Num(r.Units),
                r.UnitsPerHour is { } u ? u.ToString("0.00", CultureInfo.InvariantCulture) : "—",
                r.PercentOfTarget is { } p ? $"{p:0.0}%" : "—", r.LowCount.ToString(CultureInfo.InvariantCulture))).ToList();
            RpEmpty.Text = "Nothing in this period.";
            RpEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _rpLoading = false; RpLoading.Visibility = Visibility.Collapsed; }
    }

    private void RpPeriod_Checked(object sender, RoutedEventArgs e)
    {
        _rpPeriod = ((FrameworkElement)sender).Name[2..];
        _ = LoadReportsAsync();
    }
    private void RpGroup_Changed(object sender, SelectionChangedEventArgs e) => _ = LoadReportsAsync();
}
