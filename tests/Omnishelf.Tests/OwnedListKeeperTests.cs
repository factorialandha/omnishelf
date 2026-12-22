using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Sources.Steam;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>The last good list of games that aren't installed, kept for when a launcher changes its files.</summary>
public sealed class OwnedListKeeperTests : IDisposable
{
    private static readonly DateTimeOffset Day1 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string folder = Path.Combine(Path.GetTempPath(), $"omnishelf-owned-{Guid.NewGuid():N}");

    private OwnedListKeeper Keeper => new(new AccountImportStore(folder));

    private string SteamFile => new AccountImportStore(folder).PathFor(SourceId.Steam);

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static DetectedGame Game(int id, bool installed) =>
        new(SourceId.Steam, id.ToString(System.Globalization.CultureInfo.InvariantCulture), $"Game {id}", installed ? $@"C:\Steam\steamapps\common\{id}" : null) { IsInstalled = installed };

    private static SourceResult Steam(int installed, int owned, string? error = null) =>
        new(new SteamSource(), SourceStatus.Ok, new SourceProbe(true),
            [.. Enumerable.Range(1, installed).Select(i => Game(i, true)), .. Enumerable.Range(100, owned).Select(i => Game(i, false))],
            null, TimeSpan.Zero, []) { OwnedError = error };

    [Fact]
    public void A_failed_read_shows_the_last_good_list()
    {
        var good = Keeper.Apply(Steam(2, 10), includeOwned: true, Day1);
        Assert.Equal(OwnedLoss.None, good.OwnedLoss);

        var lost = Keeper.Apply(Steam(2, 0, "FormatException"), includeOwned: true, Day1.AddDays(3));
        Assert.Equal(OwnedLoss.Failed, lost.OwnedLoss);
        Assert.Equal(Day1, lost.OwnedListFrom);
        Assert.Equal(12, lost.Games.Count);
        Assert.Equal(2, lost.Games.Count(g => g.IsInstalled));

        // The list survives any number of failed reads, and a good read ends it.
        Assert.Equal(12, Keeper.Apply(Steam(2, 0, "FormatException"), includeOwned: true, Day1.AddDays(9)).Games.Count);
        var back = Keeper.Apply(Steam(2, 11), includeOwned: true, Day1.AddDays(10));
        Assert.Equal(OwnedLoss.None, back.OwnedLoss);
        Assert.Null(back.OwnedListFrom);
        Assert.Equal(13, back.Games.Count);
    }

    [Fact]
    public void A_failed_read_with_nothing_saved_says_so_and_keeps_the_installed_games()
    {
        var lost = Keeper.Apply(Steam(2, 0, "FormatException"), includeOwned: true, Day1);
        Assert.Equal(OwnedLoss.Failed, lost.OwnedLoss);
        Assert.Null(lost.OwnedListFrom);
        Assert.Equal(2, lost.Games.Count);
        Assert.False(File.Exists(SteamFile));
    }

    [Fact]
    public void A_list_that_is_suddenly_empty_is_a_loss_but_a_few_games_gone_is_not()
    {
        Keeper.Apply(Steam(2, OwnedListKeeper.EmptyLossAt), includeOwned: true, Day1);
        var lost = Keeper.Apply(Steam(2, 0), includeOwned: true, Day1.AddDays(1));
        Assert.Equal(OwnedLoss.Empty, lost.OwnedLoss);
        Assert.Equal(2 + OwnedListKeeper.EmptyLossAt, lost.Games.Count);

        Keeper.Forget(SourceId.Steam);
        Keeper.Apply(Steam(2, OwnedListKeeper.EmptyLossAt - 1), includeOwned: true, Day1);
        var fewer = Keeper.Apply(Steam(2, 0), includeOwned: true, Day1.AddDays(1));
        Assert.Equal(OwnedLoss.None, fewer.OwnedLoss);
        Assert.Equal(2, fewer.Games.Count);
    }

    [Fact]
    public void Installing_every_game_is_not_a_loss()
    {
        Keeper.Apply(Steam(0, 10), includeOwned: true, Day1);
        var all = Steam(0, 0) with { Games = [.. Enumerable.Range(100, 10).Select(i => Game(i, true))] };
        Assert.Equal(OwnedLoss.None, Keeper.Apply(all, includeOwned: true, Day1).OwnedLoss);
    }

    [Fact]
    public void Turning_owned_games_off_deletes_the_list()
    {
        Keeper.Apply(Steam(2, 10), includeOwned: true, Day1);
        Assert.True(File.Exists(SteamFile));
        Assert.Equal(2, Keeper.Apply(Steam(2, 0), includeOwned: false, Day1).Games.Count);
        Assert.False(File.Exists(SteamFile));
    }

    [Fact]
    public void An_unchanged_list_is_written_once_a_day()
    {
        Keeper.Apply(Steam(2, 10), includeOwned: true, Day1);
        Keeper.Apply(Steam(2, 10), includeOwned: true, Day1.AddHours(2));
        Assert.Equal(Day1, new AccountImportStore(folder).Load(SourceId.Steam)!.ImportedAt);
        Keeper.Apply(Steam(2, 10), includeOwned: true, Day1.AddDays(1));
        Assert.Equal(Day1.AddDays(1), new AccountImportStore(folder).Load(SourceId.Steam)!.ImportedAt);
    }

    [Fact]
    public void A_damaged_saved_list_and_a_failed_or_absent_launcher_change_nothing()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(SteamFile, "{ not json");
        Assert.Equal(2, Keeper.Apply(Steam(2, 0, "FormatException"), includeOwned: true, Day1).Games.Count);

        Keeper.Apply(Steam(2, 10), includeOwned: true, Day1);
        var absent = Steam(0, 0) with { Status = SourceStatus.NotInstalled };
        Assert.Same(absent, Keeper.Apply(absent, includeOwned: true, Day1));
    }
}
