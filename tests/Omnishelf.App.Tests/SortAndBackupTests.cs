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

        var json = Encoding.UTF8.GetString(SettingsBackup.Export(false, true, LibrarySort.MostPlayed, ["ea"], stats).Bytes!);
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

    // ---- Every export can be imported again (the reader's limits: 2 MiB and 20,000 games) -------------

    private static GameStats Chosen(int i, string? title = null) =>
        new(TimeSpan.Zero, 0, null, Hidden: i % 3 == 1, Favourite: i % 3 != 1) { CustomTitle = title };

    private static Dictionary<GameKey, GameStats> Games(int count, Func<int, string?>? title = null) =>
        Enumerable.Range(1, count).ToDictionary(
            i => new GameKey(SourceId.Steam, i.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            i => Chosen(i, title?.Invoke(i)));

    private static SettingsBackupData Import(byte[] bytes) => SettingsBackup.Read(new MemoryStream(bytes)) ?? throw new Xunit.Sdk.XunitException("the file was refused");

    [Fact]
    public void Every_choice_and_setting_round_trips_including_unicode_titles()
    {
        var titles = new[] { "ゼルダの伝説", "Pokémon Légendes", "Ελληνικά", "مرحبا", "🎮 Night Shift", "👩‍🚀 Space", "Café\"Quotes\"", new string('ж', TitleSanitizer.MaxLength) };
        var stats = new Dictionary<GameKey, GameStats>
        {
            [new(SourceId.Steam, "570")] = new(TimeSpan.Zero, 0, null, false, Favourite: true),
            [new(SourceId.Gog, "1207658924")] = new(TimeSpan.Zero, 0, null, true),
            [new(SourceId.Epic, "Fortnite")] = new(TimeSpan.Zero, 0, null, true, Favourite: true) { CustomTitle = "Both" },
        };
        for (var i = 0; i < titles.Length; i++)
        {
            stats[new(SourceId.Steam, (100 + i).ToString(System.Globalization.CultureInfo.InvariantCulture))] = new(TimeSpan.Zero, 0, null, false) { CustomTitle = titles[i] };
        }

        foreach (var sort in Enum.GetValues<LibrarySort>())
        {
            var export = SettingsBackup.Export(true, false, sort, ["ea", "xbox"], stats);
            Assert.Equal(SettingsExportProblem.None, export.Problem);
            var back = Import(export.Bytes!);
            Assert.Equal(sort, back.Sort);
            Assert.True(back.ShowOwnedGames);
            Assert.False(back.MergeDuplicates);
            Assert.Equal(["ea", "xbox"], back.DisabledSources);
            Assert.Equal(0, back.Skipped);
            Assert.Equal(stats.Count, back.Games.Count);
            foreach (var g in back.Games)
            {
                var s = stats[g.Key];
                Assert.Equal(s.Favourite, g.Favourite);
                Assert.Equal(s.Hidden, g.Hidden);
                Assert.Equal(s.CustomTitle, g.Title);
            }
        }
    }

    [Fact]
    public void Too_many_games_is_refused_before_anything_is_written_even_when_small()
    {
        // The real limits: the count is checked first, so it decides even where the size would too.
        var over = SettingsBackup.Export(true, true, LibrarySort.Name, [], Games(SettingsBackup.MaxGames + 1));
        Assert.Equal(SettingsExportProblem.TooManyGames, over.Problem);
        Assert.Null(over.Bytes);
        Assert.Equal(SettingsBackup.MaxGames + 1, over.Games);
    }

    [Fact]
    public void The_game_count_limit_on_its_own_both_sides()
    {
        // With no size limit in the way: exactly the most games is a file the reader takes whole; one more isn't made.
        var at = SettingsBackup.Export(true, true, LibrarySort.Name, [], Games(SettingsBackup.MaxGames), long.MaxValue, SettingsBackup.MaxGames);
        Assert.Equal(SettingsExportProblem.None, at.Problem);
        var back = SettingsBackup.Parse(at.Bytes!);
        Assert.NotNull(back);
        Assert.Equal(SettingsBackup.MaxGames, back.Games.Count);
        Assert.Equal(0, back.Skipped);

        var over = SettingsBackup.Export(true, true, LibrarySort.Name, [], Games(SettingsBackup.MaxGames + 1), long.MaxValue, SettingsBackup.MaxGames);
        Assert.Equal(SettingsExportProblem.TooManyGames, over.Problem);
    }

    [Fact]
    public void The_size_limit_both_sides_in_utf8_bytes()
    {
        // Titles padded so the file is exactly 2 MiB: it's made and imported whole. One byte more isn't made.
        var stats = Games(9000, _ => "a");
        var size = SettingsBackup.Export(true, true, LibrarySort.Name, [], stats).Bytes!.Length;
        var missing = SettingsBackup.MaxBytes - size;
        Assert.True(missing > 0 && missing < 9000L * (TitleSanitizer.MaxLength - 1), $"start size {size}");
        foreach (var key in stats.Keys.ToList())
        {
            var add = (int)Math.Min(missing, TitleSanitizer.MaxLength - 1);
            stats[key] = stats[key] with { CustomTitle = new string('a', 1 + add) };
            missing -= add;
            if (missing == 0)
            {
                break;
            }
        }

        var at = SettingsBackup.Export(true, true, LibrarySort.Name, [], stats);
        Assert.Equal(SettingsExportProblem.None, at.Problem);
        Assert.Equal(SettingsBackup.MaxBytes, at.Bytes!.Length);
        Assert.Equal(9000, Import(at.Bytes).Games.Count);

        var first = stats.Keys.First(k => stats[k].CustomTitle!.Length < TitleSanitizer.MaxLength);
        stats[first] = stats[first] with { CustomTitle = stats[first].CustomTitle + "a" };
        var over = SettingsBackup.Export(true, true, LibrarySort.Name, [], stats);
        Assert.Equal(SettingsExportProblem.TooBig, over.Problem);
        Assert.Null(over.Bytes);
    }

    [Fact]
    public void Non_latin_titles_count_by_their_bytes_not_their_letters()
    {
        // 5,000 games named in 200 Chinese characters: about a million letters, but far more bytes than the reader takes.
        var stats = Games(5000, _ => new string('游', TitleSanitizer.MaxLength));
        Assert.True(5000L * TitleSanitizer.MaxLength < SettingsBackup.MaxBytes);
        var export = SettingsBackup.Export(true, true, LibrarySort.Name, [], stats);
        Assert.Equal(SettingsExportProblem.TooBig, export.Problem);

        // Under the limit, the same titles import whole.
        var fewer = SettingsBackup.Export(true, true, LibrarySort.Name, [], Games(500, _ => new string('游', TitleSanitizer.MaxLength)));
        Assert.Equal(SettingsExportProblem.None, fewer.Problem);
        Assert.All(Import(fewer.Bytes!).Games, g => Assert.Equal(new string('游', TitleSanitizer.MaxLength), g.Title));
    }

    [Fact]
    public void The_import_limits_are_unchanged()
    {
        Assert.Equal(2 * 1024 * 1024, SettingsBackup.MaxBytes);
        Assert.Equal(20_000, SettingsBackup.MaxGames);
    }
}
