using System.Net;
using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>
/// The background lookup that fills in genres: one paced run at a time, only while covers and game info
/// download, stopping between batches when that's turned off.
/// </summary>
[Collection("App folders")]
public sealed class LibraryGenreLookupTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"omnishelf-genre-lookup-{Guid.NewGuid():N}");
    private readonly TimeSpan pace = LibraryViewModel.ExplorePace;

    public LibraryGenreLookupTests() => LibraryViewModel.ExplorePace = TimeSpan.FromMilliseconds(150);

    public void Dispose()
    {
        LibraryViewModel.ExplorePace = pace;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private sealed class Proxy : HttpMessageHandler
    {
        private int posts;

        public int Posts => posts;

        public Action? OnPost { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post)
            {
                // Covers: none here.
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            Interlocked.Increment(ref posts);
            OnPost?.Invoke();
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var items = doc.RootElement.GetProperty("games").EnumerateArray().Select(g =>
                $$"""{"v":1,"igdb":{{int.Parse(g.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture)}},"name":"G","genres":["Indie","Puzzle","Strategy"],"themes":[],"modes":[],"developers":[],"similar":[]}""");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"v\":1,\"games\":[" + string.Join(",", items) + "]}") };
        }
    }

    private static List<GameTileViewModel> Tiles(int count)
    {
        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        return [.. Enumerable.Range(1, count).Select(i =>
        {
            var game = new DetectedGame(SourceId.Steam, (1000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"Game {i}", $@"C:\Steam\g{i}");
            return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, new SourceProbe(true), [game], null, TimeSpan.Zero, []));
        })];
    }

    [Fact]
    public async Task One_run_at_a_time_in_batches_and_each_game_once()
    {
        var proxy = new Proxy();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.DownloadCovers = true; // The shared library file may hold "off" from another test.
        vm.ShowTiles(Tiles(45));

        // A rescan (or a watcher storm) while it runs doesn't start a second run.
        var first = vm.EnsureExploreLookup();
        Assert.Same(first, vm.EnsureExploreLookup());
        Assert.Same(first, vm.EnsureExploreLookup());
        await first.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        // 45 games in batches of 20; the second go-round finds nothing left to ask.
        Assert.Equal(3, proxy.Posts);
        Assert.True(vm.ShowLibraryGenres);
        Assert.Equal(45, vm.LibraryGenreChips.Single(c => c.Name == "Indie").Count);

        await vm.EnsureExploreLookup().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(3, proxy.Posts);
    }

    [Fact]
    public async Task Nothing_is_asked_with_downloads_off_and_turning_them_off_stops_a_run()
    {
        var proxy = new Proxy();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.ShowTiles(Tiles(60));

        vm.DownloadCovers = false;
        await vm.EnsureExploreLookup().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(0, proxy.Posts);
        Assert.True(vm.ShowLibraryGenresOff);

        // Turned off while the first batch is out: no second batch.
        proxy.OnPost = () => vm.DownloadCovers = false;
        vm.DownloadCovers = true;
        try
        {
            await vm.EnsureExploreLookup().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.Equal(1, proxy.Posts);
        }
        finally
        {
            proxy.OnPost = null;
            vm.DownloadCovers = true;
        }
    }
}
