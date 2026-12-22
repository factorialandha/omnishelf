using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class SaleTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-sale-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private const string Good = """{"shop":"GOG","price":4.99,"regular":19.99,"currency":"GBP","cut":75,"expiry":"2026-12-21T17:00:00.000Z","url":"https://itad.link/abc/","low":true}""";

    private static IReadOnlyDictionary<long, SaleDeal?>? Parse(string json, params long[] asked) => SaleList.Parse(Encoding.UTF8.GetBytes(json), asked);

    [Fact]
    public void Parses_deals_nones_and_laters_in_the_order_asked()
    {
        var deals = Parse($$"""{"v":1,"games":[{{Good}},{"none":true},{"later":true}]}""", 11, 12, 13);
        Assert.NotNull(deals);
        var d = deals![11]!;
        Assert.Equal(("GOG", 4.99m, 19.99m, "GBP", 75, true), (d.Shop, d.Price, d.Regular, d.Currency, d.Cut, d.Low));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 17, 0, 0, TimeSpan.Zero), d.Expiry);
        Assert.Equal("https://itad.link/abc/", d.Url.AbsoluteUri);
        Assert.True(deals.ContainsKey(12));
        Assert.Null(deals[12]);
        // "later" isn't remembered, so it's asked about again.
        Assert.False(deals.ContainsKey(13));
    }

    [Theory]
    [InlineData("""{"v":1,"games":[]}""")]
    [InlineData("""{"v":2,"games":[{"none":true}]}""")]
    [InlineData("""{"games":[{"none":true}]}""")]
    [InlineData("""{"v":1,"games":[{"none":true},{"none":true}]}""")]
    [InlineData("not json")]
    [InlineData("")]
    public void Refuses_an_answer_that_doesnt_line_up(string json) => Assert.Null(Parse(json, 1));

    [Theory]
    [InlineData("url", "\"http://itad.link/abc/\"")]
    [InlineData("url", "\"https://store.example/abc/\"")]
    [InlineData("url", "\"https://itad.link.example/abc/\"")]
    [InlineData("url", "\"https://me@itad.link/abc/\"")]
    [InlineData("url", "\"https://itad.link:8443/abc/\"")]
    [InlineData("shop", "\"<b>GOG</b>\"")]
    [InlineData("shop", "\"\"")]
    [InlineData("currency", "\"gbp\"")]
    [InlineData("cut", "0")]
    [InlineData("cut", "101")]
    [InlineData("cut", "7.5")]
    [InlineData("price", "-1")]
    [InlineData("price", "25")]
    [InlineData("price", "\"4.99\"")]
    [InlineData("expiry", "\"soon\"")]
    public void A_deal_with_a_bad_field_is_dropped(string field, string value)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(Good)!.AsObject();
        node[field] = System.Text.Json.Nodes.JsonNode.Parse(value);
        var deals = Parse($$"""{"v":1,"games":[{{node.ToJsonString()}}]}""", 5);
        Assert.NotNull(deals);
        Assert.False(deals!.ContainsKey(5));
    }

    [Fact]
    public void Country_is_the_windows_region_or_us()
    {
        Assert.Equal("GB", SaleList.Country(new RegionInfo("en-GB")));
        Assert.Equal("DE", SaleList.Country(new RegionInfo("de-DE")));
        Assert.Matches("^[A-Z]{2}$", SaleList.Country());
    }

    private sealed class Handler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(Uri Uri, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.RequestUri!, body));
            return respond(request, body);
        }
    }

    [Fact]
    public async Task Sends_only_ids_and_country_and_reads_the_answer_back_in_order()
    {
        var handler = new Handler((_, body) =>
        {
            // Answer in the order the (shuffled) request asked: 11 on sale, the rest not.
            var asked = JsonDocument.Parse(body!).RootElement.GetProperty("games").EnumerateArray().Select(e => e.GetInt64()).ToList();
            var items = asked.Select(id => id == 11 ? Good : """{"none":true}""");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"v\":1,\"games\":[" + string.Join(",", items) + "]}") };
        });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var answer = await cache.GetSalesAsync([11, 12, 13, 11, -4], "GB", TestContext.Current.CancellationToken);

        Assert.Equal(SaleStatus.Answered, answer.Status);
        Assert.Equal("GOG", answer.Deals[11]!.Shop);
        Assert.Null(answer.Deals[12]);
        var (uri, sent) = Assert.Single(handler.Requests);
        Assert.Equal("https://proxy.test/v1/sale", uri.AbsoluteUri);
        using var doc = JsonDocument.Parse(sent!);
        Assert.Equal(["country", "games"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("GB", doc.RootElement.GetProperty("country").GetString());
        Assert.Equal([11L, 12, 13], doc.RootElement.GetProperty("games").EnumerateArray().Select(e => e.GetInt64()).Order());
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public async Task A_server_without_prices_or_a_failure_says_so_and_a_bad_country_sends_nothing()
    {
        var status = HttpStatusCode.NotFound;
        var handler = new Handler((_, _) => new HttpResponseMessage(status) { Content = new StringContent("no") });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(SaleStatus.NotAvailable, (await cache.GetSalesAsync([1], "GB", ct)).Status);
        status = HttpStatusCode.InternalServerError;
        Assert.Equal(SaleStatus.Failed, (await cache.GetSalesAsync([1], "GB", ct)).Status);
        status = HttpStatusCode.OK;
        Assert.Equal(SaleStatus.Failed, (await cache.GetSalesAsync([1], "GB", ct)).Status);
        Assert.Equal(3, handler.Requests.Count);

        Assert.Empty((await cache.GetSalesAsync([1], "gb", ct)).Deals);
        Assert.Empty((await cache.GetSalesAsync([1], "GBR", ct)).Deals);
        Assert.Empty((await cache.GetSalesAsync([], "GB", ct)).Deals);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task A_price_outage_doesnt_hold_up_art()
    {
        var ct = TestContext.Current.CancellationToken;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/sale")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]) };
            }

            asked.TrySetResult();
            var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            busy.Headers.Add("Retry-After", "300");
            return busy;
        });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sale = cache.GetSalesAsync([1], "GB", stop.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

        // More covers than there are download slots: the waiting price lookup holds none of them.
        var covers = Enumerable.Range(1, 5).Select(i =>
            cache.GetAsync(new DetectedGame(SourceId.Steam, $"{570 + i}", $"Game {i}", $@"C:\Steam\g{i}"), ct));
        Assert.All(await Task.WhenAll(covers).WaitAsync(TimeSpan.FromSeconds(10), ct), Assert.NotNull);
        Assert.Equal(TimeSpan.Zero, cache.PausedFor);
        Assert.False(sale.IsCompleted);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sale);
    }
}
