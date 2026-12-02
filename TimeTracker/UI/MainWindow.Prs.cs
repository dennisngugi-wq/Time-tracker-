using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Prs.Contracts;

namespace TimeTracker.UI;

/// <summary>
/// "My PRS": the same productivity entries as the website, created here or there. The form starts from the last
/// entry's project/task and the times this computer recorded; the person can change everything before saving.
/// The website's checks apply unchanged (the server does them), and errors show the website's messages.
/// </summary>
public partial class MainWindow
{
    private AgentPrsDto? _prs;
    private bool _prsLoading;

    private sealed record PrsRow(string Time, string What, string Work, string Units, string Status);

    private async Task LoadPrsAsync(bool resetForm)
    {
        if (_prsLoading) return;
        _prsLoading = true;
        // Opening the page or changing the day: spinner, and the form is greyed out until its values arrive
        // (no empty boxes that suddenly fill in). The 30 s background refresh stays quiet.
        var showBusy = resetForm || _prs is null;
        if (showBusy) { PrsLoading.Visibility = Visibility.Visible; PrsFormCard.IsEnabled = false; PrsFormCard.Opacity = 0.55; }
        try
        {
            PrsDate.SelectedDate ??= DateTime.Today;
            var day = DateOnly.FromDateTime(PrsDate.SelectedDate.Value);
            var data = await _s.Api.GetPrsAsync(day);
            if (data is null) { ShowPrsErrors(["Cannot reach the website right now. Your entry can be filled once it is back."]); return; }
            _prs = data;

            var filled = data.Entries.Where(e => e.Status != EntryStatus.Rejected).Sum(e => e.WorkMinutes) * 60;
            PrsRecorded.Text = Hm(data.RecordedSeconds);
            PrsFilled.Text = filled > 0 ? Hm(filled) : "—";
            var diff = filled - data.RecordedSeconds;
            PrsDiff.Text = filled == 0 ? "—" : (diff > 0 ? "+" : diff < 0 ? "−" : "") + Hm(Math.Abs(diff));
            PrsDiff.Foreground = diff > 30 * 60 && filled > 0 ? (System.Windows.Media.Brush)FindResource("AccentBrush") : (System.Windows.Media.Brush)FindResource("InkBrush");

            PrsGrid.ItemsSource = data.Entries.Select(e => new PrsRow(
                $"{e.StartTime:HH\\:mm}–{e.EndTime:HH\\:mm}", $"{e.ProjectName} · {e.TaskName} · {e.SubtaskName}",
                Hm(e.WorkMinutes * 60), e.UnitsCompleted.ToString("0.##", CultureInfo.InvariantCulture),
                e.Status == EntryStatus.InProgress ? "In progress" : e.Status.ToString())).ToList();
            PrsEmpty.Visibility = data.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            PrsFormCard.Visibility = data.CanCreate ? Visibility.Visible : Visibility.Collapsed;
            PrsNoCreate.Visibility = data.CanCreate ? Visibility.Collapsed : Visibility.Visible;
            if (resetForm) FillPrsForm(data);
        }
        finally { _prsLoading = false; PrsLoading.Visibility = Visibility.Collapsed; PrsFormCard.IsEnabled = true; PrsFormCard.Opacity = 1; }
    }

    private void FillPrsForm(AgentPrsDto data)
    {
        PrsErrors.Visibility = Visibility.Collapsed;
        PrsProject.ItemsSource = data.Lookups.Projects;
        var p = data.Lookups.Projects.FirstOrDefault(x => x.Id == data.Defaults.ProjectId);
        PrsProject.SelectedItem = p;
        if (p is not null)
        {
            var t = p.Tasks.FirstOrDefault(x => x.Id == data.Defaults.TaskId);
            PrsTask.SelectedItem = t;
            if (t is not null) PrsSubtask.SelectedItem = t.Subtasks.FirstOrDefault(x => x.Id == data.Defaults.SubtaskId) ?? (t.Subtasks.Count == 1 ? t.Subtasks[0] : null);
        }
        // Times this computer recorded (after any entry already made that day); they confirm or change them.
        var sg = data.Suggestion;
        PrsStart.Text = sg is null ? "" : sg.Start.ToString("HH:mm");
        PrsEnd.Text = sg is null ? "" : sg.End.ToString("HH:mm");
        PrsBreak.Text = sg is null || sg.SuggestedBreakMinutes == 0 ? "" : $"{sg.SuggestedBreakMinutes / 60:00}:{sg.SuggestedBreakMinutes % 60:00}";
        PrsTyping.Text = ""; PrsUnits.Text = "0"; PrsReason.Text = "";
        UpdatePrsCalc();
    }

    private void PrsDate_Changed(object? sender, SelectionChangedEventArgs e) { if (IsLoaded && NavPrs.IsChecked == true) _ = LoadPrsAsync(resetForm: true); }

    private void PrsProject_Changed(object sender, SelectionChangedEventArgs e)
    {
        var p = PrsProject.SelectedItem as LookupProject;
        PrsTask.ItemsSource = p?.Tasks;
        PrsTask.SelectedItem = p?.Tasks.Count == 1 ? p.Tasks[0] : null;
    }

    private void PrsTask_Changed(object sender, SelectionChangedEventArgs e)
    {
        var t = PrsTask.SelectedItem as LookupTask;
        PrsSubtask.ItemsSource = t?.Subtasks;
        PrsSubtask.SelectedItem = t?.Subtasks.Count == 1 ? t.Subtasks[0] : null;
        UpdatePrsCalc();
    }

    private void PrsCalc_Changed(object sender, RoutedEventArgs e) => UpdatePrsCalc();

    /// <summary>Worked time and % of target, like the website shows next to Units Completed.</summary>
    private void UpdatePrsCalc()
    {
        if (PrsCalc is null) return;
        // Unit Type comes from the task, target from the chosen subtask (PMP sets targets per subtask).
        var selTask = PrsTask.SelectedItem as LookupTask; var selSub = PrsSubtask.SelectedItem as LookupSubtask;
        // The system's target wins; with none set, the person may type one (optional).
        var dbTarget = selSub is null ? null : selSub.TargetPerHour ?? selTask?.TargetPerHour;
        PrsUnitType.Text = selTask?.UnitType.ToString() ?? "";
        var canType = selSub is not null && dbTarget is null;
        if (_prsUpdatingTarget) return;
        _prsUpdatingTarget = true;
        try
        {
            if (!canType) PrsTarget.Text = dbTarget?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            else if (PrsTarget.IsReadOnly) PrsTarget.Text = ""; // was showing the system's value: start empty
            PrsTarget.IsReadOnly = !canType; PrsTarget.IsTabStop = canType; PrsTarget.Opacity = canType ? 1 : 0.75;
            PrsTarget.ToolTip = canType ? "No target is set for this subtask. Type one if you know it (optional)." : "Set on the project's subtask";
        }
        finally { _prsUpdatingTarget = false; }
        var target = dbTarget ?? (canType ? OwnTarget() : null);
        var start = Time(PrsStart.Text); var end = SmartEnd(start, Time(PrsEnd.Text));
        if (start is null || end is null) { PrsCalc.Text = ""; return; }
        var dur = (int)(end.Value - start.Value).TotalMinutes; if (dur <= 0) dur += 24 * 60; // night shift
        var work = dur - Minutes(PrsBreak.Text) - Minutes(PrsTyping.Text);
        var units = double.TryParse(PrsUnits.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var u) ? u : 0;
        var pct = target is > 0 && work > 0 ? units / (target.Value * work / 60.0) * 100 : (double?)null;
        // Share of the 8h day with one decimal (47 min = 9.8%); the target % only once units are entered.
        PrsCalc.Text = $"Worked {work / 60}h {work % 60:00}m · {DayPct(work * 60)} of 8h day"
                       + (pct is null || units <= 0 ? "" : $" · {pct.Value:0.0}% of target");
    }

    private bool _prsUpdatingTarget;
    /// <summary>The target the person typed (only offered when the subtask has none), or null.</summary>
    private double? OwnTarget() => !PrsTarget.IsReadOnly && double.TryParse(PrsTarget.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    private async void PrsSave_Click(object sender, RoutedEventArgs e)
    {
        var errors = new List<string>();
        var p = PrsProject.SelectedItem as LookupProject; var t = PrsTask.SelectedItem as LookupTask; var st = PrsSubtask.SelectedItem as LookupSubtask;
        if (p is null) errors.Add("Project Name cannot be blank.");
        if (t is null) errors.Add("Task Name cannot be blank.");
        if (st is null) errors.Add("Subtask Name cannot be blank.");
        var start = Time(PrsStart.Text); var end = SmartEnd(start, Time(PrsEnd.Text));
        if (start is null) errors.Add("Start Time cannot be blank (HH:MM).");
        if (end is null) errors.Add("End Time cannot be blank (HH:MM).");
        if (!double.TryParse(PrsUnits.Text.Trim().Length == 0 ? "0" : PrsUnits.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var units)) errors.Add("Units Completed must be a number.");
        if (errors.Count > 0) { ShowPrsErrors(errors); return; }

        PrsSave.IsEnabled = false; PrsSave.Content = Spinner.Busy("Saving…");
        try
        {
            var day = DateOnly.FromDateTime(PrsDate.SelectedDate ?? DateTime.Today);
            var (ok, errs) = await _s.Api.CreatePrsAsync(new EntryUpsert([0], p!.Id, t!.Id, st!.Id, day, start!.Value, end!.Value,
                Minutes(PrsBreak.Text), Minutes(PrsTyping.Text), units, PrsReason.Text.Trim().Length == 0 ? null : PrsReason.Text.Trim(), OwnTarget()));
            if (ok is null) { ShowPrsErrors(errs); return; }
            var pending = ok.Saved.Any(x => x.Status == EntryStatus.Pending);
            ShowToast(pending ? "PRS saved · waiting for supervisor approval" : "PRS saved");
            await LoadPrsAsync(resetForm: true); // next entry starts after this one
            // Saved, with something to check (e.g. more time than the computer recorded): keep it on screen.
            if (ok.Warnings.Count > 0)
            {
                PrsErrorsText.Text = "Saved. Please note:\n• " + string.Join("\n• ", ok.Warnings);
                PrsErrors.Visibility = Visibility.Visible;
            }
        }
        finally { PrsSave.IsEnabled = true; PrsSave.Content = "Save"; }
    }

    private void ShowPrsErrors(IEnumerable<string> errors)
    {
        PrsErrorsText.Text = "Please fix the following:\n• " + string.Join("\n• ", errors);
        PrsErrors.Visibility = Visibility.Visible;
    }

    /// <summary>People write 12-hour times: start 8:00, end 5:00 means 17:00 (not a night shift), like the website.</summary>
    private static TimeOnly? SmartEnd(TimeOnly? start, TimeOnly? end) =>
        start is { } s && end is { } e && e <= s && e.Hour < 12 && e.AddHours(12) > s ? e.AddHours(12) : end;

    /// <summary>"8", "8:30", "0830", "17:05" -> time.</summary>
    private static TimeOnly? Time(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        if (s.Length is 3 or 4 && s.All(char.IsDigit)) s = s[..^2] + ":" + s[^2..];
        if (!s.Contains(':') && int.TryParse(s, out var h) && h is >= 0 and < 24) return new TimeOnly(h, 0);
        return TimeOnly.TryParseExact(s, ["H:mm", "HH:mm", "H:m"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    }

    /// <summary>"1:30" -> 90, "45" -> 45, "" -> 0.</summary>
    private static int Minutes(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return 0;
        if (s.Contains(':')) { var p = s.Split(':'); return (int.TryParse(p[0], out var h) ? h : 0) * 60 + (int.TryParse(p[1], out var m) ? m : 0); }
        return int.TryParse(s, out var n) ? n : 0;
    }

    /// <summary>Share of the 8h day, one decimal: 47 min = 9.8% (never rounded down to 0%).</summary>
    internal static string DayPct(int seconds)
    {
        var p = seconds * 100.0 / Prs.Contracts.DayClock.StandardDaySeconds;
        return (p >= 100 ? Math.Round(p).ToString(CultureInfo.InvariantCulture) : p.ToString("0.0", CultureInfo.InvariantCulture)) + "%";
    }

    private static string Hm(int seconds) => $"{seconds / 3600}:{seconds % 3600 / 60:00}";
}
