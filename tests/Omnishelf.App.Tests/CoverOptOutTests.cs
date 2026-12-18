using System.Collections.Concurrent;
using System.Net;
using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>
/// Turning art downloads off (Settings > Privacy) stops covers already queued or on their way: nothing about
/// a game is sent after the switch is off, and turning it back on asks once for each missing cover.
/// </summary>
[Collection("App folders")]
public sealed class CoverOptOutTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"omnishelf-cover-opt-out-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    /// <summary>A proxy whose cover answers (404, no cover) wait until <see cref="Release"/>.</summary>
    private sealed class HeldProxy : HttpMessageHandler
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Covers { get; } = new();

        public SemaphoreSlim Arrived { get; } = new(0);

        public void Release() => release.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/v1/cover/", StringComparison.Ordinal))
            {
                // Explore and genre lookups: not what this test is about.
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            Covers.Enqueue(request.RequestUri.AbsolutePath);
            Arrived.Release();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static List<GameTileViewModel> Tiles(int count)
    {
        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        return [.. Enumerable.Range(1, count).Select(i =>
        {
            var game = new DetectedGame(SourceId.Steam, (2000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"Game {i}", $@"C:\Steam\g{i}");
            return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, new SourceProbe(true), [game], null, TimeSpan.Zero, []));
        })];
    }

    private static async Task ArriveAsync(HeldProxy proxy, int count, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            Assert.True(await proxy.Arrived.WaitAsync(TimeSpan.FromSeconds(20), ct), $"only {i} of {count} cover requests arrived");
        }
    }

    [Fact]
    public void A_cover_queued_when_downloads_are_turned_off_is_never_requested() => OneThread.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var proxy = new HeldProxy();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.DownloadCovers = true; // The shared library file may hold "off" from another test.
        try
        {
            // Four covers on their way (the most at once), a fifth waiting for a slot.
            var tiles = Tiles(5);
            vm.ShowTiles(tiles);
            var load = vm.LoadCoversForTest(tiles);
            await ArriveAsync(proxy, 4, ct);
            await Task.Delay(200, ct);
            Assert.Equal(4, proxy.Covers.Count);

            vm.DownloadCovers = false;
            proxy.Release();
            await load.WaitAsync(TimeSpan.FromSeconds(20), ct);
            await Task.Delay(300, ct);

            Assert.Equal(4, proxy.Covers.Count);
            Assert.Equal(0, vm.CoversLoadingForTest);
        }
        finally
        {
            proxy.Release();
            vm.DownloadCovers = true;
        }
    });

    [Fact]
    public void Turning_downloads_back_on_asks_once_for_each_missing_cover() => OneThread.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var proxy = new HeldProxy();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.DownloadCovers = true;
        try
        {
            var tiles = Tiles(5);
            vm.ShowTiles(tiles);
            var load = vm.LoadCoversForTest(tiles);
            await ArriveAsync(proxy, 4, ct);

            // Off while four are out, then straight back on before they've stopped.
            vm.DownloadCovers = false;
            vm.DownloadCovers = true;
            proxy.Release();

            // The four stopped ones are asked again and the fifth for the first time: five more, each once.
            await ArriveAsync(proxy, 5, ct);
            await load.WaitAsync(TimeSpan.FromSeconds(20), ct);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (vm.CoversLoadingForTest > 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, ct);
            }

            await Task.Delay(300, ct);
            var after = proxy.Covers.Skip(4).ToList();
            Assert.Equal(5, after.Count);
            Assert.Equal(5, after.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(0, vm.CoversLoadingForTest);
        }
        finally
        {
            proxy.Release();
            vm.DownloadCovers = true;
        }
    });

    /// <summary>A proxy with details for every game; every image request waits for the test.</summary>
    private sealed class PageProxy : HttpMessageHandler
    {
        private const string Details = """
            {"v":1,"summary":"A game.","genres":["Indie"],"developers":[],"publishers":[],"released":"2020-09-17","artworks":["ar1","ar2"],"screenshots":["s1","s2","s3"]}
            """;

        public ConcurrentQueue<string> Requests { get; } = new();

        public SemaphoreSlim ImageArrived { get; } = new(0);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Enqueue(path);
            if (path.StartsWith("/v1/details/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Details) };
            }

            ImageArrived.Release();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task Turning_downloads_off_while_a_game_page_loads_sends_nothing_more()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxy = new PageProxy();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        var page = new GamePageViewModel(Tiles(1)[0]);
        using var off = new CancellationTokenSource();

        // Details arrive; the first backdrop is on its way when downloads are turned off.
        var load = page.LoadAsync(cache, download: true, ct, off.Token);
        Assert.True(await proxy.ImageArrived.WaitAsync(TimeSpan.FromSeconds(20), ct));
        var sent = proxy.Requests.Count;
        await off.CancelAsync();
        await load.WaitAsync(TimeSpan.FromSeconds(20), ct);
        await Task.Delay(200, ct);

        // The other backdrop and the three screenshots are never asked for; the saved details still show.
        Assert.Equal(2, sent);
        Assert.Equal(sent, proxy.Requests.Count);
        Assert.Equal("A game.", page.Details?.Summary);
        Assert.False(page.IsLoadingDetails);
    }
}
