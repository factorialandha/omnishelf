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
/// Covers let go while the window is out of sight come back from the disk cache: showing the window again sends
/// nothing to the proxy for games already looked up, including those it had no cover for.
/// </summary>
[Collection("App folders")]
public sealed class CoverReleaseTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"omnishelf-cover-release-{Guid.NewGuid():N}");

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

    /// <summary>A proxy with no covers: every cover request is counted and answered 404 at once.</summary>
    private sealed class NoCovers : HttpMessageHandler
    {
        public ConcurrentQueue<string> Covers { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/v1/cover/", StringComparison.Ordinal))
            {
                Covers.Enqueue(request.RequestUri.AbsolutePath);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public void Showing_the_window_again_asks_the_proxy_for_nothing_already_looked_up() => OneThread.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var proxy = new NoCovers();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.DownloadCovers = true; // The shared library file may hold "off" from another test.

        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        var tiles = Enumerable.Range(1, 3).Select(i =>
        {
            var game = new DetectedGame(SourceId.Steam, (3000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"Game {i}", $@"C:\Steam\g{i}") { IsInstalled = true };
            return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, new SourceProbe(true), [game], null, TimeSpan.Zero, []));
        }).ToList();
        vm.ShowTiles(tiles);
        await vm.LoadCoversForTest(tiles).WaitAsync(TimeSpan.FromSeconds(20), ct);
        var asked = proxy.Covers.Count;
        Assert.Equal(3, asked);

        vm.ReleaseImages();
        Assert.True(vm.ImagesReleased);
        vm.RestoreImages();
        Assert.False(vm.ImagesReleased);
        await Task.Delay(300, ct);

        Assert.Equal(asked, proxy.Covers.Count);
        Assert.Equal(0, vm.CoversLoadingForTest);
    });
}
