using Omnishelf.Core.Host;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Tracking;

/// <summary>One running process as the platform sees it. Path and package come from a limited-rights query only.</summary>
public sealed record RunningProcess(int Id, string? ImagePath, string? PackageFamilyName);

/// <summary>Lists running processes. Read-only: the tracker never opens a process for more than its image name.</summary>
public interface IProcessSnapshot
{
    IReadOnlyList<RunningProcess> Capture();
}

public enum SessionState
{
    /// <summary>Launched; no process from the game's folder or package seen yet.</summary>
    Starting,

    /// <summary>At least one matching process is running.</summary>
    Running,

    /// <summary>Was running and every matching process has gone.</summary>
    Closed,

    /// <summary>No matching process appeared within <see cref="SessionTracker.StartupWindow"/>.</summary>
    Failed,
}

/// <summary>A launch being watched. Playtime counts from the first matching process to the last time one was seen.</summary>
public sealed class PlaySession
{
    internal PlaySession(DetectedGame game, DateTimeOffset launchedAt, TimeSpan startupWindow)
    {
        Game = game;
        LaunchedAt = launchedAt;
        StartupWindow = startupWindow;
    }

    /// <summary>How long the game may take to appear before the session counts as failed.</summary>
    public TimeSpan StartupWindow { get; }

    public DetectedGame Game { get; }
    public DateTimeOffset LaunchedAt { get; }
    public SessionState State { get; internal set; } = SessionState.Starting;
    public DateTimeOffset? FirstSeen { get; internal set; }
    public DateTimeOffset? LastSeen { get; internal set; }
    public bool IsActive => State is SessionState.Starting or SessionState.Running;

    /// <summary>The game's processes seen at the last poll (empty until it runs). Used to find its window.</summary>
    public IReadOnlyList<int> ProcessIds { get; internal set; } = [];

    public TimeSpan Played => FirstSeen is { } f && LastSeen is { } l ? l - f : TimeSpan.Zero;

    internal int Misses { get; set; }
}

/// <summary>
/// Watches launched games by process: any process whose image is inside the game's install folder,
/// or (Xbox / Store games) whose package family matches. Polls every 2 s after a launch until
/// the game is seen, every 5 s for the rest of the first two minutes, then every 30 s.
/// Uses <see cref="TimeProvider"/> so tests drive the clock.
/// </summary>
public sealed class SessionTracker(IProcessSnapshot snapshot, TimeProvider time)
{
    public static readonly TimeSpan StartupWindow = TimeSpan.FromMinutes(2);

    /// <summary>Startup window when the user finishes the launch in the launcher (Battle.net's Play button).</summary>
    public static readonly TimeSpan UserStartWindow = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Poll interval just after a launch, until the game is seen: short, so a game closed again while it is
    /// still loading is noticed rather than waited for until <see cref="StartupWindow"/> ends.
    /// </summary>
    public static readonly TimeSpan StartingPoll = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan FastPoll = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan SlowPoll = TimeSpan.FromSeconds(30);

    /// <summary>Poll interval while a long-window session (user presses Play) is still waiting to start.</summary>
    public static readonly TimeSpan WaitingPoll = TimeSpan.FromSeconds(15);

    /// <summary>Polls in a row with no matching process before a running game counts as closed (covers launcher relaunches).</summary>
    public const int MissesBeforeClosed = 2;

    private readonly List<PlaySession> sessions = [];
    private readonly Lock gate = new();

    /// <summary>Completed by <see cref="Begin"/>, so a launch cuts a slow wait short instead of sitting out the rest of it.</summary>
    private TaskCompletionSource launched = NewSignal();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<PlaySession> Active
    {
        get
        {
            lock (gate)
            {
                return [.. sessions];
            }
        }
    }

    /// <summary>Start watching a game just launched. A second launch of a game already watched returns the existing session.</summary>
    public PlaySession Begin(DetectedGame game, TimeSpan? startupWindow = null)
    {
        lock (gate)
        {
            var existing = sessions.Find(s => s.Game.Source == game.Source && s.Game.ExternalId == game.ExternalId);
            if (existing is not null)
            {
                return existing;
            }

            var session = new PlaySession(game, time.GetUtcNow(), startupWindow ?? StartupWindow);
            sessions.Add(session);
            launched.TrySetResult();
            return session;
        }
    }

    /// <summary>
    /// The user gave up on a game that has not started: stop watching it. A game already running is
    /// left alone so its playtime still counts. Returns the session that was dropped, if any.
    /// </summary>
    public PlaySession? StopWaiting(DetectedGame game)
    {
        lock (gate)
        {
            var waiting = sessions.Find(s => s.State == SessionState.Starting && s.Game.Source == game.Source && s.Game.ExternalId == game.ExternalId);
            if (waiting is not null)
            {
                waiting.State = SessionState.Failed;
                sessions.Remove(waiting);
            }

            return waiting;
        }
    }

    /// <summary>How long until the next poll should run.</summary>
    public TimeSpan NextDelay
    {
        get
        {
            var now = time.GetUtcNow();
            lock (gate)
            {
                if (sessions.Exists(s => s.State == SessionState.Starting && now - s.LaunchedAt < StartupWindow))
                {
                    return StartingPoll;
                }

                if (sessions.Exists(s => now - s.LaunchedAt < StartupWindow))
                {
                    return FastPoll;
                }

                return sessions.Exists(s => s.State == SessionState.Starting && now - s.LaunchedAt < s.StartupWindow) ? WaitingPoll : SlowPoll;
            }
        }
    }

    /// <summary>Take one snapshot and advance every session. Returns sessions whose state changed; finished ones are dropped.</summary>
    public IReadOnlyList<PlaySession> Poll()
    {
        lock (gate)
        {
            if (sessions.Count == 0)
            {
                return [];
            }
        }

        var processes = snapshot.Capture();
        var now = time.GetUtcNow();
        var changed = new List<PlaySession>();
        lock (gate)
        {
            foreach (var s in sessions)
            {
                var before = s.State;
                var ids = processes.Where(p => Matches(s.Game, p)).Select(p => p.Id).ToArray();
                if (ids.Length > 0)
                {
                    s.ProcessIds = ids;
                    s.FirstSeen ??= now;
                    s.LastSeen = now;
                    s.Misses = 0;
                    s.State = SessionState.Running;
                }
                else if (s.State == SessionState.Running && ++s.Misses >= MissesBeforeClosed)
                {
                    s.State = SessionState.Closed;
                }
                else if (s.State == SessionState.Starting && now - s.LaunchedAt >= s.StartupWindow)
                {
                    s.State = SessionState.Failed;
                }

                if (s.State != before)
                {
                    changed.Add(s);
                }
            }

            sessions.RemoveAll(s => !s.IsActive);
        }

        return changed;
    }

    /// <summary>
    /// Poll until cancelled, reporting each state change, then (after every poll) the sessions running now,
    /// so their playtime can be saved before they end. Both are called on the polling thread.
    /// </summary>
    public async Task RunAsync(Action<PlaySession> onChange, CancellationToken ct, Action<IReadOnlyList<PlaySession>>? onRunning = null)
    {
        ArgumentNullException.ThrowIfNull(onChange);
        while (!ct.IsCancellationRequested)
        {
            await WaitForNextPollAsync(ct).ConfigureAwait(false);
            foreach (var s in Poll())
            {
                onChange(s);
            }

            onRunning?.Invoke([.. Active.Where(s => s.State == SessionState.Running)]);
        }
    }

    /// <summary>
    /// Waits out the current interval. A game launched meanwhile restarts the wait at the short interval:
    /// otherwise the first check could come 30 s later, and a game closed before it would never be seen.
    /// </summary>
    private async Task WaitForNextPollAsync(CancellationToken ct)
    {
        while (true)
        {
            Task signal;
            lock (gate)
            {
                if (launched.Task.IsCompleted)
                {
                    launched = NewSignal();
                }

                signal = launched.Task;
            }

            using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(NextDelay, time, cut.Token);
            if (await Task.WhenAny(delay, signal).ConfigureAwait(false) == delay)
            {
                await delay.ConfigureAwait(false);
                return;
            }

            await cut.CancelAsync().ConfigureAwait(false);
        }
    }

    internal static bool Matches(DetectedGame game, RunningProcess p)
    {
        if (game.Source == SourceId.Xbox)
        {
            return p.PackageFamilyName is not null
                && string.Equals(p.PackageFamilyName, game.ExternalId, StringComparison.OrdinalIgnoreCase);
        }

        var root = WinPath.Canonicalize(game.InstallPath);
        var image = WinPath.Canonicalize(p.ImagePath);

        // A game the user added is only its own file: other programs in its folder aren't the game.
        if (game.Source == SourceId.Manual)
        {
            return image is not null && WinPath.Canonicalize(game.GetExtra("exe")) is { } exe
                && string.Equals(image, exe, StringComparison.OrdinalIgnoreCase);
        }

        // A drive root as an install folder would match every process on the drive.
        if (root is null || image is null || WinPath.GetDirectoryName(root) is null)
        {
            return false;
        }

        return WinPath.IsUnder(image, root);
    }
}
