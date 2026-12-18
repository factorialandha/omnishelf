using System.Net;
using System.Security.Cryptography;
using System.Text;
using Omnishelf.Rules;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>Rules part 2: the download path (threat T6): fixed address, GitHub's own redirects only, hard caps, verify first.</summary>
public sealed class RulesFetcherTests : IDisposable
{
    private const string Asset = "https://objects.githubusercontent.com/github-production-release-asset/1/";
    private const string Tagged = "https://github.com" + Omnishelf.Core.PublicRepo.ReleaseDownloadsPath + "rules-7/omnishelf-rules.json";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "omnishelf-fetch-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        signer.Dispose();
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static byte[] Bundle(long version) => Encoding.UTF8.GetBytes(
        $$$"""{"format":1,"version":{{{version}}},"issued":"2026-11-23","xbox":{"games":["Contoso.Game_8wekyb3d8bbwe"],"notGames":[]}}""");

    private RulesStore Store(bool pinned = true) => new(folder, pinned ? [signer.ExportSubjectPublicKeyInfo()] : [], Bundle(1));

    /// <summary>Serves the routes in the map, and 404 for anything else.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Routes { get; } = [];

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var url = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(Routes.TryGetValue(url, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static HttpResponseMessage Redirect(string to)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(to);
        return r;
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static (FakeGitHub Server, RulesFetcher Fetcher) Serve(byte[] bundle, byte[] signature)
    {
        var server = new FakeGitHub();
        var url = RulesFetcher.DefaultUrl.AbsoluteUri;
        // As GitHub does: latest -> the tagged release on github.com -> release-asset storage.
        server.Routes[url] = () => Redirect(Tagged);
        server.Routes[Tagged] = () => Redirect(Asset + "bundle");
        server.Routes[Tagged + ".sig"] = () => Redirect(Asset + "sig");
        server.Routes[Asset + "bundle"] = () => Ok(bundle);
        server.Routes[Asset + "sig"] = () => Ok(signature);
        return (server, new RulesFetcher(server, RulesFetcher.DefaultUrl));
    }

    [Fact]
    public async Task A_newer_signed_bundle_is_fetched_through_githubs_redirects_and_used()
    {
        var bundle = Bundle(7);
        var (server, fetcher) = Serve(bundle, RulesSignature.Sign(bundle, signer));

        // A newer release published between the two downloads: its signature must not be paired with this bundle.
        server.Routes[RulesFetcher.DefaultUrl.AbsoluteUri + ".sig"] = () => Ok(new byte[64]);
        using var store = Store();
        Assert.Equal(RulesAcceptResult.Accepted, await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.Equal(7, store.Current.Version);
        Assert.All(server.Requests, r => Assert.Null(r.Headers.Authorization));
        Assert.Equal(
            [RulesFetcher.DefaultUrl.AbsoluteUri, Tagged, Asset + "bundle", Tagged + ".sig", Asset + "sig"],
            server.Requests.Select(r => r.RequestUri!.AbsoluteUri));

        // The same bundle again is not newer, and is never written twice.
        Assert.Equal(RulesAcceptResult.NotNewer, await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_pinned_key_nothing_is_asked_for()
    {
        var bundle = Bundle(7);
        var (server, fetcher) = Serve(bundle, RulesSignature.Sign(bundle, signer));
        using var store = Store(pinned: false);
        Assert.Null(await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData("https://evil.example/bundle")]
    [InlineData("http://objects.githubusercontent.com/bundle")]
    [InlineData("https://objects.githubusercontent.com:8443/bundle")]
    [InlineData("https://objects.githubusercontent.com.evil.example/bundle")]
    [InlineData("https://github.com/someone/else/releases/download/rules-7/omnishelf-rules.json")]
    [InlineData("https://github.com/" + Omnishelf.Core.PublicRepo.Owner + "/" + Omnishelf.Core.PublicRepo.Name + "/releases/download/rules-7/other.json")]
    [InlineData("https://github.com/" + Omnishelf.Core.PublicRepo.Owner + "/" + Omnishelf.Core.PublicRepo.Name + "/releases/download/a/b/omnishelf-rules.json")]
    [InlineData("https://github.com/" + Omnishelf.Core.PublicRepo.Owner + "/" + Omnishelf.Core.PublicRepo.Name + "/raw/main/omnishelf-rules.json")]
    [InlineData("http://github.com/" + Omnishelf.Core.PublicRepo.Owner + "/" + Omnishelf.Core.PublicRepo.Name + "/releases/download/rules-7/omnishelf-rules.json")]
    public async Task A_redirect_anywhere_but_this_repos_release_files_is_refused(string target)
    {
        var bundle = Bundle(7);
        var (server, fetcher) = Serve(bundle, RulesSignature.Sign(bundle, signer));
        server.Routes[RulesFetcher.DefaultUrl.AbsoluteUri] = () => Redirect(target);
        using var store = Store();
        Assert.Null(await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.Equal(1, store.Current.Version);
        Assert.DoesNotContain(server.Requests, r => r.RequestUri!.AbsoluteUri == target);
    }

    [Fact]
    public async Task A_third_redirect_or_a_second_release_hop_is_refused()
    {
        var bundle = Bundle(7);
        var (server, fetcher) = Serve(bundle, RulesSignature.Sign(bundle, signer));
        server.Routes[Asset + "bundle"] = () => Redirect(Asset + "again");
        using var store = Store();
        Assert.Null(await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(server.Requests, r => r.RequestUri!.AbsoluteUri == Asset + "again");

        var other = Tagged.Replace("rules-7", "rules-8", StringComparison.Ordinal);
        var (server2, fetcher2) = Serve(bundle, RulesSignature.Sign(bundle, signer));
        server2.Routes[Tagged] = () => Redirect(other);
        Assert.Null(await fetcher2.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(server2.Requests, r => r.RequestUri!.AbsoluteUri == other);
        Assert.Equal(1, store.Current.Version);
    }

    [Fact]
    public async Task A_cancelled_read_is_a_quiet_failure()
    {
        var (server, fetcher) = Serve([], []);
        server.Routes[Asset + "bundle"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CancellingStream()) };
        using var store = Store();
        Assert.Null(await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
    }

    /// <summary>A body whose read is cancelled with a bare OperationCanceledException.</summary>
    private sealed class CancellingStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new OperationCanceledException();
    }

    [Fact]
    public async Task A_bundle_over_1_MB_is_refused_while_streaming()
    {
        var big = new byte[RulesBundle.MaxBytes + 1];
        var (server, fetcher) = Serve([], new byte[64]);
        server.Routes[Asset + "bundle"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(big)) };
        using var store = Store();
        Assert.Equal(RulesAcceptResult.TooLarge, await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(server.Requests, r => r.RequestUri!.AbsoluteUri.EndsWith(".sig", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(63)]
    [InlineData(65)]
    public async Task A_signature_that_is_not_64_bytes_is_refused(int length)
    {
        var (_, fetcher) = Serve(Bundle(7), new byte[length]);
        using var store = Store();
        Assert.Equal(RulesAcceptResult.BadSignature, await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.Equal(1, store.Current.Version);
    }

    [Fact]
    public async Task A_forged_or_older_bundle_is_refused()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = Bundle(9);
        var (_, f1) = Serve(forged, RulesSignature.Sign(forged, other));
        using var store = Store();
        Assert.Equal(RulesAcceptResult.BadSignature, await f1.CheckAsync(store, TestContext.Current.CancellationToken));

        var older = Bundle(1);
        var (_, f2) = Serve(older, RulesSignature.Sign(older, signer));
        Assert.Equal(RulesAcceptResult.NotNewer, await f2.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.Equal(1, store.Current.Version);
    }

    [Fact]
    public async Task A_server_error_or_missing_file_changes_nothing()
    {
        var (server, fetcher) = Serve([], []);
        server.Routes[Asset + "bundle"] = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        using var store = Store();
        Assert.Null(await fetcher.CheckAsync(store, TestContext.Current.CancellationToken));
        Assert.Equal(1, store.Current.Version);
    }

    [Fact]
    public void A_write_failure_keeps_the_bundle_in_use_and_the_version_floor()
    {
        // The rules folder is a file, so nothing can be written there.
        File.WriteAllText(folder, "not a folder");
        try
        {
            using var store = Store();
            var bundle = Bundle(7);
            Assert.Equal(RulesAcceptResult.WriteFailed, store.TryAccept(bundle, RulesSignature.Sign(bundle, signer)));
            Assert.Equal(1, store.Current.Version);
        }
        finally
        {
            File.Delete(folder);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("off", false)]
    [InlineData("OFF", false)]
    [InlineData("https://evil.example/rules.json", true)]
    public void Only_off_overrides_the_built_in_address(string? setting, bool on)
    {
        var url = RulesFetcher.Configured(setting);
        Assert.Equal(on, url is not null);
        if (url is not null)
        {
            Assert.Equal(RulesFetcher.DefaultUrl, url);
        }
    }
}
