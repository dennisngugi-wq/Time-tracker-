using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace TimeTracker.UI;

/// <summary>
/// Makes a ComboBox searchable as you type: the list narrows to items containing the typed text (anywhere in the
/// name, any case) on every key press. Enter or Tab picks the first match; leaving the box without picking puts
/// back the current choice.
/// </summary>
public static class LiveSearch
{
    public static void Attach(ComboBox box, Func<object, string> textOf)
    {
        box.IsEditable = true;
        box.IsTextSearchEnabled = false;
        box.StaysOpenOnEdit = true;
        var applying = false;

        ICollectionView? View() => box.ItemsSource is null ? null : CollectionViewSource.GetDefaultView(box.ItemsSource);
        void ClearFilter() { if (View() is { } v && v.Filter is not null) v.Filter = null; }

        box.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (applying || View() is not { } view) return;
            var typed = box.Text ?? "";
            if (box.SelectedItem is { } sel && textOf(sel) == typed) { ClearFilter(); return; }
            view.Filter = o => typed.Length == 0 || textOf(o).Contains(typed, StringComparison.OrdinalIgnoreCase);
            if (box.IsKeyboardFocusWithin && !box.IsDropDownOpen) box.IsDropDownOpen = true;
        }));

        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is null) return;
            applying = true;
            ClearFilter();
            box.Text = textOf(box.SelectedItem);
            applying = false;
        };

        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Tab) || View() is not { } view) return;
            var typed = box.Text ?? "";
            if (box.SelectedItem is { } sel && textOf(sel) == typed) return;
            var first = view.Cast<object>().FirstOrDefault();
            if (first is not null) { box.SelectedItem = first; box.IsDropDownOpen = false; if (e.Key == Key.Enter) e.Handled = true; }
        };

        box.LostKeyboardFocus += (_, _) =>
        {
            if (box.IsKeyboardFocusWithin) return;
            applying = true;
            ClearFilter();
            box.Text = box.SelectedItem is { } sel ? textOf(sel) : "";
            applying = false;
        };
    }

    /// <summary>The usual case: items with a Name property (projects, tasks, subtasks).</summary>
    public static void AttachByName(ComboBox box) =>
        Attach(box, o => o.GetType().GetProperty("Name")?.GetValue(o)?.ToString() ?? o.ToString() ?? "");
}
