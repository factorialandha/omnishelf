using Omnishelf.App.Services;
using Velopack;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>M4: turning Beta updates off never lets a beta be made ready or installed, and stable updates keep working.</summary>
public sealed class BetaOptOutTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "omnishelf-beta-" + Guid.NewGuid().ToString("N"));

    public BetaOptOutTests() => Directory.CreateDirectory(dir);

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private sealed class FakeFeed(string packages) : IUpdateFeed
    {
        public bool IsInstalled => true;

        public string? PackagesDir => packages;

        public UpdateInfo? Next { get; set; }

        /// <summary>Runs inside the download, before the package is written.</summary>
        public Func<CancellationToken, Task>? During { get; set; }

        public List<string> Applied { get; } = [];

        public int Downloads { get; private set; }

        public Task<UpdateInfo?> CheckAsync() => Task.FromResult(Next);

        public async Task DownloadAsync(UpdateInfo info, CancellationToken ct)
        {
            Downloads++;
            if (During is { } during)
            {
                await during(ct);
            }

            ct.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(Path.Combine(packages, info.TargetFullRelease.FileName), "package", ct);
        }

        public void ApplyAfterExit(VelopackAsset asset) => Applied.Add(asset.Version.ToString());
    }

    private static UpdateInfo Update(string version, bool downgrade = false) =>
        new(new VelopackAsset { PackageId = "OmnishelfApp", Version = SemanticVersion.Parse(version), Type = VelopackAssetType.Full, FileName = $"OmnishelfApp-{version}-full.nupkg" },
            downgrade, null!, []);

    private (AppUpdater Updater, FakeFeed Stable, FakeFeed Beta) Make(Func<string, string, bool>? verify = null)
    {
        var stable = new FakeFeed(dir);
        var beta = new FakeFeed(dir);
        return (new AppUpdater(stable, () => beta, verify ?? ((_, _) => true)), stable, beta);
    }

    private string PackageOf(string version) => Path.Combine(dir, $"OmnishelfApp-{version}-full.nupkg");

    [Fact]
    public async Task Turning_beta_off_mid_download_cancels_it_and_takes_the_stable_update_instead()
    {
        var (updater, stable, beta) = Make();
        stable.Next = Update("1.0.1");
        beta.Next = Update("1.0.2-beta");
        updater.Beta = true;
        beta.During = async ct =>
        {
            updater.Beta = false;
            await Task.Delay(Timeout.Infinite, ct);
        };

        await updater.CheckNowAsync(CancellationToken.None);

        Assert.Equal("1.0.1", updater.ReadyVersion);
        Assert.False(File.Exists(PackageOf("1.0.2-beta")));
        updater.ApplyOnExit();
        Assert.Empty(beta.Applied);
        Assert.Equal(["1.0.1"], stable.Applied);
    }

    [Fact]
    public async Task Turning_beta_off_mid_download_with_no_stable_update_leaves_nothing_ready()
    {
        var (updater, _, beta) = Make();
        beta.Next = Update("1.0.2-beta");
        updater.Beta = true;
        beta.During = async ct =>
        {
            updater.Beta = false;
            await Task.Delay(Timeout.Infinite, ct);
        };

        await updater.CheckNowAsync(CancellationToken.None);

        Assert.False(updater.IsUpdateReady);
        Assert.NotEqual(UpdateState.Ready, updater.State);
        updater.ApplyOnExit();
        Assert.Empty(beta.Applied);
    }

    [Fact]
    public async Task Turning_beta_off_after_verification_drops_the_beta_and_its_notice()
    {
        var (updater, stable, beta) = Make();
        beta.Next = Update("1.0.2-beta");
        updater.Beta = true;
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.2-beta", updater.ReadyVersion);
        Assert.True(File.Exists(PackageOf("1.0.2-beta")));

        var cleared = 0;
        updater.UpdateCleared += (_, _) => cleared++;
        updater.Beta = false;

        Assert.Equal(1, cleared);
        Assert.False(updater.IsUpdateReady);
        Assert.False(File.Exists(PackageOf("1.0.2-beta")));
        updater.ApplyOnExit();
        Assert.Empty(beta.Applied);

        // Checks resume, and the next one finds a stable release.
        stable.Next = Update("1.0.1");
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.1", updater.ReadyVersion);
        updater.ApplyOnExit();
        Assert.Equal(["1.0.1"], stable.Applied);
    }

    [Fact]
    public async Task A_beta_that_finishes_verifying_after_opt_out_is_never_made_ready()
    {
        AppUpdater? updater = null;
        var (u, _, beta) = Make((_, _) =>
        {
            // The switch flips while the package is being checked.
            updater!.Beta = false;
            return true;
        });
        updater = u;
        beta.Next = Update("1.0.2-beta");
        updater.Beta = true;
        var readyRaised = false;
        updater.UpdateReady += (_, _) => readyRaised = true;

        await updater.CheckNowAsync(CancellationToken.None);

        Assert.False(readyRaised);
        Assert.False(updater.IsUpdateReady);
        Assert.False(File.Exists(PackageOf("1.0.2-beta")));
        updater.ApplyOnExit();
        Assert.Empty(beta.Applied);
    }

    [Fact]
    public async Task A_ready_stable_update_survives_turning_beta_off()
    {
        var (updater, stable, beta) = Make();
        stable.Next = Update("1.0.3");
        beta.Next = Update("1.0.2-beta");
        updater.Beta = true;
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.3", updater.ReadyVersion);

        var cleared = 0;
        updater.UpdateCleared += (_, _) => cleared++;
        updater.Beta = false;

        Assert.Equal(0, cleared);
        Assert.Equal("1.0.3", updater.ReadyVersion);
        updater.ApplyOnExit();
        Assert.Equal(["1.0.3"], stable.Applied);
        Assert.Empty(beta.Applied);
    }

    [Fact]
    public async Task Turning_beta_back_on_does_not_bring_a_dropped_beta_back()
    {
        var (updater, _, beta) = Make();
        beta.Next = Update("1.0.2-beta");
        updater.Beta = true;
        await updater.CheckNowAsync(CancellationToken.None);
        updater.Beta = false;
        updater.Beta = true;

        Assert.False(updater.IsUpdateReady);
        updater.ApplyOnExit();
        Assert.Empty(beta.Applied);
    }

    [Fact]
    public async Task An_installed_beta_stays_until_stable_passes_it()
    {
        var (updater, stable, beta) = Make();
        // Installed: 1.0.2-beta. Stable 1.0.1 is older, so Velopack reports a downgrade and it is skipped.
        stable.Next = Update("1.0.1", downgrade: true);
        updater.Beta = false;
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal(UpdateState.UpToDate, updater.State);
        Assert.Equal(0, stable.Downloads);

        stable.Next = Update("1.0.3");
        await updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal("1.0.3", updater.ReadyVersion);
        Assert.Equal(0, beta.Downloads);
    }
}
