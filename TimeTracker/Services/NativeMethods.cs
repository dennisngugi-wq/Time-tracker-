using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TimeTracker.Services;

/// <summary>Win32 calls: last input time (idle), and the foreground window's process + title.</summary>
internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    /// <summary>Milliseconds since a person last really used the keyboard/mouse (see <see cref="RealInput"/>).</summary>
    public static uint GetIdleTimeMilliseconds() => RealInput.IdleMilliseconds();

    /// <summary>Windows' own value: since ANY input, including faked input and cursor jitter.</summary>
    public static uint SystemIdleMilliseconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref lii) ? (uint)Environment.TickCount - lii.dwTime : 0;
    }

    /// <summary>Process name (e.g. "chrome") and window title (max 200 chars) of the window in front.</summary>
    public static (string? Process, string? Title) GetForeground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return (null, null);
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            string? proc = null;
            try { using var p = Process.GetProcessById((int)pid); proc = p.ProcessName; } catch { }
            var title = sb.ToString();
            return (proc, title.Length > 200 ? title[..200] : title);
        }
        catch { return (null, null); }
    }
}
