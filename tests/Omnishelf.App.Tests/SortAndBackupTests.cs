using System.Text;
using Omnishelf.App.Services;
using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class SortAndBackupTests
{
    private static GameTileViewModel Tile(string id, string title, DateTimeOffset? played = null, TimeSpan? playtime = null, DateTimeOffset? seen = null)
    {
        var src = AllSources.Create().First(s => s.Id == SourceId.Steam);
        var game = new DetectedGame(SourceId.Steam, id, title, @"C:\Games\" + id) { IsInstalled = true, LastPlayed = played };
        var result = new SourceResult(src, SourceStatus.Ok, new SourceProbe(true), [game], null, TimeSpan.Zero, []);
        return new GameTileViewModel(game, result, new GameStats(playtime ?? TimeSpan.Zero, 0, played, false) { FirstSeen = seen });
    }

    [Fact]
    public void The_launchers_own_playtime_wins_over_ours_and_sorts_most_played()
    {
        var ours = Tile("1", "Alpha", playtime: TimeSpan.FromHours(3));
        Assert.False(ours.PlayedFromLauncher);
        Assert.Equal(TimeSpan.FromHours(3), ours.Played);

        var steam = Tile("2", "Beta", playtime: TimeSpan.FromHours(1));
        steam = new GameTileViewModel(steam.Game with { PlaytimeMinutes = 600 }, steam.Result, steam.Stats);
        Assert.True(steam.PlayedFromLauncher);
        Assert.Equal(TimeSpan.FromHours(10), steam.Played);

        Assert.Equal([steam, ours], LibraryViewModel.Ordered([ours, steam], LibrarySort.MostPlayed));
    }

    [Fact]
    public void Each_order_puts_the_right_game_first_and_keeps_ties_in_name_order()
    {
        var now = DateTimeOffset.UtcNow;
        var a = Tile("1", "Alpha", played: now.AddDays(-5), playtime: TimeSpan.FromHours(40), seen: now.AddDays(-100));
        var b = Tile("2", "Beta", played: now.AddDays(-1), playtime: TimeSpan.FromHours(2), seen: now.AddDays(-50));
        var c = Tile("3", "Gamma", seen: now.AddDays(-1));
        var d = Tile("4", "Delta");
        GameTileViewModel[] byName = [a, b, d, c];

        Assert.Equal(byName, LibraryViewModel.Ordered(byName, LibrarySort.Name));
        Assert.Equal([b, a, d, c], LibraryViewModel.Ordered(byName, LibrarySort.LastPlayed));
        Assert.Equal([a, b, d, c], LibraryViewModel.Ordered(byName, LibrarySort.MostPlayed));
        Assert.Equal([c, b, a, d], LibraryViewModel.Ordered(byName, LibrarySort.RecentlyAdded));
    }

    [Theory]
    [InlineData("MostPlayed", LibrarySort.MostPlayed)]
    [InlineData("RecentlyAdded", LibrarySort.RecentlyAdded)]
    [InlineData("2", LibrarySort.Name)]
    [InlineData("mostplayed", LibrarySort.Name)]
    [InlineData("Name, MostPlayed", LibrarySort.Name)]
    [InlineData(null, LibrarySort.Name)]
    public void Only_a_known_order_name_is_kept(string? saved, LibrarySort expected) =>
        Assert.Equal(expected, LibraryViewModel.ParseSort(saved));

    [Fact]
    public void A_settings_file_round_trips_with_only_games_that_have_choices()
    {
        var stats = new Dictionary<GameKey, GameStats>
        {
            [new(SourceId.Steam, "570")] = new(TimeSpan.FromHours(3), 2, null, false, Favourite: true),
            [new(SourceId.Gog, "1207658924")] = new(TimeSpan.Zero, 0, null, true),
            [new(SourceId.Epic, "Fortnite")] = new(TimeSpan.Zero, 0, null, false) { CustomTitle = "My game" },
            [new(SourceId.Steam, "10")] = new(TimeSpan.FromHours(9), 4, null, false),
        };

        var json = SettingsBackup.Write(false, true, LibrarySort.MostPlayed, ["ea"], stats);
        Assert.DoesNotContain("\"10\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("seconds", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sessions", json, StringComparison.OrdinalIgnoreCase);

        var back = SettingsBackup.Parse(Encoding.UTF8.GetBytes(json));
        Assert.NotNull(back);
        Assert.False(back.ShowOwnedGames);
        Assert.True(back.MergeDuplicates);
        Assert.DoesNotContain("tvModePreview", json, StringComparison.Ordinal);
        Assert.Equal(LibrarySort.MostPlayed, back.Sort);
        Assert.Equal(["ea"], back.DisabledSources);
        Assert.Equal(3, back.Games.Count);
        Assert.Equal(0, back.Skipped);
        Assert.Contains(back.Games, g => g.Key.ExternalId == "570" && g.Favourite && !g.Hidden);
        Assert.Contains(back.Games, g => g.Key.Source == SourceId.Gog && g.Hidden);
        Assert.Contains(back.Games, g => g.Title == "My game");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"format":"something-else","version":1}""")]
    [InlineData("""{"format":"omnishelf-settings","version":2}""")]
    [InlineData("""{"format":"omnishelf-settings"}""")]
    public void Anything_but_a_settings_file_is_refused(string text) =>
        Assert.Null(SettingsBackup.Parse(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Bad_values_are_ignored_and_bad_games_skipped()
    {
        var text = """
            {"format":"omnishelf-settings","version":1,
             "settings":{"showOwnedGames":"yes","sort":"Fastest","disabledSources":["steam","C:\\Windows",3,"steam"],"window":"0,0,10,10"},
             "games":[
               {"source":"steam","id":"570","favourite":true},
               {"source":"steam","id":"../../x","favourite":true},
               {"source":"manual","id":"C:\\evil.exe"},
               {"source":"nope","id":"1"},
               {"source":"gog","id":"1","title":"\u202E\u200B"},
               {"source":"gog","id":"2","title":5},
               "junk"
             ]}
            """;
        var back = SettingsBackup.Parse(Encoding.UTF8.GetBytes(text));
        Assert.NotNull(back);
        Assert.Null(back.ShowOwnedGames);
        Assert.Null(back.Sort);
        Assert.Equal(["steam"], back.DisabledSources);
        Assert.Equal("570", Assert.Single(back.Games).Key.ExternalId);
        Assert.Equal(6, back.Skipped);
    }

    [Fact]
    public void A_file_over_the_size_cap_is_refused_unread()
    {
        var big = new MemoryStream(new byte[SettingsBackup.MaxBytes + 10]);
        Assert.Null(SettingsBackup.Read(big));
    }

    [Fact]
    public void A_long_title_is_cut_to_the_usual_length()
    {
        var text = $$"""{"format":"omnishelf-settings","version":1,"games":[{"source":"steam","id":"570","title":"{{new string('a', 5000)}}"}]}""";
        var back = SettingsBackup.Parse(Encoding.UTF8.GetBytes(text));
        Assert.Equal(TitleSanitizer.MaxLength, Assert.Single(back!.Games).Title!.Length);
    }
}
