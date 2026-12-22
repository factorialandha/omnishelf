using Omnishelf.App.Services;
using Omnishelf.App.ViewModels;
using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>Closing Omnishelf (or losing it to a crash) while a game runs keeps the playtime so far.</summary>
[Collection("App folders")]
public sealed class RunningPlaytimeTests : IDisposable
{
    private static readonly DetectedGame Game = new(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");

    private readonly string realRoot = AppData.Root;
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-playtime-").FullName;

    public RunningPlaytimeTests()
    {
        AppData.Root = folder;
        using var store = OpenStore();
        store.SyncDetected([Game], DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        AppData.Root = realRoot;
        Directory.Delete(folder, recursive: true);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Processes : IProcessSnapshot
    {
        public IReadOnlyList<RunningProcess> Capture() => [new(42, Game.InstallPath + @"\dota2.exe", null)];
    }

    private LibraryStore OpenStore() => LibraryStore.Open(Path.Combine(folder, "library.db"));

    private GameStats Stats()
    {
        using var store = OpenStore();
        return store.Stats()[GameKey.Of(Game)];
    }

    /// <summary>A tracker whose game has been running since the clock's start.</summary>
    private static (SessionTracker Tracker, Clock Clock) Running()
    {
        var clock = new Clock();
        var tracker = new SessionTracker(new Processes(), clock);
        tracker.Begin(Game);
        tracker.Poll();
        return (tracker, clock);
    }

    [Fact]
    public void Closing_while_a_game_runs_saves_its_playtime_once()
    {
        var (tracker, clock) = Running();
        var vm = new LibraryViewModel();
        vm.SaveRunning(tracker.Active);
        clock.Now += TimeSpan.FromMinutes(42);
        tracker.Poll();
        vm.SaveRunning(tracker.Active);

        vm.Dispose();
        vm.Dispose(); // ShutdownRequested, then Exit.

        var stats = Stats();
        Assert.Equal(TimeSpan.FromMinutes(42), stats.Played);
        Assert.Equal(1, stats.Sessions);
    }

    [Fact]
    public void A_running_games_playtime_is_in_the_library_file_before_anything_closes()
    {
        var (tracker, clock) = Running();
        clock.Now += TimeSpan.FromMinutes(10);
        tracker.Poll();
        using var vm = new LibraryViewModel();
        vm.SaveRunning(tracker.Active);

        Assert.Equal(TimeSpan.FromMinutes(10), Stats().Played);
    }
}
