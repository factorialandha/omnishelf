using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class DuplicateMergeTests
{
    private static GameTileViewModel Tile(SourceId source, string id, string title, bool installed = true, DateTimeOffset? played = null, TimeSpan? playtime = null, bool pick = false)
    {
        ISource src = source == SourceId.Manual ? new Omnishelf.Sources.Manual.ManualSource([]) : AllSources.Create().First(s => s.Id == source);
        var game = new DetectedGame(source, id, title, installed ? @"C:\Games\" + id : null) { IsInstalled = installed, LastPlayed = played };
        var result = new SourceResult(src, SourceStatus.Ok, new SourceProbe(true), [game], null, TimeSpan.Zero, []);
        var stats = playtime is { } p ? new GameStats(p, 1, played, false) : pick ? new GameStats(TimeSpan.Zero, 0, null, false) : null;
        return new GameTileViewModel(game, result, stats is null ? null : stats with { PlayCopy = pick });
    }

    [Fact]
    public void The_installed_copy_shows_and_the_others_are_offered_on_its_page()
    {
        var steamOwned = Tile(SourceId.Steam, "1", "Hades", installed: false);
        var epic = Tile(SourceId.Epic, "Min", "Hades™");
        var gog = Tile(SourceId.Gog, "2", "HADES", installed: false);
        var other = Tile(SourceId.Steam, "3", "Celeste");

        var shown = DuplicateMerge.Combine([steamOwned, epic, gog, other]);
        Assert.Equal(2, shown.Count);
        var hades = Assert.Single(shown, t => t.SortKey == "hades");
        Assert.Same(epic, hades);
        Assert.Equal([SourceId.Steam, SourceId.Gog], hades.Alternates.Select(a => a.Game.Source));
        Assert.Equal("Also in Steam and GOG", hades.AlsoInText);
        Assert.Equal("Epic Games +2", hades.SourceLabel);
        Assert.Equal("Epic Games +2", hades.HeroCaption);
        Assert.Equal("Hades™, Epic Games and 2 more launchers", hades.AccessibleName);
        Assert.Equal("Steam", other.SourceLabel);
        Assert.Equal(" +2", hades.MoreLaunchersText);

        var pair = DuplicateMerge.Combine([Tile(SourceId.Gog, "9", "Celeste"), Tile(SourceId.Epic, "C", "Celeste", installed: false)]);
        Assert.Equal("Celeste, GOG and 1 more launcher", Assert.Single(pair).AccessibleName);
        Assert.Equal("Install in Steam", hades.Alternates[0].AlternateLabel);
        Assert.True(hades.IsIn(SourceId.Gog));
        Assert.False(other.HasAlternates);
    }

    [Fact]
    public void Played_last_then_played_most_decides_between_installed_copies()
    {
        var now = DateTimeOffset.UtcNow;
        var steam = Tile(SourceId.Steam, "1", "Hades", played: now.AddDays(-3), playtime: TimeSpan.FromHours(30));
        var epic = Tile(SourceId.Epic, "Min", "Hades", played: now.AddDays(-1));
        Assert.Same(epic, Assert.Single(DuplicateMerge.Combine([steam, epic])));

        var a = Tile(SourceId.Steam, "1", "Hades", playtime: TimeSpan.FromHours(1));
        var b = Tile(SourceId.Gog, "2", "Hades", playtime: TimeSpan.FromHours(5));
        Assert.Same(b, Assert.Single(DuplicateMerge.Combine([a, b])));
    }

    [Fact]
    public void Two_copies_from_one_launcher_stay_apart_and_split_undoes_everything()
    {
        var one = Tile(SourceId.Steam, "1", "Doom");
        var two = Tile(SourceId.Steam, "2", "Doom");
        var epic = Tile(SourceId.Epic, "D", "Doom");
        var shown = DuplicateMerge.Combine([one, two, epic]);
        Assert.Equal(2, shown.Count);
        Assert.Single(shown.SelectMany(t => t.Alternates));

        var split = DuplicateMerge.Split([one, two, epic]);
        Assert.Equal(3, split.Count);
        Assert.All(split, t => Assert.False(t.HasAlternates));
    }

    [Fact]
    public void A_launcher_chip_finds_a_game_merged_into_another_launchers_tile()
    {
        var epic = Tile(SourceId.Epic, "Min", "Hades");
        var steam = Tile(SourceId.Steam, "1", "Hades", installed: false);
        DuplicateMerge.Combine([epic, steam]);
        Assert.True(new LauncherFilterViewModel("Steam", SourceId.Steam, false, 1).Matches(epic));
    }

    [Fact]
    public void A_copy_the_user_added_reads_as_added_by_you()
    {
        var manual = Tile(SourceId.Manual, "m1", "Hades");
        var epic = Tile(SourceId.Epic, "Min", "Hades", installed: false);
        var steam = Tile(SourceId.Steam, "1", "Hades", installed: false);

        DuplicateMerge.Combine([manual, epic]);
        Assert.Equal("Also in Epic Games", manual.AlsoInText);
        Assert.Equal("Epic Games +1", manual.SourceLabel);
        Assert.Same(manual, DuplicateMerge.Combine([manual, epic]).Single());

        DuplicateMerge.Combine([epic, manual]);
        var shown = DuplicateMerge.Combine([Tile(SourceId.Epic, "Min", "Hades", playtime: TimeSpan.FromHours(9)), Tile(SourceId.Manual, "m1", "Hades")]);
        Assert.Equal("Also added by you", Assert.Single(shown).AlsoInText);

        shown = DuplicateMerge.Combine([Tile(SourceId.Gog, "2", "Hades", playtime: TimeSpan.FromHours(9)), Tile(SourceId.Manual, "m1", "Hades"), steam]);
        Assert.Equal("Also in Steam, and added by you", Assert.Single(shown).AlsoInText);
    }

    [Theory]
    [InlineData("Grand Theft Auto V", "Grand Theft Auto V Legacy")]
    [InlineData("Grand Theft Auto V", "Grand Theft Auto V Enhanced")]
    [InlineData("Tom Clancy's Rainbow Six® Siege", "Tom Clancy’s Rainbow Six Siege")]
    [InlineData("Batman: Arkham Asylum", "Batman™: Arkham Asylum Game of the Year Edition")]
    [InlineData("Batman: Arkham Asylum", "Batman Arkham Asylum GOTY")]
    [InlineData("Red Dead Redemption 2", "Red Dead Redemption 2: Ultimate Edition")]
    [InlineData("Age of Empires II", "Age of Empires II: Definitive Edition")]
    [InlineData("Microsoft Flight Simulator", "Microsoft Flight Simulator for Windows 10")]
    [InlineData("Microsoft Flight Simulator", "Microsoft Flight Simulator Standard Edition (Windows 10)")]
    [InlineData("Ori and the Blind Forest", "Ori & the Blind Forest")]
    [InlineData("Star Wars Jedi: Fallen Order", "STAR WARS Jedi - Fallen Order™ Deluxe Edition")]
    public void Spellings_and_editions_of_one_game_share_a_key(string a, string b) =>
        Assert.Equal(TitleMatch.Key(a), TitleMatch.Key(b));

    [Theory]
    [InlineData("Minecraft: Java Edition", "Minecraft: Bedrock Edition")]
    [InlineData("The Elder Scrolls V: Skyrim", "The Elder Scrolls V: Skyrim Special Edition")]
    [InlineData("Mafia", "Mafia: Definitive Edition II")]
    [InlineData("Halo 2", "Halo 3")]
    [InlineData("Resident Evil 2", "Resident Evil 2 Remake")]
    [InlineData("Gold", "Gold Edition")]
    public void Different_games_keep_different_keys(string a, string b) =>
        Assert.NotEqual(TitleMatch.Key(a), TitleMatch.Key(b));

    [Fact]
    public void A_bare_legacy_or_enhanced_suffix_merges_on_purpose()
    {
        // Chosen knowingly: "Legacy", "Enhanced" and "PC" at the end are dropped even
        // when they belong to a different game's name. Merging only groups copies, and Settings turns it off.
        Assert.Equal(TitleMatch.Key("Doom"), TitleMatch.Key("Doom Legacy"));
        Assert.Equal(TitleMatch.Key("Doom"), TitleMatch.Key("Doom PC"));
    }

    [Fact]
    public void An_edition_name_is_never_the_whole_key()
    {
        Assert.Equal("legacy", TitleMatch.Key("Legacy"));
        Assert.Equal("enhanced edition", TitleMatch.Key("Enhanced Edition"));
        Assert.Equal("", TitleMatch.Key("™ — ™"));
    }

    [Fact]
    public void A_game_owned_in_two_stores_and_two_editions_in_one_shows_once()
    {
        // A real library's GTA V: both Steam editions owned, the Rockstar copy installed.
        var legacy = Tile(SourceId.Steam, "271590", "Grand Theft Auto V Legacy", installed: false);
        var enhanced = Tile(SourceId.Steam, "3240220", "Grand Theft Auto V Enhanced", installed: false);
        var rockstar = Tile(SourceId.Rockstar, "gta5", "Grand Theft Auto V");

        var shown = Assert.Single(DuplicateMerge.Combine([legacy, enhanced, rockstar]));
        Assert.Same(rockstar, shown);
        Assert.Equal(2, shown.Alternates.Count);
        Assert.Equal("Rockstar Games +1", shown.SourceLabel);
        Assert.Equal("Also in Steam", shown.AlsoInText);
        Assert.False(rockstar.ShowsEdition);
        Assert.True(legacy.ShowsEdition && enhanced.ShowsEdition);
        Assert.Equal("Install in Steam · Legacy", legacy.AlternateLabel);
        Assert.Equal("Steam · Enhanced", new CopyRow(enhanced, primary: false).Name);
        Assert.Equal("Steam · Legacy", new CopyRow(legacy, primary: false).Name);
        Assert.Equal("Rockstar Games", new CopyRow(rockstar, primary: true).Name);

        // Steam's two editions alone: one tile, no "+1", both rows named.
        var steamOnly = Assert.Single(DuplicateMerge.Combine([legacy, enhanced]));
        Assert.Equal("Steam", steamOnly.SourceLabel);
        Assert.Null(steamOnly.AlsoInText);
        Assert.True(steamOnly.ShowsEdition);

        // Off: every copy on its own again, no edition names.
        Assert.Equal(3, DuplicateMerge.Split([legacy, enhanced, rockstar]).Count);
        Assert.False(legacy.ShowsEdition);
    }

    [Fact]
    public void The_copy_the_user_picked_is_used_by_play_while_installed()
    {
        var now = DateTimeOffset.UtcNow;
        var rockstar = Tile(SourceId.Rockstar, "gta5", "Grand Theft Auto V", pick: true);
        var steam = Tile(SourceId.Steam, "3240220", "Grand Theft Auto V Enhanced", played: now, playtime: TimeSpan.FromHours(40));
        var shown = Assert.Single(DuplicateMerge.Combine([steam, rockstar]));
        Assert.Same(rockstar, shown);
        Assert.Equal("Installed · your pick for Play", new CopyRow(rockstar, primary: true).Status);
        Assert.True(new CopyRow(rockstar, primary: true).CanLetPlayChoose);
        Assert.True(new CopyRow(steam, primary: false).CanUseForPlay);

        // Uninstalled, the pick waits: Play uses the installed copy.
        var gone = Tile(SourceId.Rockstar, "gta5", "Grand Theft Auto V", installed: false, pick: true);
        Assert.Same(steam, Assert.Single(DuplicateMerge.Combine([steam, gone])));
        Assert.False(new CopyRow(gone, primary: false).CanUseForPlay);
    }
}
