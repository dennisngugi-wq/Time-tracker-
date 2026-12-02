using System.Runtime.InteropServices;

namespace TimeTracker.Services;

/// <summary>
/// Tells when a person last really used the keyboard or mouse, so idle time is accurate.
/// Windows' own "last input" (GetLastInputInfo) is reset by anything, which makes people look busy while away:
///   - input faked by software (mouse-jiggler apps, scripts, auto-clickers) - Windows marks it "injected";
///   - a key held down or stuck (auto-repeat) - only the first press counts;
///   - cursor jitter: a faulty touchpad, a mouse on a vibrating desk, tiny jiggler moves. Movement only counts
///     when the cursor travels at least <see cref="MoveDistance"/> pixels within <see cref="MoveWindowMs"/>.
/// Clicks, the wheel and key presses always count. Uses low-level keyboard/mouse hooks, which see every
/// event but never read or store what was typed. Falls back to GetLastInputInfo if the hooks cannot be set.
/// Must be started on a thread with a message loop (the UI thread).
/// </summary>
internal static class RealInput
{
    private const int MoveDistance = 12;
    private const int MoveWindowMs = 2000;

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_MOUSEMOVE = 0x200;
    private const uint LLKHF_INJECTED = 0x10, LLKHF_LOWER_IL_INJECTED = 0x02, LLMHF_INJECTED = 0x01, LLMHF_LOWER_IL_INJECTED = 0x02;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    // Kept in fields so the GC never collects the callbacks while Windows still calls them.
    private static readonly HookProc KeyProc = OnKey, MouseProc = OnMouse;
    private static IntPtr _kbHook, _msHook;
    private static long _lastReal = Environment.TickCount64;   // last input a person made
    private static long _lastSeen = Environment.TickCount64;   // last event the hooks saw at all (health check)
    private static readonly HashSet<uint> Down = new();
    private static long _lastKey;                               // a held key repeats every ~30 ms
    private static POINT _anchor;
    private static long _anchorAt;

    public static bool Running => _kbHook != IntPtr.Zero && _msHook != IntPtr.Zero;

    public static void Start()
    {
        Stop();
        var mod = GetModuleHandle(null);
        _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, KeyProc, mod, 0);
        _msHook = SetWindowsHookEx(WH_MOUSE_LL, MouseProc, mod, 0);
        if (!Running) Stop();
        _lastSeen = Environment.TickCount64;
        // Start from Windows' value so a fresh start does not invent activity.
        _lastReal = Math.Min(_lastReal, Environment.TickCount64 - NativeMethods.SystemIdleMilliseconds());
    }

    public static void Stop()
    {
        if (_kbHook != IntPtr.Zero) UnhookWindowsHookEx(_kbHook);
        if (_msHook != IntPtr.Zero) UnhookWindowsHookEx(_msHook);
        _kbHook = _msHook = IntPtr.Zero;
        Down.Clear();
    }

    /// <summary>A person just did something the hooks cannot see (e.g. unlocked the PC).</summary>
    public static void MarkActive() => _lastReal = Environment.TickCount64;

    /// <summary>Milliseconds since the last real keyboard/mouse use. Call on the UI thread.</summary>
    public static uint IdleMilliseconds()
    {
        var sys = NativeMethods.SystemIdleMilliseconds();
        if (!Running) return sys;
        var now = Environment.TickCount64;
        // Windows silently removes a hook that once answered too slowly: if Windows saw input
        // that our hooks did not see at all for a while, put them back.
        if (sys < 2000 && now - _lastSeen > 10_000) { Start(); if (!Running) return sys; }
        return (uint)Math.Clamp(now - _lastReal, 0, uint.MaxValue);
    }

    private static IntPtr OnKey(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                _lastSeen = Environment.TickCount64;
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var msg = (int)wParam;
                var faked = (k.flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
                if (_lastSeen - _lastKey > 1000) Down.Clear(); // a key-up we missed (e.g. while locked) must not block it forever
                _lastKey = _lastSeen;
                if (msg is WM_KEYUP or WM_SYSKEYUP) Down.Remove(k.vkCode);
                else if (msg is WM_KEYDOWN or WM_SYSKEYDOWN && !faked && Down.Add(k.vkCode)) _lastReal = _lastSeen; // first press only
            }
            catch { }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static IntPtr OnMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var now = _lastSeen = Environment.TickCount64;
                var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if ((m.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) == 0)
                {
                    if ((int)wParam != WM_MOUSEMOVE) _lastReal = now; // click or wheel
                    else if (now - _anchorAt > MoveWindowMs) { _anchor = m.pt; _anchorAt = now; } // start a new window
                    else
                    {
                        long dx = m.pt.X - _anchor.X, dy = m.pt.Y - _anchor.Y;
                        if (dx * dx + dy * dy >= MoveDistance * MoveDistance) { _lastReal = now; _anchor = m.pt; _anchorAt = now; }
                    }
                }
            }
            catch { }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }
}
