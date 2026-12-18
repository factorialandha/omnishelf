using System.Net;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Sources;
using Omnishelf.Sources.Accounts;
using Xunit;

namespace Omnishelf.Tests;

public sealed class ItchAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private const string Key = "abcDEF0123456789abcDEF0123456789abcdEF01";

    private sealed class ItchHttp(Func<Uri, AccountResponse> answer) : IAccountHttp
    {
        public List<(string Method, Uri Uri, string? Auth)> Calls { get; } = [];

        public List<AccountAuth> Auths { get; } = [];

        public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            Calls.Add(("GET cookies", uri, null));
            return Task.FromResult(answer(uri));
        }

        public Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct)
        {
            Calls.Add(("GET", uri, auth.Authorization));
            Auths.Add(auth);
            return Task.FromResult(answer(uri));
        }

        public Task<AccountResponse> PostAsync(Uri uri, AccountBody body, AccountAuth? auth, CancellationToken ct)
        {
            Calls.Add(("POST", uri, auth?.Authorization));
            return Task.FromResult(answer(uri));
        }
    }

    private static AccountResponse Json(string body) => new(HttpStatusCode.OK, body, "application/json");

    private const string Page = """
        {"page":1,"per_page":500,"owned_keys":[
          {"id":1,"game":{"id":1234,"title":"Celeste Classic","classification":"game"}},
          {"id":2,"game":{"id":5678,"title":"A Soundtrack","classification":"soundtrack"}},
          {"id":3,"game":{"id":91011,"title":"Pixel Tool","classification":"tool"}},
          {"id":4,"game":{"id":-5,"title":"Bad id","classification":"game"}},
          {"id":5,"game":{"id":"77","title":"String id","classification":"game"}},
          {"id":6,"game":{"id":2222,"title":"No class"}},
          {"id":7,"game":{"id":1234,"title":"Celeste Classic","classification":"game"}},
          {"id":8}
        ]}
        """;

    [Fact]
    public async Task Itch_imports_games_only_with_the_raw_key_v2_and_no_cookies()
    {
        var http = new ItchHttp(_ => Json(Page));

        var import = await new ItchAccountProvider().ImportWithKeyAsync(http, Key, Now, CancellationToken.None);

        Assert.Equal(SourceId.Itch, import.Source);
        Assert.Equal(["1234", "2222"], import.Games.Select(g => g.ExternalId).Order(StringComparer.Ordinal));
        Assert.Contains(import.Games, g => g.Title == "Celeste Classic");
        var call = Assert.Single(http.Calls);
        Assert.Equal("GET", call.Method);
        // itch.io's v2 API: the key itself, no "Bearer", plus the v2 Accept header.
        Assert.Equal(Key, call.Auth);
        Assert.Contains(new KeyValuePair<string, string>("Accept", "application/vnd.itch.v2"), http.Auths[0].Headers);
        Assert.True(AccountEndpoints.Itch.AllowsApi(call.Uri), call.Uri.ToString());
    }

    [Fact]
    public async Task Itch_reads_further_pages_only_while_they_are_full()
    {
        var full = "{\"owned_keys\":[" + string.Join(',', Enumerable.Range(1, 500).Select(i => "{\"game\":{\"id\":" + i + ",\"title\":\"Game " + i + "\",\"classification\":\"game\"}}")) + "]}";
        var http = new ItchHttp(u => u.Query.EndsWith("page=1", StringComparison.Ordinal) ? Json(full) : Json(Page));

        var import = await new ItchAccountProvider().ImportWithKeyAsync(http, Key, Now, CancellationToken.None);

        Assert.Equal(2, http.Calls.Count);
        Assert.Equal(502, import.Games.Count);
    }

    [Fact]
    public async Task Itch_empty_library_is_an_empty_object_and_imports_nothing()
    {
        var http = new ItchHttp(_ => Json("""{"page":1,"per_page":50,"owned_keys":{}}"""));

        var import = await new ItchAccountProvider().ImportWithKeyAsync(http, Key, Now, CancellationToken.None);

        Assert.Empty(import.Games);
        Assert.Single(http.Calls);
    }

    [Fact]
    public async Task Itch_pages_by_the_page_size_itch_io_used()
    {
        var full = "{\"per_page\":2,\"owned_keys\":[{\"game\":{\"id\":1,\"title\":\"One\",\"classification\":\"game\"}},{\"game\":{\"id\":2,\"title\":\"Two\",\"classification\":\"game\"}}]}";
        var last = "{\"per_page\":2,\"owned_keys\":[{\"game\":{\"id\":3,\"title\":\"Three\",\"classification\":\"game\"}}]}";
        var http = new ItchHttp(u => u.Query.EndsWith("page=1", StringComparison.Ordinal) ? Json(full) : Json(last));

        var import = await new ItchAccountProvider().ImportWithKeyAsync(http, Key, Now, CancellationToken.None);

        Assert.Equal(2, http.Calls.Count);
        Assert.Equal(3, import.Games.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Itch_refused_key_is_an_unauthorized_error(HttpStatusCode status)
    {
        var http = new ItchHttp(_ => new AccountResponse(status, "", null));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new ItchAccountProvider().ImportWithKeyAsync(http, Key, Now, CancellationToken.None));
    }

    [Fact]
    public async Task Itch_errors_field_is_an_unauthorized_error()
    {
        var http = new ItchHttp(_ => Json("""{"errors":["invalid key"]}"""));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new ItchAccountProvider().ImportWithKeyAsync(http, Key, Now, CancellationToken.None));
    }

    [Theory]
    [InlineData("short", false)]
    [InlineData("abcDEF0123456789abcD", true)]
    [InlineData("abcDEF0123456789abc!xyz", false)]
    [InlineData("abcDEF0123456789 abcDEF", false)]
    [InlineData("abcDEF0123456789abcDEF0123456789\n", false)]
    public void Itch_key_shape_is_checked_before_sending(string key, bool ok)
    {
        Assert.Equal(ok, new ItchAccountProvider().IsKeyShaped(key));
    }

    [Fact]
    public async Task Itch_badly_shaped_key_sends_nothing()
    {
        var http = new ItchHttp(_ => Json(Page));

        await Assert.ThrowsAsync<ArgumentException>(() => new ItchAccountProvider().ImportWithKeyAsync(http, "bad key", Now, CancellationToken.None));
        Assert.Empty(http.Calls);
    }

    [Fact]
    public async Task Itch_has_no_cookie_import()
    {
        Assert.Null(await new ItchAccountProvider().TryImportAsync(new ItchHttp(_ => Json(Page)), Now, CancellationToken.None));
    }

    [Theory]
    [InlineData("https://api.itch.io/profile/owned-keys?page=1", true)]
    [InlineData("https://api.itch.io/profile/owned-keys/x", false)]
    [InlineData("https://api.itch.io/profile", false)]
    [InlineData("https://api.itch.io/games/1", false)]
    [InlineData("http://api.itch.io/profile/owned-keys", false)]
    [InlineData("https://itch.io/profile/owned-keys", false)]
    public void Itch_api_list_is_one_exact_path(string url, bool allowed)
    {
        Assert.Equal(allowed, AccountEndpoints.Itch.AllowsApi(new Uri(url)));
        Assert.False(AccountEndpoints.Itch.AllowsPost(new Uri(url)));
        Assert.False(AccountEndpoints.Itch.AllowsCookieDomain("itch.io"));
    }
}
