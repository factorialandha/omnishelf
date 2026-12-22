using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Sources;
using Omnishelf.Sources.Amazon;
using Omnishelf.Sources.BattleNet;
using Omnishelf.Sources.Ea;
using Omnishelf.Sources.Epic;
using Omnishelf.Sources.Gog;
using Omnishelf.Sources.Itch;
using Omnishelf.Sources.Riot;
using Omnishelf.Sources.Rockstar;
using Omnishelf.Sources.Steam;
using Omnishelf.Sources.Ubisoft;
using Omnishelf.Sources.Xbox;
using Xunit;

namespace Omnishelf.Tests;

public class SourceTests
{
    private static async Task<SourceResult> Run(ISource source, FakeRawHost? machine = null) =>
        await new DetectionRunner(machine ?? Fixtures.FullMachine()).RunAsync(source, TestContext.Current.CancellationToken);

    private static void AssertLaunchable(SourceResult r)
    {
        foreach (var g in r.Games)
        {
            var plan = r.Source.PlanLaunch(g, r.Probe);
            var verdict = LaunchPlanValidator.Validate(plan, g, r.Probe);
            Assert.True(verdict.Allowed, $"{g.Title}: {verdict.Reason} ({plan})");
        }
    }

    [Fact]
    public async Task Steam_finds_installed_games_across_libraries_and_skips_the_rest()
    {
        var r = await Run(new SteamSource());

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(@"C:\Program Files (x86)\Steam\steam.exe", r.Probe.LauncherExe, ignoreCase: true);
        Assert.Equal(["Dota 2", "Portal 2"], r.Games.Select(g => g.Title));
        var dota = r.Games[0];
        Assert.Equal(@"C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta", dota.InstallPath, ignoreCase: true);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1763700000), dota.LastPlayed);
        Assert.Equal(1320, dota.PlaytimeMinutes); // Steam's own playtime.
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Portal 2", r.Games[1].InstallPath);
        AssertLaunchable(r);
        Assert.Equal("steam://rungameid/570", r.Source.PlanLaunch(dota, r.Probe).ToString());
    }

    [Fact]
    public async Task A_game_file_Windows_wont_let_us_read_skips_only_that_game()
    {
        var machine = Fixtures.FullMachine();
        machine.Unreadable.Add(@"C:\Program Files (x86)\Steam\steamapps\appmanifest_570.acf");

        var r = await Run(new SteamSource(), machine);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal("Portal 2", Assert.Single(r.Games).Title);
    }

    [Fact]
    public async Task Epic_keeps_games_and_drops_engine_addons_and_hostile_ids()
    {
        var r = await Run(new EpicSource());

        var game = Assert.Single(r.Games);
        Assert.Equal("Fortnite", game.ExternalId);
        Assert.Equal("com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true",
            r.Source.PlanLaunch(game, r.Probe).ToString());
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Gog_drops_dlc_and_launches_through_galaxy()
    {
        var r = await Run(new GogSource());

        Assert.Equal(["Disco Elysium", "The Witcher 3"], r.Games.Select(g => g.Title));
        var plan = Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(r.Games[1], r.Probe));
        Assert.Equal(["/launchViaAutostart", "/gameId=1207658924", "/command=runGame", @"/path=C:\GOG Games\The Witcher 3"], plan.Args);
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Gog_without_galaxy_runs_the_play_task_after_a_confirm()
    {
        var m = new FakeRawHost();
        Fixtures.AddGog(m);
        m.Reg(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client", @"C:\Nowhere", RegistryView.Registry32);
        var r = await Run(new GogSource(), m);

        Assert.Null(r.Probe.LauncherExe);
        var game = r.Games.Single(g => g.ExternalId == "1207658924");
        var plan = Assert.IsType<LaunchPlan.GameExe>(r.Source.PlanLaunch(game, r.Probe));
        Assert.Equal(@"C:\GOG Games\The Witcher 3\bin\x64\game.exe", plan.ExePath);
        Assert.Equal(["-skip", "intro movie"], plan.Args);
        var verdict = LaunchPlanValidator.Validate(plan, game, r.Probe);
        Assert.True(verdict.Allowed);
        Assert.True(verdict.NeedsConfirmation);
    }

    [Fact]
    public async Task Ubisoft_reads_installs_and_rejects_bad_ids()
    {
        var r = await Run(new UbisoftSource());

        // Far Cry 6 takes its installed-programs name; a name with a control or bidi character falls back to the folder.
        Assert.Equal(["Assassin's Creed Unity", "Far Cry® 6", "Seven"], r.Games.Select(g => g.Title));
        Assert.Equal("uplay://launch/635", r.Source.PlanLaunch(r.Games[0], r.Probe).ToString());
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Ea_uses_installer_data_and_never_resolves_entities()
    {
        var r = await Run(new EaSource());

        var game = Assert.Single(r.Games);
        Assert.Equal("Plants vs. Zombies Garden Warfare 2", game.Title);
        Assert.Equal("1026023,Origin.OFR.50.0001131", game.ExternalId);
        var plan = Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(game, r.Probe));
        Assert.EndsWith(@"\EALauncher.exe", plan.ExePath, StringComparison.Ordinal);
        Assert.Equal(["origin2://game/launch?offerIds=1026023,Origin.OFR.50.0001131"], plan.Args);
        AssertLaunchable(r);
    }

    [Fact]
    public async Task BattleNet_maps_uninstall_uids_to_product_codes()
    {
        var r = await Run(new BattleNetSource());

        var game = Assert.Single(r.Games);
        Assert.Equal("Pro", game.ExternalId);
        Assert.Equal(["--exec=launch Pro"], Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(game, r.Probe)).Args);
        AssertLaunchable(r);
    }

    [Fact]
    public async Task BattleNet_falls_back_to_product_db()
    {
        var m = new FakeRawHost();
        m.File(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", "MZ");
        m.File(@"C:\ProgramData\Battle.net\Agent\product.db", ProtoFixtures.ProductDb(
            ("agent", "agent", @"C:\ProgramData\Battle.net\Agent"),
            ("fenris", "Fen", @"C:\Program Files (x86)\Diablo IV")));
        var r = await Run(new BattleNetSource(), m);

        var game = Assert.Single(r.Games);
        Assert.Equal("Fen", game.ExternalId);
        Assert.Equal(@"C:\Program Files (x86)\Diablo IV", game.InstallPath);
    }

    [Fact]
    public async Task Xbox_uses_gaming_root_game_config_and_known_list_only()
    {
        var r = await Run(new XboxSource());

        Assert.Equal(["Contoso Game", "Forza Horizon 6", "Halo Infinite", "Minecraft"], r.Games.Select(g => g.Title));
        Assert.Equal(@"D:\XboxGames\Forza Horizon 6\Content", r.Games.Single(g => g.Title == "Forza Horizon 6").InstallPath);
        var halo = r.Games.Single(g => g.Title == "Halo Infinite");
        Assert.Equal("activate Microsoft.HaloInfinite_8wekyb3d8bbwe!Game", r.Source.PlanLaunch(halo, r.Probe).ToString());
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Xbox_takes_windows_own_game_list_and_the_rules_list_only_overrides_it()
    {
        // A Store game in WindowsApps that no rules list names: Windows' game list (Game Bar's) confirms it.
        var m = Fixtures.FullMachine();
        m.Packages.Add(new("DovetailGames.TrainSimWorld4_8zrtwt33k1hxt", "DovetailGames.TrainSimWorld4_1.0_x64__8zrtwt33k1hxt",
            @"C:\Program Files\WindowsApps\DovetailGames.TrainSimWorld4_1.0_x64__8zrtwt33k1hxt", "Train Sim World 4", ["AppTrainSimWorld4Shipping"], false, false, true));
        m.Packages.Add(new("Contoso.GameTool_abcdefghjkmnp", "Contoso.GameTool_1_x64__abcdefghjkmnp",
            @"C:\Program Files\WindowsApps\Contoso.GameTool_1_x64__abcdefghjkmnp", "Game Tool", ["App"], false, false, true));
        m.GameFamilies.Add("DovetailGames.TrainSimWorld4_8zrtwt33k1hxt");
        m.GameFamilies.Add("Contoso.GameTool_abcdefghjkmnp");
        m.GameFamilies.Add("Microsoft.NotInstalled_8wekyb3d8bbwe"); // Owned, not installed: no package, so no game.

        var known = new XboxKnownGames(["Microsoft.MinecraftUWP_8wekyb3d8bbwe"], ["Contoso.GameTool_abcdefghjkmnp"]);
        var r = await Run(new XboxSource(known), m);

        Assert.Equal(["Contoso Game", "Forza Horizon 6", "Halo Infinite", "Minecraft", "Train Sim World 4"], r.Games.Select(g => g.Title));
        Assert.DoesNotContain(r.Games, g => g.Title is "Game Tool" or "Calculator");
        Assert.Equal("activate DovetailGames.TrainSimWorld4_8zrtwt33k1hxt!AppTrainSimWorld4Shipping",
            r.Source.PlanLaunch(r.Games.Single(g => g.Title == "Train Sim World 4"), r.Probe).ToString());
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Machine_without_launchers_reports_not_installed()
    {
        var results = await new DetectionRunner(new FakeRawHost()).RunAllAsync(
            AllSources.Create().Where(s => s.Id != SourceId.Xbox), TestContext.Current.CancellationToken);

        Assert.All(results, r => Assert.Equal(SourceStatus.NotInstalled, r.Status));
    }

    [Theory]
    [InlineData("Proton Experimental", true)]
    [InlineData("Proton 9.0", true)]
    [InlineData("Proton BattlEye Runtime", true)]
    [InlineData("Steam Linux Runtime 3.0 (sniper)", true)]
    [InlineData("SteamVR", true)]
    [InlineData("Protonic Reversal", false)]
    [InlineData("The Planet Crafter", false)]
    public void Steam_tools_are_not_games(string name, bool tool) =>
        Assert.Equal(tool, Omnishelf.Sources.Steam.SteamSource.IsToolName(name));

    [Fact]
    public async Task BattleNet_product_db_drops_stale_uninstall_entries_and_adds_flavors()
    {
        var m = new FakeRawHost();
        m.File(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", "MZ");
        Fixtures.Uninstall(m, "World of Warcraft", "World of Warcraft", "Blizzard Entertainment", @"G:\World of Warcraft",
            "\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --uid=wow", RegistryView.Registry32);
        Fixtures.Uninstall(m, "Burning Crusade Classic", "Burning Crusade Classic", "Blizzard Entertainment", @"G:\World of Warcraft",
            "\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --uid=wow_classic", RegistryView.Registry32);
        m.File(@"C:\ProgramData\Battle.net\Agent\product.db", ProtoFixtures.ProductDb(
            ("agent", "agent", @"C:\ProgramData\Battle.net\Agent"),
            ("wow", "WoW", @"G:\World of Warcraft\_retail_"),
            ("wowf", "WoWF", @"G:\World of Warcraft\_forever_")));
        var r = await Run(new BattleNetSource(), m);

        Assert.Equal(["WoW", "WoWF"], r.Games.Select(g => g.ExternalId).Order(StringComparer.Ordinal));
        Assert.Equal("World of Warcraft", r.Games.Single(g => g.ExternalId == "WoW").Title);
        AssertLaunchable(r);
    }

    private static FakeRawHost BattleNetMachine(bool s2Updated)
    {
        var m = new FakeRawHost();
        m.File(@"G:\Battle.net\Battle.net.exe", "MZ");
        Fixtures.Uninstall(m, "Battle.net", "Battle.net", "Blizzard Entertainment", @"G:\Battle.net", "\"G:\\Battle.net\\Battle.net Launcher.exe\" --uninstall", RegistryView.Registry32);
        m.File(@"C:\ProgramData\Battle.net\Agent\product.db", ProtoFixtures.ProductDbWithState(
            ("battle.net", "bna", "G:/Battle.net", null, true, true),
            ("s2", "s2", "G:/StarCraft II", null, true, s2Updated),
            ("wow", "wow", "G:/World of Warcraft", "_retail_", true, true),
            ("wowf", "wowf", "G:/World of Warcraft", "_forever_", true, true),
            ("fenris", "fenris", "G:/Diablo IV", null, true, true)));
        m.File(@"G:\StarCraft II\Support64\SC2Switcher_x64.exe", "MZ");
        m.File(@"G:\World of Warcraft\_retail_\Wow.exe", "MZ");
        m.File(@"G:\World of Warcraft\_forever_\Wow.exe", "MZ");
        // Diablo IV.exe is missing, as it was on the test PC before its update.
        return m;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BattleNet_games_always_start_through_the_client(bool updated)
    {
        // A game started from its own exe gets no sign-in from the client and asks the user to
        // log in again, so even fully updated games with their exe on disk go through the client.
        var r = await Run(new BattleNetSource(), BattleNetMachine(s2Updated: updated));
        Assert.Equal(4, r.Games.Count);
        foreach (var g in r.Games)
        {
            var plan = Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(g, r.Probe));
            Assert.Equal(@"G:\Battle.net\Battle.net.exe", plan.ExePath);
            Assert.Equal([$"--exec=launch {g.ExternalId}"], plan.Args);
            Assert.True(LaunchPlanValidator.Validate(plan, g, r.Probe).Allowed);
        }

        Assert.Equal(@"G:\World of Warcraft\_forever_", r.Games.Single(g => g.ExternalId == "WoWF").InstallPath);
        AssertLaunchable(r);
    }

    [Fact]
    public async Task BattleNet_game_exes_cannot_be_started_directly()
    {
        var r = await Run(new BattleNetSource(), BattleNetMachine(s2Updated: true));
        var s2 = r.Games.Single(g => g.ExternalId == "S2");
        var good = Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(s2, r.Probe));

        Assert.False(LaunchPlanValidator.Validate(good with { ExePath = @"G:\StarCraft II\Support64\SC2Switcher_x64.exe" }, s2, r.Probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(good with { Args = ["--exec=launch WoW"] }, s2, r.Probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.GameExe(@"G:\StarCraft II\Support64\SC2Switcher_x64.exe", ["-launch"], @"G:\StarCraft II"), s2, r.Probe).Allowed);
    }

    [Theory]
    [InlineData(@"..\..\Windows")]
    [InlineData(@"C:\x")]
    public async Task BattleNet_hostile_flavor_keeps_the_install_path(string flavor)
    {
        var m = new FakeRawHost();
        m.File(@"G:\Battle.net\Battle.net.exe", "MZ");
        Fixtures.Uninstall(m, "Battle.net", "Battle.net", "Blizzard Entertainment", @"G:\Battle.net", "\"G:\\Battle.net\\Battle.net Launcher.exe\" --uninstall", RegistryView.Registry32);
        m.File(@"C:\ProgramData\Battle.net\Agent\product.db", ProtoFixtures.ProductDbWithState(
            ("wow", "wow", "G:/World of Warcraft", flavor, true, true)));
        var r = await Run(new BattleNetSource(), m);
        Assert.Equal(@"G:\World of Warcraft", Assert.Single(r.Games).InstallPath);
    }

    [Fact]
    public async Task Amazon_reads_installed_games_from_its_database_and_starts_them_through_the_client()
    {
        var r = await Run(new AmazonSource());

        Assert.Equal(SourceStatus.Ok, r.Status);
        var game = Assert.Single(r.Games); // The uninstalled row and the malformed ID are skipped.
        Assert.Equal("Fallout 3: Game of the Year Edition", game.Title);
        Assert.Equal(Fixtures.AmazonFallout, game.ExternalId);
        Assert.Equal(@"C:\Amazon Games\Library\Fallout 3", game.InstallPath);
        Assert.Equal($"amazon-games://play/{Fixtures.AmazonFallout}", r.Source.PlanLaunch(game, r.Probe).ToString());
        Assert.EndsWith(@"\Amazon Games.exe", r.Probe.LauncherExe, StringComparison.Ordinal);
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Amazon_refuses_a_database_without_its_table()
    {
        var m = new FakeRawHost();
        m.File(Fixtures.AmazonDb, Fixtures.SqliteBytes("CREATE TABLE Other (Id TEXT);"));
        var r = await Run(new AmazonSource(), m);

        Assert.Empty(r.Games);
        Assert.NotEqual(SourceStatus.Ok, r.Status);
    }

    [Fact]
    public async Task Itch_reads_caves_and_runs_a_windows_exe_inside_the_install_folder()
    {
        var r = await Run(new ItchSource());

        Assert.Equal(SourceStatus.Ok, r.Status);
        // The tool, the escape attempt and the Linux-only build are skipped; a second cave of a game is ignored.
        Assert.Equal(["Celeste Classic", "Elsewhere"], r.Games.Select(g => g.Title));
        var celeste = r.Games[0];
        Assert.Equal("1001", celeste.ExternalId);
        Assert.Equal(@"C:\Users\Player\AppData\Roaming\itch\apps\celeste-classic", celeste.InstallPath);
        var plan = Assert.IsType<LaunchPlan.GameExe>(r.Source.PlanLaunch(celeste, r.Probe));
        Assert.Equal(@"C:\Users\Player\AppData\Roaming\itch\apps\celeste-classic\bin\Celeste.exe", plan.ExePath);
        Assert.Equal(@"D:\Games\Elsewhere", r.Games[1].InstallPath);
        AssertLaunchable(r);
        Assert.True(LaunchPlanValidator.Validate(plan, celeste, r.Probe).NeedsConfirmation);
    }

    [Theory]
    [InlineData("""{"candidates":[{"path":"C:\\Windows\\calc.exe","flavor":"windows"}]}""")]
    [InlineData("""{"candidates":[{"path":"..\\x.exe","flavor":"windows"}]}""")]
    [InlineData("""{"candidates":[{"path":"game.bat","flavor":"windows"}]}""")]
    [InlineData("""{"candidates":"nope"}""")]
    [InlineData("not json")]
    public void Itch_never_picks_an_exe_outside_the_game(string verdict) =>
        Assert.Null(ItchSource.Executable(verdict, @"C:\Games\Itch\game"));

    [Fact]
    public async Task Riot_reads_product_settings_and_launches_through_the_riot_client()
    {
        var r = await Run(new RiotSource());

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(@"C:\Riot Games\Riot Client\RiotClientServices.exe", r.Probe.LauncherExe);
        // The Riot Client's own entry and a malformed folder name are skipped; an unknown product keeps its folder name.
        Assert.Equal(["League of Legends", "New Game (PBE)", "VALORANT"], r.Games.Select(g => g.Title).Order(StringComparer.Ordinal));
        var valorant = r.Games.Single(g => g.ExternalId == "valorant.live");
        Assert.Equal(@"C:\Riot Games\VALORANT\live", valorant.InstallPath);
        var plan = Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(valorant, r.Probe));
        Assert.Equal(["--launch-product=valorant", "--launch-patchline=live"], plan.Args);
        AssertLaunchable(r);
    }

    [Fact]
    public void Riot_launch_must_use_the_riot_client_and_the_games_own_product()
    {
        var game = new DetectedGame(SourceId.Riot, "valorant.live", "VALORANT", @"C:\Riot Games\VALORANT\live");
        var probe = new SourceProbe(true, @"C:\Riot Games\Riot Client", @"C:\Riot Games\Riot Client\RiotClientServices.exe");
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(probe.LauncherExe!, ["--launch-product=league_of_legends", "--launch-patchline=live"]), game, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(@"C:\Evil\RiotClientServices.exe", ["--launch-product=valorant", "--launch-patchline=live"]), game, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.GameExe(@"C:\Riot Games\VALORANT\live\VALORANT.exe", [], @"C:\Riot Games\VALORANT\live"), game, probe).Allowed);
        Assert.False(IdPatterns.IsValid(SourceId.Riot, "valorant.live --x"));
    }

    [Fact]
    public async Task Rockstar_finds_games_by_uninstall_entry_and_registry_and_launches_through_the_launcher()
    {
        var r = await Run(new RockstarSource());

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(Fixtures.RockstarLauncher + @"\Launcher.exe", r.Probe.LauncherExe);
        // L.A. Noire's exe is gone and GTA V Enhanced has no InstallFolder, so neither shows.
        Assert.Equal(["Brand New Rockstar Game", "Grand Theft Auto V", "Red Dead Redemption 2"], r.Games.Select(g => g.Title));
        var gta = r.Games.Single(g => g.ExternalId == "gta5");
        Assert.Equal(@"D:\Games\GTAV", gta.InstallPath);
        var plan = Assert.IsType<LaunchPlan.LauncherExe>(r.Source.PlanLaunch(gta, r.Probe));
        Assert.Equal(["-launchTitleInFolder", @"D:\Games\GTAV"], plan.Args);
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Rockstar_titles_come_from_the_rules_bundle_in_use()
    {
        var titles = new[] { new Omnishelf.Rules.RockstarTitle("rdr2", "RDR2 (renamed by rules)", "RDR2.exe") };
        var r = await Run(new RockstarSource(titles));

        // Without a registry mapping for GTA V only the uninstall entries count; L.A. Noire is no longer a
        // known title, so its entry's own name is used and no exe is required.
        Assert.Equal(["Brand New Rockstar Game", "L.A. Noire", "RDR2 (renamed by rules)"], r.Games.Select(g => g.Title));
    }
}
