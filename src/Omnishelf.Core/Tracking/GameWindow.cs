namespace Omnishelf.Core.Tracking;

/// <summary>
/// One top-level window as the platform sees it: who owns it and how it is shown. Nothing about its
/// contents; the handle is only ever passed back to the platform to bring that window forward.
/// </summary>
public sealed record TopWindow(
    nint Handle,
    int ProcessId,
    bool Visible,
    bool Owned,
    bool ToolWindow,
    bool Cloaked,
    bool Minimized,
    int Width,
    int Height,
    bool FullScreen = false);

/// <summary>Picks the window to bring forward for a running game.</summary>
public static class GameWindow
{
    /// <summary>Smaller than this (in pixels, each side) is a helper or a hidden message window, not the game.</summary>
    public const int MinimumSide = 64;

    /// <summary>
    /// The game's main window: a visible, unowned, uncloaked, non-tool window of one of the game's
    /// processes. The largest one wins, so a splash or a crash reporter loses to the game itself; a
    /// minimised one counts only when there's nothing else (it is restored when brought forward).
    /// </summary>
    public static TopWindow? Pick(IEnumerable<TopWindow> windows, IReadOnlyCollection<int> processIds)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(processIds);
        if (processIds.Count == 0)
        {
            return null;
        }

        var candidates = windows
            .Where(w => w.Handle != 0 && processIds.Contains(w.ProcessId) && w.Visible && !w.Owned && !w.ToolWindow && !w.Cloaked)
            .ToList();

        return candidates
            .Where(w => !w.Minimized && w.Width >= MinimumSide && w.Height >= MinimumSide)
            .OrderByDescending(w => (long)w.Width * w.Height)
            .FirstOrDefault()
            ?? candidates.FirstOrDefault(w => w.Minimized);
    }

    /// <summary>
    /// Steam Big Picture: a window of Steam's processes that covers its whole screen. Steam's desktop
    /// window, even maximised, leaves the taskbar showing, so it never counts.
    /// </summary>
    public static TopWindow? PickFullScreen(IEnumerable<TopWindow> windows, IReadOnlyCollection<int> processIds)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(processIds);
        return windows.FirstOrDefault(w => w.Handle != 0 && processIds.Contains(w.ProcessId) && w.Visible && w.FullScreen
            && !w.Owned && !w.ToolWindow && !w.Cloaked && !w.Minimized);
    }

    /// <summary>Whether a window of one of these processes is showing (the game hasn't closed its window yet).</summary>
    public static bool AnyShowing(IEnumerable<TopWindow> windows, IReadOnlyCollection<int> processIds) =>
        Pick(windows, processIds) is not null;
}
