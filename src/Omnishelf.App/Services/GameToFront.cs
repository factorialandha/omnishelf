using Omnishelf.Core.Tracking;

namespace Omnishelf.App.Services;

/// <summary>What <see cref="GameToFront"/> needs from Windows. The real one is <see cref="WindowsForegroundAccess"/>.</summary>
internal interface IForegroundAccess
{
    IReadOnlyList<TopWindow> Windows();

    int ForegroundProcessId();

    bool IsForeground(nint hwnd);

    bool ShellIsForeground();

    bool BringForward(nint hwnd);
}

internal sealed class WindowsForegroundAccess : IForegroundAccess
{
    public IReadOnlyList<TopWindow> Windows() => Platform.Windows.WindowsForeground.TopLevelWindows();

    public int ForegroundProcessId() => Platform.Windows.WindowsForeground.ForegroundProcessId();

    public bool IsForeground(nint hwnd) => Platform.Windows.WindowsForeground.IsForeground(hwnd);

    public bool ShellIsForeground() => Platform.Windows.WindowsForeground.ShellIsForeground();

    public bool BringForward(nint hwnd) => Platform.Windows.WindowsForeground.BringForward(hwnd);
}

/// <summary>
/// TV mode: once a game Omnishelf started is running, its window is brought in front of Omnishelf (and of
/// a launcher client that opened over it); once its windows close, Omnishelf comes back in front.
/// <para>
/// Only what Windows allows: Omnishelf may hand the foreground to another window while it is itself in
/// front, and take it back when nothing (the desktop) or the game's own launcher is in front. If the user
/// has moved on to anything else, it is left alone. Nothing is ever forced, hooked or made topmost.
/// </para>
/// </summary>
internal sealed class GameToFront(IForegroundAccess windows, TimeProvider time, Func<nint> ourWindow)
{
    /// <summary>How long after the game is first seen running to keep trying to bring its window forward.</summary>
    public static readonly TimeSpan PushFor = TimeSpan.FromSeconds(30);

    /// <summary>How often to look, while a game is being handed over or watched.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    /// <summary>Looks in a row without any game window before the game counts as closed (a restart flickers).</summary>
    public const int MissesBeforeBack = 4;

    private enum Phase
    {
        Idle,
        Pushing,
        Watching,
    }

    private Phase phase = Phase.Idle;
    private PlaySession? session;
    private Func<IReadOnlyCollection<int>> watchedProcesses = () => [];
    private Func<IReadOnlyList<TopWindow>, IReadOnlyCollection<int>, TopWindow?> pick = GameWindow.Pick;
    private Func<IReadOnlyCollection<int>> launcherProcesses = () => [];
    private DateTimeOffset pushUntil;
    private bool seenWindow;
    private int misses;

    /// <summary>True while a game is being handed the foreground or watched; the caller ticks every <see cref="Interval"/>.</summary>
    public bool IsBusy => phase != Phase.Idle;

    /// <summary>Set when the game has closed and Omnishelf should come back (restore the TV window, then call <see cref="TakeBack"/>).</summary>
    public event EventHandler? ComeBack;

    /// <summary>A game Omnishelf launched in TV mode is now running: hand it the foreground.</summary>
    public void Start(PlaySession running, Func<IReadOnlyCollection<int>>? launcherIds = null)
    {
        ArgumentNullException.ThrowIfNull(running);
        session = running;
        watchedProcesses = () => running.ProcessIds;
        pick = GameWindow.Pick;
        launcherProcesses = launcherIds ?? (() => []);
        pushUntil = time.GetUtcNow() + PushFor;
        seenWindow = false;
        misses = 0;
        phase = Phase.Pushing;
        Tick();
    }

    /// <summary>
    /// A part of Steam Omnishelf opened in TV mode (Big Picture, SteamVR): watched like a game. Its
    /// window is found among <paramref name="processes"/> by <paramref name="window"/>; once it has shown
    /// and then gone, Omnishelf comes back, over the desktop or <paramref name="launcherIds"/> only.
    /// </summary>
    public void StartApp(
        Func<IReadOnlyCollection<int>> processes,
        Func<IReadOnlyList<TopWindow>, IReadOnlyCollection<int>, TopWindow?> window,
        Func<IReadOnlyCollection<int>>? launcherIds = null)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(window);
        session = null;
        watchedProcesses = processes;
        pick = window;
        launcherProcesses = launcherIds ?? (() => []);
        pushUntil = time.GetUtcNow() + PushFor;
        seenWindow = false;
        misses = 0;
        phase = Phase.Pushing;
        Tick();
    }

    /// <summary>TV mode ended, or another game started: forget this one.</summary>
    public void Stop()
    {
        phase = Phase.Idle;
        session = null;
        watchedProcesses = () => [];
    }

    /// <summary>The tracker says the game has closed. If it wasn't noticed already, come back now.</summary>
    public void SessionClosed(PlaySession closed)
    {
        if (phase != Phase.Idle && ReferenceEquals(closed, session))
        {
            Back();
        }
    }

    public void Tick()
    {
        if (phase == Phase.Idle)
        {
            return;
        }

        var ids = watchedProcesses();
        var all = windows.Windows();
        var gameWindow = pick(all, ids);
        var gameInFront = ids.Contains(windows.ForegroundProcessId());

        if (phase == Phase.Pushing)
        {
            if (gameInFront)
            {
                phase = Phase.Watching;
            }
            else if (gameWindow is not null && windows.IsForeground(ourWindow()) && windows.BringForward(gameWindow.Handle))
            {
                phase = Phase.Watching;
            }
            else if (time.GetUtcNow() >= pushUntil)
            {
                // Something else is in front (the user's choice, or a launcher Windows won't let us move): leave it.
                phase = Phase.Watching;
            }
        }

        if (phase != Phase.Watching)
        {
            return;
        }

        if (gameWindow is not null)
        {
            seenWindow = true;
            misses = 0;
        }
        else if (seenWindow && ++misses >= MissesBeforeBack)
        {
            Back();
        }
    }

    private void Back()
    {
        phase = Phase.Idle;
        session = null;
        watchedProcesses = () => [];
        ComeBack?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Brings Omnishelf back in front, but only over the desktop or the game's own launcher client, so
    /// it never jumps over something the user went to on purpose. Returns whether it is now in front.
    /// </summary>
    public bool TakeBack()
    {
        var ours = ourWindow();
        if (windows.IsForeground(ours))
        {
            return true;
        }

        var front = windows.ForegroundProcessId();
        if (!windows.ShellIsForeground() && !launcherProcesses().Contains(front))
        {
            return false;
        }

        return windows.BringForward(ours);
    }
}
