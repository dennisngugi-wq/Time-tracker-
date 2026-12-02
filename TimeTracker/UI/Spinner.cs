using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace TimeTracker.UI;

/// <summary>A small spinning ring, shown whenever the app is waiting (loading, saving, signing in...).</summary>
public sealed class Spinner : Grid
{
    private readonly Ellipse _ring = new() { StrokeThickness = 2, StrokeDashCap = PenLineCap.Round };
    private double _size = 16;

    public Spinner()
    {
        Children.Add(_ring);
        RenderTransformOrigin = new Point(0.5, 0.5);
        var rot = new RotateTransform();
        RenderTransform = rot;
        rot.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        VerticalAlignment = VerticalAlignment.Center;
        Brush = Brushes.White;
        Layout();
    }

    /// <summary>Diameter in pixels.</summary>
    public double Size { get => _size; set { _size = value; Layout(); } }

    public Brush Brush { get => _ring.Stroke; set => _ring.Stroke = value; }

    private void Layout()
    {
        Width = Height = _size;
        // A 75% arc: dash lengths are in units of the stroke thickness.
        var circumference = Math.PI * (_size - _ring.StrokeThickness) / _ring.StrokeThickness;
        _ring.StrokeDashArray = [circumference * 0.75, circumference];
    }

    /// <summary>Button content while busy: spinner + text (e.g. "Saving…"); restore with the original content.</summary>
    public static object Busy(string text, Brush? brush = null, double size = 14)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(new Spinner { Size = size, Brush = brush ?? Brushes.White, Margin = new Thickness(0, 0, 8, 0) });
        p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }
}
