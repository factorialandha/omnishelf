using System.Net;
using System.Text;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class GameDetailsTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly DetectedGame Hades = new(SourceId.Epic, "Min", "Hades", @"C:\Epic Games\Hades");
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-details-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private const string Good = """
        {"v":1,"summary":"Defy the god of the dead.\n\nHack and slash.","genres":["Indie","Indie","Roguelike"],
         "developers":["Supergiant Games"],"publishers":[],"released":"2020-09-17","artworks":["ar1"],"screenshots":["s1","s2"]}
        """;

    [Fact]
    public void Parses_the_proxy_shape()
    {
        var d = GameDetails.Parse(Encoding.UTF8.GetBytes(Good));
        Assert.NotNull(d);
        Assert.Equal("Defy the god of the dead.\n\nHack and slash.", d!.Summary);
        Assert.Equal(["Indie", "Roguelike"], d.Genres);
        Assert.Equal(["Supergiant Games"], d.Developers);
        Assert.Empty(d.Publishers);
        Assert.Equal(new DateOnly(2020, 9, 17), d.Released);
        Assert.Equal(["ar1"], d.Artworks);
        Assert.Equal(["s1", "s2"], d.Screenshots);
        Assert.False(d.IsEmpty);
    }

    [Fact]
    public void Does_not_trust_the_proxy()
    {
        // Markup stays text, control and bidi characters go, image IDs that aren't IDs are dropped,
        // wrong types are ignored, and lists and the summary are capped.
        var json = $$"""
            {"v":1,"summary":"<b>Bold</b> \u202Eevil\u0007 {{new string('x', 5000)}}",
             "genres":[1, "{{new string('g', 80)}}", "A","B","C","D","E","F","G"],
             "developers":"Supergiant","released":"1900-01-01",
             "artworks":["../etc","AB","ok1"],"screenshots":["https://x/y"]}
            """;
        var d = GameDetails.Parse(Encoding.UTF8.GetBytes(json));
        Assert.NotNull(d);
        Assert.StartsWith("<b>Bold</b> evil ", d!.Summary, StringComparison.Ordinal);
        Assert.True(d.Summary!.Length <= GameDetails.MaxSummary);
        Assert.Equal(6, d.Genres.Count);
        Assert.Equal(40, d.Genres[0].Length);
        Assert.Empty(d.Developers);
        Assert.Null(d.Released);
        Assert.Equal(["ok1"], d.Artworks);
        Assert.Empty(d.Screenshots);

        Assert.Null(GameDetails.Parse(Encoding.UTF8.GetBytes("""{"v":2}""")));
        Assert.Null(GameDetails.Parse(Encoding.UTF8.GetBytes("[]")));
        Assert.Null(GameDetails.Parse(Encoding.UTF8.GetBytes("not json")));
        Assert.Null(GameDetails.Parse(new byte[GameDetails.MaxBytes + 1]));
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
    public async Task Details_are_fetched_once_and_kept_on_disk()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Good) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await cache.GetDetailsAsync(Hades, ct, download: false));
        Assert.Empty(handler.Requests);

        var first = await cache.GetDetailsAsync(Hades, ct);
        Assert.Equal("Supergiant Games", first!.Developers[0]);
        Assert.Equal("https://proxy.test/v1/details/epic/Min?title=Hades", Assert.Single(handler.Requests).AbsoluteUri);

        Assert.NotNull(await cache.GetDetailsAsync(Hades, ct));
        Assert.NotNull(await cache.GetDetailsAsync(Hades, ct, download: false));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_404_or_junk_is_a_miss_asked_again_after_a_day()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"v":1}""") });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await cache.GetDetailsAsync(Hades, ct));
        Assert.Null(await cache.GetDetailsAsync(Hades, ct));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Images_use_only_checked_ids_and_real_image_bytes()
    {
        var handler = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("/junk", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) });
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await cache.GetImageAsync(IgdbImage.Art, "../x", ct));
        Assert.Null(await cache.GetImageAsync(IgdbImage.Art, "AB", ct));
        Assert.Empty(handler.Requests);

        var art = await cache.GetImageAsync(IgdbImage.Art, "ar1", ct);
        Assert.Equal(Jpeg, await File.ReadAllBytesAsync(art!, ct));
        Assert.Equal("https://proxy.test/v1/image/art/ar1", handler.Requests[^1].AbsoluteUri);
        Assert.NotNull(await cache.GetImageAsync(IgdbImage.Shot, "s1", ct));
        Assert.Equal("https://proxy.test/v1/image/shot/s1", handler.Requests[^1].AbsoluteUri);

        Assert.Null(await cache.GetImageAsync(IgdbImage.Shot, "junk", ct));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(art, await cache.GetImageAsync(IgdbImage.Art, "ar1", ct, download: false));
        Assert.Equal(3, handler.Requests.Count);
    }
}
