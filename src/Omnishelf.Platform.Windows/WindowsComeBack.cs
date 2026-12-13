using System.Runtime.InteropServices;

namespace Omnishelf.Platform.Windows;

/// <summary>
/// What the TV controller shortcut (hold View + Menu over a game) needs to bring Omnishelf back in front.
/// Windows lets a background program take the foreground only just after keyboard input, so the shortcut
/// sends one Alt tap first. This is the only place Omnishelf ever synthesises input, and only Alt: the
/// caller decides when (TV mode, a finished hold, the game in front, not elevated, Alt not already down).
/// </summary>
public static class WindowsComeBack
{
    private const ushort VkMenu = 0x12;
    private const uint InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevation = 20;

    /// <summary>The window in front now, or 0.</summary>
    public static nint ForegroundWindow() => OperatingSystem.IsWindows() ? GetForegroundWindow() : 0;

    /// <summary>The process that owns a window, or 0.</summary>
    public static int ProcessOf(nint hwnd) =>
        OperatingSystem.IsWindows() && hwnd != 0 && GetWindowThreadProcessId(hwnd, out var pid) != 0 ? (int)pid : 0;

    /// <summary>
    /// Whether the window belongs to an elevated program, or one whose elevation can't be read (treated
    /// the same, so the shortcut does nothing over it).
    /// </summary>
    public static bool IsElevated(nint hwnd)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        if (hwnd == 0 || GetWindowThreadProcessId(hwnd, out var pid) == 0)
        {
            return true;
        }

        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == 0)
        {
            return true;
        }

        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
            {
                return true;
            }

            try
            {
                return !GetTokenInformation(token, TokenElevation, out var elevated, sizeof(int), out _) || elevated != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>Whether a real Alt key is held right now (then no Alt is sent, so it can't be released early).</summary>
    public static bool AltIsDown() => OperatingSystem.IsWindows() && (GetAsyncKeyState(VkMenu) & 0x8000) != 0;

    /// <summary>
    /// One Alt press and release, in one call. If Windows took the press but not the release, the release is
    /// sent on its own, so Alt is never left down.
    /// </summary>
    public static void TapAlt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Input[] tap = [Key(VkMenu, 0), Key(VkMenu, KeyEventKeyUp)];
        uint sent = 0;
        try
        {
            sent = SendInput((uint)tap.Length, tap, Marshal.SizeOf<Input>());
        }
        finally
        {
            if (sent == 1 && SendInput(1, [tap[1]], Marshal.SizeOf<Input>()) != 1)
            {
                System.Diagnostics.Trace.TraceWarning("Omnishelf: Windows didn't take the Alt release.");
            }
        }
    }

    private static Input Key(ushort vk, uint flags) =>
        new() { Type = InputKeyboard, U = new InputUnion { Keyboard = new KeyboardInput { VirtualKey = vk, Flags = flags } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    // The union is as big as its largest member (mouse input), so the struct size matches Windows' INPUT.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

#pragma warning disable SYSLIB1054 // DllImport keeps the project free of unsafe code, as in WindowsForeground.
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int informationClass, out int information, int length, out int returnLength);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
#pragma warning restore SYSLIB1054
}
