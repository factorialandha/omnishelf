using System.Globalization;
using System.Net;
using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>While the art server says "wait", covers already saved on this PC still show at once.</summary>
[Collection("App folders")]
public sealed class BusyArtServerTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-busy-art-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>Has a cover for game 900 only; says "wait five minutes" for every other one.</summary>
    private sealed class BusyProxy : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/900", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]) });
            }

            var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            busy.Headers.Add("Retry-After", "300");
            return Task.FromResult(busy);
        }
    }

    private static GameTileViewModel Tile(int id)
    {
        var game = new DetectedGame(SourceId.Steam, id.ToString(CultureInfo.InvariantCulture), $"Game {id}", $@"C:\Steam\g{id}");
        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, new SourceProbe(true), [game], null, TimeSpan.Zero, []));
    }

    [Fact]
    public void Saved_covers_dont_wait_for_a_busy_art_server() => OneThread.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new CoverCache(new HttpClient(new BusyProxy()), new Uri("https://proxy.test/"), folder);
        var saved = Tile(900);
        Assert.NotNull(await cache.GetAsync(saved.Game, ct));
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.DownloadCovers = true;

        // Enough missing covers to take every download slot, then one that's already saved.
        List<GameTileViewModel> tiles = [.. Enumerable.Range(1, 6).Select(Tile), saved];
        vm.ShowTiles(tiles);
        _ = vm.LoadCoversForTest(tiles);

        for (var i = 0; i < 100 && vm.CoversLoadingForTest > 6; i++)
        {
            await Task.Delay(100, ct);
        }

        Assert.Equal(6, vm.CoversLoadingForTest);
        Assert.True(cache.PausedFor > TimeSpan.Zero);
    });
}
