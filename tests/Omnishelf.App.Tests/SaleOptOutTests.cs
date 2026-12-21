using System.Collections.Concurrent;
using System.Net;
using Omnishelf.App.ViewModels;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>Explore's On sale view asks the proxy only while art downloads are on, like every other lookup.</summary>
[Collection("App folders")]
public sealed class SaleOptOutTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"omnishelf-sale-opt-out-{Guid.NewGuid():N}");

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

    /// <summary>A proxy whose sale answers wait until <see cref="Release"/>; every other request is a 404.</summary>
    private sealed class HeldProxy : HttpMessageHandler
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Sales { get; } = new();

        public SemaphoreSlim Arrived { get; } = new(0);

        public void Release() => release.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/v1/sale")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            Sales.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            Arrived.Release();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"v":1,"games":[{"none":true}]}""") };
        }
    }

    [Fact]
    public void Turning_downloads_off_while_prices_load_sends_nothing_more() => OneThread.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var proxy = new HeldProxy();
        using var cache = new CoverCache(new HttpClient(proxy), new Uri("https://proxy.test/"), folder);
        using var vm = new LibraryViewModel();
        vm.UseCoversForTest(cache);
        vm.DownloadCovers = true; // The shared library file may hold "off" from another test.
        vm.SaleCountry = () => "GB";
        try
        {
            vm.Suggestions.Add(new SuggestionViewModel(new Suggestion(
                new ExploreGame(4242, "Pyre", "pyre", null, ["Indie"], [], [], [], null, 0, null), 0, [])));
            vm.SetExploreViewCommand.Execute(ExploreView.Sale);
            Assert.True(await proxy.Arrived.WaitAsync(TimeSpan.FromSeconds(20), ct), "the sale request never arrived");
            Assert.Contains("\"country\":\"GB\"", Assert.Single(proxy.Sales), StringComparison.Ordinal);
            Assert.True(vm.IsDiscoverLoading);

            vm.DownloadCovers = false;
            await vm.SaleLoadForTest!.WaitAsync(TimeSpan.FromSeconds(20), ct);
            proxy.Release();
            await Task.Delay(300, ct);

            Assert.Single(proxy.Sales);
            Assert.False(vm.IsDiscoverLoading);
            Assert.Equal("Turn on art downloads in Settings to see sale prices. They come through the same server as covers.", vm.DiscoverEmpty);

            // Opening On sale again with downloads off asks nothing.
            vm.SetExploreViewCommand.Execute(ExploreView.ForYou);
            vm.SetExploreViewCommand.Execute(ExploreView.Sale);
            await Task.Delay(300, ct);
            Assert.Single(proxy.Sales);
        }
        finally
        {
            proxy.Release();
            vm.DownloadCovers = true;
            vm.SetExploreViewCommand.Execute(ExploreView.ForYou);

            // The shared library file must hold "on" and For you again before the next test opens it.
            await vm.StoreIdleForTest.WaitAsync(TimeSpan.FromSeconds(20), ct);
        }
    });
}
