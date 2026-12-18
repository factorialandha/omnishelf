using System.Diagnostics;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Library;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>
/// The "opens fast" claim, checked on every build: a full rescan of a 500-game PC (every launcher read,
/// then the library file updated) must finish within 5 seconds. The machine is synthetic, so this measures
/// our parsing and saving, not a real disk; the app logs real timings to timings.txt.
/// </summary>
public sealed class RescanSpeedTests
{
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_500_game_rescan_takes_under_five_seconds()
    {
        var m = Fixtures.FullMachine();
        for (var i = 0; i < 400; i++)
        {
            var id = (100_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            m.File($@"{Fixtures.SteamRoot}\steamapps\appmanifest_{id}.acf", Fixtures.Acf(id, $"Synthetic Game {i}", $"Synthetic {i}", 4));
        }

        for (var i = 0; i < 50; i++)
        {
            var id = (2_000_000_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var key = $@"SOFTWARE\GOG.com\Games\{id}";
            var path = $@"C:\GOG Games\Synthetic {i}";
            m.Reg(RegistryHive.LocalMachine, key, "gameID", id, RegistryView.Registry32);
            m.Reg(RegistryHive.LocalMachine, key, "gameName", $"GOG Synthetic {i}", RegistryView.Registry32);
            m.Reg(RegistryHive.LocalMachine, key, "path", path, RegistryView.Registry32);
            m.File($@"{path}\goggame-{id}.info", $$"""{"gameId":"{{id}}","rootGameId":"{{id}}","name":"GOG Synthetic {{i}}","playTasks":[{"isPrimary":true,"type":"FileTask","path":"game.exe"}]}""");
        }

        for (var i = 0; i < 50; i++)
        {
            m.File($@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests\S{i}.item",
                Fixtures.EpicItem($"Synth{i}", $"Epic Synthetic {i}", $@"C:\Games\Synth{i}", $"ns{i}", $"item{i}", "[\"public\",\"games\",\"applications\"]"));
        }

        var file = Path.Combine(Path.GetTempPath(), $"omnishelf-speed-{Guid.NewGuid():N}.db");
        try
        {
            using var store = LibraryStore.Open(file);
            var ct = TestContext.Current.CancellationToken;

            // Once to warm up (JIT, first SQLite open), as the app has by its second scan; then timed.
            await RescanAsync(m, store, ct);
            var clock = Stopwatch.StartNew();
            var found = await RescanAsync(m, store, ct);
            clock.Stop();

            Assert.True(found >= 500, $"Only {found} games were found; the synthetic machine should have 500 or more.");
            Assert.True(clock.Elapsed < Budget, $"A {found}-game rescan took {clock.Elapsed.TotalMilliseconds:0} ms, over the {Budget.TotalSeconds:0} s budget.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    private static async Task<int> RescanAsync(FakeRawHost m, LibraryStore store, CancellationToken ct)
    {
        var results = await new DetectionRunner(m, includeOwned: true).RunAllAsync(AllSources.Create(), ct);
        var games = results.SelectMany(r => r.Games).ToList();
        store.SyncDetected(games, DateTimeOffset.UtcNow);
        return games.Count;
    }
}
