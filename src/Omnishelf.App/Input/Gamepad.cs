using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Omnishelf.App.Input;

/// <summary>A controller button as TV mode uses it. The left stick counts as the D-pad.</summary>
public enum PadButton
{
    Up,
    Down,
    Left,
    Right,
    A,
    B,
    X,
    Y,
    LB,
    RB,
    Menu,

    /// <summary>The View button (Back on older pads): opens the focused game's page.</summary>
    View,

    /// <summary>The left trigger, pulled past about a quarter: Shift on the TV keyboard.</summary>
    LT,
}

/// <summary>
/// Turns controller snapshots into presses: a press when a button goes down, and for the four directions
/// a repeat while held (after a pause), so holding the stick walks through the grid. Pure, so it is tested
/// without a controller.
/// </summary>
public sealed class PadRepeater
{
    public static readonly TimeSpan FirstRepeat = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan NextRepeat = TimeSpan.FromMilliseconds(110);

    private readonly Dictionary<PadButton, TimeSpan> nextFire = [];
    private HashSet<PadButton> held = [];

    public IReadOnlyList<PadButton> Update(IReadOnlySet<PadButton> down, TimeSpan now)
    {
        var pressed = new List<PadButton>();
        foreach (var b in down)
        {
            if (!held.Contains(b))
            {
                pressed.Add(b);
                nextFire[b] = now + FirstRepeat;
            }
            else if (IsDirection(b) && now >= nextFire[b])
            {
                pressed.Add(b);
                nextFire[b] = now + NextRepeat;
            }
        }

        held = [.. down];
        return pressed;
    }

    public static bool IsDirection(PadButton b) => b is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;

    /// <summary>XInput's button bits, left stick and left trigger to buttons; the stick needs about half its travel.</summary>
    public static HashSet<PadButton> Decode(ushort buttons, short lx, short ly, byte leftTrigger = 0)
    {
        const byte TriggerThreshold = 64;
        const short Threshold = 16000;
        var set = new HashSet<PadButton>();
        void Add(bool on, PadButton b)
        {
            if (on)
            {
                set.Add(b);
            }
        }

        Add((buttons & 0x0001) != 0 || ly > Threshold, PadButton.Up);
        Add((buttons & 0x0002) != 0 || ly < -Threshold, PadButton.Down);
        Add((buttons & 0x0004) != 0 || lx < -Threshold, PadButton.Left);
        Add((buttons & 0x0008) != 0 || lx > Threshold, PadButton.Right);
        Add((buttons & 0x0010) != 0, PadButton.Menu);
        Add((buttons & 0x0020) != 0, PadButton.View);
        Add((buttons & 0x0100) != 0, PadButton.LB);
        Add((buttons & 0x0200) != 0, PadButton.RB);
        Add((buttons & 0x1000) != 0, PadButton.A);
        Add((buttons & 0x2000) != 0, PadButton.B);
        Add((buttons & 0x4000) != 0, PadButton.X);
        Add((buttons & 0x8000) != 0, PadButton.Y);
        Add(leftTrigger > TriggerThreshold, PadButton.LT);
        return set;
    }
}

/// <summary>One controller reading: buttons, left stick and left trigger, as XInput gives them.</summary>
public readonly record struct PadReading(ushort Buttons, short ThumbLX, short ThumbLY, byte LeftTrigger);

/// <summary>What TV Settings shows for the controller's battery. XInput gives four levels, not a percentage.</summary>
public enum ControllerBattery
{
    /// <summary>Plugged in by cable, or a pad that doesn't report a battery.</summary>
    Wired,
    Empty,
    Low,
    Medium,
    Full,
}

/// <summary>
/// Reads the first connected Xbox-style controller through XInput (built into Windows, no driver or
/// package) about 60 times a second, only while TV mode is on. Elsewhere, or without XInput, it does nothing.
/// </summary>
public sealed class XInputGamepad
{
    private const int ErrorSuccess = 0;

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly PadRepeater repeater = new();
    private readonly Func<uint, PadReading?> read;
    private readonly Func<TimeSpan> now;
    private bool unavailable;
    private int idleTicks;

    public XInputGamepad()
        : this(ReadXInput, StartClock(), !OperatingSystem.IsWindows())
    {
    }

    /// <summary>Tests: a fake controller and clock, polled by hand.</summary>
    internal XInputGamepad(Func<uint, PadReading?> read, Func<TimeSpan> now, bool unavailable = false)
    {
        this.read = read;
        this.now = now;
        this.unavailable = unavailable;
        timer.Tick += (_, _) => Poll();
    }

    public event EventHandler<PadButton>? Pressed;

    public bool IsRunning => timer.IsEnabled;

    public void Start()
    {
        if (!unavailable)
        {
            timer.Start();
        }
    }

    public void Stop() => timer.Stop();

    /// <summary>After sleep: forget held buttons and look for a controller on the next tick.</summary>
    public void Reset()
    {
        idleTicks = 0;
        repeater.Update(new HashSet<PadButton>(), now());
    }

    internal void Poll()
    {
        // No controller: check four times a second instead of sixty.
        if (idleTicks > 0)
        {
            idleTicks--;
            return;
        }

        try
        {
            for (uint user = 0; user < 4; user++)
            {
                if (read(user) is { } state)
                {
                    var down = PadRepeater.Decode(state.Buttons, state.ThumbLX, state.ThumbLY, state.LeftTrigger);
                    foreach (var b in repeater.Update(down, now()))
                    {
                        Pressed?.Invoke(this, b);
                    }

                    return;
                }
            }

            repeater.Update(new HashSet<PadButton>(), now());
            idleTicks = 15;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            unavailable = true;
            timer.Stop();
        }
    }

    private static Func<TimeSpan> StartClock()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        return () => clock.Elapsed;
    }

    internal static PadReading? ReadXInput(uint user) =>
        NativeMethods.XInputGetState(user, out var s) == ErrorSuccess ? new PadReading(s.Buttons, s.ThumbLX, s.ThumbLY, s.LeftTrigger) : null;

    /// <summary>
    /// The first connected controller's battery, or null with no controller. Read only, and only when TV
    /// Settings asks (when it opens, then at most every 30 s), never in the 60-a-second poll.
    /// </summary>
    public static ControllerBattery? ReadBattery()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            for (uint user = 0; user < 4; user++)
            {
                if (NativeMethods.XInputGetState(user, out _) != ErrorSuccess)
                {
                    continue;
                }

                // BATTERY_DEVTYPE_GAMEPAD
                return NativeMethods.XInputGetBatteryInformation(user, 0, out var info) == ErrorSuccess
                    ? Battery(info.BatteryType, info.BatteryLevel)
                    : ControllerBattery.Wired;
            }

            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>XInput's battery type and level to what TV Settings shows. Pure, so it is tested.</summary>
    internal static ControllerBattery Battery(byte type, byte level) => type switch
    {
        // BATTERY_TYPE_ALKALINE, BATTERY_TYPE_NIMH
        2 or 3 => level switch
        {
            0 => ControllerBattery.Empty,
            1 => ControllerBattery.Low,
            2 => ControllerBattery.Medium,
            _ => ControllerBattery.Full,
        },

        // Wired, disconnected or unknown: nothing useful to show as a level.
        _ => ControllerBattery.Wired,
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputBatteryInformation
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    private static class NativeMethods
    {
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int XInputGetState(uint userIndex, out XInputState state);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int XInputGetBatteryInformation(uint userIndex, byte devType, out XInputBatteryInformation info);
    }
}
