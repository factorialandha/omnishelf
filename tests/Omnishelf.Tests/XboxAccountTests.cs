using System.Net;
using System.Text.Json;
using Omnishelf.Core.Sources;
using Omnishelf.Rules;
using Omnishelf.Sources.Accounts;
using Xunit;

namespace Omnishelf.Tests;

public sealed class XboxAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly XboxAccountProvider Xbox = new("000000004C12AE6F");

    private static AccountResponse Json(string body) => new(HttpStatusCode.OK, body, "application/json");

    private sealed class XboxHttp(Func<Uri, AccountResponse> answer) : IAccountHttp
    {
        public List<(string Method, Uri Uri, AccountAuth? Auth, AccountBody? Body)> Calls { get; } = [];

        public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct) => throw new InvalidOperationException("Xbox never uses cookies.");

        public Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct)
        {
            Calls.Add(("GET", uri, auth, null));
            return Task.FromResult(answer(uri));
        }

        public Task<AccountResponse> PostAsync(Uri uri, AccountBody body, AccountAuth? auth, CancellationToken ct)
        {
            Calls.Add(("POST", uri, auth, body));
            return Task.FromResult(answer(uri));
        }
    }

    private static AccountResponse Answer(Uri u) => u.Host switch
    {
        "login.live.com" => Json("""{"token_type":"bearer","access_token":"MSA.TOKEN","refresh_token":"NEVER-READ","user_id":"abc","expires_in":3600}"""),
        "user.auth.xboxlive.com" => Json("""{"Token":"USER.TOKEN","DisplayClaims":{"xui":[{"uhs":"1234567890"}]}}"""),
        "xsts.auth.xboxlive.com" => Json("""{"Token":"XSTS.TOKEN","DisplayClaims":{"xui":[{"uhs":"1234567890","xid":"2535400000000001","gtg":"Someone"}]}}"""),
        "titlehub.xboxlive.com" => Json("""
            {"titles":[
              {"titleId":"1659804324","pfn":"Microsoft.HalifaxBaseGame_8wekyb3d8bbwe","name":"Forza Horizon 5","type":"Game","devices":["PC","XboxSeries"],"titleHistory":{"lastTimePlayed":"2026-11-30T20:00:00.000Z"}},
              {"titleId":"1767409010","pfn":"Microsoft.SeaofThieves_8wekyb3d8bbwe","name":"Sea of Thieves®","type":"Game"},
              {"titleId":"328178078","pfn":"Microsoft.XboxApp_8wekyb3d8bbwe","name":"Xbox","type":"App"},
              {"titleId":"1144039928","name":"Halo 3 (Xbox 360)","type":"Game"},
              {"titleId":"12; drop","pfn":"Evil.Pkg_8wekyb3d8bbwe","name":"Evil","type":"Game"}
            ]}
            """),
        "userstats.xboxlive.com" => Json("""{"statlistscollection":[{"arrangebyfield":"xuid","xuid":"2535400000000001","stats":[{"name":"MinutesPlayed","titleid":"1659804324","value":"754"},{"name":"MinutesPlayed","titleid":"1767409010","value":"0"}]}]}"""),
        _ => new AccountResponse(HttpStatusCode.NotFound, "", null),
    };

    [Fact]
    public async Task Xbox_imports_played_games_with_minutes_through_the_fixed_endpoints()
    {
        var http = new XboxHttp(Answer);

        var import = await Xbox.ImportWithCodeAsync(http, "M.C1_BAY.code", "verifier", Now, CancellationToken.None);

        Assert.Equal(SourceId.Xbox, import.Source);
        Assert.Equal(["Microsoft.HalifaxBaseGame_8wekyb3d8bbwe", "Microsoft.SeaofThieves_8wekyb3d8bbwe"], import.Games.Select(g => g.ExternalId));
        Assert.Equal(754, import.Games[0].PlaytimeMinutes);
        Assert.Null(import.Games[1].PlaytimeMinutes);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 20, 0, 0, TimeSpan.Zero), import.Games[0].LastPlayed);

        // Four POSTs, each exactly one of the store's list; one GET on the title history pattern.
        Assert.Equal(["POST", "POST", "POST", "GET", "POST"], http.Calls.Select(c => c.Method));
        Assert.All(http.Calls.Where(c => c.Method == "POST"), c => Assert.True(AccountEndpoints.Xbox.AllowsPost(c.Uri), c.Uri.ToString()));
        Assert.True(AccountEndpoints.Xbox.AllowsApi(http.Calls[3].Uri));
        Assert.Equal("/users/xuid(2535400000000001)/titles/titlehistory/decoration/detail", http.Calls[3].Uri.AbsolutePath);
        Assert.Equal("XBL3.0 x=1234567890;XSTS.TOKEN", http.Calls[3].Auth!.Authorization);

        // The code exchange sends the PKCE verifier and no client secret.
        var form = http.Calls[0].Body!.Form!.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("verifier", form["code_verifier"]);
        Assert.Equal("000000004C12AE6F", form["client_id"]);
        Assert.DoesNotContain("client_secret", form.Keys);
        Assert.Null(http.Calls[0].Auth);

        // The stats batch holds only digit title IDs from the history, serialised, never hand-built.
        using var stats = JsonDocument.Parse(http.Calls[4].Body!.Json!);
        Assert.Equal(["1659804324", "1767409010"], stats.RootElement.GetProperty("stats").EnumerateArray().Select(s => s.GetProperty("titleid").GetString()));
        Assert.Equal("2535400000000001", stats.RootElement.GetProperty("xuids")[0].GetString());

        // No call ever carries the refresh token.
        Assert.DoesNotContain(http.Calls, c => (c.Body?.Json ?? "").Contains("NEVER-READ", StringComparison.Ordinal)
            || (c.Body?.Form?.Any(f => f.Value.Contains("NEVER-READ", StringComparison.Ordinal)) ?? false)
            || (c.Auth?.Authorization ?? "").Contains("NEVER-READ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"Token":"T","DisplayClaims":{"xui":[{"uhs":"1","xid":"../me"}]}}""")]
    [InlineData("""{"Token":"T","DisplayClaims":{"xui":[{"uhs":"1;x","xid":"1"}]}}""")]
    [InlineData("""{"Token":"T","DisplayClaims":{"xui":[]}}""")]
    [InlineData("""{"Token":"T;x","DisplayClaims":{"xui":[{"uhs":"1","xid":"1"}]}}""")]
    public void Xsts_answer_with_an_odd_user_is_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => XboxAccountProvider.ParseXsts(json));

    [Fact]
    public void Sign_in_starts_on_microsofts_page_with_state_and_pkce()
    {
        var uri = Xbox.SignInUri("STATE", "CHALLENGE");
        Assert.Equal("login.live.com", uri.Host);
        Assert.True(AccountEndpoints.Xbox.AllowsNavigation(uri));
        Assert.Contains("state=STATE", uri.Query, StringComparison.Ordinal);
        Assert.Contains("code_challenge=CHALLENGE&code_challenge_method=S256", uri.Query, StringComparison.Ordinal);
        Assert.Contains("client_id=000000004C12AE6F", uri.Query, StringComparison.Ordinal);
        Assert.Equal(43, Pkce.NewVerifier().Length);
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")); // RFC 7636 appendix B
    }

    [Fact]
    public void Redirect_takes_microsofts_long_codes_but_not_endless_ones()
    {
        var real = "M.C5" + new string('a', 688); // 692 characters, the length seen on a real run
        Assert.Equal(real, Xbox.MatchRedirect(new Uri("https://login.live.com/oauth20_desktop.srf?code=" + real + "&state=S"), "S")!.Code);
        var huge = new string('a', XboxAccountProvider.MaxCodeLength + 1);
        Assert.Null(Xbox.MatchRedirect(new Uri("https://login.live.com/oauth20_desktop.srf?code=" + huge + "&state=S"), "S")!.Code);
    }

    [Theory]
    [InlineData("https://login.live.com/oauth20_desktop.srf?code=M.C1.abc&state=S", "M.C1.abc", null)]
    [InlineData("https://login.live.com/oauth20_desktop.srf?code=M.C1.abc&state=OTHER", null, "state")]
    [InlineData("https://login.live.com/oauth20_desktop.srf?code=M.C1.abc", null, "state")]
    [InlineData("https://login.live.com/oauth20_desktop.srf?error=access_denied&state=S", null, "access_denied")]
    [InlineData("https://login.live.com/oauth20_desktop.srf?state=S", null, "no code")]
    [InlineData("https://login.live.com/oauth20_desktop.srf?lc=1033#code=M.C1.abc&state=S", "M.C1.abc", null)]
    [InlineData("https://login.live.com/oauth20_desktop.srf?state=S#code=M.C1.abc", null, "no code")]
    [InlineData("https://login.live.com/oauth20_desktop.srf?code=M.C1%2Babc~&state=S", null, "code length 9 odd 2b 7e")]
    public void Redirect_gives_the_code_only_with_our_state(string url, string? code, string? error)
    {
        var outcome = Xbox.MatchRedirect(new Uri(url), "S");
        Assert.NotNull(outcome);
        Assert.Equal((code, error), (outcome!.Code, outcome.Error));
    }

    [Theory]
    [InlineData("https://login.live.com/oauth20_authorize.srf?code=x&state=S")]
    [InlineData("http://login.live.com/oauth20_desktop.srf?code=x&state=S")]
    [InlineData("https://login.live.com.evil.example/oauth20_desktop.srf?code=x&state=S")]
    [InlineData("https://evil.example/oauth20_desktop.srf?code=x&state=S")]
    public void Other_pages_are_not_the_redirect(string url) => Assert.Null(Xbox.MatchRedirect(new Uri(url), "S"));

    [Theory]
    [InlineData("https://login.live.com/oauth20_token.srf", true)]
    [InlineData("https://user.auth.xboxlive.com/user/authenticate", true)]
    [InlineData("https://xsts.auth.xboxlive.com/xsts/authorize", true)]
    [InlineData("https://userstats.xboxlive.com/batch", true)]
    [InlineData("https://userstats.xboxlive.com/batch?x=1", false)]
    [InlineData("https://social.xboxlive.com/users/me/people", false)]
    [InlineData("https://profile.xboxlive.com/users/batch/profile/settings", false)]
    public void Xbox_posts_only_to_its_four_endpoints(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Xbox.AllowsPost(new Uri(url)));

    [Theory]
    [InlineData("https://login.live.com/oauth20_authorize.srf", true)]
    [InlineData("https://account.live.com/password/reset", true)]
    [InlineData("https://login.microsoft.com/consumers/fido/get", true)]
    [InlineData("https://login.microsoftonline.com/common", false)]
    [InlineData("https://microsoft.com.evil.example/", false)]
    [InlineData("https://www.xbox.com/", false)]
    public void Xbox_window_shows_only_microsofts_consumer_sign_in(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Xbox.AllowsNavigation(new Uri(url)));

    [Theory]
    [InlineData("https://fpt.live.com/?session_id=x", true)]
    [InlineData("https://df.cfp.microsoft.com/Clear.HTML", true)]
    [InlineData("https://cfp.microsoft.com/", false)]
    [InlineData("https://ads.example.com/", false)]
    public void Xbox_frames_allow_only_microsofts_risk_check(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Xbox.AllowsFrame(new Uri(url)));

    [Fact]
    public void Xbox_sign_in_needs_the_client_id_from_the_rules_and_the_kill_switch_works()
    {
        Assert.Null(AccountProviders.For(SourceId.Xbox, null));
        var builtIn = RulesBundle.Parse(RulesStore.BuiltInBytes());
        Assert.Equal("000000004C12AE6F", builtIn.XboxClientId);
        Assert.IsType<XboxAccountProvider>(AccountProviders.For(SourceId.Xbox, builtIn));
        var off = RulesBundle.Parse("""{"format":2,"version":3,"issued":"2026-12-07","xbox":{"games":[],"notGames":[]},"accounts":{"off":["xbox"]},"accountClients":{"xbox":{"clientId":"000000004C12AE6F"}}}"""u8);
        Assert.False(off.AllowsSignIn(SourceId.Xbox));
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse("""{"format":2,"version":3,"issued":"2026-12-07","xbox":{"games":[],"notGames":[]},"accountClients":{"xbox":{"clientId":"38cd2fa8-66fd-4760-afb2-405eb65d5b0c"}}}"""u8));
    }

    [Fact]
    public async Task Xbox_never_imports_from_cookies()
    {
        Assert.Null(await Xbox.TryImportAsync(new XboxHttp(Answer), Now, CancellationToken.None));
        Assert.Empty(AccountEndpoints.Xbox.CookieDomains);
    }
}
