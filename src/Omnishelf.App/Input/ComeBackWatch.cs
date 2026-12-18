using Avalonia.Threading;

namespace Omnishelf.App.Input;

/// <summary>
/// The View + Menu hold that brings Omnishelf back over a game: fires once when both have been held for
/// <see cref="HoldFor"/>, and again only after both buttons have been let go. Pure, so it is tested without a
/// controller.
/// </summary>
public sealed class ComeBackHold
{
    public static readonly TimeSpan HoldFor = TimeSpan.FromSeconds(1.5);

    private TimeSpan? since;
    private bool armed = true;

    public bool Update(bool view, bool menu, TimeSpan now)
    {
        if (!view && !menu)
        {
            armed = true;
            since = null;
            return false;
        }

        if (!view || !menu)
        {
            since = null;
            return false;
        }

        since ??= now;
        if (armed && now - since.Value >= HoldFor)
        {
            armed = false;
            return true;
        }

        return false;
    }
}

/// <summary>
/// Reads only the View and Menu buttons of the first connected controller, 10 times a second, while a game
/// Omnishelf started is in front in TV mode, so the hold can be noticed. Read only: it never vibrates the
/// controller or passes input anywhere, and the game keeps getting the buttons as usual.
/// </summary>
public sealed class ComeBackWatch
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private const ushort MenuBit = 0x0010;
    private const ushort ViewBit = 0x0020;

    private readonly DispatcherTimer timer = new() { Interval = Interval };
    private readonly ComeBackHold hold = new();
    private readonly Func<uint, PadReading?> read;
    private readonly Func<TimeSpan> now;
    private bool unavailable;

    public ComeBackWatch()
        : this(XInputGamepad.ReadXInput, StartClock(), !OperatingSystem.IsWindows())
    {
    }

    /// <summary>Tests: a fake controller and clock, polled by hand.</summary>
    internal ComeBackWatch(Func<uint, PadReading?> read, Func<TimeSpan> now, bool unavailable = false)
    {
        this.read = read;
        this.now = now;
        this.unavailable = unavailable;
        timer.Tick += (_, _) => Poll();
    }

    /// <summary>Both buttons were held for <see cref="ComeBackHold.HoldFor"/>.</summary>
    public event EventHandler? Held;

    public bool IsRunning => timer.IsEnabled;

    /// <summary>
    /// When it runs: the shortcut is on, TV mode is on, a game Omnishelf started is running, and Omnishelf
    /// isn't the window in front. Any of them ending stops it.
    /// </summary>
    public static bool ShouldRun(bool shortcutOn, bool tvMode, bool gameActive, bool omnishelfInFront) =>
        shortcutOn && tvMode && gameActive && !omnishelfInFront;

    public void Update(bool run)
    {
        if (run && !unavailable)
        {
            timer.Start();
        }
        else
        {
            timer.Stop();
            hold.Update(false, false, now());
        }
    }

    internal void Poll()
    {
        try
        {
            for (uint user = 0; user < 4; user++)
            {
                if (read(user) is { } state)
                {
                    if (hold.Update((state.Buttons & ViewBit) != 0, (state.Buttons & MenuBit) != 0, now()))
                    {
                        Held?.Invoke(this, EventArgs.Empty);
                    }

                    return;
                }
            }

            hold.Update(false, false, now());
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
}
