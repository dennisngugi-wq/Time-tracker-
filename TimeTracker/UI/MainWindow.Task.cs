using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Prs.Contracts;

namespace TimeTracker.UI;

/// <summary>
/// Current task card (Today page): what I'm working on now. It starts with yesterday's choice; Switch saves the part
/// before and starts the new one; End day saves it now. If neither is pressed, the server saves it when the computer
/// is switched off - nothing is lost by forgetting.
/// </summary>
public partial class MainWindow
{
    private CurrentTaskDto? _task;
    private LookupsDto? _taskLookups;
    private DateTime _taskLookupsAt;
    private bool _taskFilling, _taskBusy;
    /// <summary>null = just showing the task; "edit" / "change" / "end" / "start" = that form is open.</summary>
    private string? _taskMode;

    private async Task LoadTaskAsync()
    {
        if (!_s.Tracked || !_s.Api.HasToken) { TaskCard.Visibility = Visibility.Collapsed; return; }
        if (_taskBusy) return;
        if (_taskLookups is null || DateTime.UtcNow - _taskLookupsAt > TimeSpan.FromMinutes(10))
        {
            if (await _s.Api.GetPrsAsync(DateOnly.FromDateTime(DateTime.Today)) is { } prs) { _taskLookups = prs.Lookups; _taskLookupsAt = DateTime.UtcNow; }
        }
        var cur = await _s.Api.TaskAsync();
        if (cur is null || _taskLookups is null) return; // offline: keep what is shown
        var changed = _task?.Open?.Id != cur.Open?.Id || _task?.Open?.SubtaskId != cur.Open?.SubtaskId;
        _task = cur;
        TaskCard.Visibility = Visibility.Visible;
        // Don't change the boxes while someone is choosing in them.
        var choosing = TaskProject.IsKeyboardFocusWithin || TaskTask.IsKeyboardFocusWithin || TaskSubtask.IsKeyboardFocusWithin
                       || TaskProject.IsDropDownOpen || TaskTask.IsDropDownOpen || TaskSubtask.IsDropDownOpen;
        if (_taskMode is null && (changed || TaskProject.ItemsSource is null || (!choosing && !SelectionDiffers()))) FillTaskForm();
        UpdateTaskTexts();
    }

    private void FillTaskForm()
    {
        if (_taskLookups is null) return;
        _taskFilling = true;
        TaskProject.ItemsSource = _taskLookups.Projects;
        var open = _task?.Open;
        var p = _taskLookups.Projects.FirstOrDefault(x => x.Id == open?.ProjectId);
        TaskProject.SelectedItem = p;
        TaskTask.ItemsSource = p?.Tasks;
        var t = p?.Tasks.FirstOrDefault(x => x.Id == open?.TaskId);
        TaskTask.SelectedItem = t;
        TaskSubtask.ItemsSource = t?.Subtasks;
        TaskSubtask.SelectedItem = t?.Subtasks.FirstOrDefault(x => x.Id == open?.SubtaskId);
        TaskStart.Text = open is null ? "" : open.StartUtc.ToLocalTime().ToString("HH:mm");
        _taskFilling = false;
    }

    private bool SelectionDiffers() =>
        TaskSubtask.SelectedItem is LookupSubtask s && s.Id != _task?.Open?.SubtaskId;

    private void UpdateTaskTexts()
    {
        var open = _task?.Open;
        TaskSince.Text = open is null ? "Not started" : $"since {open.StartUtc.ToLocalTime():HH:mm} · {Hm(open.WorkedSeconds)} on it";
        TaskNow.Text = open is null ? "Choose what you are working on and press Start."
            : $"Now: {open.ProjectName} · {open.TaskName} · {open.SubtaskName ?? "choose a subtask"}";
        // No task running: the form is the way to start one.
        var mode = open is null ? "start" : _taskMode;
        TaskActions.Visibility = open is not null && mode is null ? Visibility.Visible : Visibility.Collapsed;
        TaskForm.Visibility = mode is null ? Visibility.Collapsed : Visibility.Visible;
        TaskFormTitle.Text = mode switch
        {
            "edit" => "Edit this task (fix a wrong choice - nothing is split)",
            "change" => $"Change task: the part since {open?.StartUtc.ToLocalTime():HH:mm} is saved to your PRS",
            "end" => "End day: save today's task to your PRS",
            _ => "Start a task",
        };
        TaskPickGrid.Visibility = mode is "edit" or "change" or "start" ? Visibility.Visible : Visibility.Collapsed;
        TaskStartBox.Visibility = mode == "edit" ? Visibility.Visible : Visibility.Collapsed;
        TaskUnitsBox.Visibility = TaskReasonBox.Visibility = mode is "change" or "end" ? Visibility.Visible : Visibility.Collapsed;
        TaskFixBtn.Visibility = mode == "edit" ? Visibility.Visible : Visibility.Collapsed;
        TaskSwitchBtn.Visibility = mode is "change" or "start" ? Visibility.Visible : Visibility.Collapsed;
        TaskEndBtn.Visibility = mode == "end" ? Visibility.Visible : Visibility.Collapsed;
        TaskCancelBtn.Visibility = open is not null ? Visibility.Visible : Visibility.Collapsed;
        if (!_taskBusy)
        {
            TaskSwitchBtn.Content = mode == "start" ? "Start" : "Change task";
            TaskFixBtn.IsEnabled = TaskSubtask.SelectedItem is not null && SelectionDiffers();
            TaskSwitchBtn.IsEnabled = TaskSubtask.SelectedItem is not null && (mode == "start" || SelectionDiffers());
        }
        TaskParts.ItemsSource = (_task?.Today ?? []).Where(x => x.Status != "open").Select(x =>
            $"{x.StartUtc.ToLocalTime():HH:mm}–{x.EndUtc?.ToLocalTime():HH:mm}   {x.ProjectName ?? "—"} · {x.SubtaskName ?? "—"}   " + x.Status switch
            {
                "saved" => x.EndedBy == "shutdown" ? "Saved at switch-off" : "Saved",
                "needs_task" => "Choose a task in My PRS",
                _ => "Not saved: " + x.Note,
            }).ToList();
    }

    private void TaskMode_Click(object sender, RoutedEventArgs e)
    {
        _taskMode = (string)((FrameworkElement)sender).Tag;
        TaskErrors.Visibility = Visibility.Collapsed;
        FillTaskForm(); // start from the running task's choice
        UpdateTaskTexts();
    }

    private void TaskCancel_Click(object sender, RoutedEventArgs e)
    {
        _taskMode = null;
        TaskErrors.Visibility = Visibility.Collapsed;
        TaskUnits.Text = ""; TaskReason.Text = "";
        FillTaskForm();
        UpdateTaskTexts();
    }

    private void TaskProject_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_taskFilling) return;
        var p = TaskProject.SelectedItem as LookupProject;
        TaskTask.ItemsSource = p?.Tasks;
        TaskTask.SelectedItem = p?.Tasks.Count == 1 ? p.Tasks[0] : null;
        UpdateTaskTexts();
    }

    private void TaskTask_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_taskFilling) return;
        var t = TaskTask.SelectedItem as LookupTask;
        TaskSubtask.ItemsSource = t?.Subtasks;
        TaskSubtask.SelectedItem = t?.Subtasks.Count == 1 ? t.Subtasks[0] : null;
        UpdateTaskTexts();
    }

    private void TaskSubtask_Changed(object sender, SelectionChangedEventArgs e) { if (!_taskFilling) UpdateTaskTexts(); }


    private async void TaskFix_Click(object sender, RoutedEventArgs e)
    {
        if (_task?.Open is not { } open) return;
        if (TaskProject.SelectedItem is not LookupProject p || TaskTask.SelectedItem is not LookupTask t || TaskSubtask.SelectedItem is not LookupSubtask st)
        { ShowTaskErrors(["Choose the project, task and subtask."]); return; }
        // The start time is read-only (from the computer's records): only the choice is corrected.
        await RunTaskAsync(TaskFixBtn, "Saving…", () => _s.Api.EditTaskAsync(open.Id, new TaskEditRequest(p.Id, t.Id, st.Id, null)));
    }

    private (double? Units, string? Reason, string? Error) TaskInputs()
    {
        var text = TaskUnits.Text.Trim();
        double? units = null;
        if (text.Length > 0)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var u) || u < 0) return (null, null, "Units must be a number.");
            units = u;
        }
        return (units, TaskReason.Text.Trim().Length == 0 ? null : TaskReason.Text.Trim(), null);
    }

    private async void TaskSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (TaskProject.SelectedItem is not LookupProject p || TaskTask.SelectedItem is not LookupTask t || TaskSubtask.SelectedItem is not LookupSubtask st)
        { ShowTaskErrors(["Choose the project, task and subtask."]); return; }
        var (units, reason, err) = TaskInputs();
        if (err is not null) { ShowTaskErrors([err]); return; }
        await RunTaskAsync(TaskSwitchBtn, _task?.Open is null ? "Starting…" : "Switching…",
            () => _s.Api.StartTaskAsync(new TaskStartRequest(p.Id, t.Id, st.Id), units, reason));
    }

    private async void TaskEnd_Click(object sender, RoutedEventArgs e)
    {
        var (units, reason, err) = TaskInputs();
        if (err is not null) { ShowTaskErrors([err]); return; }
        await RunTaskAsync(TaskEndBtn, "Saving…", () => _s.Api.EndTaskAsync(new TaskEndRequest(units, reason)));
    }

    private async Task RunTaskAsync(Button button, string busyText, Func<Task<TaskEndResult?>> call)
    {
        var label = button.Content;
        _taskBusy = true;
        button.IsEnabled = false; button.Content = Spinner.Busy(busyText, button == TaskEndBtn ? null : (System.Windows.Media.Brush)FindResource("InkBrush"));
        TaskSpin.Visibility = Visibility.Visible;
        try
        {
            var res = await call();
            if (res is null) { ShowTaskErrors(["Can't reach the server. Try again in a moment."]); return; }
            if (res.Errors.Count > 0) { ShowTaskErrors(res.Errors); return; }
            TaskErrors.Visibility = Visibility.Collapsed;
            TaskUnits.Text = ""; TaskReason.Text = "";
            _taskMode = null; // back to showing the task
            _task = res.Current;
            FillTaskForm();
            UpdateTaskTexts();
            ShowToast(button == TaskEndBtn ? "Saved to your PRS" : button == TaskFixBtn ? "Task corrected" : label as string == "Start" ? "Task started" : "Task changed");
        }
        finally
        {
            _taskBusy = false;
            button.IsEnabled = true; button.Content = label;
            TaskSpin.Visibility = Visibility.Collapsed;
            UpdateTaskTexts();
        }
    }

    private void ShowTaskErrors(IEnumerable<string> errors)
    {
        TaskErrorsText.Text = string.Join("\n", errors);
        TaskErrors.Visibility = Visibility.Visible;
    }
}
