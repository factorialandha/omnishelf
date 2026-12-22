using System.Security.Cryptography;
using Omnishelf.App.Services;
using Omnishelf.Rules;
using Velopack;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>M1: an update is installed only if its signed release manifest matches it exactly, up to the moment it is handed over.</summary>
public sealed class ReleaseManifestCheckTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "omnishelf-manifest-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa releaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Dictionary<string, byte[]> published = [];

    public ReleaseManifestCheckTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        releaseKey.Dispose();
        Directory.Delete(dir, recursive: true);
    }

    private sealed class FakeFeed(string packages, string body) : IUpdateFeed
    {
        public bool IsInstalled => true;

        public string? PackagesDir => packages;

        public UpdateInfo? Next { get; set; }

        public List<string> Applied { get; } = [];

        public Task<UpdateInfo?> CheckAsync() => Task.FromResult(Next);

        public Task DownloadAsync(UpdateInfo info, CancellationToken ct) =>
            File.WriteAllTextAsync(Path.Combine(packages, info.TargetFullRelease.FileName), body, ct);

        public void ApplyAfterExit(VelopackAsset asset) => Applied.Add(asset.Version.ToString());
    }

    private static string Channel(bool beta) => AppUpdater.Channel(beta);

    private static string FileFor(string version, bool beta) => $"OmnishelfApp-{version}-{Channel(beta)}-full.nupkg";

    private static UpdateInfo Update(string version, bool beta) =>
        new(new VelopackAsset { PackageId = "OmnishelfApp", Version = SemanticVersion.Parse(version), Type = VelopackAssetType.Full, FileName = FileFor(version, beta) }, false, null!, []);

    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body)));

    /// <summary>Publishes a manifest (signed by <paramref name="key"/>) for this version, the way the release job does.</summary>
    private void Publish(string version, bool beta, string body, ECDsa? key = null, Func<ReleaseManifest, ReleaseManifest>? change = null, bool withSignature = true)
    {
        var channel = Channel(beta);
        var manifest = new ReleaseManifest("OmnishelfApp", version, channel, ReleaseManifest.ArchitectureOf(channel)!, FileFor(version, beta),
            System.Text.Encoding.UTF8.GetByteCount(body), Hash(body));
        manifest = change?.Invoke(manifest) ?? manifest;
        var bytes = manifest.ToBytes();
        var url = $"{Omnishelf.Core.PublicRepo.Url}/releases/download/v{version}{(beta ? "-beta" : "")}/{ReleaseManifest.AssetName("OmnishelfApp", version, channel)}";
        published[url] = bytes;
        if (withSignature)
        {
            published[url + ".sig"] = ReleaseManifest.Sign(bytes, key ?? releaseKey);
        }
    }

    private ReleaseCheck Check(bool require = true) =>
        new([releaseKey.ExportSubjectPublicKeyInfo()], require, (url, max, _) =>
            Task.FromResult(published.TryGetValue(url.ToString(), out var b) ? b[..Math.Min(b.Length, max + 1)] : null));

    private (AppUpdater Updater, FakeFeed Stable, FakeFeed Beta) Make(string body, bool require = true)
    {
        var stable = new FakeFeed(dir, body);
        var beta = new FakeFeed(dir, body);
        return (new AppUpdater(stable, () => beta, (_, _) => true, Check(require)), stable, beta);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_package_matching_its_signed_manifest_is_installed(bool beta)
    {
        var (updater, stable, betaFeed) = Make("the package");
        updater.Beta = beta;
        (beta ? betaFeed : stable).Next = Update("1.0.5", beta);
        Publish("1.0.5", beta, "the package");

        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.5", updater.ReadyVersion);
        updater.ApplyOnExit();
        Assert.Equal(["1.0.5"], (beta ? betaFeed : stable).Applied);
    }

    [Fact]
    public async Task A_changed_package_is_refused_even_when_the_feed_hash_was_recomputed()
    {
        // The feed (and Velopack's check against it) says the tampered bytes are fine; only the manifest knows better.
        var (updater, stable, _) = Make("tampered package");
        stable.Next = Update("1.0.5", beta: false);
        Publish("1.0.5", false, "the package");

        await updater.CheckNowAsync(CancellationToken.None);
        AssertRefused(updater, stable, "1.0.5", beta: false);
    }

    [Fact]
    public async Task A_manifest_signed_by_an_unknown_key_is_refused()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (updater, stable, _) = Make("the package");
        stable.Next = Update("1.0.5", beta: false);
        Publish("1.0.5", false, "the package", key: other);

        await updater.CheckNowAsync(CancellationToken.None);
        AssertRefused(updater, stable, "1.0.5", beta: false);
    }

    [Fact]
    public async Task A_missing_signature_or_manifest_is_refused_once_manifests_are_required()
    {
        var (updater, stable, _) = Make("the package");
        stable.Next = Update("1.0.5", beta: false);
        Publish("1.0.5", false, "the package", withSignature: false);
        await updater.CheckNowAsync(CancellationToken.None);
        AssertRefused(updater, stable, "1.0.5", beta: false);

        published.Clear();
        await updater.CheckNowAsync(CancellationToken.None);
        AssertRefused(updater, stable, "1.0.5", beta: false);
    }

    [Fact]
    public async Task Before_manifests_are_required_a_release_without_one_still_installs_but_a_bad_one_never_does()
    {
        var (updater, stable, _) = Make("the package", require: false);
        stable.Next = Update("1.0.5", beta: false);
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.5", updater.ReadyVersion);

        var (strict, stable2, _) = Make("tampered package", require: false);
        stable2.Next = Update("1.0.6", beta: false);
        Publish("1.0.6", false, "the package");
        await strict.CheckNowAsync(CancellationToken.None);
        AssertRefused(strict, stable2, "1.0.6", beta: false);
    }

    public static TheoryData<string> Mismatches => ["version", "channel", "architecture", "fileName", "size", "packageId"];

    [Theory]
    [MemberData(nameof(Mismatches))]
    public async Task A_manifest_that_disagrees_with_the_update_in_any_field_is_refused(string field)
    {
        var (updater, stable, _) = Make("the package");
        stable.Next = Update("1.0.5", beta: false);
        Publish("1.0.5", false, "the package", change: m => field switch
        {
            "version" => m with { Version = "1.0.4" },
            "channel" => m with { Channel = Channel(true) },
            "architecture" => m with { Channel = "win-arm64" == Channel(false) ? "win-x64" : "win-arm64", Architecture = "win-arm64" == Channel(false) ? "x64" : "arm64" },
            "fileName" => m with { FileName = "OmnishelfApp-1.0.5-other-full.nupkg" },
            "size" => m with { Size = m.Size + 1 },
            _ => m with { PackageId = "SomethingElse" },
        });

        await updater.CheckNowAsync(CancellationToken.None);
        AssertRefused(updater, stable, "1.0.5", beta: false);
    }

    [Fact]
    public async Task A_package_replaced_after_it_was_checked_never_reaches_the_installer()
    {
        var (updater, stable, _) = Make("the package");
        stable.Next = Update("1.0.5", beta: false);
        Publish("1.0.5", false, "the package");
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.5", updater.ReadyVersion);

        File.WriteAllText(Path.Combine(dir, FileFor("1.0.5", beta: false)), "swapped package");
        updater.ApplyOnExit();
        Assert.Empty(stable.Applied);
    }

    private void AssertRefused(AppUpdater updater, FakeFeed feed, string version, bool beta)
    {
        Assert.False(updater.IsUpdateReady);
        Assert.Equal(UpdateState.Failed, updater.State);
        Assert.False(File.Exists(Path.Combine(dir, FileFor(version, beta))));
        updater.ApplyOnExit();
        Assert.Empty(feed.Applied);
    }
}
