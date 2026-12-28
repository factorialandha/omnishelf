using System.Net;
using System.Text;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class ExploreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly DetectedGame Hades = new(SourceId.Epic, "Min", "Hades", @"C:\Epic Games\Hades");
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-explore-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private const string Good = """
        {"v":1,"igdb":113112,"name":"Hades","slug":"hades--1","cover":"co39vc","genres":["Role-playing (RPG)","Indie"],
         "themes":["Action"],"modes":["Single player"],"developers":["Supergiant Games"],"rating":93.5,"ratings":812,"released":"2020-09-17",
         "similar":[{"igdb":1,"name":"Dead Cells","slug":"dead-cells","cover":"co1","genres":["Platform"],"rating":88,"ratings":300}]}
        """;

    [Fact]
    public void Parses_the_proxy_shape()
    {
        var info = ExploreInfo.Parse(Encoding.UTF8.GetBytes(Good));
        Assert.NotNull(info);
        Assert.Equal(113112, info!.Game.IgdbId);
        Assert.Equal("hades--1", info.Game.Slug);
        Assert.Equal(new Uri("https://www.igdb.com/games/hades--1"), info.Game.IgdbPage);
        Assert.Equal(["Single player"], info.Game.Modes);
        Assert.Equal(93.5, info.Game.Rating);
        Assert.Equal(812, info.Game.RatingCount);
        Assert.Equal(new DateOnly(2020, 9, 17), info.Game.Released);
        var s = Assert.Single(info.Similar);
        Assert.Equal("Dead Cells", s.Name);
        Assert.Equal(300, s.RatingCount);
    }

    [Fact]
    public void Does_not_trust_the_proxy()
    {
        var json = """
            {"v":1,"igdb":5,"name":"A\u202Eb\u0007","slug":"../../evil","cover":"../x","genres":["x\u200By",7],"rating":900,"ratings":-4,"released":"1900-01-01",
             "similar":[{"igdb":5,"name":"self"},{"igdb":-1,"name":"neg"},{"igdb":6,"name":"   "},{"igdb":"7","name":"str"},
               {"igdb":8,"name":"ok","slug":"https://igdb.com"},{"igdb":8,"name":"dup"}]}
            """;
        var info = ExploreInfo.Parse(Encoding.UTF8.GetBytes(json));
        Assert.NotNull(info);
        Assert.Equal("A b", info!.Game.Name);
        Assert.Null(info.Game.Slug);
        Assert.Null(info.Game.IgdbPage);
        Assert.Null(info.Game.Cover);
        Assert.Equal(["x y"], info.Game.Genres);
        Assert.Equal(100, info.Game.Rating);
        Assert.Equal(0, info.Game.RatingCount);
        Assert.Null(info.Game.Released);
        var ok = Assert.Single(info.Similar);
        Assert.Equal(8, ok.IgdbId);
        Assert.Null(ok.Slug);

        Assert.Null(ExploreInfo.Parse("""{"v":2,"igdb":1,"name":"x"}"""u8));
        Assert.Null(ExploreInfo.Parse("""{"v":1,"name":"x"}"""u8));
        Assert.Null(ExploreInfo.Parse("not json"u8));
        Assert.Null(ExploreInfo.Parse(new byte[ExploreInfo.MaxBytes + 1]));
    }

    [Fact]
    public async Task Cache_asks_once_and_sends_only_id_and_title()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Good) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;

        Assert.False(cache.HasExplore(Hades));
        Assert.Null(await cache.GetExploreAsync(Hades, ct, download: false));
        Assert.Empty(handler.Requests);

        Assert.Equal(113112, (await cache.GetExploreAsync(Hades, ct))!.Game.IgdbId);
        Assert.Equal("https://proxy.test/v1/explore/epic/Min?title=Hades", Assert.Single(handler.Requests).AbsoluteUri);
        Assert.True(cache.HasExplore(Hades));
        Assert.NotNull(await cache.GetExploreAsync(Hades, ct));
        Assert.Single(handler.Requests);

        Assert.Null(await cache.GetExploreAsync(new DetectedGame(SourceId.Manual, "m1", "Mine", @"C:\x"), ct));
        Assert.Single(handler.Requests);
    }

    private sealed class BodyHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(request.Method + " " + request.RequestUri!.AbsolutePath + " " + body);
            return respond(request, body);
        }
    }

    [Fact]
    public async Task A_batch_asks_for_many_games_at_once_and_saves_each_like_one()
    {
        var dota = new DetectedGame(SourceId.Steam, "570", "Dota 2", @"C:\Steam\dota");
        var none = new DetectedGame(SourceId.Ubisoft, "5", "Nothing", @"C:\Ubi\x");
        var later = new DetectedGame(SourceId.Gog, "1207658924", "Later", @"C:\GOG\x");
        var mine = new DetectedGame(SourceId.Manual, "m1", "Mine", @"C:\x");
        // Answers in the order asked (the app shuffles each batch): Hades found, Ubisoft none, GOG later, Dota damaged.
        var answers = new Dictionary<string, string> { ["Min"] = Good, ["5"] = "{\"none\":true}", ["1207658924"] = "{\"later\":true}", ["570"] = "{\"igdb\":\"bad\"}" };
        var handler = new BodyHandler((_, body) =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var items = doc.RootElement.GetProperty("games").EnumerateArray().Select(g => answers[g.GetProperty("id").GetString()!]);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"v\":1,\"games\":[" + string.Join(",", items) + "]}") };
        });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;

        var found = await cache.GetExploreBatchAsync([Hades, none, later, dota, mine], ct);
        Assert.NotNull(found);
        Assert.Equal(113112, found[Hades]!.Game.IgdbId);
        Assert.Null(found[none]);
        Assert.Null(found[later]);
        Assert.Null(found[dota]);
        Assert.Null(found[mine]);
        var sent = Assert.Single(handler.Bodies);
        Assert.StartsWith("POST /v1/explore {\"games\":[", sent, StringComparison.Ordinal);
        Assert.Contains("{\"source\":\"epic\",\"id\":\"Min\",\"title\":\"Hades\"}", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Mine", sent, StringComparison.Ordinal);

        // Saved exactly like the one-game route, and a "none" is remembered for a day.
        Assert.True(cache.HasExplore(Hades));
        Assert.Equal(113112, (await cache.GetExploreAsync(Hades, ct, download: false))!.Game.IgdbId);
        Assert.False(cache.HasExplore(later));
        await cache.GetExploreBatchAsync([none], ct);
        Assert.Single(handler.Bodies);

        // Background lookups ask only about what a batch would send: not saved, no fresh "none", not added by hand.
        Assert.False(cache.NeedsExplore(Hades));
        Assert.False(cache.NeedsExplore(none));
        Assert.True(cache.NeedsExplore(later));
        Assert.True(cache.NeedsExplore(dota));
        Assert.False(cache.NeedsExplore(mine));
    }

    [Fact]
    public async Task A_batch_never_sends_a_title_or_body_the_proxy_would_refuse()
    {
        var handler = new BodyHandler((_, body) =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var n = doc.RootElement.GetProperty("games").GetArrayLength();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"v\":1,\"games\":[" + string.Join(",", Enumerable.Repeat("{\"later\":true}", n)) + "]}") };
        });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var games = Enumerable.Range(1, 20).Select(i => new DetectedGame(SourceId.Epic, $"e{i}", new string('\u6f22', i == 1 ? 121 : 120), @"C:\x")).ToList();
        var found = await cache.GetExploreBatchAsync(games, TestContext.Current.CancellationToken);
        Assert.Equal(20, found!.Count);
        var sent = Assert.Single(handler.Bodies);
        var json = sent[(sent.IndexOf('{', StringComparison.Ordinal))..];
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(json) <= 8000);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.InRange(doc.RootElement.GetProperty("games").GetArrayLength(), 15, 20);
        Assert.Contains("\u6f22", json, StringComparison.Ordinal);

        await cache.GetExploreBatchAsync([new DetectedGame(SourceId.Epic, "long", new string('x', 121), @"C:\x")], TestContext.Current.CancellationToken);
        Assert.Contains("\"id\":\"long\",\"title\":null", handler.Bodies[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_older_proxy_without_batches_says_so_and_a_busy_one_pauses()
    {
        var status = HttpStatusCode.MethodNotAllowed;
        var handler = new BodyHandler((_, _) =>
        {
            var r = new HttpResponseMessage(status);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return r;
        });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await cache.GetExploreBatchAsync([Hades], ct));

        status = HttpStatusCode.ServiceUnavailable;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetExploreBatchAsync([Hades], cts.Token));
        Assert.InRange(cache.PausedFor, TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(90));
    }

    [Fact]
    public async Task Cover_images_use_the_cover_route()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1]) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        Assert.NotNull(await cache.GetImageAsync(IgdbImage.Cover, "co1", TestContext.Current.CancellationToken));
        Assert.Equal("https://proxy.test/v1/image/cover/co1", Assert.Single(handler.Requests).AbsoluteUri);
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

    // Recommender

    private static ExploreGame G(long id, string name, string[]? genres = null, string[]? themes = null, string[]? devs = null,
        double? rating = null, int ratings = 0) =>
        new(id, name, null, null, genres ?? [], themes ?? [], [], devs ?? [], rating, ratings, null);

    private static OwnedGame Own(string title, double hours, ExploreGame game, ExploreGame[]? similar = null, int daysAgo = 5, bool favourite = false) =>
        new(title, title, TimeSpan.FromHours(hours), hours > 0 ? Now.AddDays(-daysAgo) : null, favourite, new ExploreInfo(game, similar ?? []));

    [Fact]
    public void Weight_grows_with_play_time_but_slowly_and_favours_recent_play()
    {
        var g = G(1, "x");
        Assert.Equal(0, Recommender.Weight(Own("a", 0, g), Now));
        Assert.True(Recommender.Weight(Own("a", 100, g), Now) > Recommender.Weight(Own("a", 10, g), Now));
        Assert.True(Recommender.Weight(Own("a", 1000, g), Now) < 3 * Recommender.Weight(Own("a", 10, g), Now));
        Assert.True(Recommender.Weight(Own("a", 10, g, daysAgo: 3), Now) > Recommender.Weight(Own("a", 10, g, daysAgo: 1000), Now));
        Assert.True(Recommender.Weight(Own("a", 0.3, g, daysAgo: 200), Now) < 0);
        Assert.True(Recommender.Weight(Own("a", 0, g, favourite: true), Now) > 0);
    }

    [Fact]
    public void Suggests_similar_games_of_what_is_played_most_and_skips_owned_and_dismissed()
    {
        var deadCells = G(10, "Dead Cells", ["Roguelike"], ["Action"], ["Motion Twin"], 88, 300);
        var celeste = G(11, "Celeste", ["Platform"], ["Action"], rating: 92, ratings: 500);
        var farming = G(12, "Farm Life", ["Simulator"], ["Comedy"], rating: 70, ratings: 10);
        var owned2 = G(13, "Owned Elsewhere ™", ["Roguelike"]);
        var gone = G(14, "Dismissed One", ["Roguelike"]);
        var supergiant = G(15, "Pyre", ["Role-playing (RPG)"], devs: ["Supergiant Games"], rating: 80, ratings: 100);

        var library = new List<OwnedGame>
        {
            Own("Hades", 120, G(1, "Hades", ["Roguelike", "Role-playing (RPG)"], ["Action"], ["Supergiant Games"]), [deadCells, owned2, gone, supergiant, G(2, "Bastion")]),
            Own("Bastion", 15, G(2, "Bastion", ["Role-playing (RPG)"], ["Action"], ["Supergiant Games"]), [deadCells, celeste]),
            Own("Stardew", 0.2, G(3, "Stardew", ["Simulator"], ["Comedy"]), [farming], daysAgo: 400),
            new("Owned Elsewhere", "Owned Elsewhere", TimeSpan.Zero, null, false, null),
        };

        var r = Recommender.Recommend(library, new HashSet<long> { 14 }, Now);
        var ids = r.NewToYou.Select(s => s.Game.IgdbId).ToList();
        Assert.Equal(10, ids[0]);
        Assert.DoesNotContain(2L, ids);
        Assert.DoesNotContain(13L, ids);
        Assert.DoesNotContain(14L, ids);
        Assert.DoesNotContain(12L, ids);
        Assert.Contains(15L, ids);

        var top = r.NewToYou[0];
        Assert.Equal(ReasonKind.SimilarToPlayed, top.Reasons[0].Kind);
        Assert.Equal("Hades", top.Reasons[0].Game);
        Assert.Equal(TimeSpan.FromHours(120), top.Reasons[0].Played);

        var pyre = r.NewToYou.Single(s => s.Game.IgdbId == 15);
        Assert.Contains(pyre.Reasons, x => x.Kind == ReasonKind.SameDeveloper && x.Tag == "Supergiant Games" && x.Game == "Hades");
        Assert.All(r.NewToYou, s => Assert.InRange(s.Reasons.Count, 1, Recommender.MaxReasons));
        Assert.Contains("Action", r.Taste);

        // Dead Cells is similar to both Hades and Bastion: both are reasons, the most played first.
        var dc = r.NewToYou.Single(s => s.Game.IgdbId == 10);
        Assert.Equal(["Hades", "Bastion"], dc.Reasons.Where(x => x.Kind == ReasonKind.SimilarToPlayed).Select(x => x.Game));
    }

    [Fact]
    public void Backlog_picks_barely_played_owned_games_that_fit()
    {
        var library = new List<OwnedGame>
        {
            Own("Hades", 80, G(1, "Hades", ["Roguelike"], ["Action"]), [G(4, "Returnal")]),
            Own("Returnal", 0, G(4, "Returnal", ["Roguelike", "Shooter"], ["Action", "Science fiction"], rating: 86, ratings: 200)),
            Own("Farm", 0, G(5, "Farm", ["Simulator"], ["Comedy"])),
            Own("Long played", 50, G(6, "Long played", ["Roguelike"])),
        };

        var r = Recommender.Recommend(library, new HashSet<long>(), Now);
        var pick = Assert.Single(r.Backlog);
        Assert.Equal("Returnal", pick.Owned.Title);
        Assert.Equal(ReasonKind.SimilarToPlayed, pick.Reasons[0].Kind);
        Assert.DoesNotContain(r.NewToYou, s => s.Game.IgdbId == 4);
    }

    [Fact]
    public void Games_with_unknown_playtime_only_fill_the_backlog_places_left_over()
    {
        var library = new List<OwnedGame> { Own("Hades", 80, G(1, "Hades", ["Roguelike"], ["Action"])) };
        library.Add(Own("Unknown", 0, G(2, "Unknown", ["Roguelike"], ["Action"], rating: 95, ratings: 900)) with { PlaytimeKnown = false });
        library.Add(Own("Unplayed", 0, G(3, "Unplayed", ["Roguelike"], ["Action"])));

        var r = Recommender.Recommend(library, new HashSet<long>(), Now);
        Assert.Equal(["Unplayed", "Unknown"], r.Backlog.Select(b => b.Owned.Title));

        library.AddRange(Enumerable.Range(10, Recommender.MaxBacklog).Select(i => Own($"Game {i}", 0, G(i, $"Game {i}", ["Roguelike"], ["Action"]))));
        r = Recommender.Recommend(library, new HashSet<long>(), Now);
        Assert.Equal(Recommender.MaxBacklog, r.Backlog.Count);
        Assert.All(r.Backlog, b => Assert.True(b.Owned.PlaytimeKnown));
    }

    [Fact]
    public void A_copy_with_unknown_playtime_makes_the_game_unknown()
    {
        var library = new List<OwnedGame>
        {
            Own("Hades", 80, G(1, "Hades", ["Roguelike"], ["Action"])),
            Own("Returnal", 0, G(4, "Returnal", ["Roguelike"], ["Action"])),
            Own("Returnal (other store)", 0, G(4, "Returnal", ["Roguelike"], ["Action"])) with { PlaytimeKnown = false },
        };

        Assert.False(Assert.Single(Recommender.Recommend(library, new HashSet<long>(), Now).Backlog).Owned.PlaytimeKnown);
    }

    [Fact]
    public void A_short_tracked_time_is_no_dislike_when_the_real_playtime_is_unknown()
    {
        var tried = Own("a", 0.3, G(1, "x"), daysAgo: 200);
        Assert.True(Recommender.Weight(tried, Now) < 0);
        Assert.True(Recommender.Weight(tried with { PlaytimeKnown = false }, Now) > 0);
    }

    [Fact]
    public void A_placeholder_developer_is_never_a_who_made_reason()
    {
        var library = new List<OwnedGame>
        {
            Own("Dota 2", 300, G(1, "Dota 2", ["MOBA"], ["Action"], ["Other"]), [G(2, "Mystery", ["MOBA"], ["Action"], ["Other"])]),
        };

        var r = Recommender.Recommend(library, new HashSet<long>(), Now);
        Assert.DoesNotContain(r.NewToYou.SelectMany(s => s.Reasons), x => x.Kind == ReasonKind.SameDeveloper);
        Assert.False(Recommender.IsRealDeveloper("Other"));
        Assert.True(Recommender.IsRealDeveloper("Supergiant Games"));
    }

    [Fact]
    public void Nothing_played_means_nothing_to_suggest()
    {
        var r = Recommender.Recommend([Own("Unplayed", 0, G(1, "Unplayed"), [G(2, "Other")])], new HashSet<long>(), Now);
        Assert.Same(Recommendations.Empty, r);
    }
}
