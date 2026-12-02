using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TimeTracker.Config;
using TimeTracker.Services;

namespace TimeTracker.UI;

/// <summary>
/// The installer the employee sees: welcome -> installing (live progress) -> done.
/// It is the same exe as the app itself (see Program.cs), so there is only ONE file to hand out.
/// Installs for the current user only: no administrator rights, no UAC prompt.
/// </summary>
public partial class SetupWizard : Window
{
    private static readonly string[] StepNames =
    [
        "Preparing",
        "Copying files",
        "Creating shortcuts",
        "Starting at sign-in",
        "Finishing",
    ];

    private readonly (TextBlock Icon, TextBlock Label, Spinner Spin)[] _rows = new (TextBlock, TextBlock, Spinner)[StepNames.Length];
    private bool _installing;
    private int _lastStep = -1;

    public SetupWizard()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppConfig.Instance.AppVersion}";
        PathText.Text = SelfInstaller.InstallDir;
        BuildStepRows();
    }

    private void BuildStepRows()
    {
        for (var i = 0; i < StepNames.Length; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Height = 22 };
            var slot = new Grid { Width = 22, Margin = new Thickness(0, 0, 12, 0) };
            var icon = new TextBlock
            {
                Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14,
                Foreground = (Brush)FindResource("GreenBrush"), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
            };
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6, Height = 6, Fill = (Brush)FindResource("InputLineBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var spin = new Spinner { Size = 16, Brush = (Brush)FindResource("BrandBrush"), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center };
            slot.Children.Add(dot);
            slot.Children.Add(icon);
            slot.Children.Add(spin);
            var label = new TextBlock { Text = StepNames[i], Foreground = (Brush)FindResource("MutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(slot);
            row.Children.Add(label);
            StepList.Children.Add(row);
            _rows[i] = (icon, label, spin);
            icon.Tag = dot;
        }
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_installing) e.Cancel = true;   // never leave a half-copied app behind
        base.OnClosing(e);
    }

    // ------------------------------------------------------------- install
    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        _installing = true;
        CloseButton.IsEnabled = false;
        var desktop = DesktopCheck.IsChecked == true;

        WelcomePage.Visibility = Visibility.Collapsed;
        InstallPage.Visibility = Visibility.Visible;
        ErrorBox.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        HeaderSpin.Visibility = Visibility.Visible;
        InstallTitle.Text = "Installing";
        _lastStep = -1;
        foreach (var r in _rows) ResetRow(r);
        SetBar(0);

        var report = new Progress<(int Step, double Fraction)>(OnProgress);
        try
        {
            await Task.Run(() => SelfInstaller.Install(desktop, (s, f) => ((IProgress<(int, double)>)report).Report((s, f))));
        }
        catch (Exception ex)
        {
            _installing = false;
            CloseButton.IsEnabled = true;
            HeaderSpin.Visibility = Visibility.Collapsed;
            InstallTitle.Text = "Couldn't install";
            ErrorText.Text = ex.Message;
            ErrorBox.Visibility = Visibility.Visible;
            RetryButton.Visibility = Visibility.Visible;
            return;
        }

        // Let the bar reach 100% and the last tick show before moving on.
        SetBar(100);
        MarkDone(StepNames.Length - 1);
        await Task.Delay(550);

        _installing = false;
        CloseButton.IsEnabled = true;
        InstallPage.Visibility = Visibility.Collapsed;
        DonePage.Visibility = Visibility.Visible;
        BadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, Pop());
        BadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, Pop());
    }

    private static DoubleAnimation Pop() => new(0.4, 1, TimeSpan.FromMilliseconds(450))
    {
        EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }
    };

    private void OnProgress((int Step, double Fraction) p)
    {
        // Steps 0..4 share the bar; copying the file is by far the longest, so it gets most of it.
        double[] start = [0, 8, 88, 93, 97];
        double[] span = [8, 80, 5, 4, 3];
        SetBar(start[p.Step] + span[p.Step] * p.Fraction);

        if (p.Step != _lastStep)
        {
            for (var i = _lastStep < 0 ? 0 : _lastStep; i < p.Step; i++) MarkDone(i);
            Activate(p.Step);
            _lastStep = p.Step;
        }
    }

    private void SetBar(double value) =>
        Bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
            new DoubleAnimation(Math.Min(100, value), TimeSpan.FromMilliseconds(220)));

    private void ResetRow((TextBlock Icon, TextBlock Label, Spinner Spin) r)
    {
        r.Icon.Visibility = Visibility.Collapsed;
        r.Spin.Visibility = Visibility.Collapsed;
        ((UIElement)r.Icon.Tag).Visibility = Visibility.Visible;
        r.Label.Foreground = (Brush)FindResource("MutedBrush");
        r.Label.FontWeight = FontWeights.Normal;
    }

    private void Activate(int i)
    {
        var r = _rows[i];
        ((UIElement)r.Icon.Tag).Visibility = Visibility.Collapsed;
        r.Spin.Visibility = Visibility.Visible;
        r.Label.Foreground = (Brush)FindResource("InkBrush");
        r.Label.FontWeight = FontWeights.SemiBold;
    }

    private void MarkDone(int i)
    {
        var r = _rows[i];
        ((UIElement)r.Icon.Tag).Visibility = Visibility.Collapsed;
        r.Spin.Visibility = Visibility.Collapsed;
        r.Icon.Visibility = Visibility.Visible;
        r.Label.Foreground = (Brush)FindResource("Ink2Brush");
        r.Label.FontWeight = FontWeights.Normal;
    }

    // ------------------------------------------------------------- finish
    private void Finish_Click(object sender, RoutedEventArgs e)
    {
        try { SelfInstaller.LaunchInstalled(showWindow: OpenCheck.IsChecked == true); }
        catch { /* it also starts at the next sign-in */ }
        Close();
    }
}
