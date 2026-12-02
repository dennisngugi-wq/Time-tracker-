using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TimeTracker.Services;

/// <summary>
/// OS power/session events: sleep/resume, lock/unlock, logoff/shutdown, and display on/off
/// (screen switched off by power settings or the lid). Any of these pauses tracking.
/// </summary>
public sealed class PowerSessionListener : IDisposable
{
    /// <summary>Tracking pauses. Arg = EventKinds.Locked / Sleep / PowerOff, plus a short detail.</summary>
    public event Action<string, string?>? Paused;    // sleep, lock, logoff, display off
    public event Action<string, string?>? Resumed;   // wake, unlock, display on
    /// <summary>Windows is shutting down, restarting or signing out: last chance to save and upload.</summary>
    public event Action<string>? ShuttingDown;

    private readonly DisplayWatcher _display;

    public PowerSessionListener()
    {
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.SessionEnding += OnSessionEnding;
        _display = new DisplayWatcher();
        _display.DisplayOff += (_, _) => Paused?.Invoke(Models.EventKinds.Locked, "Screen turned off");
        _display.DisplayOn += (_, _) => Resumed?.Invoke(Models.EventKinds.Unlocked, "Screen turned on");
    }

    private void OnPowerModeChanged(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) Paused?.Invoke(Models.EventKinds.Sleep, "Went to sleep");
        else if (e.Mode == PowerModes.Resume) Resumed?.Invoke(Models.EventKinds.Wake, "Woke from sleep");
    }

    private void OnSessionSwitch(object? s, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.RemoteDisconnect:
            case SessionSwitchReason.ConsoleDisconnect:
                Paused?.Invoke(Models.EventKinds.Locked, "Locked"); break;
            case SessionSwitchReason.SessionLogoff:
                Paused?.Invoke(Models.EventKinds.PowerOff, "Signed out of Windows"); break;
            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.RemoteConnect:
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.SessionLogon:
                Resumed?.Invoke(Models.EventKinds.Unlocked, "Unlocked"); break;
        }
    }

    private void OnSessionEnding(object? s, SessionEndingEventArgs e) =>
        ShuttingDown?.Invoke(e.Reason == SessionEndReasons.SystemShutdown ? "Computer shut down or restarted" : "Signed out of Windows");

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.SessionEnding -= OnSessionEnding;
        _display.Dispose();
    }

    /// <summary>Hidden window that receives GUID_CONSOLE_DISPLAY_STATE notifications (screen off/on/dimmed).</summary>
    private sealed class DisplayWatcher : System.Windows.Forms.NativeWindow, IDisposable
    {
        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
        private const int WM_POWERBROADCAST = 0x0218, PBT_POWERSETTINGCHANGE = 0x8013;
        private readonly IntPtr _reg;
        public event EventHandler? DisplayOff;
        public event EventHandler? DisplayOn;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; public uint Data; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        public DisplayWatcher()
        {
            CreateHandle(new System.Windows.Forms.CreateParams());
            var g = GUID_CONSOLE_DISPLAY_STATE;
            _reg = RegisterPowerSettingNotification(Handle, ref g, 0);
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == WM_POWERBROADCAST && (int)m.WParam == PBT_POWERSETTINGCHANGE)
            {
                var s = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
                if (s.PowerSetting == GUID_CONSOLE_DISPLAY_STATE)
                {
                    if (s.Data == 0) DisplayOff?.Invoke(this, EventArgs.Empty);      // 0 = off, 1 = on, 2 = dimmed
                    else if (s.Data == 1) DisplayOn?.Invoke(this, EventArgs.Empty);
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_reg != IntPtr.Zero) UnregisterPowerSettingNotification(_reg);
            DestroyHandle();
        }
    }
}
