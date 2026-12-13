using System.Net;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class CoverCacheTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly DetectedGame Dota = new(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-art-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private (CoverCache Cache, Handler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new Handler(respond);
        return (new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder), handler);
    }

    private static HttpResponseMessage Bytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    [Fact]
    public async Task With_downloads_off_only_saved_covers_are_used_and_nothing_is_asked_for()
    {
        var (cache, handler) = Make(_ => Bytes(Jpeg));
        using var _ = cache;
        Assert.Null(await cache.GetAsync(Dota, TestContext.Current.CancellationToken, download: false));
        Assert.Empty(handler.Requests);

        var saved = await cache.GetAsync(Dota, TestContext.Current.CancellationToken);
        Assert.Equal(saved, await cache.GetAsync(Dota, TestContext.Current.CancellationToken, download: false));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Downloads_once_then_serves_from_disk()
    {
        var (cache, handler) = Make(_ => Bytes(Jpeg));
        using var _ = cache;
        var first = await cache.GetAsync(Dota, TestContext.Current.CancellationToken);
        var second = await cache.GetAsync(Dota, TestContext.Current.CancellationToken);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(Jpeg, await File.ReadAllBytesAsync(first!, TestContext.Current.CancellationToken));
        Assert.Single(handler.Requests);
        Assert.Equal("https://proxy.test/v1/cover/steam/570?title=Dota%202", handler.Requests[0].AbsoluteUri);
        Assert.StartsWith(folder, first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Non_images_and_oversized_files_are_never_written()
    {
        var (cache, _) = Make(_ => Bytes("<html>"u8.ToArray()));
        using var c1 = cache;
        Assert.Null(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));

        var big = new byte[CoverCache.MaxBytes + 10];
        Jpeg.CopyTo(big, 0);
        var (cache2, _) = Make(_ => Bytes(big));
        using var c2 = cache2;
        Assert.Null(await cache2.GetAsync(Dota with { ExternalId = "571" }, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(folder, "*.img", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_miss_is_remembered_and_errors_are_not()
    {
        var (cache, handler) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var c1 = cache;
        Assert.Null(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));
        Assert.Null(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));
        Assert.Single(handler.Requests);

        var (failing, failHandler) = Make(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        using var c2 = failing;
        var other = Dota with { ExternalId = "730" };
        Assert.Null(await failing.GetAsync(other, TestContext.Current.CancellationToken));
        Assert.Null(await failing.GetAsync(other, TestContext.Current.CancellationToken));
        Assert.Equal(2, failHandler.Requests.Count);
    }

    [Fact]
    public async Task Ids_that_do_not_fit_the_store_pattern_are_never_requested_or_used_as_paths()
    {
        var (cache, handler) = Make(_ => Bytes(Jpeg));
        using var _ = cache;
        Assert.Null(await cache.GetAsync(Dota with { ExternalId = @"..\..\evil" }, TestContext.Current.CancellationToken));
        var ea = new DetectedGame(SourceId.Ea, "..", "Odd", null);
        var path = await cache.GetAsync(ea, TestContext.Current.CancellationToken);
        Assert.Single(handler.Requests);
        Assert.StartsWith(Path.Combine(folder, "ea") + Path.DirectorySeparatorChar, path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_week_long_miss_from_an_older_version_is_ignored_and_removed()
    {
        var (cache, handler) = Make(_ => Bytes(Jpeg));
        using var _ = cache;
        var stem = Path.Combine(folder, "steam", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("570"u8))[..32]);
        Directory.CreateDirectory(Path.GetDirectoryName(stem)!);
        await File.WriteAllBytesAsync(stem + ".none", [], TestContext.Current.CancellationToken);

        Assert.NotNull(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));
        Assert.Single(handler.Requests);
        Assert.False(File.Exists(stem + ".none"));
    }

    [Fact]
    public async Task Games_added_by_hand_are_never_sent_to_the_proxy()
    {
        var (cache, handler) = Make(_ => Bytes(Jpeg));
        using var _ = cache;
        var mine = new DetectedGame(SourceId.Manual, "m0123456789ab", "My Game", null);
        Assert.Null(await cache.GetAsync(mine, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF }, true)]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, true)]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, true)]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, false)]
    [InlineData(new byte[] { }, false)]
    public void Image_sniffing(byte[] data, bool expected) => Assert.Equal(expected, CoverCache.IsImage(data));

    private static HttpResponseMessage Busy(HttpStatusCode code, int seconds)
    {
        var r = new HttpResponseMessage(code);
        r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return r;
    }

    [Fact]
    public async Task A_429_pauses_for_its_Retry_After_then_retries_without_remembering_a_miss()
    {
        var times = new List<DateTimeOffset>();
        var calls = 0;
        var (cache, handler) = Make(_ =>
        {
            times.Add(DateTimeOffset.UtcNow);
            return ++calls == 1 ? Busy(HttpStatusCode.TooManyRequests, 1) : Bytes(Jpeg);
        });
        using var _ = cache;
        Assert.NotNull(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(times[1] - times[0] >= TimeSpan.FromMilliseconds(900), $"retried after {times[1] - times[0]}");
        Assert.Empty(Directory.GetFiles(folder, "*.miss", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task PausedFor_tells_how_long_the_proxy_asked_everyone_to_wait()
    {
        var (cache, _) = Make(_ => Busy(HttpStatusCode.TooManyRequests, 60));
        using var c = cache;
        Assert.Equal(TimeSpan.Zero, cache.PausedFor);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync(Dota, cts.Token));
        Assert.InRange(cache.PausedFor, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task A_cover_waiting_for_a_download_slot_is_never_sent_once_cancelled()
    {
        // Four downloads held open fill every slot; a fifth waits for one.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = new SemaphoreSlim(0);
        var handler = new HeldHandler(release.Task, arrived);
        using var cache = new CoverCache(new HttpClient(handler), new Uri("https://proxy.test/"), folder);
        using var off = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var held = Enumerable.Range(1, 4).Select(i => cache.GetAsync(Dota with { ExternalId = (600 + i).ToString(System.Globalization.CultureInfo.InvariantCulture) }, off.Token)).ToList();
        for (var i = 0; i < 4; i++)
        {
            Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        }

        var queued = cache.GetAsync(Dota, off.Token);
        await off.CancelAsync();
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        foreach (var t in held)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
        }

        Assert.Equal(4, handler.Count);
        Assert.DoesNotContain(handler.Paths, p => p.Contains("/570", StringComparison.Ordinal));

        // Nothing was remembered as missing, so turning downloads back on asks again.
        Assert.Empty(Directory.GetFiles(folder, "*.miss", SearchOption.AllDirectories));
    }

    private sealed class HeldHandler(Task release, SemaphoreSlim arrived) : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> paths = new();

        public int Count => paths.Count;

        public IEnumerable<string> Paths => paths;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            paths.Enqueue(request.RequestUri!.AbsolutePath);
            arrived.Release();
            await release.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task A_proxy_that_stays_busy_gives_no_cover_this_run_and_no_miss()
    {
        var (cache, handler) = Make(_ => Busy(HttpStatusCode.ServiceUnavailable, 1));
        using var _ = cache;
        Assert.Null(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(folder, "*.miss", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ClearMisses_forgets_every_none_but_keeps_saved_art()
    {
        var (cache, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var c = cache;
        Assert.Null(await cache.GetAsync(Dota, TestContext.Current.CancellationToken));
        Assert.NotEmpty(Directory.GetFiles(folder, "*.miss", SearchOption.AllDirectories));
        File.WriteAllBytes(Path.Combine(folder, "kept.jpg"), Jpeg);
        File.WriteAllBytes(Path.Combine(folder, "kept.missing"), []);
        var outside = Directory.CreateTempSubdirectory("omnishelf-outside-").FullName;
        File.WriteAllBytes(Path.Combine(outside, "other.miss"), []);
        Directory.CreateSymbolicLink(Path.Combine(folder, "link"), outside);
        cache.ClearMisses();
        Assert.True(File.Exists(Path.Combine(outside, "other.miss")));
        Assert.True(File.Exists(Path.Combine(folder, "kept.missing")));
        Directory.Delete(Path.Combine(folder, "link"));
        Directory.Delete(outside, recursive: true);
        Assert.Empty(Directory.GetFiles(folder, "*.miss", SearchOption.AllDirectories));
        Assert.True(File.Exists(Path.Combine(folder, "kept.jpg")));
    }

    [Fact]
    public void Retry_After_is_capped_and_defaults_when_missing()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(CoverCache.DefaultPause, CoverCache.RetryAfter(new HttpResponseMessage(HttpStatusCode.TooManyRequests), now));
        Assert.Equal(CoverCache.MaxPause, CoverCache.RetryAfter(Busy(HttpStatusCode.TooManyRequests, 86400), now));
        Assert.Equal(TimeSpan.FromSeconds(30), CoverCache.RetryAfter(Busy(HttpStatusCode.TooManyRequests, 30), now));
    }
}
