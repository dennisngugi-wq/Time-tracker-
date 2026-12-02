using System.Windows;
using TimeTracker.Services;

namespace TimeTracker.UI;

/// <summary>
/// Shown once per computer: sign in with Employee ID + PRS password. There is no registration -
/// accounts are created on the website by supervisors/admins. Signing in links this computer
/// to the employee, then tracking starts.
/// </summary>
public partial class LoginWindow : Window
{
    private readonly ApiClient _api;
    private bool _busy;

    public string? EmployeeName { get; private set; }
    public string? EmployeeCode { get; private set; }
    public string? DeviceStatus { get; private set; }
    public bool Tracked { get; private set; } = true;

    public LoginWindow(ApiClient api)
    {
        InitializeComponent();
        _api = api;
        Loaded += (_, _) => { Activate(); CodeBox.Focus(); Topmost = false; };
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        var code = CodeBox.Text.Trim();
        var password = PasswordBox1.Password;
        if (code.Length < 3) { ShowError("Enter your Employee ID."); CodeBox.Focus(); return; }
        if (password.Length == 0) { ShowError("Enter your password."); PasswordBox1.Focus(); return; }

        SetBusy(true);
        try
        {
            var (ok, err) = await _api.EnrollAsync(code, password);
            if (ok is null) { ShowError(err ?? "Sign-in failed."); return; }
            EmployeeName = ok.EmployeeName;
            EmployeeCode = code.ToUpperInvariant();
            DeviceStatus = ok.Status;
            Tracked = ok.Tracked;
            DoneTitle.Text = $"You're all set, {FirstName(ok.EmployeeName)}!";
            PendingNote.Visibility = ok.Status == "pending" ? Visibility.Visible : Visibility.Collapsed;
            FormPanel.Visibility = Visibility.Collapsed;
            DonePanel.Visibility = Visibility.Visible;
            PasswordBox1.Clear();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Done_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SignInButton.IsEnabled = !busy;
        SignInText.Text = busy ? "Signing in..." : "Sign in";
        SignInSpin.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy) ErrorBox.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBox.Visibility = Visibility.Visible;
    }

    private static string FirstName(string full) => full.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? full;
}
