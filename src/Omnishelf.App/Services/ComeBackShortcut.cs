namespace Omnishelf.App.Services;

/// <summary>What <see cref="ComeBackShortcut"/> needs from Windows. The real one is <see cref="WindowsComeBackAccess"/>.</summary>
internal interface IComeBackAccess
{
    nint ForegroundWindow();

    int ProcessOf(nint hwnd);

    bool IsElevated(nint hwnd);

    bool AltIsDown();

    void TapAlt();

    bool BringForward(nint hwnd);
}

internal sealed class WindowsComeBackAccess : IComeBackAccess
{
    public nint ForegroundWindow() => Platform.Windows.WindowsComeBack.ForegroundWindow();

    public int ProcessOf(nint hwnd) => Platform.Windows.WindowsComeBack.ProcessOf(hwnd);

    public bool IsElevated(nint hwnd) => Platform.Windows.WindowsComeBack.IsElevated(hwnd);

    public bool AltIsDown() => Platform.Windows.WindowsComeBack.AltIsDown();

    public void TapAlt() => Platform.Windows.WindowsComeBack.TapAlt();

    public bool BringForward(nint hwnd) => Platform.Windows.WindowsForeground.BringForward(hwnd);
}

/// <summary>What one use of the shortcut did, for timings.txt and tests.</summary>
public enum ComeBackOutcome
{
    /// <summary>The shortcut is switched off, or TV mode isn't on: nothing happened.</summary>
    Off,

    /// <summary>Omnishelf was already in front.</summary>
    AlreadyInFront,

    /// <summary>Something other than the game is in front (a browser, a chat app, Game Bar, a UAC prompt): only asked, so the taskbar flashes.</summary>
    NotOverGame,

    /// <summary>The game runs elevated: only asked.</summary>
    Elevated,

    /// <summary>A real Alt key is held: only asked.</summary>
    AltHeld,

    /// <summary>Omnishelf is in front.</summary>
    Returned,

    /// <summary>Windows still said no after the Alt tap.</summary>
    Refused,
}

/// <summary>
/// TV mode: holding View + Menu over a game Omnishelf started brings Omnishelf back in front. Windows only
/// lets a background program take the foreground just after keyboard input, so one Alt tap is sent first,
/// and only when all of these hold: the shortcut is on, TV mode is on, the game Omnishelf started is the
/// window in front, it isn't elevated, and no real Alt key is down. Otherwise Omnishelf only asks, and
/// Windows flashes its taskbar button. Only Omnishelf's own window is ever brought forward.
/// </summary>
internal sealed class ComeBackShortcut(IComeBackAccess windows, Func<bool> shortcutOn, Func<bool> tvMode, Action<ComeBackOutcome>? log = null)
{
    public ComeBackOutcome Return(nint ourWindow, IReadOnlyCollection<int> gameProcessIds)
    {
        var outcome = Decide(ourWindow, gameProcessIds);
        log?.Invoke(outcome);
        return outcome;
    }

    private ComeBackOutcome Decide(nint ourWindow, IReadOnlyCollection<int> gameProcessIds)
    {
        if (!shortcutOn() || !tvMode() || ourWindow == 0)
        {
            return ComeBackOutcome.Off;
        }

        // Every check is about this one window; if another comes in front before the tap, it only asks.
        var front = windows.ForegroundWindow();
        if (front == ourWindow)
        {
            return ComeBackOutcome.AlreadyInFront;
        }

        ComeBackOutcome AskOnly(ComeBackOutcome why)
        {
            windows.BringForward(ourWindow);
            return why;
        }

        if (front == 0 || !gameProcessIds.Contains(windows.ProcessOf(front)))
        {
            return AskOnly(ComeBackOutcome.NotOverGame);
        }

        if (windows.IsElevated(front))
        {
            return AskOnly(ComeBackOutcome.Elevated);
        }

        if (windows.AltIsDown())
        {
            return AskOnly(ComeBackOutcome.AltHeld);
        }

        if (windows.ForegroundWindow() != front)
        {
            return AskOnly(ComeBackOutcome.NotOverGame);
        }

        windows.TapAlt();
        return windows.BringForward(ourWindow) ? ComeBackOutcome.Returned : ComeBackOutcome.Refused;
    }
}
