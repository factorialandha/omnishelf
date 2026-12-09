using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Xunit;

namespace Omnishelf.Tests;

public sealed class GameWindowTests
{
    private static TopWindow W(nint handle, int pid, int w = 1920, int h = 1080, bool owned = false, bool tool = false, bool cloaked = false, bool minimized = false) =>
        new(handle, pid, Visible: true, owned, tool, cloaked, minimized, w, h);

    [Fact]
    public void The_largest_plain_window_of_the_game_wins()
    {
        var picked = GameWindow.Pick(
        [
            W(1, 10, 400, 300), // splash
            W(2, 10),           // the game
            W(3, 99),           // someone else's, bigger or not
            W(4, 11, 2560, 1440, owned: true),
            W(5, 11, 2560, 1440, tool: true),
            W(6, 11, 2560, 1440, cloaked: true),
            W(7, 11, 10, 10),
        ], [10, 11]);
        Assert.Equal(2, picked?.Handle);
    }

    [Fact]
    public void A_minimised_window_counts_only_when_nothing_else_does()
    {
        Assert.Equal(1, GameWindow.Pick([W(1, 10, minimized: true, w: 160, h: 28)], [10])?.Handle);
        Assert.Equal(2, GameWindow.Pick([W(1, 10, minimized: true), W(2, 10, 800, 600)], [10])?.Handle);
    }

    [Fact]
    public void No_processes_or_no_windows_pick_nothing()
    {
        Assert.Null(GameWindow.Pick([W(1, 10)], []));
        Assert.Null(GameWindow.Pick([], [10]));
        Assert.Null(GameWindow.Pick([W(0, 10)], [10]));
    }

    private sealed class Snapshot : IProcessSnapshot
    {
        public List<RunningProcess> Running { get; } = [];

        public IReadOnlyList<RunningProcess> Capture() => [.. Running];
    }

    [Fact]
    public void The_tracker_keeps_the_ids_of_the_games_processes()
    {
        var procs = new Snapshot();
        var tracker = new SessionTracker(procs, TimeProvider.System);
        var s = tracker.Begin(new DetectedGame(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta"));
        Assert.Empty(s.ProcessIds);

        procs.Running.Add(new RunningProcess(42, @"C:\Steam\steamapps\common\dota 2 beta\game\bin\win64\dota2.exe", null));
        procs.Running.Add(new RunningProcess(7, @"C:\Steam\steam.exe", null));
        tracker.Poll();
        Assert.Equal([42], s.ProcessIds);

        // The launcher stub hands over to the real game under a new id.
        procs.Running.RemoveAt(0);
        procs.Running.Add(new RunningProcess(43, @"C:\Steam\steamapps\common\dota 2 beta\game\bin\win64\dota2.exe", null));
        tracker.Poll();
        Assert.Equal([43], s.ProcessIds);
    }
}
