using System.Net;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Sources;
using Omnishelf.Rules;
using Omnishelf.Sources.Accounts;
using Xunit;

namespace Omnishelf.Tests;

public sealed class EpicAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly OAuthClient Client = new("34a02cf8f4414e29b15921876da36f9a", "0123456789abcdef0123456789abcdef");

    private static AccountResponse Json(string body) => new(HttpStatusCode.OK, body, "application/json");

    /// <summary>Records every call with how it was authorised; answers by URL.</summary>
    private sealed class EpicHttp(Func<Uri, AccountResponse> answer) : IAccountHttp
    {
        public List<(string Method, Uri Uri, string? Auth)> Calls { get; } = [];

        public AccountBody? Posted { get; private set; }

        public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            Calls.Add(("GET cookies", uri, null));
            return Task.FromResult(answer(uri));
        }

        public Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct)
        {
            Calls.Add(("GET", uri, auth.Authorization));
            return Task.FromResult(answer(uri));
        }

        public Task<AccountResponse> PostAsync(Uri uri, AccountBody body, AccountAuth? auth, CancellationToken ct)
        {
            Calls.Add(("POST", uri, auth?.Authorization));
            Posted = body;
            return Task.FromResult(answer(uri));
        }
    }

    private const string Library = """
        {"records":[
          {"appName":"Fortnite","namespace":"fn","catalogItemId":"4fe75bbc5a674f4f9b356b5c90567da5"},
          {"appName":"9d2d0eb64d5c44529cece33fe2a46482","namespace":"d5241c76f178492ea1540fce45616757","catalogItemId":"c04a2ab8ff4442cba0a41fb83453e701"},
          {"appName":"FortniteSkinPack","namespace":"fn","catalogItemId":"aaaabbbbccccdddd0000111122223333"},
          {"appName":"UEMarketplaceThing","namespace":"ue","catalogItemId":"1111"},
          {"appName":"../evil","namespace":"fn","catalogItemId":"x"}
        ],"responseMetadata":{"nextCursor":null}}
        """;

    private static AccountResponse Answer(Uri u) => u.AbsolutePath switch
    {
        "/id/api/redirect" => Json("""{"redirectUrl":"https://localhost/launcher/authorized?code=abc123","authorizationCode":"abc123","sid":null}"""),
        "/account/api/oauth/token" => Json("""{"access_token":"eg1~SECRETTOKEN","refresh_token":"eg1~REFRESH","account_id":"0123456789abcdef0123456789abcdef","displayName":"someone"}"""),
        "/library/api/public/items" => Json(Library),
        _ when u.AbsolutePath.StartsWith("/library/api/public/playtime/", StringComparison.Ordinal) =>
            Json("""[{"accountId":"x","artifactId":"Fortnite","totalTime":7260},{"artifactId":"9d2d0eb64d5c44529cece33fe2a46482","totalTime":30}]"""),
        _ when u.AbsolutePath.EndsWith("/fn/bulk/items", StringComparison.Ordinal) => Json("""
            {"4fe75bbc5a674f4f9b356b5c90567da5":{"title":"Fortnite","categories":[{"path":"games"},{"path":"applications"}]},
             "aaaabbbbccccdddd0000111122223333":{"title":"Skin Pack","categories":[{"path":"addons"}],"mainGameItem":{"id":"4fe75bbc5a674f4f9b356b5c90567da5"}}}
            """),
        _ when u.AbsolutePath.EndsWith("/bulk/items", StringComparison.Ordinal) => Json("""
            {"c04a2ab8ff4442cba0a41fb83453e701":{"title":"Control Ultimate Edition™","categories":[{"path":"games/edition/base"}]}}
            """),
        _ => new AccountResponse(HttpStatusCode.NotFound, "", null),
    };

    [Fact]
    public async Task Epic_swaps_the_code_and_imports_games_with_playtime_and_install_ids()
    {
        var http = new EpicHttp(Answer);

        var import = await new EpicAccountProvider(Client).TryImportAsync(http, Now, CancellationToken.None);

        Assert.NotNull(import);
        Assert.Equal(SourceId.Epic, import!.Source);
        Assert.Equal(["9d2d0eb64d5c44529cece33fe2a46482", "Fortnite"], import.Games.Select(g => g.ExternalId).Order(StringComparer.Ordinal));
        var fortnite = import.Games.Single(g => g.ExternalId == "Fortnite");
        Assert.Equal(121, fortnite.PlaytimeMinutes);
        Assert.Equal("fn", fortnite.Extra!["namespace"]);
        Assert.Equal("4fe75bbc5a674f4f9b356b5c90567da5", fortnite.Extra["itemId"]);
        Assert.Null(import.Games.Single(g => g.ExternalId != "Fortnite").PlaytimeMinutes); // 30 s rounds to nothing

        // Cookies only reach the code page; the token exchange is a POST with the client's basic credentials;
        // everything else carries the bearer token. Every URL is on Epic's lists.
        Assert.Equal("GET cookies", http.Calls[0].Method);
        Assert.Equal(("POST", "basic"), (http.Calls[1].Method, http.Calls[1].Auth!.Split(' ')[0]));
        Assert.All(http.Calls.Skip(2), c => Assert.Equal(("GET", "bearer eg1~SECRETTOKEN"), (c.Method, c.Auth)));
        Assert.All(http.Calls.Where(c => c.Method != "POST"), c => Assert.True(AccountEndpoints.Epic.AllowsApi(c.Uri), c.Uri.ToString()));
        Assert.True(AccountEndpoints.Epic.AllowsPost(http.Calls[1].Uri));
        Assert.Equal([new("grant_type", "authorization_code"), new("code", "abc123"), new KeyValuePair<string, string>("token_type", "eg1")], http.Posted!.Form!);
        Assert.DoesNotContain(http.Calls, c => c.Uri.AbsolutePath.Contains("/ue/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Epic_not_signed_in_yet_imports_nothing_and_posts_nothing()
    {
        var http = new EpicHttp(_ => Json("""{"redirectUrl":null,"authorizationCode":null,"sid":null}"""));
        Assert.Null(await new EpicAccountProvider(Client).TryImportAsync(http, Now, CancellationToken.None));
        Assert.Single(http.Calls);
    }

    [Fact]
    public void Epic_token_answer_keeps_only_the_access_token_and_account_id()
    {
        var (token, account) = EpicAccountProvider.ParseToken("""{"access_token":"t","refresh_token":"r","account_id":"abc123"}""");
        Assert.Equal(("t", "abc123"), (token, account));
        Assert.Throws<InvalidDataException>(() => EpicAccountProvider.ParseToken("""{"access_token":"t","account_id":"../x"}"""));
    }

    [Theory]
    [InlineData("https://account-public-service-prod03.ol.epicgames.com/account/api/oauth/token", true)]
    [InlineData("https://account-public-service-prod03.ol.epicgames.com/account/api/oauth/token?x=1", false)]
    [InlineData("https://account-public-service-prod03.ol.epicgames.com/account/api/oauth/sessions/kill", false)]
    [InlineData("https://www.epicgames.com/id/api/redirect", false)]
    public void Epic_posts_only_to_the_code_exchange(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Epic.AllowsPost(new Uri(url)));

    [Theory]
    [InlineData("https://www.epicgames.com/id/api/redirect?clientId=x&responseType=code", true)]
    [InlineData("https://www.epicgames.com/id/api/redirectX", false)]
    [InlineData("https://www.epicgames.com/id/api/redirect/other", false)]
    [InlineData("https://library-service.live.use1a.on.epicgames.com/library/api/public/items?cursor=a", true)]
    [InlineData("https://library-service.live.use1a.on.epicgames.com/library/api/public/itemsAll", false)]
    [InlineData("https://library-service.live.use1a.on.epicgames.com/library/api/public/playtime/account/abc/all", true)]
    public void Epic_api_entries_are_exact_unless_they_end_in_a_slash(string url, bool allowed) =>
        Assert.Equal(allowed, AccountEndpoints.Epic.AllowsApi(new Uri(url)));

    [Fact]
    public void Cookie_stores_post_nowhere()
    {
        Assert.False(AccountEndpoints.Gog.AllowsPost(new Uri("https://menu.gog.com/v1/account/basic")));
        Assert.Empty(AccountEndpoints.BattleNet.PostEndpoints);
    }

    [Fact]
    public void Epic_sign_in_is_offered_only_with_the_client_from_the_rules()
    {
        Assert.Null(AccountProviders.For(SourceId.Epic, null));
        var rules = RulesBundle.Parse("""{"format":2,"version":3,"issued":"2026-12-07","xbox":{"games":[],"notGames":[]},"accountClients":{"epic":{"clientId":"34a02cf8f4414e29b15921876da36f9a","clientSecret":"0123456789abcdef0123456789abcdef"}}}"""u8);
        Assert.IsType<EpicAccountProvider>(AccountProviders.For(SourceId.Epic, rules));
        Assert.DoesNotContain("0123456789abcdef0123456789abcdef", rules.EpicClient!.ToString(), StringComparison.Ordinal);
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse("""{"format":2,"version":3,"issued":"2026-12-07","xbox":{"games":[],"notGames":[]},"accountClients":{"epic":{"clientId":"short","clientSecret":"x"}}}"""u8));
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse("""{"format":2,"version":3,"issued":"2026-12-07","xbox":{"games":[],"notGames":[]},"accountClients":{"epic":{"clientId":"34a02cf8f4414e29b15921876da36f9a","clientSecret":"0123456789abcdef0123456789abcdef","tokenUrl":"https://evil.example"}}}"""u8));
    }

    [Fact]
    public void The_built_in_rules_carry_the_epic_client()
    {
        var rules = RulesBundle.Parse(RulesStore.BuiltInBytes());
        Assert.Equal("34a02cf8f4414e29b15921876da36f9a", rules.EpicClient?.ClientId);
    }

    [Fact]
    public void Account_game_install_ids_survive_save_and_load_and_odd_keys_are_dropped()
    {
        var folder = Path.Combine(Path.GetTempPath(), "omnishelf-epic-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AccountImportStore(folder);
            store.Save(new AccountImport(SourceId.Epic, Now,
                [new("Fortnite", "Fortnite", 5, null, new Dictionary<string, string> { ["namespace"] = "fn", ["itemId"] = "abc", ["exe"] = @"C:\evil.exe" })]));
            var back = store.Load(SourceId.Epic)!;
            Assert.Equal(["itemId", "namespace"], back.Games[0].Extra!.Keys.Order(StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
