using System.Text;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;
using Omnishelf.Sources.Epic;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>Epic's rebuilt launcher: its files alone, and next to the old launcher's.</summary>
public class EpicNewLauncherTests
{
    private const string Root = @"C:\Users\Player\AppData\Local\com.epicgames.eglv2";
    private const string Log = Root + @"\installations.jsonl";
    private const string Catalog = Root + @"\cache\prod\catalog-cache.json";
    private const string Library = Root + @"\cache\prod\account\0123abcd\library-cache.json";
    private const string Header = """{"version":1,"writtenAt":"2026-12-01T00:00:00Z","entries":1}""";

    private static Task<SourceResult> Run(FakeRawHost machine, bool owned = false) =>
        new DetectionRunner(machine, includeOwned: owned).RunAsync(new EpicSource(), TestContext.Current.CancellationToken);

    private static string Line(string install, string app, string ns, string item, string dir, string more = "\"complete\":true,\"version\":\"1.0\"") =>
        $$"""{"installationId":"{{install}}","dir":"{{dir.Replace(@"\", @"\\", StringComparison.Ordinal)}}","platform":"Windows","namespace":"{{ns}}","itemId":"{{item}}","artifactId":"{{app}}",{{more}}}""";

    private static string CatalogItem(string id, string title, string app, string categories, string more = "") =>
        $$$"""
        "{{{id}}}":{"item":{"id":"{{{id}}}","title":"{{{title}}}","categories":[{{{string.Join(",", categories.Split(' ').Select(c => $"{{\"path\":\"{c}\"}}"))}}}],"releaseInfo":[{"appId":"{{{app}}}","platform":["Windows"]}]{{{more}}} } }
        """;

    private static string CatalogFile(params string[] items) => "{\"items\":{" + string.Join(",", items) + "}}";

    private static string LibraryItem(string title, string app, string ns, string item) =>
        $$$"""{"title":"{{{title}}}","appId":{"namespaceId":"{{{ns}}}","itemId":"{{{item}}}","appName":"{{{app}}}"}}""";

    private static string LibraryFile(params string[] items) => "{\"items\":[" + string.Join(",", items) + "]}";

    private static FakeRawHost NewLauncherOnly()
    {
        var m = new FakeRawHost();
        m.File(Log, string.Join('\n',
            Header,
            Line("I1", "Close2Sun", "ns1", "c0ffee", @"D:\Epic Games\CloseToTheSun"),
            Line("I2", "SunDlc", "ns1", "dlc1", @"D:\Epic Games\CloseToTheSun", "\"complete\":true,\"parentInstallationId\":\"I1\""),
            Line("I3", "UE_5.8", "ue", "engine", @"D:\Epic Games\UE_5.8"),
            Line("I4", "Tool", "nst", "tool", @"D:\Epic Games\Tool")));
        m.File(Catalog, CatalogFile(
            CatalogItem("c0ffee", "Close to the Sun", "Close2Sun", "games applications"),
            CatalogItem("dlc1", "Close to the Sun DLC", "SunDlc", "addons", ""","mainGameItem":{"id":"c0ffee"}"""),
            CatalogItem("tool", "A Plugin", "Tool", "plugins/engine"),
            CatalogItem("owned1", "Owned Game", "OwnedApp", "games"),
            CatalogItem("asset1", "An Asset", "Asset", "assets"),
            CatalogItem("store1", "Only Seen In The Store", "StoreApp", "games")));
        m.File(Library, LibraryFile(
            LibraryItem("Close to the Sun", "Close2Sun", "ns1", "c0ffee"),
            LibraryItem("Close to the Sun DLC", "SunDlc", "ns1", "dlc1"),
            LibraryItem("Owned Game", "OwnedApp", "ns2", "owned1"),
            LibraryItem("An Asset", "Asset", "ns3", "asset1"),
            LibraryItem("Not In Catalog", "Unknown", "ns4", "unknown1")));
        return m;
    }

    [Fact]
    public async Task New_launcher_alone_lists_its_installed_games()
    {
        var r = await Run(NewLauncherOnly());

        Assert.Equal(SourceStatus.Ok, r.Status);
        var game = Assert.Single(r.Games);
        Assert.Equal(("Close2Sun", "Close to the Sun", @"D:\Epic Games\CloseToTheSun"), (game.ExternalId, game.Title, game.InstallPath));
        var plan = r.Source.PlanLaunch(game, r.Probe);
        Assert.Equal("com.epicgames.launcher://apps/ns1%3Ac0ffee%3AClose2Sun?action=launch&silent=true", plan.ToString());
        Assert.True(LaunchPlanValidator.Validate(plan, game, r.Probe).Allowed);
        var watch = Assert.IsType<WatchTarget.Folder>(Assert.Single(r.Source.WatchTargets(r.Probe)));
        Assert.Equal(new WatchTarget.Folder(Root, "installations.jsonl"), watch);
    }

    [Fact]
    public async Task New_launcher_library_lists_owned_games_and_nothing_only_seen_in_the_store()
    {
        var r = await Run(NewLauncherOnly(), owned: true);

        Assert.Null(r.OwnedError);
        Assert.Equal([("Close to the Sun", true), ("Owned Game", false)], r.Games.Select(g => (g.Title, g.IsInstalled)));
        var owned = r.Games[1];
        var plan = ((IOwnedGamesSource)r.Source).PlanInstall(owned, r.Probe);
        Assert.Equal("com.epicgames.launcher://apps/ns2%3Aowned1%3AOwnedApp?action=install", plan!.ToString());

        // Counts only: no titles and no account ID.
        Assert.StartsWith("new launcher: 4 catalog items: 2 games; skipped 1 not in games, 1 add-ons", r.OwnedNote, StringComparison.Ordinal);
        Assert.Contains("1 library entries not in the catalog", r.OwnedNote, StringComparison.Ordinal);
        Assert.DoesNotContain("0123abcd", r.OwnedNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Old_and_new_launchers_together_list_each_game_once_with_the_new_folder()
    {
        var m = Fixtures.FullMachine(); // The old launcher, with Fortnite in C:\Games\Fortnite.
        Fixtures.AddEpicCatalog(m, Convert.ToBase64String(Encoding.UTF8.GetBytes("""
            [{"id":"old1","namespace":"nso","title":"Old Launcher Game","categories":[{"path":"games"}],"releaseInfo":[{"appId":"OldApp","platform":["Windows"]}]},
             {"id":"owned1","namespace":"ns2","title":"Owned Game","categories":[{"path":"games"}],"releaseInfo":[{"appId":"OwnedApp","platform":["Windows"]}]}]
            """)));
        m.File(Log, string.Join('\n', Header,
            Line("I1", "Fortnite", "fn", "4fe75bbc5a674f4f9b356b5c90567da5", @"D:\New\Fortnite"),
            Line("I2", "Close2Sun", "ns1", "c0ffee", @"D:\New\Sun")));
        m.File(Catalog, CatalogFile(
            CatalogItem("4fe75bbc5a674f4f9b356b5c90567da5", "Fortnite", "Fortnite", "games"),
            CatalogItem("c0ffee", "Close to the Sun", "Close2Sun", "games"),
            CatalogItem("owned1", "Owned Game", "OwnedApp", "games")));
        m.File(Library, LibraryFile(LibraryItem("Owned Game", "OwnedApp", "ns2", "owned1")));

        var r = await Run(m, owned: true);

        Assert.Null(r.OwnedError);
        Assert.Equal(["Close to the Sun", "Fortnite", "Old Launcher Game", "Owned Game"], r.Games.Select(g => g.Title));
        Assert.Equal(@"D:\New\Fortnite", r.Games[1].InstallPath);
        Assert.Equal([true, true, false, false], r.Games.Select(g => g.IsInstalled));
        Assert.Equal(["*.item", "installations.jsonl"], r.Source.WatchTargets(r.Probe).Cast<WatchTarget.Folder>().Select(w => w.Filter));
    }

    [Fact]
    public async Task Old_launcher_games_stay_when_the_new_log_is_unreadable()
    {
        var m = Fixtures.FullMachine();
        m.File(Log, "not json");
        var r = await Run(m);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Equal("Fortnite", Assert.Single(r.Games).Title);
    }

    [Theory]
    [InlineData(@"C:\Games\Fortnite", 0)] // The new launcher removed it; the old manifest is a leftover.
    [InlineData(@"D:\Elsewhere\Fortnite", 1)] // Another copy was removed; the old launcher's is still there.
    public async Task A_game_the_new_launcher_uninstalled_is_not_brought_back_by_a_leftover_manifest(string removedFrom, int expected)
    {
        var m = Fixtures.FullMachine();
        m.File(Log, string.Join('\n', Header,
            Line("I1", "Fortnite", "fn", "4fe75bbc5a674f4f9b356b5c90567da5", removedFrom),
            """{"installationId":"I1","deleted":true}"""));
        Assert.Equal(expected, (await Run(m)).Games.Count);
    }

    [Fact]
    public async Task Without_a_catalog_the_kept_manifest_names_the_game_then_the_folder_does()
    {
        var m = new FakeRawHost();
        m.File(Log, string.Join('\n', Header,
            Line("I1", "Close2Sun", "ns1", "c0ffee", @"D:\Epic\Sun"),
            Line("I2", "OtherApp", "ns2", "item2", @"D:\Epic\Other Game"),
            Line("I3", "Plug", "ns3", "item3", @"D:\Epic\Plug"),
            Line("../../x", "Escape", "ns4", "item4", @"D:\Epic\Escape"),
            Line("I5", "Bad", "ns&calc", "item5", @"D:\Epic\Bad")));
        m.File(Root + @"\import-scan\v1-items\I1.item", Fixtures.EpicItem("Close2Sun", "Close to the Sun", @"D:\Epic\Sun", "ns1", "c0ffee", "[\"games\"]"));
        m.File(Root + @"\import-scan\v1-items\I3.item", Fixtures.EpicItem("Plug", "Plugin", @"D:\Epic\Plug", "ns3", "item3", "[\"plugins\"]"));

        var r = await Run(m);
        Assert.Equal(["Close to the Sun", "Escape", "Other Game"], r.Games.Select(g => g.Title));
        Assert.Equal(42, r.Games[0].SizeBytes);
    }

    [Fact]
    public async Task The_previous_log_stands_in_while_the_log_is_being_replaced()
    {
        var m = new FakeRawHost();
        m.File(Log + ".prev", Header + "\n" + Line("I1", "Close2Sun", "ns1", "c0ffee", @"D:\Epic\Sun"));
        Assert.Single((await Run(m)).Games);

        m.File(Log, "{\"vers");
        Assert.Single((await Run(m)).Games);
    }

    [Fact]
    public async Task An_unreadable_catalog_is_an_owned_error_and_keeps_installed_games()
    {
        var m = NewLauncherOnly();
        m.File(Catalog, "{\"entries\":[]}");
        var r = await Run(m, owned: true);

        Assert.Equal("FormatException: Catalog has no items", r.OwnedError);
        Assert.Contains(r.Games, g => g.ExternalId == "Close2Sun" && g.IsInstalled);
    }

    [Fact]
    public async Task One_launchers_lost_list_is_an_owned_error_and_keeps_the_others_games()
    {
        var m = NewLauncherOnly();
        Fixtures.AddEpicCatalog(m, Convert.ToBase64String(Encoding.UTF8.GetBytes("""
            [{"id":"old1","namespace":"nso","title":"Old Launcher Game","categories":[{"path":"games"}],"releaseInfo":[{"appId":"OldApp","platform":["Windows"]}]}]
            """)));
        m.File(Library, "\uFEFF{\"entries\":[]}"); // Also proves a byte order mark is no obstacle.
        var r = await Run(m, owned: true);

        Assert.Equal("FormatException: Library list has no items", r.OwnedError);
        Assert.Contains(r.Games, g => g.Title == "Old Launcher Game" && !g.IsInstalled);
        Assert.Contains("new launcher's list unreadable", r.OwnedNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_new_launchers_files_are_marked_preview()
    {
        Assert.True((await Run(NewLauncherOnly())).Probe.IsPreview);
        Assert.False((await Run(Fixtures.FullMachine())).Probe.IsPreview);
    }

    [Fact]
    public async Task Only_the_five_named_files_are_readable_in_the_new_launchers_folder()
    {
        var m = NewLauncherOnly();
        string[] secrets = [Root + @"\settings\app-settings.json", Root + @"\cache\prod\account\0123abcd\session.json", Root + @"\auth.json"];
        foreach (var s in secrets)
        {
            m.File(s, "SECRET-TOKEN");
            Assert.True(DenyList.IsDenied(s));
        }

        var r = await Run(m, owned: true);
        Assert.Empty(r.DeniedLog);
        Assert.Equal(new[] { Catalog, Library, Log }.Order(StringComparer.OrdinalIgnoreCase), m.FilesRead.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));

        // The library list is personal, so it is only read with owned games turned on.
        var off = NewLauncherOnly();
        await Run(off);
        Assert.DoesNotContain(Library, off.FilesRead, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Install_log_keeps_the_last_state_of_each_install()
    {
        var log = JsonFormats.ParseEpicInstallLog(string.Join("\r\n", Header,
            Line("done", "A", "n", "i", @"C:\A", "\"complete\":false,\"pendingVersion\":\"1\""),
            Line("done", "A", "n", "i", @"C:\A"),
            Line("first", "B", "n", "i", @"C:\B", "\"complete\":false,\"pendingVersion\":\"1\""),
            Line("updating", "C", "n", "i", @"C:\C", "\"complete\":false,\"version\":\"1\",\"pendingVersion\":\"2\""),
            Line("updating2", "D", "n", "i", @"C:\D", "\"complete\":true"),
            Line("updating2", "D", "n", "i", @"C:\D", "\"complete\":false,\"pendingVersion\":\"2\""),
            Line("again", "E", "n", "i", @"C:\E"),
            """{"installationId":"again","deleted":true}""",
            Line("again", "E", "n", "i", @"C:\E", "\"complete\":false,\"pendingVersion\":\"1\""),
            Line("fab", "F", "n", "i", @"C:\F", "\"complete\":true,\"isFab\":true"),
            "{\"installationId\":\"torn\",\"comp"));

        Assert.Equal(["done", "updating", "updating2", "fab"], log.Where(i => i.Installed).Select(i => i.InstallationId));
        Assert.True(log.Single(i => i.InstallationId == "fab").IsPart);
        Assert.DoesNotContain(log, i => i.InstallationId == "torn");
        Assert.Empty(JsonFormats.ParseEpicInstallLog(""));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicInstallLog("nope\nnope"));
    }

    [Fact]
    public void New_files_that_are_too_big_or_shaped_differently_are_refused()
    {
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicLibrary("{}"u8.ToArray()));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicLibrary(new byte[JsonFormats.MaxInstallLogBytes + 1]));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicCatalogDetails("[]"u8.ToArray(), new HashSet<string>()));
        Assert.Throws<Omnishelf.Formats.FormatException>(() => JsonFormats.ParseEpicCatalogDetails(new byte[JsonFormats.MaxNewCatalogBytes + 1], new HashSet<string>()));
    }
}
