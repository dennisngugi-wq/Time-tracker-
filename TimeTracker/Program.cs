using System.Windows;
using TimeTracker.Services;
using TimeTracker.UI;

namespace TimeTracker;

internal static class Program
{
    public const string AfterUpdateArg = "--after-update";
    private const string ShowSignalName = "TimeTracker_ShowWindow";

    [STAThread]
    private static void Main(string[] args)
    {
        // 0. Removal, started from "Apps & features".
        if (args.Contains(SelfInstaller.UninstallArg))
        {
            if (System.Windows.MessageBox.Show("Remove DDD Time Tracker from this computer?", "DDD Time Tracker",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                SelfInstaller.Uninstall();
            }
            return;
        }

        // 1a. First run from Downloads/wherever: the setup wizard (welcome, install, done).
        //     "--silent" skips it for IT: installs with no window at all (see 1b).
        if (!SelfInstaller.IsInstalledCopy && !args.Contains(SelfInstaller.SilentArg))
        {
            var setup = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            setup.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/TimeTracker;component/UI/Theme.xaml")
            });
            setup.Run(new SetupWizard());   // the wizard starts the installed copy itself
            return;
        }

        // 1b. Silent install: copy to %LOCALAPPDATA%, register start-at-sign-in, relaunch from there, exit.
        if (SelfInstaller.EnsureInstalledAndRelaunchIfNeeded())
        {
            return;
        }

        var background = args.Contains(SelfInstaller.BackgroundArg);   // started by Windows at sign-in
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);

        // 2. One instance only: a second copy would count the same minutes twice.
        //    Opening the app again just brings the running window forward.
        //    After a self-update the old process may still be exiting, so wait for it.
        using var mutex = new Mutex(false, "TimeTracker_SingleInstance_Mutex");
        bool owns;
        try { owns = mutex.WaitOne(args.Contains(AfterUpdateArg) ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { owns = true; } // previous instance crashed or lost power
        if (!owns)
        {
            if (!background) showSignal.Set();
            return;
        }

        try { Run(background, showSignal); }
        finally { mutex.ReleaseMutex(); }
    }

    private static void Log(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeTracker");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "errors.log"), $"{DateTime.Now:O}  {ex}{Environment.NewLine}");
        }
        catch { /* logging must never fail the app */ }
    }

    private static void Run(bool background, EventWaitHandle showSignal)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // An unexpected error in a window must never stop the counting: log it and carry on.
        app.DispatcherUnhandledException += (_, e) => { Log(e.Exception); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception); e.SetObserved(); };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/TimeTracker;component/UI/Theme.xaml")
        });

        // 3. Tracking starts now, before anything is shown, and keeps going until Windows shuts down.
        var services = new AppServices();
        var tray = new TrayIcon(services);

        app.Startup += async (_, _) =>
        {
            if (!services.Api.HasToken)
            {
                tray.ShowSignIn(); // time is already being saved; it uploads once signed in
            }
            else if (!background)
            {
                tray.ShowWindow("today");
            }
            await services.RefreshStatusAsync();
            await services.Sync.SyncNowAsync();
            await Task.Delay(TimeSpan.FromMinutes(2));
            await services.Updates.CheckAndApplyAsync();
        };

        // Someone opened the app again (Start menu / desktop): show the window of this running copy.
        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
                app.Dispatcher.BeginInvoke(() => tray.ShowWindow("today"));
        }) { IsBackground = true, Name = "show-window-listener" };
        listener.Start();

        app.SessionEnding += (_, _) => services.Tracker.FlushOnShutdown();
        app.Exit += (_, _) =>
        {
            tray.Dispose();
            services.Dispose();
        };
        app.Run();
    }
}
