using System.Net;
using System.Text;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class DiscoverTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-discover-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private const string List = """
        {"v":1,"games":[
          {"igdb":10,"name":"Starfall","slug":"starfall","cover":"co10","genres":["Strategy","Indie"],"released":"2027-02-14","hypes":1240,"precision":"day"},
          {"igdb":11,"name":"Quiet Harbour","genres":["Adventure"],"released":"2027-01-01","hypes":-5,"precision":"year"},
          {"igdb":12,"name":"Owned One","genres":["Role-playing (RPG)"],"hypes":30,"precision":"quarter"},
          {"igdb":10,"name":"Starfall again"},
          {"igdb":"13","name":"Bad id"},
          {"igdb":14,"name":"Odd precision","precision":"<script>","hypes":99999999999}
        ]}
        """;

    [Fact]
    public void Parses_a_list_checking_every_field()
    {
        var games = DiscoverList.Parse(Encoding.UTF8.GetBytes(List));
        Assert.NotNull(games);
        Assert.Equal([10L, 11, 12, 14], games!.Select(g => g.Game.IgdbId));
        Assert.Equal(1240, games[0].Hypes);
        Assert.Equal(DatePrecision.Day, games[0].Precision);
        Assert.Equal(new DateOnly(2027, 2, 14), games[0].Game.Released);
        Assert.Equal(0, games[1].Hypes);
        Assert.Equal(DatePrecision.Quarter, games[2].Precision);
        Assert.Equal(DatePrecision.Year, games[3].Precision);
        Assert.Equal(10_000_000, games[3].Hypes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"v\":2,\"games\":[]}")]
    [InlineData("{\"v\":1,\"games\":{}}")]
    [InlineData("{\"v\":1}")]
    [InlineData("not json")]
    public void Refuses_what_isnt_a_list(string json) => Assert.Null(DiscoverList.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Caps_a_long_list()
    {
        var items = string.Join(",", Enumerable.Range(1, 200).Select(i => $"{{\"igdb\":{i},\"name\":\"G{i}\"}}"));
        Assert.Equal(DiscoverList.MaxGames, DiscoverList.Parse(Encoding.UTF8.GetBytes("{\"v\":1,\"games\":[" + items + "]}"))!.Count);
    }

    [Fact]
    public void Genres_keep_only_plain_names_and_real_ids()
    {
        const string json = """
            {"v":1,"genres":[{"id":15,"name":"Strategy"},{"id":12,"name":"Role-playing (RPG)"},{"id":0,"name":"Zero"},
              {"id":1000000,"name":"Too big"},{"id":7,"name":"<b>Bold</b>"},{"id":8,"name":"Line\nbreak"},{"id":15,"name":"Again"},
              {"id":32,"name":"Indie"}]}
            """;
        var genres = DiscoverList.ParseGenres(Encoding.UTF8.GetBytes(json));
        Assert.Equal(["Strategy", "Role-playing (RPG)", "Line break", "Indie"], genres!.Select(g => g.Name));
        Assert.Null(DiscoverList.ParseGenres("{\"v\":1,\"games\":[]}"u8));
    }

    [Fact]
    public void Pick_leaves_out_owned_and_hidden_games_and_says_which_taste_genres_fit()
    {
        var games = DiscoverList.Parse(Encoding.UTF8.GetBytes(List))!;
        var ownedById = new ExploreGame(12, "Owned One (Deluxe)", null, null, [], [], [], [], null, 0, null);
        OwnedGame[] owned =
        [
            new("a", "Owned One (Deluxe)", TimeSpan.FromHours(3), null, false, new ExploreInfo(ownedById, [])),
            new("b", "Odd Precision™", TimeSpan.Zero, null, false, null),
        ];
        var picks = DiscoverList.Pick(games, owned, new HashSet<long> { 11 }, ["Indie", "Role-playing (RPG)", "Strategy", "Adventure"]);
        var pick = Assert.Single(picks);
        Assert.Equal(10, pick.Listed.Game.IgdbId);
        // Taste order, at most two, only from the top three taste genres.
        Assert.Equal(["Indie", "Strategy"], pick.Fits);
    }

    [Fact]
    public void Taste_genres_come_from_what_is_played_most()
    {
        var now = DateTimeOffset.Now;
        var rpg = new ExploreGame(1, "Long RPG", null, null, ["Role-playing (RPG)", "Adventure"], [], [], [], null, 0, null);
        var puzzle = new ExploreGame(2, "Short Puzzle", null, null, ["Puzzle"], [], [], [], null, 0, null);
        var result = Recommender.Recommend(
            [new OwnedGame("a", "Long RPG", TimeSpan.FromHours(200), now, false, new ExploreInfo(rpg, [])),
             new OwnedGame("b", "Short Puzzle", TimeSpan.FromHours(2), now, false, new ExploreInfo(puzzle, []))],
            new HashSet<long>(), now);
        Assert.Equal("Puzzle", result.TasteGenres[^1]);
        Assert.Contains("Role-playing (RPG)", result.TasteGenres.Take(2));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task Lists_are_fetched_once_then_read_from_disk_and_kept_when_the_proxy_fails()
    {
        var status = HttpStatusCode.OK;
        var handler = new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent(List) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await cache.GetDiscoverAsync(DiscoverKind.Upcoming, 15, ct, download: false));
        Assert.Equal(4, (await cache.GetDiscoverAsync(DiscoverKind.Upcoming, 15, ct))!.Count);
        Assert.Equal("https://proxy.test/v1/discover/upcoming?genre=15", Assert.Single(handler.Requests).AbsoluteUri);
        Assert.Equal(4, (await cache.GetDiscoverAsync(DiscoverKind.Upcoming, 15, ct))!.Count);
        Assert.Single(handler.Requests);

        // Older than six hours: asked again; a failure keeps the saved list.
        File.SetLastWriteTimeUtc(Path.Combine(folder, "discover", "upcoming-15.json"), DateTime.UtcNow.AddHours(-7));
        status = HttpStatusCode.InternalServerError;
        Assert.Equal(4, (await cache.GetDiscoverAsync(DiscoverKind.Upcoming, 15, ct))!.Count);
        Assert.Equal(2, handler.Requests.Count);

        await cache.GetDiscoverAsync(DiscoverKind.New, null, ct);
        Assert.Equal("https://proxy.test/v1/discover/new", handler.Requests[^1].AbsoluteUri);
    }

    [Fact]
    public async Task A_server_without_the_lists_is_asked_again_after_minutes_not_a_day()
    {
        var status = HttpStatusCode.NotFound;
        var handler = new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent(List) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await cache.GetDiscoverAsync(DiscoverKind.Upcoming, null, ct));
        Assert.Null(await cache.GetDiscoverAsync(DiscoverKind.Upcoming, null, ct));
        Assert.Single(handler.Requests);

        // The server gets the lists; a quarter of an hour later they're asked for again.
        File.SetLastWriteTimeUtc(Path.Combine(folder, "discover", "upcoming-all.miss"), DateTime.UtcNow - CoverCache.ListMissRetry - TimeSpan.FromSeconds(1));
        status = HttpStatusCode.OK;
        Assert.Equal(4, (await cache.GetDiscoverAsync(DiscoverKind.Upcoming, null, ct))!.Count);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task A_bad_genre_id_or_kind_never_reaches_the_proxy()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(List) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await cache.GetDiscoverAsync(DiscoverKind.New, 0, ct));
        Assert.Null(await cache.GetDiscoverAsync(DiscoverKind.New, 1_000_000, ct));
        Assert.Null(await cache.GetDiscoverAsync((DiscoverKind)7, null, ct));
        Assert.Empty(handler.Requests);
    }
}
