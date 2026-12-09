using System.Runtime.InteropServices;
using Omnishelf.Core.Tracking;

namespace Omnishelf.Platform.Windows;

/// <summary>
/// Moves the foreground between Omnishelf and a game it started, using only what Windows documents for
/// it: AllowSetForegroundWindow and SetForegroundWindow from the foreground process. No hooks, no code in
/// other processes, no synthetic input, no topmost windows. If Windows' foreground lock says no (the user
/// has moved on to something else), nothing is forced: Windows flashes the taskbar button instead.
/// </summary>
public static class WindowsForeground
{
    private const int AsfwAny = -1;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const uint GwOwner = 4;
    private const int SwRestore = 9;
    private const int DwmwaCloaked = 14;

    /// <summary>
    /// Lets the next process that asks take the foreground once. Called just before a launch while
    /// Omnishelf is in front, so a launcher client, or the game it starts, can come up in front of
    /// Omnishelf. Windows drops the permission at the user's next input or foreground change.
    /// </summary>
    public static void AllowNextToTakeForeground()
    {
        if (OperatingSystem.IsWindows())
        {
            AllowSetForegroundWindow(AsfwAny);
        }
    }

    /// <summary>The visible top-level windows, with what's needed to pick a game's main window.</summary>
    public static IReadOnlyList<TopWindow> TopLevelWindows()
    {
        var result = new List<TopWindow>();
        if (!OperatingSystem.IsWindows())
        {
            return result;
        }

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindowThreadProcessId(hwnd, out var pid) == 0 || !GetWindowRect(hwnd, out var r))
            {
                return true;
            }

            var exStyle = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
            var cloaked = DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var c, sizeof(int)) == 0 && c != 0;
            result.Add(new TopWindow(
                hwnd,
                (int)pid,
                Visible: true,
                Owned: GetWindow(hwnd, GwOwner) != 0,
                ToolWindow: (exStyle & WsExToolWindow) != 0,
                Cloaked: cloaked,
                Minimized: IsIconic(hwnd),
                Width: r.Right - r.Left,
                Height: r.Bottom - r.Top,
                FullScreen: CoversMonitor(hwnd, r)));
            return true;
        }, 0);
        return result;
    }

    /// <summary>The process that owns the window in front, or 0 when there is none.</summary>
    public static int ForegroundProcessId()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        var hwnd = GetForegroundWindow();
        return hwnd == 0 || GetWindowThreadProcessId(hwnd, out var pid) == 0 ? 0 : (int)pid;
    }

    /// <summary>Whether this window is the one in front.</summary>
    public static bool IsForeground(nint hwnd) => OperatingSystem.IsWindows() && hwnd != 0 && GetForegroundWindow() == hwnd;

    /// <summary>Whether the window in front is the desktop or the taskbar (nothing the user is using).</summary>
    public static bool ShellIsForeground()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var hwnd = GetForegroundWindow();
        if (hwnd == 0)
        {
            return true;
        }

        return hwnd == GetShellWindow() || ClassOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    /// <summary>
    /// Brings a window forward (restoring it if minimised). Windows allows this when Omnishelf is in
    /// front, or nothing is; otherwise it only flashes the taskbar. Returns whether the window is now in front.
    /// </summary>
    public static bool BringForward(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0 || !IsWindow(hwnd))
        {
            return false;
        }

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        SetForegroundWindow(hwnd);
        return GetForegroundWindow() == hwnd;
    }

    /// <summary>Whether the handle still names a window.</summary>
    public static bool Exists(nint hwnd) => OperatingSystem.IsWindows() && hwnd != 0 && IsWindow(hwnd);

    /// <summary>Whether the window covers the whole of the monitor it is on (taskbar included).</summary>
    private static bool CoversMonitor(nint hwnd, Rect r)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNull);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        var m = info.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    private static string ClassOf(nint hwnd)
    {
        var buffer = new char[64];
        var n = GetClassNameW(hwnd, buffer, buffer.Length);
        return n > 0 ? new string(buffer, 0, n) : "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private const uint MonitorDefaultToNull = 0;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

#pragma warning disable SYSLIB1054 // DllImport keeps the project free of unsafe code, as in WindowsProcessSnapshot.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hwnd, [Out] char[] className, int maxCount);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
#pragma warning restore SYSLIB1054
}
