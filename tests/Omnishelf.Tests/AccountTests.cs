using System.Net;
using System.Text;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Rules;
using Omnishelf.Sources.Accounts;
using Omnishelf.Sources.BattleNet;
using Omnishelf.Sources.Gog;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>Optional store sign-in, part 1 (GOG and Battle.net): allowlists, parsers, merge, the saved import (threat rows T18–T24).</summary>
public sealed class AccountTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "omnishelf-accounts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class FakeHttp(Func<Uri, AccountResponse> answer) : IAccountHttp
    {
        public List<Uri> Asked { get; } = [];

        public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            Asked.Add(uri);
            return Task.FromResult(answer(uri));
        }
    }

    private static AccountResponse Json(string body) => new(HttpStatusCode.OK, body, "application/json");

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    // ---- Allowlists (T20, T22) ----------------------------------------------------------------

    [Theory]
    [InlineData("https://www.gog.com/account/", true)]
    [InlineData("https://login.gog.com/auth", true)]
    [InlineData("https://gog.com/", true)]
    [InlineData("about:blank", true)]
    [InlineData("http://www.gog.com/account/", false)]
    [InlineData("https://www.gog.com:8443/", false)]
    [InlineData("https://user@www.gog.com/", false)]
    [InlineData("https://evilgog.com/", false)]
    [InlineData("https://gog.com.evil.example/", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://www.google.com/search?q=x", false)]
    [InlineData("https://www.google.com/recaptcha/api2/anchor", false)]
    public void Gog_sign_in_window_shows_only_gog_pages(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Gog.AllowsNavigation(new Uri(url)));

    [Theory]
    [InlineData("https://login.gog.com/auth", true)]
    [InlineData("https://challenges.cloudflare.com/cdn-cgi/challenge-platform/h/b/turnstile", true)]
    [InlineData("https://consentcdn.cookiebot.com/sdk/bc-v4.min.html", true)]
    [InlineData("about:blank", true)]
    [InlineData("about:srcdoc", true)]
    [InlineData("https://creatives.attn.tv/creatives-iframe", false)]
    [InlineData("https://gum.criteo.com/syncframe", false)]
    [InlineData("http://challenges.cloudflare.com/", false)]
    [InlineData("https://challenges.cloudflare.com.evil.example/", false)]
    [InlineData("https://evilcookiebot.com/", false)]
    [InlineData("data:text/html,hi", false)]
    [InlineData("javascript:alert(1)", false)]
    public void Gog_sign_in_page_frames_only_store_captcha_and_consent(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Gog.AllowsFrame(new Uri(url)));

    [Fact]
    public void Frame_hosts_never_widen_top_level_navigation()
    {
        Assert.False(AccountEndpoints.Gog.AllowsNavigation(new Uri("https://challenges.cloudflare.com/")));
        Assert.False(AccountEndpoints.BattleNet.AllowsNavigation(new Uri("https://hcaptcha.com/")));
    }

    [Theory]
    [InlineData("https://menu.gog.com/v1/account/basic", true)]
    [InlineData("https://www.gog.com/u/someone/games/stats?page=2", true)]
    [InlineData("https://www.gog.com/account/getFilteredProducts?page=1", true)]
    [InlineData("https://www.gog.com/account/settings", false)]
    [InlineData("https://www.gog.com/cart/add", false)]
    [InlineData("https://www.gog.com/u/../account/settings", false)]
    [InlineData("http://menu.gog.com/v1/account/basic", false)]
    [InlineData("https://embed.gog.com/userData.json", false)]
    public void Gog_import_may_only_call_read_only_library_endpoints(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Gog.AllowsApi(new Uri(url)));

    [Theory]
    [InlineData("https://account.battle.net/api/games-and-subs", true)]
    [InlineData("https://account.battle.net/api/classic-games", false)]
    [InlineData("https://account.battle.net/api/details", false)]
    [InlineData("https://account.battle.net/security", false)]
    [InlineData("https://us.shop.battle.net/api/checkout", false)]
    public void Battle_net_import_may_only_call_the_games_list(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.BattleNet.AllowsApi(new Uri(url)));

    [Theory]
    [InlineData(".gog.com", true)]
    [InlineData("menu.gog.com", true)]
    [InlineData("www.gog.com", true)]
    [InlineData("com", false)]
    [InlineData(".com", false)]
    [InlineData("gog.com.evil.example", false)]
    [InlineData("login.gog.com", false)]
    [InlineData(".google.com", false)]
    public void Only_cookies_for_the_store_domain_or_api_hosts_are_copied(string domain, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Gog.AllowsCookieDomain(domain));

    [Fact]
    public async Task Requests_outside_the_list_are_refused_before_anything_is_sent()
    {
        using var http = new AccountHttp(AccountEndpoints.Gog, [], null);
        await Assert.ThrowsAsync<AccountEndpointDeniedException>(() => http.GetAsync(new Uri("https://www.gog.com/account/settings"), CancellationToken.None));
        await Assert.ThrowsAsync<AccountEndpointDeniedException>(() => http.GetAsync(new Uri("https://example.com/"), CancellationToken.None));
    }

    [Fact]
    public void Only_cookies_for_the_store_api_hosts_are_sent_and_only_to_matching_hosts()
    {
        using var http = new AccountHttp(AccountEndpoints.Gog,
        [
            new SessionCookie("gog-al", "abc", ".gog.com", "/"),
            new SessionCookie("menu", "m1", "menu.gog.com", "/"),
            new SessionCookie("google", "g", ".google.com", "/"),
            new SessionCookie("tld", "t", "com", "/"),
            new SessionCookie("bad;name", "x", ".gog.com", "/"),
            new SessionCookie("inj", "a\r\nX-Evil: 1", ".gog.com", "/"),
            new SessionCookie("scoped", "s", ".gog.com", "/account/"),
        ], null);

        Assert.Equal("gog-al=abc", http.CookieHeaderFor(new Uri("https://www.gog.com/u/x/games/stats")));
        Assert.Equal("gog-al=abc; menu=m1", http.CookieHeaderFor(new Uri("https://menu.gog.com/v1/account/basic")));
        Assert.Equal("gog-al=abc; scoped=s", http.CookieHeaderFor(new Uri("https://www.gog.com/account/getFilteredProducts")));
    }

    // ---- GOG ------------------------------------------------------------------------------------

    private const string GogBasic = """{"isLoggedIn":true,"username":"player_1","userId":"48628349957132247","accessToken":"SECRET","clientId":"x"}""";

    private static string GogStats(int page, int pages, params (string Id, string Title, int? Minutes)[] games)
    {
        var items = games.Select(g =>
        {
            var stats = g.Minutes is { } m
                ? "{\"48628349957132247\":{\"playtime\":" + m + ",\"lastSession\":\"2026-11-30T20:00:00+00:00\"}}"
                : "[]";
            return "{\"game\":{\"id\":\"" + g.Id + "\",\"title\":\"" + g.Title + "\"},\"stats\":" + stats + "}";
        });
        return "{\"page\":" + page + ",\"pages\":" + pages + ",\"_embedded\":{\"items\":[" + string.Join(",", items) + "]}}";
    }

    [Fact]
    public async Task Gog_reads_every_stats_page_with_playtime()
    {
        var http = new FakeHttp(u => u.Host == "menu.gog.com" ? Json(GogBasic)
            : u.Query.Contains("page=1", StringComparison.Ordinal) ? Json(GogStats(1, 2, ("1207658924", "The Witcher: Enhanced Edition", 754), ("1495134320", "The Witcher 3: Wild Hunt", null)))
            : Json(GogStats(2, 2, ("1207658924", "The Witcher: Enhanced Edition", 754), ("2093619782", "Cyberpunk 2077®", 3120))));

        var import = await new GogAccountProvider().TryImportAsync(http, Now, CancellationToken.None);

        Assert.NotNull(import);
        Assert.Equal(SourceId.Gog, import!.Source);
        Assert.Equal(["1207658924", "1495134320", "2093619782"], import.Games.Select(g => g.ExternalId));
        Assert.Equal(754, import.Games[0].PlaytimeMinutes);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 20, 0, 0, TimeSpan.Zero), import.Games[0].LastPlayed);
        Assert.Null(import.Games[1].PlaytimeMinutes);
        Assert.Equal("Cyberpunk 2077®", import.Games[2].Title);
        Assert.All(http.Asked, u => Assert.True(AccountEndpoints.Gog.AllowsApi(u)));
        Assert.Contains(http.Asked, u => u.AbsolutePath == "/u/player_1/games/stats");
    }

    [Fact]
    public async Task Gog_not_signed_in_yet_imports_nothing()
    {
        var http = new FakeHttp(_ => Json("""{"isLoggedIn":false}"""));
        Assert.Null(await new GogAccountProvider().TryImportAsync(http, Now, CancellationToken.None));
        Assert.Single(http.Asked);
    }

    [Fact]
    public async Task Gog_falls_back_to_the_product_list_when_stats_are_unavailable()
    {
        var http = new FakeHttp(u => u.Host == "menu.gog.com" ? Json(GogBasic)
            : u.AbsolutePath.StartsWith("/u/", StringComparison.Ordinal) ? new AccountResponse(HttpStatusCode.OK, "<html>private</html>", "text/html")
            : Json("""{"totalPages":1,"products":[{"id":1207658924,"title":"The Witcher"},{"id":"not-a-number","title":"Bad"},{"id":5,"title":""}]}"""));

        var import = await new GogAccountProvider().TryImportAsync(http, Now, CancellationToken.None);

        Assert.Equal(["1207658924"], import!.Games.Select(g => g.ExternalId));
    }

    [Fact]
    public async Task Gog_owned_list_is_the_product_list_with_playtime_from_stats()
    {
        // Real account (2026-12-07): the stats pages held 3 games while the account owned more.
        var http = new FakeHttp(u => u.Host == "menu.gog.com" ? Json(GogBasic)
            : u.AbsolutePath.StartsWith("/u/", StringComparison.Ordinal) ? Json(GogStats(1, 1, ("1207658924", "The Witcher: Enhanced Edition", 754), ("1111", "Only In Stats", 5)))
            : u.Query.Contains("page=1", StringComparison.Ordinal)
                ? Json("""{"totalPages":2,"products":[{"id":1207658924,"title":"The Witcher: Enhanced Edition"},{"id":1495134320,"title":"The Witcher 3: Wild Hunt"}]}""")
                : Json("""{"totalPages":2,"products":[{"id":2093619782,"title":"Cyberpunk 2077"}]}"""));

        var import = await new GogAccountProvider().TryImportAsync(http, Now, CancellationToken.None);

        Assert.Equal(["1111", "1207658924", "1495134320", "2093619782"], import!.Games.Select(g => g.ExternalId).Order(StringComparer.Ordinal));
        Assert.Equal(754, import.Games.Single(g => g.ExternalId == "1207658924").PlaytimeMinutes);
        Assert.Null(import.Games.Single(g => g.ExternalId == "1495134320").PlaytimeMinutes);
        Assert.All(http.Asked, u => Assert.True(AccountEndpoints.Gog.AllowsApi(u)));
    }

    [Fact]
    public async Task Gog_with_neither_list_readable_is_an_error()
    {
        var http = new FakeHttp(u => u.Host == "menu.gog.com" ? Json(GogBasic) : new AccountResponse(HttpStatusCode.OK, "<html></html>", "text/html"));
        await Assert.ThrowsAsync<InvalidDataException>(() => new GogAccountProvider().TryImportAsync(http, Now, CancellationToken.None));
    }

    [Theory]
    [InlineData("""{"isLoggedIn":true,"username":"../../account","userId":"1"}""")]
    [InlineData("""{"isLoggedIn":true,"username":"ok","userId":"1; drop"}""")]
    public void Gog_account_answer_with_an_odd_user_name_is_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => GogAccountProvider.ParseAccount(json));

    [Fact]
    public async Task Gog_page_count_is_capped()
    {
        var http = new FakeHttp(u => u.Host == "menu.gog.com" ? Json(GogBasic) : Json(GogStats(1, 1_000_000, ("1", "A", 1))));
        await new GogAccountProvider().TryImportAsync(http, Now, CancellationToken.None);
        // Account answer, one product-list page (not a product list here), then the capped stats pages.
        Assert.Equal(GogAccountProvider.MaxPages + 2, http.Asked.Count);
    }

    // ---- Battle.net -------------------------------------------------------------------------------

    [Fact]
    public async Task Battle_net_maps_account_titles_to_known_product_codes()
    {
        var http = new FakeHttp(_ => Json("""
            {"gameAccounts":[
              {"titleId":5730135,"localizedGameName":"World of Warcraft"},
              {"titleId":5730135,"localizedGameName":"World of Warcraft"},
              {"titleId":4613486,"localizedGameName":"Diablo IV"},
              {"titleId":999,"localizedGameName":"Something new"},
              {"titleId":"5272175"}
            ]}
            """));

        var import = await new BattleNetAccountProvider().TryImportAsync(http, Now, CancellationToken.None);

        // One WoW licence covers every WoW flavour the Battle.net app installs separately.
        Assert.Equal(["WoW", "WoWC", "WoWF", "Fen"], import!.Games.Select(g => g.ExternalId));
        Assert.Equal("Diablo IV", import.Games[3].Title);
        Assert.All(import.Games, g => Assert.Null(g.PlaytimeMinutes));
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Battle_net_not_signed_in_yet_imports_nothing(HttpStatusCode status)
    {
        var http = new FakeHttp(_ => new AccountResponse(status, "", null));
        Assert.Null(await new BattleNetAccountProvider().TryImportAsync(http, Now, CancellationToken.None));
    }

    [Fact]
    public void Battle_net_answer_in_an_unknown_shape_is_an_error() =>
        Assert.Throws<InvalidDataException>(() => BattleNetAccountProvider.ParseGamesAndSubs("""{"something":[]}"""));

    [Fact]
    public void Every_account_title_id_maps_to_a_product_in_the_table()
    {
        Assert.Equal("Pro", BattleNetProducts.ByAccountTitleId(5272175)?.Code);
        Assert.Null(BattleNetProducts.ByAccountTitleId(1));
    }

    // ---- Merge and the "new games since your last scan" check (T21) --------------------------------

    private static SourceResult Result(SourceId source, params DetectedGame[] games) =>
        new(new GogSource(), SourceStatus.Ok, new SourceProbe(true, @"C:\Galaxy", @"C:\Galaxy\GalaxyClient.exe"), games, null, TimeSpan.Zero, []);

    [Fact]
    public void Account_games_are_owned_only_and_local_data_wins()
    {
        var installed = new DetectedGame(SourceId.Gog, "1", "Alpha", @"C:\GOG Games\Alpha") { PlaytimeMinutes = 10 };
        var noPlaytime = new DetectedGame(SourceId.Gog, "2", "Beta", @"C:\GOG Games\Beta");
        var import = new AccountImport(SourceId.Gog, Now, [new("1", "Alpha", 999), new("2", "Beta", 42, Now), new("3", "Gamma", 5)]);

        var merged = AccountMerge.Apply(Result(SourceId.Gog, installed, noPlaytime), import, includeOwned: true);

        Assert.Equal(10, merged.Games.Single(g => g.ExternalId == "1").PlaytimeMinutes);
        Assert.Equal(42, merged.Games.Single(g => g.ExternalId == "2").PlaytimeMinutes);
        var owned = merged.Games.Single(g => g.ExternalId == "3");
        Assert.False(owned.IsInstalled);
        Assert.Null(owned.InstallPath);

        var notShown = AccountMerge.Apply(Result(SourceId.Gog, installed, noPlaytime), import, includeOwned: false);
        Assert.DoesNotContain(notShown.Games, g => g.ExternalId == "3");
    }

    [Fact]
    public void Games_found_locally_but_missing_from_the_import_are_counted()
    {
        var import = new AccountImport(SourceId.Gog, Now, [new("1", "Alpha")]);
        var local = Result(SourceId.Gog,
            new DetectedGame(SourceId.Gog, "1", "Alpha", @"C:\A"),
            new DetectedGame(SourceId.Gog, "2", "Beta", @"C:\B"),
            new DetectedGame(SourceId.Gog, "3", "Gamma", null) { IsInstalled = false });

        Assert.Equal(2, AccountMerge.CountNewSinceImport(local, import));
        Assert.Equal(0, AccountMerge.CountNewSinceImport(local, null));
        Assert.Equal(0, AccountMerge.CountNewSinceImport(local, new AccountImport(SourceId.BattleNet, Now, [])));
        Assert.Equal(["Beta", "Gamma"], AccountMerge.NewSinceImport(local, import).Select(g => g.Title));
    }

    [Fact]
    public void A_fresh_import_never_reports_new_games()
    {
        // Real PC (2026-12-07): Battle.net imported 7 games, the PC had 8, and the row said "sign in again" at once.
        var local = Result(SourceId.Gog,
            new DetectedGame(SourceId.Gog, "1", "Alpha", @"C:\A"),
            new DetectedGame(SourceId.Gog, "2", "Free game the account doesn't list", @"C:\B"));
        var import = AccountMerge.WithLocalBaseline(new AccountImport(SourceId.Gog, Now, [new("1", "Alpha")]), local);

        Assert.Equal(0, AccountMerge.CountNewSinceImport(local, import));

        var later = Result(SourceId.Gog, [.. local.Games, new DetectedGame(SourceId.Gog, "3", "Installed later", @"C:\C")]);
        Assert.Equal(["Installed later"], AccountMerge.NewSinceImport(later, import).Select(g => g.Title));

        // The baseline survives a save and load.
        var store = new AccountImportStore(folder);
        store.Save(import);
        Assert.Equal(0, AccountMerge.CountNewSinceImport(local, store.Load(SourceId.Gog)));
    }

    // ---- The saved import (T18) -----------------------------------------------------------------

    [Fact]
    public void Saved_import_round_trips_and_holds_only_the_game_list()
    {
        var store = new AccountImportStore(folder);
        store.Save(new AccountImport(SourceId.Gog, Now, [new("1207658924", "The Witcher", 754, Now), new("2", "Beta")]));

        var text = File.ReadAllText(store.PathFor(SourceId.Gog));
        Assert.DoesNotContain("player_1", text, StringComparison.Ordinal);
        var loaded = store.Load(SourceId.Gog);
        Assert.Equal(Now, loaded!.ImportedAt);
        Assert.Equal(754, loaded.Games[0].PlaytimeMinutes);
        Assert.Equal(["1207658924", "2"], loaded.Games.Select(g => g.ExternalId));

        store.Forget(SourceId.Gog);
        Assert.Null(store.Load(SourceId.Gog));
    }

    [Fact]
    public void A_tampered_import_file_is_read_strictly()
    {
        var store = new AccountImportStore(folder);
        Directory.CreateDirectory(folder);
        File.WriteAllText(store.PathFor(SourceId.BattleNet), """{"format":1,"source":"battlenet","importedAt":"2026-12-07T12:00:00Z","games":[{"id":"Pro","title":"Overwatch 2"},{"id":"calc.exe","title":"Evil"}]}""");
        Assert.Equal(["Pro"], store.Load(SourceId.BattleNet)!.Games.Select(g => g.ExternalId));

        File.WriteAllText(store.PathFor(SourceId.Gog), """{"format":1,"source":"battlenet","importedAt":"2026-12-07T12:00:00Z","games":[]}""");
        Assert.Null(store.Load(SourceId.Gog));

        File.WriteAllText(store.PathFor(SourceId.Gog), "not json");
        Assert.Null(store.Load(SourceId.Gog));
    }

    // ---- Kill switch (T23) and install action ----------------------------------------------------

    private static byte[] Bundle(string extra) => Encoding.UTF8.GetBytes(
        $$"""{"format":1,"version":2,"issued":"2026-12-07","xbox":{"games":[],"notGames":[]}{{extra}}}""");

    [Fact]
    public void Rules_bundle_can_switch_a_store_sign_in_off_and_nothing_else()
    {
        Assert.True(RulesBundle.Parse(Bundle("")).AllowsSignIn(SourceId.Gog));
        var off = RulesBundle.Parse(Bundle(""","accounts":{"off":["gog"]}"""));
        Assert.False(off.AllowsSignIn(SourceId.Gog));
        Assert.True(off.AllowsSignIn(SourceId.BattleNet));

        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse(Bundle(""","accounts":{"off":["example.com"]}""")));
        // A store this build doesn't know yet is skipped, not a reason to drop the bundle.
        Assert.True(RulesBundle.Parse(Bundle(""","accounts":{"off":["some-new-store"]}""")).AllowsSignIn(SourceId.Gog));
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse(Bundle(""","accounts":{"off":["gog"],"hosts":["evil.example"]}""")));
    }

    [Fact]
    public void An_owned_battle_net_game_opens_only_its_page_in_the_app()
    {
        var probe = new SourceProbe(true, @"C:\B", @"C:\B\Battle.net.exe");
        var owned = new DetectedGame(SourceId.BattleNet, "Fen", "Diablo IV", null) { IsInstalled = false };

        var plan = new BattleNetSource().PlanInstall(owned, probe);

        Assert.True(LaunchPlanValidator.Validate(plan!, owned, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(@"C:\B\Battle.net.exe", ["--exec=launch Pro"]), owned, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(@"C:\Windows\System32\cmd.exe", ["--exec=launch Fen"]), owned, probe).Allowed);

        var steamOwned = new DetectedGame(SourceId.Steam, "570", "Dota 2", null) { IsInstalled = false };
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(@"C:\Steam\steam.exe", ["-applaunch", "570"]), steamOwned, probe).Allowed);
    }

    [Fact]
    public async Task An_answer_cut_off_halfway_is_a_network_failure_like_any_other()
    {
        using var content = new StreamContent(new CutStream());
        await Assert.ThrowsAsync<HttpRequestException>(() => AccountHttp.ReadCappedAsync(content, TestContext.Current.CancellationToken));
    }

    /// <summary>Some bytes, then what HttpClient throws when the connection drops before the end.</summary>
    private sealed class CutStream : MemoryStream
    {
        private bool started;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (started)
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded);
            }

            started = true;
            buffer.Span[0] = (byte)'{';
            return ValueTask.FromResult(1);
        }
    }
}
