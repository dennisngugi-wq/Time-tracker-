using System.Diagnostics;

namespace TimeTracker.Services;

/// <summary>
/// Makes the app install itself with ZERO dialogs and ZERO admin rights,
/// because the people running this have no IT background and there is no
/// deployment tooling (Intune/GPO/SCCM) to push it for them.
///
/// Flow:
///   1. Employee double-clicks the one .exe they were sent (sitting in
///      Downloads, a shared drive, wherever).
///   2. On first launch, we detect we are NOT running from the installed
///      location, silently copy ourselves there, register a per-user logon
///      Scheduled Task (no admin needed - this is a per-user task, not a
///      system-wide one), relaunch from the installed copy, and exit.
///   3. From then on, Windows starts it automatically at every logon from
///      the installed copy - the employee never opens it again.
///
/// Running the same distributed .exe a second time (e.g. because someone
/// forwarded it again) is harmless: it just re-copies over itself and
/// re-registers the same task (/F overwrites).
/// </summary>
public static class SelfInstaller
{
    private const string TaskName = "TimeTrackerAutoStart";

    public static string InstallDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "TimeTracker");

    public static string InstalledExePath => Path.Combine(InstallDir, "TimeTracker.exe");

    public const string SilentArg = "--silent";
    public const string UninstallArg = "--uninstall";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DDDTimeTracker";

    private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DDD Time Tracker.lnk");
    private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DDD Time Tracker.lnk");

    /// <summary>True when this process runs from the installed location (not from Downloads etc.).</summary>
    public static bool IsInstalledCopy
    {
        get
        {
            var current = Environment.ProcessPath;
            return current is not null && string.Equals(
                Path.GetFullPath(current), Path.GetFullPath(InstalledExePath), StringComparison.OrdinalIgnoreCase);
        }
    }

    public const int InstallSteps = 5;

    /// <summary>
    /// The real install, used by the setup wizard. Per user, no admin rights.
    /// <paramref name="report"/> gets (step 0-4, fraction 0-1 inside that step).
    /// Throws on failure so the wizard can show it.
    /// </summary>
    public static void Install(bool desktopShortcut, Action<int, double> report)
    {
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot find the installer file.");

        // 0. Stop a running copy (upgrade) so its file can be replaced; tracking resumes when we start it again.
        report(0, 0);
        StopOtherCopies();
        report(0, 1);

        // 1. Copy the app.
        Directory.CreateDirectory(InstallDir);
        var target = InstalledExePath;
        var backup = target + ".old";
        try { if (File.Exists(backup)) File.Delete(backup); } catch { /* still in use: harmless */ }
        if (File.Exists(target))
        {
            try { File.Move(target, backup, overwrite: true); } catch { /* copy below overwrites if possible */ }
        }
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[1 << 20];
            long done = 0, total = Math.Max(1, input.Length);
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                done += read;
                report(1, (double)done / total);
            }
        }

        // 2. Shortcuts (a missing shortcut must never fail the install).
        report(2, 0);
        TryCreateShortcut(StartMenuLink, target);
        if (desktopShortcut) TryCreateShortcut(DesktopLink, target); else TryDelete(DesktopLink);
        report(2, 1);

        // 3. Start at every sign-in.
        report(3, 0);
        RegisterLogonTask();
        report(3, 1);

        // 4. "Apps & features" entry so it can be removed normally.
        report(4, 0);
        RegisterUninstallEntry(target);
        report(4, 1);
    }

    /// <summary>Starts the installed copy; without <paramref name="showWindow"/> it stays in the tray.</summary>
    public static void LaunchInstalled(bool showWindow)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = InstalledExePath,
            Arguments = showWindow ? "" : BackgroundArg,
            UseShellExecute = true,
            WorkingDirectory = InstallDir
        });
    }

    /// <summary>Removes the app for this user. Local data in %LOCALAPPDATA%\TimeTracker is kept (it may hold unsent time).</summary>
    public static void Uninstall()
    {
        StopOtherCopies();
        try { Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true)?.DeleteValue(RunValue, false); } catch { }
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        RunHidden("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F");
        TryDelete(DesktopLink);
        TryDelete(StartMenuLink);

        // This exe cannot delete itself while running: a hidden command removes the folder a moment after we exit.
        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{InstallDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private static void StopOtherCopies()
    {
        var me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("TimeTracker"))
        {
            try
            {
                if (p.Id == me) continue;
                p.Kill();
                p.WaitForExit(5000);
            }
            catch { /* already gone, or not ours to stop */ }
            finally { p.Dispose(); }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void RunHidden(string file, string args)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = file, Arguments = args, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            proc?.WaitForExit(5000);
        }
        catch { }
    }

    private static void TryCreateShortcut(string linkPath, string targetExe)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(linkPath);
            link.TargetPath = targetExe;
            link.WorkingDirectory = Path.GetDirectoryName(targetExe);
            link.IconLocation = targetExe + ",0";
            link.Description = "DDD Time Tracker";
            link.Save();
        }
        catch { /* shortcuts are a convenience only */ }
    }

    private static void RegisterUninstallEntry(string exe)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKey);
            if (key is null) return;
            key.SetValue("DisplayName", "DDD Time Tracker");
            key.SetValue("DisplayVersion", Config.AppConfig.Instance.AppVersion);
            key.SetValue("Publisher", "Digital Divide Data");
            key.SetValue("InstallLocation", InstallDir);
            key.SetValue("DisplayIcon", exe);
            key.SetValue("UninstallString", $"\"{exe}\" {UninstallArg}");
            key.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch { }
    }

    /// <summary>
    /// Returns true if this call relaunched the installed copy and the
    /// caller should exit immediately without doing anything else.
    /// </summary>
    public static bool EnsureInstalledAndRelaunchIfNeeded()
    {
        var currentExePath = Environment.ProcessPath;
        if (currentExePath is null)
        {
            return false; // Can't determine - assume we're fine, don't loop forever.
        }

        var alreadyInstalled = string.Equals(
            Path.GetFullPath(currentExePath),
            Path.GetFullPath(InstalledExePath),
            StringComparison.OrdinalIgnoreCase);

        if (alreadyInstalled)
        {
            // Make sure the autostart task exists even if it was somehow
            // removed - cheap to re-register every normal startup.
            RegisterLogonTask();
            return false;
        }

        // First run from Downloads/wherever: install and hand off.
        Directory.CreateDirectory(InstallDir);

        try
        {
            File.Copy(currentExePath, InstalledExePath, overwrite: true);
        }
        catch (IOException)
        {
            // The installed copy is currently running (e.g. employee
            // double-clicked the distributed file again while it's already
            // tracking). Nothing to do - just let this process exit; the
            // already-running tray instance is untouched thanks to the
            // single-instance mutex in Program.cs.
            return true;
        }

        RegisterLogonTask();

        Process.Start(new ProcessStartInfo
        {
            FileName = InstalledExePath,
            UseShellExecute = true
        });

        return true;
    }

    public const string BackgroundArg = "--background";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "DDD Time Tracker";

    /// <summary>
    /// Two independent ways to start at every Windows sign-in, so tracking resumes after a restart or
    /// power-off even if one is blocked: a per-user logon Scheduled Task, and the per-user Run key.
    /// Both start it hidden in the tray; the single-instance guard stops a second copy.
    /// </summary>
    /// <summary>True when Windows will start the app at sign-in (Run key present).</summary>
    public static bool StartsAtSignIn()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        catch { return false; }
    }

    private static void RegisterLogonTask()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            key?.SetValue(RunValue, $"\"{InstalledExePath}\" {BackgroundArg}");
        }
        catch
        {
            // Still have the scheduled task below.
        }

        try
        {
            // ONLOGON + /RL LIMITED = runs as the current user at their next
            // logon, no admin/UAC prompt required to create or run it.
            var args = $"/Create /SC ONLOGON /TN \"{TaskName}\" /TR \"\\\"{InstalledExePath}\\\" {BackgroundArg}\" /RL LIMITED /F";

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            proc?.WaitForExit(5000);
        }
        catch
        {
            // The Run key above still starts it at the next sign-in.
        }
    }
}
