using System.Buffers.Binary;
using System.Text;
using Microsoft.Data.Sqlite;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;
using Omnishelf.Sources.Epic;
using Omnishelf.Sources.Gog;
using Omnishelf.Core.Host;
using Omnishelf.Sources.Steam;
using Omnishelf.Sources.Ubisoft;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>Owned but not installed games: Steam (package cache and played here), Epic (catalog cache), GOG (Galaxy's database), Ubisoft (cloud-save folders).</summary>
public sealed class OwnedGamesTests
{
    private const string AppInfoPath = Fixtures.SteamRoot + @"\appcache\appinfo.vdf";
    private const string PackageInfoPath = Fixtures.SteamRoot + @"\appcache\packageinfo.vdf";
    private const string CatCache = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Catalog\catcache.bin";
    private const string GalaxyDb = @"C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db";

    private static Task<SourceResult> Run(ISource source, FakeRawHost machine, bool owned = true) =>
        new DetectionRunner(machine, includeOwned: owned).RunAsync(source, TestContext.Current.CancellationToken);

    // ---- Steam ----------------------------------------------------------------------------------

    private static FakeRawHost SteamMachine()
    {
        var m = Fixtures.FullMachine();
        m.File(Fixtures.SteamRoot + @"\userdata\12345\config\localconfig.vdf", """
            "UserLocalConfigStore"
            {
                "Software" { "Valve" { "Steam" { "apps" {
                    "570" { "LastPlayed" "1763700000" }
                    "620" { "LastPlayed" "1700000000" }
                    "400" { "LastPlayed" "1690000000" "Playtime" "45" }
                    "1070560" { "LastPlayed" "1690000000" }
                    "730" { }
                } } } }
            }
            """);
        m.File(AppInfoPath, AppInfoV29(
            (570, "Dota 2", "Game"),
            (400, "Portal", "Game"),
            (730, "Counter-Strike 2", "game"),
            (1070560, "Steam Linux Runtime", "Tool"),
            (999, "Not played here", "Game")));
        return m;
    }

    [Fact]
    public async Task Steam_lists_games_played_here_that_are_not_installed()
    {
        var r = await Run(new SteamSource(), SteamMachine());

        Assert.Null(r.OwnedError);
        Assert.Equal(["Counter-Strike 2", "Dota 2", "Portal", "Portal 2"], r.Games.Select(g => g.Title));
        var portal = r.Games.Single(g => g.Title == "Portal");
        Assert.False(portal.IsInstalled);
        Assert.Null(portal.InstallPath);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1690000000), portal.LastPlayed);
        Assert.Equal(45, portal.PlaytimeMinutes);
        Assert.Null(r.Games.Single(g => g.Title == "Counter-Strike 2").LastPlayed);

        // Installed wins: Dota is listed once, installed.
        Assert.True(r.Games.Single(g => g.ExternalId == "570").IsInstalled);
        Assert.Empty(r.DeniedLog);
    }

    [Fact]
    public async Task Steam_lists_every_game_in_the_package_cache_played_or_not()
    {
        var m = SteamMachine();
        m.File(AppInfoPath, AppInfoV29(
            (570, "Dota 2", "Game"),
            (400, "Portal", "Game"),
            (730, "Counter-Strike 2", "game"),
            (1070560, "Steam Linux Runtime", "Tool"),
            (999, "Never played", "Game"),
            (1000, "Never played: Soundtrack", "Music"),
            (1001, "Never played DLC", "DLC"),
            (480, "Spacewar", "Game")));
        m.File(PackageInfoPath, PackageInfo(28, (0, [480, 1001]), (5000, [999, 1000, 1001]), (5001, [400]), (5002, [123456])));
        var r = await Run(new SteamSource(), m);

        Assert.Null(r.OwnedError);
        // 999 is owned but never run here; package 0 (Steam's own, Spacewar) is not the user's library.
        Assert.Equal(["Counter-Strike 2", "Dota 2", "Never played", "Portal", "Portal 2"], r.Games.Select(g => g.Title));
        Assert.False(r.Games.Single(g => g.ExternalId == "999").IsInstalled);
        Assert.Equal(45, r.Games.Single(g => g.Title == "Portal").PlaytimeMinutes);
        Assert.Equal("4 packages listing 5 apps; 5 apps played here; 4 games, 3 DLC/tools/test clients/other skipped, 2 not in the app info cache", r.OwnedNote);
    }

    [Theory]
    [InlineData("New World Public Test Realm", true)]
    [InlineData("Dune: Awakening Public Test Client", true)]
    [InlineData("RoadCraft - Public Test Server", true)]
    [InlineData("PlanetSide 2 - Test", true)]
    [InlineData("Miscreated: Experimental Server", true)]
    [InlineData("Osiris: New Dawn (Experimental Branch)", true)]
    [InlineData("Marvel's Avengers Beta", true)]
    [InlineData("Some Game Playtest", true)]
    [InlineData("Test Drive Unlimited 2", false)]
    [InlineData("The Talos Principle", false)]
    [InlineData("Talisman: Prologue", false)]
    [InlineData("Beta Decay", false)]
    public void Steam_test_clients_are_known_by_name(string name, bool test) =>
        Assert.Equal(test, SteamSource.IsTestClientName(name));

    [Fact]
    public async Task Owned_test_clients_are_skipped_but_an_installed_one_stays()
    {
        var m = SteamMachine();
        m.File(PackageInfoPath, PackageInfo(28, (5000, [1205550, 1083500, 400])));
        m.File(AppInfoPath, AppInfoV29(
            (570, "Dota 2", "Game"),
            (400, "Portal", "Game"),
            (1205550, "New World Public Test Realm", "Game"),
            (1083500, "PlanetSide 2 - Test", "Game")));
        m.File(Fixtures.SteamRoot + @"\steamapps\appmanifest_1083500.acf", Fixtures.Acf("1083500", "PlanetSide 2 - Test", "PlanetSide 2 - Test", 4));
        var r = await Run(new SteamSource(), m);

        Assert.DoesNotContain(r.Games, g => g.ExternalId == "1205550");
        Assert.Contains(r.Games, g => g.ExternalId == "400");
        Assert.True(r.Games.Single(g => g.ExternalId == "1083500").IsInstalled);
    }

    [Fact]
    public async Task A_broken_package_cache_keeps_the_games_played_here()
    {
        var m = SteamMachine();
        m.File(PackageInfoPath, [0x28, 0x55, 0x56, 0x06, 1, 0, 0, 0, 7, 0]);
        var r = await Run(new SteamSource(), m);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Counter-Strike 2", "Dota 2", "Portal", "Portal 2"], r.Games.Select(g => g.Title));
        Assert.StartsWith("package cache unreadable;", r.OwnedNote, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageInfo_reads_v27_and_v28()
    {
        foreach (var version in new[] { 27, 28 })
        {
            var packages = SteamPackageInfo.Read(PackageInfo(version, (0, [7]), (42, [400, 620])));
            Assert.Equal([0u, 42u], packages.Keys.Order());
            Assert.Equal([400u, 620u], packages[42]);
        }
    }

    [Fact]
    public void PackageInfo_rejects_truncated_and_unknown_input()
    {
        var good = PackageInfo(28, (42, [400, 620]));
        for (var cut = 0; cut < good.Length; cut++)
        {
            Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamPackageInfo.Read(good.AsSpan(0, cut)));
        }

        var wrongMagic = (byte[])good.Clone();
        wrongMagic[0] = 0x26;
        Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamPackageInfo.Read(wrongMagic));

        var badType = (byte[])good.Clone();
        badType[8 + 4 + 20 + 4 + 8] = 0x42; // first value type of the first package
        Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamPackageInfo.Read(badType));
    }

    [Fact]
    public async Task Owned_files_are_not_read_unless_the_setting_is_on()
    {
        var m = SteamMachine();
        Fixtures.AddEpicCatalog(m, EpicCatalog());
        var steam = await Run(new SteamSource(), m, owned: false);
        var epic = await Run(new EpicSource(), m, owned: false);

        Assert.All(steam.Games.Concat(epic.Games), g => Assert.True(g.IsInstalled));
        // appinfo.vdf is read for the installed games' VR flags only (bounded, installed IDs only); the
        // licence and played lists that make a game "owned" are not.
        Assert.DoesNotContain(m.FilesRead, f => f.EndsWith("packageinfo.vdf", StringComparison.OrdinalIgnoreCase) || f.EndsWith("catcache.bin", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_broken_appinfo_keeps_the_installed_games()
    {
        var m = SteamMachine();
        m.File(AppInfoPath, [0x29, 0x44, 0x56, 0x07, 1, 0, 0, 0, 0xFF]);
        var r = await Run(new SteamSource(), m);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(["Dota 2", "Portal 2"], r.Games.Select(g => g.Title));
        Assert.Equal(nameof(Omnishelf.Formats.FormatException), r.OwnedError);
    }

    [Fact]
    public void AppInfo_reads_v28_and_v29_and_skips_unwanted_entries()
    {
        foreach (var bytes in new[] { AppInfoV29((400, "Portal", "Game"), (620, "Portal 2", "Game")), AppInfoV28((400, "Portal", "Game"), (620, "Portal 2", "Game")) })
        {
            var info = SteamAppInfo.Read(bytes, new HashSet<uint> { 400 });
            var portal = Assert.Single(info).Value;
            Assert.Equal("Portal", portal.Name);
            Assert.Equal("Game", portal.Type);
        }
    }

    [Fact]
    public void AppInfo_rejects_truncated_and_garbage_input()
    {
        var good = AppInfoV29((400, "Portal", "Game"));
        var wanted = new HashSet<uint> { 400 };
        for (var cut = 0; cut < good.Length - 1; cut += 7)
        {
            Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamAppInfo.Read(good.AsSpan(0, cut), wanted));
        }

        var random = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var junk = new byte[random.Next(0, 512)];
            random.NextBytes(junk);
            if (junk.Length >= 4)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(junk, 0x07564429);
            }

            try
            {
                SteamAppInfo.Read(junk, wanted);
            }
            catch (Omnishelf.Formats.FormatException)
            {
                // Expected: anything else (index, overflow, stack) would fail the test.
            }
        }

        // An unknown value type is an error, not a guess.
        var unknown = AppInfoV29((400, "Portal", "Game"));
        var at = Array.IndexOf(unknown, (byte)0x01, 60 + 16);
        unknown[at] = 0x09;
        Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamAppInfo.Read(unknown, wanted));

        // Deep nesting is refused.
        Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamAppInfo.Read(AppInfoV29Nested(400, depth: 40), wanted));
    }

    // Steam's own shard numbers for these IDs, read from a real cache.
    [Theory]
    [InlineData(5u, 205)]
    [InlineData(7u, 196)]
    [InlineData(10u, 144)]
    [InlineData(815370u, 0xab)]
    public void AppInfo_shard_of_an_app(uint appId, int shard) => Assert.Equal(shard, SteamAppInfo.ShardOf(appId));

    [Fact]
    public async Task Steam_reads_the_sharded_app_info_cache_beside_an_empty_old_file()
    {
        var m = SteamMachine();
        m.File(AppInfoPath, []);
        m.File(PackageInfoPath, PackageInfo(28, (5000, [815370, 1001])));
        AddShards(m, (570, "Dota 2", "Game"), (400, "Portal", "Game"), (815370, "Green Hell", "Game"), (1001, "Some DLC", "DLC"));
        var r = await Run(new SteamSource(), m);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Dota 2", "Green Hell", "Portal", "Portal 2"], r.Games.Select(g => g.Title));
        Assert.False(r.Games.Single(g => g.ExternalId == "815370").IsInstalled);
        Assert.Empty(r.DeniedLog);
    }

    [Fact]
    public async Task A_broken_shard_costs_only_its_own_games()
    {
        var m = SteamMachine();
        m.File(AppInfoPath, []);
        AddShards(m, (400, "Portal", "Game"), (730, "Counter-Strike 2", "game"));
        m.File(ShardPath(400), [0x2A, 0x44, 0x56, 0x07, 1]);
        var r = await Run(new SteamSource(), m);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Counter-Strike 2", "Dota 2", "Portal 2"], r.Games.Select(g => g.Title));
        Assert.EndsWith("; 1 app info files unreadable", r.OwnedNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_every_shard_is_broken_the_owned_read_says_so()
    {
        var m = SteamMachine();
        m.File(AppInfoPath, []);
        m.File(ShardPath(400), [1, 2, 3, 4, 5]);
        var r = await Run(new SteamSource(), m);

        Assert.Equal(["Dota 2", "Portal 2"], r.Games.Select(g => g.Title));
        Assert.Equal(nameof(Omnishelf.Formats.FormatException), r.OwnedError);
    }

    [Fact]
    public void AppInfo_shard_rejects_truncated_and_garbage_input()
    {
        var shard = SteamAppInfo.ShardOf(400);
        var neighbour = Enumerable.Range(1_000, 100_000).Select(i => (uint)i).First(i => SteamAppInfo.ShardOf(i) == shard);
        var good = AppInfoShard((400, "Portal", "Game"), (neighbour, "Neighbour", "Game"));
        var wanted = new HashSet<uint> { 400 };
        Assert.Equal("Portal", Assert.Single(SteamAppInfo.ReadShard(good, shard, wanted)).Value.Name);
        for (var cut = 0; cut < good.Length; cut++)
        {
            Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamAppInfo.ReadShard(good.AsSpan(0, cut), shard, wanted));
        }

        // A shard under another's name, and an app in the wrong shard, are errors, not missing games.
        Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamAppInfo.ReadShard(good, shard ^ 1, wanted));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => SteamAppInfo.ReadShard(AppInfoShard((400, "Portal", "Game"), (620, "Portal 2", "Game")), shard, wanted));

        var random = new Random(7);
        for (var i = 0; i < 5000; i++)
        {
            var junk = (byte[])good.Clone();
            for (var n = 0; n < 3; n++)
            {
                junk[random.Next(4, junk.Length)] = (byte)random.Next(256);
            }

            try
            {
                SteamAppInfo.ReadShard(junk, shard, wanted);
            }
            catch (Omnishelf.Formats.FormatException)
            {
                // Expected: anything else (index, overflow, stack) would fail the test.
            }
        }
    }

    // ---- Epic -----------------------------------------------------------------------------------

    private static string EpicCatalog() => Convert.ToBase64String(Encoding.UTF8.GetBytes("""
        [
          {"id":"4fe75bbc5a674f4f9b356b5c90567da5","namespace":"fn","title":"Fortnite","categories":[{"path":"games"}],"mainGameItem":null,"releaseInfo":[{"appId":"Fortnite","platform":["Windows"]}]},
          {"id":"c0ffee","namespace":"ns1","title":"Close to the Sun","categories":[{"path":"games"},{"path":"applications"}],"releaseInfo":[{"appId":"Close2Sun","platform":["Windows","Mac"]}]},
          {"id":"dlc1","namespace":"ns1","title":"Close to the Sun DLC","categories":[{"path":"addons"},{"path":"games"}],"mainGameItem":{"id":"c0ffee"},"releaseInfo":[{"appId":"C2SDlc","platform":["Windows"]}]},
          {"id":"mac1","namespace":"ns2","title":"Mac only","categories":[{"path":"games"}],"releaseInfo":[{"appId":"MacOnly","platform":["Mac"]}]},
          {"id":"evil","namespace":"ns&calc","title":"Hostile","categories":[{"path":"games"}],"releaseInfo":[{"appId":"Evil","platform":["Windows"]}]},
          {"id":"long","namespace":"ns3","title":"Long","categories":[{"path":"games"}],"releaseInfo":[{"appId":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","platform":["Windows"]}]}
        ]
        """));

    [Fact]
    public async Task Epic_lists_base_games_from_the_catalog_cache()
    {
        var m = Fixtures.FullMachine();
        Fixtures.AddEpicCatalog(m, EpicCatalog());
        var r = await Run(new EpicSource(), m);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Close to the Sun", "Fortnite"], r.Games.Select(g => g.Title));
        var sun = r.Games[0];
        Assert.False(sun.IsInstalled);
        var plan = Assert.IsType<LaunchPlan.Uri>(((Omnishelf.Core.Sources.IOwnedGamesSource)r.Source).PlanInstall(sun, r.Probe));
        Assert.Equal("apps/ns1%3Ac0ffee%3AClose2Sun?action=install", plan.Rest);
        Assert.True(LaunchPlanValidator.Validate(plan, sun, r.Probe).Allowed);
        Assert.True(r.Games[1].IsInstalled);

        // The report gets counts only, so a mismatch with a real cache can be diagnosed without titles.
        Assert.Equal("6 catalog items: 4 games; skipped 0 not in games, 1 add-ons, 1 without a Windows release, 0 missing a title or ID, 0 editions and 0 test builds of a listed game; main game link to another item on 1, to itself on 0; "
            + "categories of skipped items: addons 1, games 1; 2 failed the ID check (app name 1, namespace 1)", r.OwnedNote);
    }

    [Fact]
    public async Task Epic_base_games_are_those_in_games_and_editions_of_a_listed_game_fold_into_it()
    {
        // From real detection reports: base games may sit only under games/..., and
        // "applications" alone also covers Twinmotion and betas.
        var m = Fixtures.FullMachine();
        Fixtures.AddEpicCatalog(m, Convert.ToBase64String(Encoding.UTF8.GetBytes("""
            [
              {"id":"a1","namespace":"nsa","title":"Edition Game","categories":[{"path":"games/edition/base"},{"path":"games/edition"},{"path":"applications"}],"releaseInfo":[{"appId":"EditionGame","platform":["Windows"]}]},
              {"id":"b1","namespace":"nsb","title":"Applications Game","categories":[{"path":"applications"}],"releaseInfo":[{"appId":"AppsGame","platform":["Windows"]}]},
              {"id":"c1","namespace":"nsc","title":"An Engine","categories":[{"path":"engines"},{"path":"applications"}],"releaseInfo":[{"appId":"Engine","platform":["Windows"]}]},
              {"id":"d1","namespace":"nsd","title":"A Plugin","categories":[{"path":"plugins/engine"},{"path":"applications"}],"releaseInfo":[{"appId":"Plugin","platform":["Windows"]}]},
              {"id":"e1","namespace":"nse","title":"Soundtrack","categories":[{"path":"digitalextras/soundtrack"},{"path":"applications"}],"releaseInfo":[{"appId":"Ost","platform":["Windows"]}]},
              {"id":"g1","namespace":"nsg","title":"Secret Project","categories":[{"path":"secretproject/beta"}],"releaseInfo":[{"appId":"Secret","platform":["Windows"]}]},
              {"id":"h1","namespace":"nsh","title":"Self Linked Game? 2","categories":[{"path":"games"}],"mainGameItem":{"id":"h1","namespace":"nsh"},"releaseInfo":[{"appId":"SelfLinked","platform":["Windows"]}]},
              {"id":"i1","namespace":"nsa","title":"Linked Edition","categories":[{"path":"games/edition"},{"path":"applications"}],"mainGameItem":{"id":"a1","namespace":"nsa"},"releaseInfo":[{"appId":"LinkedEdition","platform":["Windows"]}]},
              {"id":"j1","namespace":"nsb","title":"Linked Extra","categories":[{"path":"applications"}],"mainGameItem":{"id":"b1","namespace":"nsb"},"releaseInfo":[{"appId":"LinkedExtra","platform":["Windows"]}]},
              {"id":"k1","namespace":"nsk","title":"Who Am I?!","categories":[{"path":"games"}],"releaseInfo":[{"appId":"WhoAmI","platform":["Windows"]}]},
              {"id":"p1","namespace":"nsp","title":"Cycle One","categories":[{"path":"games"}],"mainGameItem":{"id":"p2"},"releaseInfo":[{"appId":"CycleOne","platform":["Windows"]}]},
              {"id":"p2","namespace":"nsp","title":"Cycle Two","categories":[{"path":"games"}],"mainGameItem":{"id":"p1"},"releaseInfo":[{"appId":"CycleTwo","platform":["Windows"]}]},
              {"id":"q1","namespace":"nsq","title":"Killing Floor 2","categories":[{"path":"games"}],"releaseInfo":[{"appId":"Finch","platform":["Windows"]}]},
              {"id":"q2","namespace":"nsq","title":"KillingFloor2Beta","categories":[{"path":"games"}],"releaseInfo":[{"appId":"FinchBeta","platform":["Windows"]}]},
              {"id":"r1","namespace":"nsr","title":"Alphabeta","categories":[{"path":"games"}],"releaseInfo":[{"appId":"Alphabeta","platform":["Windows"]}]},
              {"id":"m1","namespace":"nsm","title":"Who Wants to Be a Millionaire?","categories":[{"path":"games"}],"releaseInfo":[{"appId":"Millionaire","platform":["Windows"]}]},
              {"id":"f1","namespace":"nsa","title":"Edition DLC","categories":[{"path":"addons"},{"path":"applications"}],"mainGameItem":{"id":"a1"},"releaseInfo":[{"appId":"EditionDlc","platform":["Windows"]}]}
            ]
            """)));
        var r = await Run(new EpicSource(), m);

        Assert.Null(r.OwnedError);
        // "Applications Game" is not in games; "Linked Edition" folds into "Edition Game"; "Linked Extra" is an add-on.
        // Epic's "?" for a trademark sign is dropped; a real "?" is kept, also at the end of a title that reads as a question.
        // Two items that name each other as main game (a messy cache) are both kept rather than both dropped.
        // "KillingFloor2Beta" is a test build of the listed "Killing Floor 2"; "Alphabeta" has no "Alpha" to belong to.
        Assert.Equal(["Alphabeta", "Cycle One", "Cycle Two", "Edition Game", "Fortnite", "Killing Floor 2", "Self Linked Game 2", "Who Am I?!", "Who Wants to Be a Millionaire?"], r.Games.Select(g => g.Title));
        // What was skipped as "not in games" is named by Epic's category paths, never by title.
        // A path outside Epic's known top-level categories prints as "other", so no product name reaches the report.
        Assert.Equal("17 catalog items: 8 games; skipped 5 not in games, 2 add-ons, 0 without a Windows release, 0 missing a title or ID, 1 editions and 1 test builds of a listed game; main game link to another item on 5, to itself on 1; "
            + "categories of skipped items: applications 6, addons 1, digitalextras/soundtrack 1, engines 1, other 1, plugins/engine 1; 0 failed the ID check", r.OwnedNote);
    }

    [Fact]
    public async Task Epic_with_only_a_catalog_cache_still_counts_as_installed()
    {
        var m = new FakeRawHost();
        Fixtures.AddEpicCatalog(m, EpicCatalog());
        var r = await Run(new EpicSource(), m);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(["Close to the Sun", "Fortnite"], r.Games.Select(g => g.Title));
        Assert.All(r.Games, g => Assert.False(g.IsInstalled));
    }

    [Fact]
    public void Epic_catalog_cache_that_is_not_base64_or_too_big_is_refused()
    {
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicCatalogCache("not base64!"u8.ToArray()));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicCatalogCache(Encoding.ASCII.GetBytes(Convert.ToBase64String("{}"u8))));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicCatalogCache(new byte[JsonFormats.MaxCatalogCacheBytes + 1]));
    }

    // ---- GOG ------------------------------------------------------------------------------------

    [Fact]
    public async Task Gog_lists_owned_games_from_galaxy_and_drops_dlc_and_bonus_items()
    {
        var m = Fixtures.FullMachine();
        m.File(GalaxyDb, GalaxyDatabase(view: false));
        var r = await Run(new GogSource(), m);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Cyberpunk 2077", "Disco Elysium", "SWAT 4: Gold Edition", "The Witcher 3"], r.Games.Select(g => g.Title));
        var cyberpunk = r.Games[0];
        Assert.False(cyberpunk.IsInstalled);

        // Galaxy's own playtime: the owned game keeps it, and the installed Witcher 3 takes it on.
        Assert.Equal(95, cyberpunk.PlaytimeMinutes);
        Assert.Null(cyberpunk.LastPlayed);
        var witcher = r.Games.Single(g => g.Title == "The Witcher 3");
        Assert.True(witcher.IsInstalled);
        Assert.Equal(4210, witcher.PlaytimeMinutes);
        Assert.Equal(new DateTimeOffset(2026, 10, 30, 21, 15, 0, TimeSpan.Zero), witcher.LastPlayed);
        var swat = r.Games.Single(g => g.Title == "SWAT 4: Gold Edition");
        Assert.Null(swat.PlaytimeMinutes);
        Assert.Null(swat.LastPlayed);
        var plan = ((Omnishelf.Core.Sources.IOwnedGamesSource)r.Source).PlanInstall(cyberpunk, r.Probe)!;
        Assert.Equal(new LaunchPlan.Uri("goggalaxy", "openGameView/1423049311"), plan);
        Assert.True(LaunchPlanValidator.Validate(plan, cyberpunk, r.Probe).Allowed);

        // Galaxy's other files stay denied, and the installed scan never reads the database.
        Assert.DoesNotContain(m.FilesRead, f => f.EndsWith("config.json", StringComparison.OrdinalIgnoreCase));
        var installedOnly = await Run(new GogSource(), m, owned: false);
        Assert.All(installedOnly.Games, g => Assert.True(g.IsInstalled));
    }

    [Theory]
    [InlineData("4210", 4210)]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("+5", null)]
    [InlineData("52560000", null)]
    [InlineData("12.5", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Gog_playtime_minutes_are_whole_and_sane(string? value, int? expected) =>
        Assert.Equal(expected, Omnishelf.Sources.Gog.GalaxyLibrary.Minutes(value));

    [Fact]
    public void Gog_last_played_is_utc_and_not_in_the_future()
    {
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 21, 14, 3, TimeSpan.Zero), Omnishelf.Sources.Gog.GalaxyLibrary.PlayedAt("2026-11-20 21:14:03"));
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 20, 14, 3, TimeSpan.Zero), Omnishelf.Sources.Gog.GalaxyLibrary.PlayedAt("2026-11-20T21:14:03+01:00"));
        Assert.Null(Omnishelf.Sources.Gog.GalaxyLibrary.PlayedAt("2007-12-31 23:00:00"));
        Assert.Null(Omnishelf.Sources.Gog.GalaxyLibrary.PlayedAt(DateTimeOffset.UtcNow.AddDays(3).ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Null(Omnishelf.Sources.Gog.GalaxyLibrary.PlayedAt(new string('1', 41)));
        Assert.Null(Omnishelf.Sources.Gog.GalaxyLibrary.PlayedAt("yesterday"));
    }

    [Fact]
    public async Task Gog_reads_a_database_galaxy_keeps_in_wal_mode()
    {
        var bytes = GalaxyDatabase(view: false, wal: true);
        Assert.Equal(2, bytes[18]);
        var m = Fixtures.FullMachine();
        m.File(GalaxyDb, bytes);
        var r = await Run(new GogSource(), m);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Cyberpunk 2077", "Disco Elysium", "SWAT 4: Gold Edition", "The Witcher 3", "Trench\u00AE"], r.Games.Select(g => g.Title));
        Assert.Equal(2, bytes[18]); // The host's bytes are left as they were.
    }

    [Fact]
    public async Task Gog_refuses_a_view_standing_in_for_a_table_and_garbage()
    {
        var m = Fixtures.FullMachine();
        m.File(GalaxyDb, GalaxyDatabase(view: true));
        var r = await Run(new GogSource(), m);
        Assert.Equal("FormatException: Galaxy database doesn't have the expected tables", r.OwnedError);
        Assert.Equal(["Disco Elysium", "The Witcher 3"], r.Games.Select(g => g.Title));

        m.File(GalaxyDb, Encoding.UTF8.GetBytes("SQLite format 3\0 but not really"));
        r = await Run(new GogSource(), m);
        Assert.NotNull(r.OwnedError);
        Assert.Equal(2, r.Games.Count);
    }

    // ---- Install pages --------------------------------------------------------------------------

    [Fact]
    public void Install_pages_are_the_only_action_for_a_game_that_is_not_installed()
    {
        var owned = new DetectedGame(SourceId.Steam, "400", "Portal", null) { IsInstalled = false };
        var installed = owned with { InstallPath = @"C:\Steam\steamapps\common\Portal", IsInstalled = true };
        var probe = new SourceProbe(true, @"C:\Steam", @"C:\Steam\steam.exe");

        Assert.True(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "install/400"), owned, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "rungameid/400"), owned, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "install/400\n"), owned, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "install/401"), owned, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "install/400"), installed, probe).Allowed);

        var epic = new DetectedGame(SourceId.Epic, "Close2Sun", "Close to the Sun", null,
            new Dictionary<string, string> { ["namespace"] = "ns1", ["itemId"] = "c0ffee" }) { IsInstalled = false };
        Assert.True(LaunchPlanValidator.Validate(new LaunchPlan.Uri("com.epicgames.launcher", "apps/ns1%3Ac0ffee%3AClose2Sun?action=install"), epic, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("com.epicgames.launcher", "apps/ns1%3Ac0ffee%3AClose2Sun?action=install&x=1"), epic, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("com.epicgames.launcher", "apps/ns1%3Ac0ffee%3AClose2Sun?action=launch&silent=true"), epic, probe).Allowed);

        var gog = new DetectedGame(SourceId.Gog, "1207658924", "The Witcher", null) { IsInstalled = false };
        Assert.True(LaunchPlanValidator.Validate(new LaunchPlan.Uri("goggalaxy", "openGameView/1207658924"), gog, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("goggalaxy", "openGameView/1207658924"), gog with { IsInstalled = true, InstallPath = @"C:\GOG\Witcher" }, probe).Allowed);

        var bnet = new DetectedGame(SourceId.BattleNet, "wow", "World of Warcraft", null) { IsInstalled = false };
        Assert.Null(LaunchPlanValidator.InstallUri(bnet));
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(@"C:\Battle.net\Battle.net.exe", ["--exec=launch wow"]), bnet, probe).Allowed);
    }

    // ---- Ubisoft --------------------------------------------------------------------------------

    private const string UbiRoot = @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher";
    private const string UbiConfigurations = UbiRoot + @"\cache\configuration\configurations";
    private const string UbiOwnership = UbiRoot + @"\cache\ownership\11111111-2222-3333-4444-555555555555";

    private static FakeRawHost UbisoftMachine()
    {
        var m = Fixtures.FullMachine();
        const string a = UbiRoot + @"\savegames\11111111-2222-3333-4444-555555555555";
        const string b = UbiRoot + @"\savegames\66666666-7777-8888-9999-000000000000";
        m.Dir(a + @"\4553").Dir(a + @"\635").Dir(a + @"\9999").Dir(a + @"\not-an-id").Dir(b + @"\4553").Dir(b + @"\1253").Dir(b + @"\40");
        m.File(a + @"\4553\1.save", "secret save");
        m.File(UbiOwnership, [0, 1, 0, 0, 0x40, 0xb2]);
        m.File(UbiConfigurations, UbiConfig(
            (4553, "version: 2.0\r\nroot:\r\n  name: l1\r\n  start_game:\r\n    offline:\r\n      executables:\r\n      - path:\r\n          relative: calc.exe\r\nlocalizations:\r\n  default:\r\n    l1: Anno 1800\r\n  zh-CN:\r\n    l1: 纪元1800\r\n"),
            (1253, "version: 2.0\nroot:\n  name: 'Anno 2205 ''Gold'''\n  homepage_url: https://example.com\n"),
            (40, "version: 2.0\nroot:\n  name: GAMENAME\nlocalizations:\n  default:\n    GAMENAME: \"Assassin's Creed® Revelations\"\n"),
            (635, "version: 2.0\nroot:\n  name: Assassin's Creed Unity\n"),
            (7777, "version: 2.0\nroot:\n  name: Not played here\n")));
        return m;
    }

    [Fact]
    public async Task Ubisoft_lists_games_with_cloud_saves_here_and_names_them_from_the_product_cache()
    {
        var m = UbisoftMachine();
        var r = await Run(new UbisoftSource(), m);

        Assert.Null(r.OwnedError);
        var owned = r.Games.Where(g => !g.IsInstalled).OrderBy(g => g.ExternalId, StringComparer.Ordinal).ToList();
        Assert.Equal(["1253", "40", "4553"], owned.Select(g => g.ExternalId));
        Assert.Equal(["Anno 2205 'Gold'", "Assassin's Creed® Revelations", "Anno 1800"], owned.Select(g => g.Title));
        Assert.All(owned, g =>
        {
            Assert.Null(g.InstallPath);
            Assert.Equal(UbisoftSource.FoundByCloudSaves, g.GetExtra(UbisoftSource.FoundByKey));
        });

        // Installed wins; an ID without a name is skipped (and counted); a cached product not played here is not owned.
        Assert.True(r.Games.Single(g => g.ExternalId == "635").IsInstalled);
        Assert.DoesNotContain(r.Games, g => g.ExternalId is "9999" or "7777");
        Assert.Equal("1 cloud-save folders had no name in the product cache and were skipped", r.OwnedNote);

        // Folder names only: no save file, no ownership blob, and the account folders never reach a game.
        Assert.DoesNotContain(m.FilesRead, f => f.Contains(@"\savegames\", StringComparison.OrdinalIgnoreCase) || f.Contains(@"\ownership\", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(UbiConfigurations, m.FilesRead);
        Assert.DoesNotContain(r.Games.SelectMany(g => (g.Extra ?? new Dictionary<string, string>()).Values), v => v.Contains("11111111", StringComparison.Ordinal));
        Assert.Empty(r.DeniedLog);
    }

    [Fact]
    public async Task Ubisoft_last_played_comes_from_the_play_files_dates_and_no_file_is_opened()
    {
        const string spool = @"C:\Users\Player\AppData\Local\Ubisoft Game Launcher\spool";
        const string a = spool + @"\11111111-2222-3333-4444-555555555555";
        const string b = spool + @"\66666666-7777-8888-9999-000000000000";
        var m = UbisoftMachine();
        void Play(string path, DateTimeOffset at)
        {
            m.File(path, "never read");
            m.Modified[path] = at;
        }

        var early = new DateTimeOffset(2026, 3, 1, 20, 0, 0, TimeSpan.Zero);
        var late = new DateTimeOffset(2026, 5, 1, 20, 0, 0, TimeSpan.Zero);
        Play(a + @"\635.spool", early);
        Play(b + @"\635.spool", late);
        Play(a + @"\4553.spool", early);
        Play(a + @"\5595.spool", DateTimeOffset.UtcNow.AddYears(3));
        Play(a + @"\not-an-id.spool", late);

        var r = await Run(new UbisoftSource(), m);
        DateTimeOffset? Of(string id) => r.Games.Single(g => g.ExternalId == id).LastPlayed;
        Assert.Equal(late, Of("635"));
        Assert.Equal(early, Of("4553"));
        Assert.Null(Of("5595"));
        Assert.Null(Of("1253"));
        Assert.All(r.Games, g => Assert.Null(g.PlaytimeMinutes));

        // Installed games get their date with owned games off too.
        var off = await Run(new UbisoftSource(), m, owned: false);
        Assert.Equal(late, off.Games.Single(g => g.ExternalId == "635").LastPlayed);

        Assert.DoesNotContain(m.FilesRead, f => f.Contains(@"\spool\", StringComparison.OrdinalIgnoreCase));
        Assert.True(DenyList.IsDenied(a + @"\635.spool"));
        Assert.Empty(r.DeniedLog);
    }

    [Fact]
    public async Task Ubisoft_owned_games_need_the_setting_and_survive_a_broken_product_cache()
    {
        var m = UbisoftMachine();
        var off = await Run(new UbisoftSource(), m, owned: false);
        Assert.All(off.Games, g => Assert.True(g.IsInstalled));
        Assert.DoesNotContain(UbiConfigurations, m.FilesRead);

        m.File(UbiConfigurations, [0x0a, 0xff, 0xff, 0xff, 0xff, 0x0f]);
        var broken = await Run(new UbisoftSource(), m);
        Assert.Equal("FormatException: Protobuf length runs past the end", broken.OwnedError);
        Assert.Contains(broken.Games, g => g.ExternalId == "635" && g.IsInstalled);
    }

    [Fact]
    public void Ubisoft_save_files_logs_and_account_cache_stay_denied()
    {
        Assert.True(DenyList.IsDenied(UbiOwnership));
        Assert.True(DenyList.IsDenied(UbiRoot + @"\savegames\11111111\4553\1.save"));
        Assert.True(DenyList.IsDenied(UbiRoot + @"\savegames\11111111\4553\sub"));
        Assert.True(DenyList.IsDenied(UbiRoot + @"\cache\settings\x"));
        Assert.True(DenyList.IsDenied(UbiRoot + @"\cache\configuration\other"));
        Assert.True(DenyList.IsDenied(UbiRoot + @"\logs\launcher_log.txt"));
        Assert.True(DenyList.IsDenied(@"C:\Users\a\AppData\Local\Ubisoft Game Launcher\settings.yaml"));
        Assert.False(DenyList.IsDenied(UbiConfigurations));
        Assert.False(DenyList.IsDenied(UbiRoot + @"\savegames\11111111"));
    }

    [Fact]
    public void Ubisoft_owned_game_opens_only_the_install_page()
    {
        var probe = new SourceProbe(true, UbiRoot, UbiRoot + @"\upc.exe");
        var ubi = new DetectedGame(SourceId.Ubisoft, "4553", "Anno 1800", null) { IsInstalled = false };
        Assert.Equal(new LaunchPlan.Uri("uplay", "install/4553"), new UbisoftSource().PlanInstall(ubi, probe));
        Assert.True(LaunchPlanValidator.Validate(new LaunchPlan.Uri("uplay", "install/4553"), ubi, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("uplay", "launch/4553"), ubi, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("uplay", "install/4554"), ubi, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("uplay", "install/4553"), ubi with { IsInstalled = true, InstallPath = @"C:\Games\Anno" }, probe).Allowed);
    }

    [Fact]
    public void Ubisoft_product_cache_reader_is_bounded()
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal) { "1" };
        var big = new string('x', UbisoftConfigurations.MaxYamlBytes + 1);
        Assert.Empty(UbisoftConfigurations.ReadNames(UbiConfig((1, "root:\n  name: Big\n# " + big)), wanted));
        Assert.Empty(UbisoftConfigurations.ReadNames(UbiConfig((1, "root:\n  name: \n")), wanted));
        Assert.Equal("Real", UbisoftConfigurations.ReadNames(UbiConfig((1, "other:\n  name: Wrong\nroot:\n    name: Deeper\n  name: Real\n")), wanted)["1"]);
        Assert.Throws<Omnishelf.Formats.FormatException>(() => UbisoftConfigurations.ReadNames(new byte[UbisoftConfigurations.MaxBytes + 1], wanted));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => UbisoftConfigurations.ReadNames(Enumerable.Repeat(new byte[] { 0x0a, 0x00 }, UbisoftConfigurations.MaxRecords + 1).SelectMany(x => x).ToArray(), wanted));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => UbisoftConfigurations.ReadNames([0x08, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x01], wanted));
    }

    internal static byte[] UbiConfig(params (long Id, string Yaml)[] products)
    {
        var file = new List<byte>();
        foreach (var (id, yaml) in products)
        {
            var record = ProtoFixtures.Varint(1 << 3).Concat(ProtoFixtures.Varint((ulong)id))
                .Concat(ProtoFixtures.Varint(2 << 3)).Concat(ProtoFixtures.Varint(0))
                .Concat(ProtoFixtures.Field(3, Encoding.UTF8.GetBytes(yaml))).ToArray();
            file.AddRange(ProtoFixtures.Field(1, record));
        }

        return [.. file];
    }

    // ---- Fixture builders -----------------------------------------------------------------------

    /// <summary>packageinfo.vdf as Steam writes it: header, then per package its ID, SHA-1, change number, (v28) token and KeyValues.</summary>
    private static byte[] PackageInfo(int version, params (uint Id, uint[] Apps)[] packages)
    {
        var file = new MemoryStream();
        void U32(uint v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            file.Write(b);
        }

        void Key(byte kind, string k)
        {
            file.WriteByte(kind);
            file.Write(Encoding.UTF8.GetBytes(k + "\0"));
        }

        U32(version == 28 ? 0x06565528u : 0x06565527u);
        U32(1);
        foreach (var (id, apps) in packages)
        {
            U32(id);
            file.Write(new byte[20 + 4 + (version == 28 ? 8 : 0)]);
            Key(0x00, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Key(0x02, "packageid"); U32(id);
            Key(0x02, "billingtype"); U32(10);
            Key(0x00, "appids");
            for (var i = 0; i < apps.Length; i++)
            {
                Key(0x02, i.ToString(System.Globalization.CultureInfo.InvariantCulture)); U32(apps[i]);
            }

            file.WriteByte(0x08); // appids
            Key(0x00, "extended");
            Key(0x01, "purchaserestrictedcountries"); file.Write("\0"u8);
            file.WriteByte(0x08); // extended
            file.WriteByte(0x08); // package
            file.WriteByte(0x08); // root
        }

        U32(uint.MaxValue);
        return file.ToArray();
    }

    private static byte[] AppInfoV29(params (uint Id, string Name, string Type)[] apps) => AppInfo(29, apps, nestedDepth: 0);

    internal static string ShardPath(uint appId) =>
        Fixtures.SteamRoot + $@"\appcache\appinfo\appinfo_{SteamAppInfo.ShardOf(appId):x2}.vdf";

    /// <summary>The sharded cache: each app in the file its ID belongs in.</summary>
    private static void AddShards(FakeRawHost m, params (uint Id, string Name, string Type)[] apps) => AddShards(m, null, apps);

    internal static void AddShards(FakeRawHost m, Dictionary<uint, string>? vr, params (uint Id, string Name, string Type)[] apps)
    {
        foreach (var shard in apps.GroupBy(a => ShardPath(a.Id)))
        {
            m.File(shard.Key, AppInfoShard(vr, [.. shard]));
        }
    }

    private static byte[] AppInfoShard(params (uint Id, string Name, string Type)[] apps) => AppInfoShard(null, apps);

    /// <summary>One appinfo_xx.vdf: the version 29 entries, laid out as header, index, string table and data.</summary>
    private static byte[] AppInfoShard(Dictionary<uint, string>? vr, (uint Id, string Name, string Type)[] apps)
    {
        const int summary = 64;
        var v29 = AppInfo(29, apps, nestedDepth: 0, vr);
        var table = (int)BinaryPrimitives.ReadInt64LittleEndian(v29.AsSpan(8));
        var strings = v29.AsSpan(table + 4);
        var index = new MemoryStream();
        var data = new MemoryStream();
        static void U32(Stream s, uint v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            s.Write(b);
        }

        var at = 16;
        foreach (var (id, _, _) in apps)
        {
            var kv = v29.AsSpan(at + 8 + 60, BinaryPrimitives.ReadInt32LittleEndian(v29.AsSpan(at + 4)) - 60);
            at += 8 + 60 + kv.Length;
            U32(index, id);
            U32(index, (uint)data.Length);
            U32(index, (uint)(20 + kv.Length));
            U32(index, summary);
            index.Write(new byte[summary]);
            data.Write(new byte[20]);
            data.Write(kv);
        }

        var file = new MemoryStream();
        foreach (var v in new[] { 0x0756442Au, 1u, (uint)SteamAppInfo.ShardOf(apps[0].Id), 256u, (uint)apps.Length, (uint)index.Length,
            BinaryPrimitives.ReadUInt32LittleEndian(v29.AsSpan(table)), (uint)strings.Length, (uint)data.Length, 0u, 0u })
        {
            U32(file, v);
        }

        file.Write(index.ToArray());
        file.Write(strings);
        file.Write(data.ToArray());
        return file.ToArray();
    }

    private static byte[] AppInfoV28(params (uint Id, string Name, string Type)[] apps) => AppInfo(28, apps, nestedDepth: 0);

    private static byte[] AppInfoV29Nested(uint id, int depth) => AppInfo(29, [(id, "Deep", "Game")], depth);

    /// <summary>VR flags per app: "openvr" (string "1"), "onlyvr" (int 1), "cat54" (common/category/category_54), "openvr0" (string "0").</summary>
    internal static byte[] AppInfoV29Vr(Dictionary<uint, string> vr, params (uint Id, string Name, string Type)[] apps) => AppInfo(29, apps, nestedDepth: 0, vr);

    private static byte[] AppInfo(int version, (uint Id, string Name, string Type)[] apps, int nestedDepth, Dictionary<uint, string>? vr = null)
    {
        var strings = new List<string>();
        var body = new MemoryStream();
        void U32(Stream s, uint v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            s.Write(b);
        }

        void Key(Stream s, string k)
        {
            if (version == 28)
            {
                s.Write(Encoding.UTF8.GetBytes(k + "\0"));
                return;
            }

            var i = strings.IndexOf(k);
            if (i < 0)
            {
                strings.Add(k);
                i = strings.Count - 1;
            }

            U32(s, (uint)i);
        }

        foreach (var (id, name, type) in apps)
        {
            var kv = new MemoryStream();
            kv.WriteByte(0x00); Key(kv, "appinfo");
            kv.WriteByte(0x02); Key(kv, "appid"); U32(kv, id);
            kv.WriteByte(0x00); Key(kv, "common");
            kv.WriteByte(0x01); Key(kv, "name"); kv.Write(Encoding.UTF8.GetBytes(name + "\0"));
            kv.WriteByte(0x01); Key(kv, "type"); kv.Write(Encoding.UTF8.GetBytes(type + "\0"));
            switch (vr?.GetValueOrDefault(id))
            {
                case "openvr":
                    kv.WriteByte(0x01); Key(kv, "openvrsupport"); kv.Write(Encoding.UTF8.GetBytes("1\0"));
                    break;
                case "openvr0":
                    kv.WriteByte(0x01); Key(kv, "openvrsupport"); kv.Write(Encoding.UTF8.GetBytes("0\0"));
                    break;
                case "onlyvr":
                    kv.WriteByte(0x01); Key(kv, "openvrsupport"); kv.Write(Encoding.UTF8.GetBytes("1\0"));
                    kv.WriteByte(0x02); Key(kv, "onlyvrsupport"); U32(kv, 1);
                    break;
                case "cat54":
                    kv.WriteByte(0x00); Key(kv, "category");
                    kv.WriteByte(0x01); Key(kv, "category_2"); kv.Write(Encoding.UTF8.GetBytes("1\0"));
                    kv.WriteByte(0x01); Key(kv, "category_54"); kv.Write(Encoding.UTF8.GetBytes("1\0"));
                    kv.WriteByte(0x08);
                    break;
            }

            for (var d = 0; d < nestedDepth; d++)
            {
                kv.WriteByte(0x00); Key(kv, "n");
            }

            for (var d = 0; d < nestedDepth; d++)
            {
                kv.WriteByte(0x08);
            }

            kv.WriteByte(0x08); // common
            kv.WriteByte(0x08); // appinfo
            kv.WriteByte(0x08); // root

            U32(body, id);
            U32(body, (uint)(60 + kv.Length));
            body.Write(new byte[60]);
            kv.Position = 0;
            kv.CopyTo(body);
        }

        U32(body, 0);

        var file = new MemoryStream();
        U32(file, version == 29 ? 0x07564429u : 0x07564428u);
        U32(file, 1);
        if (version == 29)
        {
            var offset = 16 + body.Length;
            Span<byte> o = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(o, offset);
            file.Write(o);
        }

        body.Position = 0;
        body.CopyTo(file);
        if (version == 29)
        {
            U32(file, (uint)strings.Count);
            foreach (var s in strings)
            {
                file.Write(Encoding.UTF8.GetBytes(s + "\0"));
            }
        }

        return file.ToArray();
    }

    /// <summary>A small galaxy-2.0.db with the tables and piece types seen on a real install.</summary>
    private static byte[] GalaxyDatabase(bool view, bool wal = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"galaxy-{Guid.NewGuid():N}.db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = (wal ? "PRAGMA journal_mode = WAL;" : "") + (view
                    ? "CREATE TABLE Real (id INTEGER, userId INT64, releaseKey TEXT); CREATE VIEW LibraryReleases AS SELECT * FROM Real;"
                    : "CREATE TABLE LibraryReleases (id INTEGER, userId INT64, releaseKey TEXT);") + """
                    CREATE TABLE GamePieces (releaseKey TEXT, gamePieceTypeId INTEGER, userId INT64, value TEXT, languageId INTEGER);
                    CREATE TABLE GamePieceTypes (id INTEGER, type TEXT);
                    INSERT INTO GamePieceTypes VALUES (8, 'dlcs'), (14, 'originalTitle'), (16, 'title');
                    """ + (wal ? "" : """
                    CREATE TABLE GameTimes (releaseKey TEXT, userId INT64, minutesInGame INTEGER);
                    CREATE TABLE LastPlayedDates (gameReleaseKey TEXT, userId INT64, lastPlayedDate TEXT);
                    INSERT INTO GameTimes VALUES ('gog_1207658924', 1, 4210), ('gog_1423049311', 1, 95), ('gog_1409964317', 1, -5);
                    INSERT INTO LastPlayedDates VALUES ('gog_1207658924', 1, '2026-10-30 21:15:00'), ('gog_1423049311', 1, 'not a date'), ('gog_1409964317', 1, '1999-01-01 00:00:00');
                    """);
                cmd.ExecuteNonQuery();
                var table = view ? "Real" : "LibraryReleases";
                void Release(string key, string title, string? dlcs = null)
                {
                    using var ins = c.CreateCommand();
                    ins.CommandText = $"""
                        INSERT INTO {table} (userId, releaseKey) VALUES (1, $k);
                        INSERT INTO GamePieces VALUES ($k, 16, 1, $t, NULL);
                        INSERT INTO GamePieces VALUES ($k, 14, 1, $o, NULL);
                        """ + (dlcs is null ? "" : "INSERT INTO GamePieces VALUES ($k, 8, 1, $d, NULL);");
                    ins.Parameters.AddWithValue("$k", key);
                    ins.Parameters.AddWithValue("$t", $$"""{"title":"{{title}}"}""");
                    ins.Parameters.AddWithValue("$o", """{"title":"Original"}""");
                    ins.Parameters.AddWithValue("$d", dlcs ?? "");
                    ins.ExecuteNonQuery();
                }

                Release("gog_1423049311", "Cyberpunk 2077", """{"dlcs":["gog_2138109459","gog_1000000001"]}""");
                Release("gog_2138109459", "Cyberpunk 2077: Phantom Liberty");
                Release("gog_1000000001", "J!NX - discount code");
                Release("gog_1207658924", "The Witcher 3"); // Installed: listed once, installed.
                Release("gog_1409964317", "SWAT 4: Gold Edition");
                if (wal)
                {
                    // Windows-1252 text, as one real title has: 0xAE is the registered sign.
                    using var odd = c.CreateCommand();
                    odd.CommandText = """
                        INSERT INTO LibraryReleases (userId, releaseKey) VALUES (1, 'gog_1200000001');
                        INSERT INTO GamePieces VALUES ('gog_1200000001', 16, 1, CAST(X'7B227469746C65223A225472656E6368AE227D' AS TEXT), NULL);
                        """;
                    odd.ExecuteNonQuery();
                }

                Release("epic_Fortnite", "Fortnite"); // Galaxy's Epic import: left to the Epic source.
                Release("xboxone_9NBLGGH4R315", "Halo"); // Galaxy's Xbox import: never used.
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
