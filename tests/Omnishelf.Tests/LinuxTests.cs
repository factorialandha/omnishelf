using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Platform.Linux;
using Omnishelf.Sources;
using Omnishelf.Sources.Heroic;
using Omnishelf.Sources.Lutris;
using Omnishelf.Sources.Steam;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>The Linux build: Z:\ paths, Steam's Linux folders, Heroic, Lutris, and the Linux platform layer.</summary>
public class LinuxTests
{
    private const string Home = @"Z:\home\player";

    private static FakeRawHost LinuxMachine()
    {
        var m = new FakeRawHost()
            .Known(KnownFolder.UserProfile, Home)
            .Known(KnownFolder.LocalApplicationData, Home + @"\.local\share")
            .Known(KnownFolder.RoamingApplicationData, Home + @"\.config")
            .Known(KnownFolder.ProgramData, null)
            .Known(KnownFolder.ProgramFiles, null)
            .Known(KnownFolder.ProgramFilesX86, null);
        m.Drives.Clear();
        return m;
    }

    private static async Task<SourceResult> Run(ISource source, FakeRawHost machine) =>
        await new DetectionRunner(machine).RunAsync(source, TestContext.Current.CancellationToken);

    private static void AssertLaunchable(SourceResult r)
    {
        Assert.NotEmpty(r.Games);
        foreach (var g in r.Games)
        {
            var plan = r.Source.PlanLaunch(g, r.Probe);
            var verdict = LaunchPlanValidator.Validate(plan, g, r.Probe);
            Assert.True(verdict.Allowed, $"{g.Title}: {verdict.Reason} ({plan})");
        }
    }

    [Theory]
    [InlineData("/home/me/Games", @"Z:\home\me\Games")]
    [InlineData("/", @"Z:\")]
    [InlineData("/home/me/../me/Games/./x", @"Z:\home\me\Games\x")]
    public void Linux_paths_become_z_drive_paths_and_back(string posix, string windows)
    {
        Assert.Equal(windows, WinPath.FromPosix(posix));
        Assert.Equal(WinPath.FromPosix(posix) is { } w ? WinPath.ToPosix(w) : null, windows == @"Z:\" ? "/" : posix.Replace("/../me", "", StringComparison.Ordinal).Replace("/./", "/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("/home/me/a\\b")]
    [InlineData("/home/me/c:stream")]
    [InlineData("/../..")]
    public void Odd_linux_paths_are_refused(string? posix) => Assert.Null(WinPath.FromPosix(posix));

    [Fact]
    public void Only_z_drive_paths_map_back_to_linux() => Assert.Null(WinPath.ToPosix(@"C:\Windows"));

    [Fact]
    public async Task Steam_on_linux_reads_linux_library_paths_and_lists_each_game_once()
    {
        var root = Home + @"\.local\share\Steam";
        var m = LinuxMachine()
            .File(root + @"\steam.sh", "#!/bin/sh")
            .File(root + @"\steamapps\libraryfolders.vdf", """
                "libraryfolders"
                {
                    "0" { "path" "/home/player/.local/share/Steam" }
                    "1" { "path" "/mnt/games/SteamLibrary" }
                }
                """)
            .File(root + @"\steamapps\appmanifest_620.acf", """
                "AppState" { "appid" "620" "name" "Portal 2" "installdir" "Portal 2" "StateFlags" "4" }
                """)
            .File(@"Z:\mnt\games\SteamLibrary\steamapps\appmanifest_570.acf", """
                "AppState" { "appid" "570" "name" "Dota 2" "installdir" "dota 2 beta" "StateFlags" "4" }
                """);

        var r = await Run(new SteamSource(), m);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(root + @"\steam.sh", r.Probe.LauncherExe);
        Assert.Equal(["Dota 2", "Portal 2"], r.Games.Select(g => g.Title).Order());
        Assert.Contains(r.Games, g => g.InstallPath == @"Z:\mnt\games\SteamLibrary\steamapps\common\dota 2 beta");
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Steam_flatpak_folder_is_found()
    {
        var root = Home + @"\.var\app\com.valvesoftware.Steam\.local\share\Steam";
        var m = LinuxMachine()
            .File(root + @"\steam.sh", "#!/bin/sh")
            .File(root + @"\steamapps\appmanifest_620.acf", """
                "AppState" { "appid" "620" "name" "Portal 2" "installdir" "Portal 2" "StateFlags" "4" }
                """);

        var r = await Run(new SteamSource(), m);

        Assert.Equal(root, r.Probe.InstallRoot);
        Assert.Equal("Portal 2", Assert.Single(r.Games).Title);
    }

    [Fact]
    public async Task Steam_never_looks_in_linux_folders_on_windows()
    {
        var r = await Run(new SteamSource(), new FakeRawHost());
        Assert.False(r.Probe.Installed);
    }

    private const string HeroicRoot = Home + @"\.config\heroic";

    private static FakeRawHost HeroicMachine() => LinuxMachine()
        .File(HeroicRoot + @"\legendaryConfig\legendary\installed.json", """
            {
              "Fortnite": { "app_name": "Fortnite", "title": "Fortnite", "install_path": "/home/player/Games/Heroic/Fortnite", "is_dlc": false },
              "SomeDlc": { "app_name": "SomeDlc", "title": "A DLC", "install_path": "/home/player/Games/Heroic/Dlc", "is_dlc": true },
              "bad id!": { "app_name": "bad id!", "title": "Hostile", "install_path": "/tmp/x" }
            }
            """)
        .File(HeroicRoot + @"\gog_store\installed.json", """
            { "installed": [ { "appName": "1207658924", "install_path": "/home/player/Games/Heroic/Unreal Gold", "is_dlc": false, "platform": "windows" } ] }
            """)
        .File(HeroicRoot + @"\store_cache\gog_library.json", """
            { "games": [ { "app_name": "1207658924", "title": "Unreal Gold" } ] }
            """)
        .File(HeroicRoot + @"\nile_config\nile\installed.json", """
            [ { "id": "amzn1.adg.product.1234-abcd", "path": "/home/player/Games/Heroic/Some Amazon Game" } ]
            """)
        .File(HeroicRoot + @"\sideload_apps\library.json", """
            { "games": [ { "app_name": "Xy12Ab", "title": "My Own Game", "is_installed": true, "folder_name": "/home/player/Games/Own" } ] }
            """)
        .File(HeroicRoot + @"\legendaryConfig\legendary\user.json", """{ "access_token": "secret" }""")
        .File(HeroicRoot + @"\gog_store\auth.json", """{ "access_token": "secret" }""");

    [Fact]
    public async Task Heroic_lists_epic_gog_amazon_and_added_games_and_launches_them_through_heroic()
    {
        var m = HeroicMachine();
        var r = await Run(new HeroicSource(), m);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(["Fortnite", "My Own Game", "Some Amazon Game", "Unreal Gold"], r.Games.Select(g => g.Title).Order());
        var fortnite = r.Games.Single(g => g.Title == "Fortnite");
        Assert.Equal("legendary.Fortnite", fortnite.ExternalId);
        Assert.Equal(@"Z:\home\player\Games\Heroic\Fortnite", fortnite.InstallPath);
        Assert.Equal("heroic://launch?appName=Fortnite&runner=legendary", r.Source.PlanLaunch(fortnite, r.Probe).ToString());
        Assert.Equal("heroic://launch?appName=amzn1.adg.product.1234-abcd&runner=nile",
            r.Source.PlanLaunch(r.Games.Single(g => g.Title == "Some Amazon Game"), r.Probe).ToString());
        AssertLaunchable(r);
    }

    [Fact]
    public async Task Heroic_never_reads_account_files()
    {
        var m = HeroicMachine();
        await Run(new HeroicSource(), m);

        Assert.DoesNotContain(m.FilesRead, f => f.EndsWith("user.json", StringComparison.OrdinalIgnoreCase) || f.EndsWith("auth.json", StringComparison.OrdinalIgnoreCase));
        Assert.True(DenyList.IsDenied(HeroicRoot + @"\legendaryConfig\legendary\user.json"));
        Assert.True(DenyList.IsDenied(HeroicRoot + @"\gog_store\auth.json"));
        Assert.True(DenyList.IsDenied(Home + @"\.config\heroic\nile_config\nile\user.json"));
    }

    [Fact]
    public async Task Heroic_flatpak_config_is_found()
    {
        var root = Home + @"\.var\app\com.heroicgameslauncher.hgl\config\heroic";
        var m = LinuxMachine().File(root + @"\sideload_apps\library.json", """
            { "games": [ { "app_name": "abc", "title": "Added", "is_installed": true } ] }
            """);

        var r = await Run(new HeroicSource(), m);

        Assert.Equal(root, r.Probe.InstallRoot);
        Assert.Equal("Added", Assert.Single(r.Games).Title);
    }

    [Fact]
    public void Heroic_launch_link_rejects_a_bad_runner_or_id()
    {
        var game = new DetectedGame(SourceId.Heroic, "legendary.Fortnite", "Fortnite", null);
        var probe = new SourceProbe(true, HeroicRoot);

        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("heroic", "launch?appName=Other&runner=legendary"), game, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "rungameid/1"), game, probe).Allowed);
        Assert.False(IdPatterns.IsValid(SourceId.Heroic, "wine.Fortnite"));
        Assert.False(IdPatterns.IsValid(SourceId.Heroic, "legendary.a&runner=x"));
    }

    private const string LutrisDb = Home + @"\.local\share\lutris\pga.db";

    private static byte[] LutrisDatabase() => Fixtures.SqliteBytes("""
        CREATE TABLE games (id INTEGER PRIMARY KEY, name TEXT, slug TEXT, runner TEXT, directory TEXT, installed INTEGER, lastplayed INTEGER, playtime REAL);
        INSERT INTO games VALUES (1, 'Battle.net', 'battlenet', 'wine', '/home/player/Games/battlenet', 1, 1763700000, 2.5);
        INSERT INTO games VALUES (2, 'Not Installed', 'gone', 'wine', NULL, 0, NULL, NULL);
        INSERT INTO games VALUES (3, 'Native Game', 'native', 'linux', '/home/player/Games/native', 1, NULL, NULL);
        """);

    [Fact]
    public async Task Lutris_lists_installed_games_with_playtime_and_launches_through_lutris()
    {
        var m = LinuxMachine().File(LutrisDb, LutrisDatabase()).File(Home + @"\.local\share\lutris\cookies", "secret");
        var r = await Run(new LutrisSource(), m);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal(["Battle.net", "Native Game"], r.Games.Select(g => g.Title).Order());
        var bnet = r.Games.Single(g => g.ExternalId == "1");
        Assert.Equal(150, bnet.PlaytimeMinutes);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1763700000), bnet.LastPlayed);
        Assert.Equal(@"Z:\home\player\Games\battlenet", bnet.InstallPath);
        Assert.Equal("lutris://rungameid/1", r.Source.PlanLaunch(bnet, r.Probe).ToString());
        AssertLaunchable(r);
        Assert.True(DenyList.IsDenied(Home + @"\.local\share\lutris\cookies"));
        Assert.False(DenyList.IsDenied(LutrisDb));
    }

    [Fact]
    public void Linux_sources_are_used_only_when_the_app_says_so()
    {
        Assert.Equal(["steam", "heroic", "lutris"], AllSources.CreateLinux().Select(s => s.Id.Value));
        Assert.DoesNotContain(AllSources.CreateWindows(), s => s.Id == SourceId.Heroic || s.Id == SourceId.Lutris);
    }

    [Theory]
    [InlineData("legendary.Fortnite", "epic", "Fortnite", true)]
    [InlineData("gog.1207658924", "gog", "1207658924", true)]
    [InlineData("nile.amzn1.adg.product.1234-abcd", "amazon", "amzn1.adg.product.1234-abcd", true)]
    [InlineData("sideload.Xy12Ab", "heroic", "sideload.Xy12Ab", false)]
    public void Heroic_games_get_art_by_their_store_id(string id, string source, string lookupId, bool canLookUp)
    {
        var game = new DetectedGame(SourceId.Heroic, id, "Some Game", null);
        var lookup = Omnishelf.Library.CoverCache.Lookup(game);

        Assert.Equal(source, lookup.Source.Value);
        Assert.Equal(lookupId, lookup.ExternalId);
        Assert.Equal(canLookUp, Omnishelf.Library.CoverCache.CanLookUp(game));
        Assert.False(Omnishelf.Library.CoverCache.CanLookUp(new DetectedGame(SourceId.Lutris, "1", "Diablo IV", null)));
    }

    [Fact]
    public void Lutris_links_go_to_xdg_open_without_slashes() =>
        Assert.Equal("lutris:rungameid/7", LinuxLaunchExecutor.LinkFor(new LaunchPlan.Uri("lutris", "rungameid/7")));

    [Theory]
    [InlineData("Z:\\home\\me\\.local\\share\\Steam\\steamapps\\common\\Game\\game.exe\0-arg\0", @"Z:\home\me\.local\share\Steam\steamapps\common\Game\game.exe")]
    [InlineData("/home/me/Games/x/game.exe\0", @"Z:\home\me\Games\x\game.exe")]
    [InlineData("C:\\windows\\system32\\services.exe\0", null)]
    [InlineData("", null)]
    public void Wine_programs_are_matched_only_on_the_linux_drive(string cmdline, string? expected) =>
        Assert.Equal(expected, LinuxProcessSnapshot.WineProgram(cmdline));

    [Fact]
    public void Linux_known_folders_follow_xdg()
    {
        var env = new Dictionary<string, string> { ["HOME"] = "/home/me", ["XDG_CONFIG_HOME"] = "/home/me/cfg" };
        var host = new LinuxRawHost(n => env.GetValueOrDefault(n));

        Assert.Equal(@"Z:\home\me", host.GetKnownFolder(KnownFolder.UserProfile));
        Assert.Equal(@"Z:\home\me\.local\share", host.GetKnownFolder(KnownFolder.LocalApplicationData));
        Assert.Equal(@"Z:\home\me\cfg", host.GetKnownFolder(KnownFolder.RoamingApplicationData));
        Assert.Null(host.GetKnownFolder(KnownFolder.ProgramData));
        Assert.Null(host.ReadRegistryString(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath"));
    }

    [Fact]
    public void Linux_host_reads_real_files_and_checks_where_they_really_are()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var dir = Directory.CreateTempSubdirectory("omnishelf-linux-");
        try
        {
            var file = Path.Combine(dir.FullName, "a.txt");
            File.WriteAllText(file, "hello");
            var link = Path.Combine(dir.FullName, "link.txt");
            File.CreateSymbolicLink(link, file);
            var host = new LinuxRawHost();

            var z = WinPath.FromPosix(file)!;
            Assert.True(host.FileExists(z));
            Assert.Contains(z, host.ListFiles(WinPath.FromPosix(dir.FullName)!, "*.txt"));
            string? seen = null;
            Assert.Equal("hello"u8.ToArray(), host.ReadAllBytes(WinPath.FromPosix(link)!, 100, f => (seen = f) is not null));
            Assert.Equal(z, seen); // The link was followed to the real file before the check.
            Assert.Throws<ReadDeniedException>(() => host.ReadAllBytes(WinPath.FromPosix(link)!, 100, _ => false));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
