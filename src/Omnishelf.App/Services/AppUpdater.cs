using System.Runtime.InteropServices;
using Omnishelf.Platform.Windows;
using Omnishelf.Rules;
using Velopack;
using Velopack.Sources;

namespace Omnishelf.App.Services;

/// <summary>
/// Auto-update (P0). Checks GitHub Releases of the public repo over HTTPS, downloads in the background,
/// and applies when the app closes, never mid-game. Before anything is applied the downloaded package
/// passes <see cref="UpdatePackageCheck"/>: Velopack has already checked its SHA-256 against the feed
/// and refuses downgrades; we add the pinned-publisher signature check on every exe and dll.
/// Only runs in an installed copy (not from a build folder or in tests).
/// </summary>
public sealed class AppUpdater
{
    /// <summary>The release feed (tech design: GitHub Releases of the public repo).</summary>
    public const string RepoUrl = Omnishelf.Core.PublicRepo.Url;

    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private int checking;
    private readonly bool installed;
    private IUpdateFeed? stable;
    private IUpdateFeed? beta;
    private readonly Func<IUpdateFeed> createBeta = () => Create(beta: true);
    private readonly Func<string, string, bool> verify = Verify;
    private readonly ReleaseCheck releaseCheck = ReleaseCheck.Default;

    // Everything below is read and changed under gate, so the Beta switch, a download finishing and the app
    // closing can't interleave: a beta the user has opted out of is never made ready or applied.
    private readonly Lock gate = new();
    private bool betaOn;

    /// <summary>Bumped each time Beta is turned off: a beta download started before that is stale when it finishes.</summary>
    private int betaGeneration;
    private CancellationTokenSource? download;
    private bool downloadIsBeta;
    private IUpdateFeed? readyFrom;
    private VelopackAsset? ready;
    private bool readyIsBeta;
    private string? readyPackage;

    /// <summary>The ready package's SHA-256 as checked against its manifest: the bytes handed over at exit must still match.</summary>
    private string? readyHash;

    public AppUpdater()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            stable = Create(beta: false);
            installed = stable?.IsInstalled == true;
            if (!installed)
            {
                stable = null;
            }
        }
#pragma warning disable CA1031 // Updates are optional: a broken install layout must never stop the app starting.
        catch (Exception)
#pragma warning restore CA1031
        {
            stable = null;
        }

        State = installed ? UpdateState.Idle : UpdateState.NotInstalled;
    }

    /// <summary>Tests: an installed updater over fake feeds and a fake package check.</summary>
    internal AppUpdater(IUpdateFeed stable, Func<IUpdateFeed> createBeta, Func<string, string, bool> verify, ReleaseCheck? releaseCheck = null)
    {
        this.stable = stable;
        this.createBeta = createBeta;
        this.verify = verify;
        this.releaseCheck = releaseCheck ?? new ReleaseCheck([], requireManifest: false, (_, _, _) => Task.FromResult<byte[]?>(null));
        installed = true;
        State = UpdateState.Idle;
    }

    /// <summary>
    /// The update channels: stable is "win-x64" (or "win-arm64"), from GitHub releases; beta is "win-x64-beta",
    /// from prereleases built on the beta branch. With beta on, both are checked and the newer wins, so a
    /// stable release newer than the last beta still arrives.
    /// </summary>
    public static string Channel(bool beta) =>
        (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64") + (beta ? "-beta" : "");

    private static Manager Create(bool beta) =>
        new Manager(new GithubSource(RepoUrl, accessToken: null, prerelease: beta),
            new UpdateOptions { AllowVersionDowngrade = false, ExplicitChannel = Channel(beta) });

    /// <summary>
    /// Beta updates (the Settings switch). Turning it off cancels a beta download in progress, drops a beta that is
    /// downloaded and waiting (its notice too, through <see cref="UpdateCleared"/>), and lets the next check find a
    /// stable update. A beta that is already installed stays until a stable release passes it.
    /// </summary>
    public bool Beta
    {
        get
        {
            lock (gate)
            {
                return betaOn;
            }
        }

        set
        {
            CancellationTokenSource? cancel = null;
            string? dropped = null;
            lock (gate)
            {
                if (betaOn == value)
                {
                    return;
                }

                betaOn = value;
                if (!value)
                {
                    betaGeneration++;
                    if (downloadIsBeta)
                    {
                        cancel = download;
                    }

                    if (ready is not null && readyIsBeta)
                    {
                        dropped = readyPackage ?? "";
                        ready = null;
                        readyFrom = null;
                        readyIsBeta = false;
                        readyPackage = null;
                        readyHash = null;
                    }
                }
            }

            try
            {
                cancel?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // That download has already finished; the generation check catches it.
            }

            if (dropped is not null)
            {
                if (dropped.Length > 0)
                {
                    TryDelete(dropped);
                }

                FoundVersion = null;
                UpdateCleared?.Invoke(this, EventArgs.Empty);
                SetState(UpdateState.Idle);
            }
        }
    }

    public UpdateState State { get; private set; }

    /// <summary>When the last check finished, whatever its result.</summary>
    public DateTimeOffset? LastChecked { get; private set; }

    /// <summary>The version being downloaded, or downloaded and ready.</summary>
    public string? FoundVersion { get; private set; }

    /// <summary>A verified update is downloaded and will be applied when the app closes.</summary>
    public bool IsUpdateReady
    {
        get
        {
            lock (gate)
            {
                return ready is not null;
            }
        }
    }

    public string? ReadyVersion
    {
        get
        {
            lock (gate)
            {
                return ready?.Version.ToString();
            }
        }
    }

    /// <summary>Raised (on a background thread) when an update is downloaded and verified.</summary>
    public event EventHandler? UpdateReady;

    /// <summary>Raised when a ready update is dropped (Beta turned off): its "installs when you quit" notice must go.</summary>
    public event EventHandler? UpdateCleared;

    /// <summary>Raised (on a background thread) whenever <see cref="State"/> changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Checks now and then every few hours until <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (!installed)
        {
            return;
        }

        try
        {
            await Task.Delay(FirstCheckDelay, ct).ConfigureAwait(false);
            // Keeps going while an update waits (CheckNowAsync skips then), so checks resume if Beta drops it.
            while (!ct.IsCancellationRequested)
            {
                await WhileGameRunsAsync(ct).ConfigureAwait(false);
                await CheckNowAsync(ct).ConfigureAwait(false);
                await Task.Delay(CheckInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // App closing.
        }
    }

    private TaskCompletionSource idle = NewIdle(done: true);

    private static TaskCompletionSource NewIdle(bool done)
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (done)
        {
            t.SetResult();
        }

        return t;
    }

    /// <summary>True while a game Omnishelf started runs: the timed check waits for it to end (the button still works).</summary>
    public bool Paused
    {
        get => !Volatile.Read(ref idle).Task.IsCompleted;
        set
        {
            if (value == Paused)
            {
                return;
            }

            if (value)
            {
                Volatile.Write(ref idle, NewIdle(done: false));
            }
            else
            {
                Volatile.Read(ref idle).TrySetResult();
            }
        }
    }

    /// <summary>Longest a timed check waits for a game: if the tracker ever sticks on "running", security updates still arrive.</summary>
    internal static readonly TimeSpan MaxGameWait = TimeSpan.FromHours(12);

    private async Task WhileGameRunsAsync(CancellationToken ct)
    {
        try
        {
            await Volatile.Read(ref idle).Task.WaitAsync(MaxGameWait, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Checked anyway.
        }
    }

    /// <summary>One check (the button, or the timer); a second call while one runs returns at once.</summary>
    public async Task CheckNowAsync(CancellationToken ct)
    {
        if (!installed || IsUpdateReady)
        {
            return;
        }

        if (Interlocked.Exchange(ref checking, 1) == 1)
        {
            return;
        }

        try
        {
            SetState(UpdateState.Checking);
            SetState(await CheckOnceAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // No network, a private repo, a GitHub outage or a bad feed: keep the current version and try later.
        catch (Exception)
#pragma warning restore CA1031
        {
            SetState(UpdateState.Failed);
        }
        finally
        {
            LastChecked = DateTimeOffset.Now;
            StateChanged?.Invoke(this, EventArgs.Empty);
            Volatile.Write(ref checking, 0);
        }
    }

    /// <summary>Tests only: shows a state on the Settings page without an installed copy or a network check.</summary>
    internal void ShowForTest(UpdateState state, string? found, DateTimeOffset? checkedAt)
    {
        FoundVersion = found;
        LastChecked = checkedAt;
        SetState(state);
    }

    private void SetState(UpdateState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<UpdateState> CheckOnceAsync(CancellationToken ct)
    {
        // A second pass only when Beta was turned off part way: then the stable update (if any) is fetched instead.
        for (var pass = 0; pass < 2; pass++)
        {
            bool wantBeta;
            int generation;
            lock (gate)
            {
                wantBeta = betaOn;
                generation = betaGeneration;
            }

            var candidates = new List<(IUpdateFeed From, UpdateInfo Info, bool IsBeta)>();
            if (await stable!.CheckAsync().ConfigureAwait(false) is { IsDowngrade: false } s)
            {
                candidates.Add((stable, s, false));
            }

            if (wantBeta)
            {
                beta ??= createBeta();
                if (await beta.CheckAsync().ConfigureAwait(false) is { IsDowngrade: false } b)
                {
                    candidates.Add((beta, b, true));
                }
            }

            if (candidates.Count == 0)
            {
                return UpdateState.UpToDate;
            }

            var (from, info, isBeta) = candidates.MaxBy(c => c.Info.TargetFullRelease.Version);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (gate)
            {
                if (isBeta && (!betaOn || betaGeneration != generation))
                {
                    continue;
                }

                download = cancel;
                downloadIsBeta = isBeta;
            }

            FoundVersion = info.TargetFullRelease.Version.ToString();
            SetState(UpdateState.Downloading);
            try
            {
                await from.DownloadAsync(info, cancel.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Beta turned off mid-download.
                continue;
            }
            finally
            {
                lock (gate)
                {
                    if (download == cancel)
                    {
                        download = null;
                        downloadIsBeta = false;
                    }
                }
            }

            var package = Path.Combine(from.PackagesDir ?? throw new InvalidOperationException("No packages folder"), info.TargetFullRelease.FileName);
            // The signed release manifest first (the whole package, every field), then the per-file package check.
            var hash = await releaseCheck.CheckAsync(info.TargetFullRelease, Channel(isBeta), isBeta, package, ct).ConfigureAwait(false);
            if (hash is null || !verify(package, info.TargetFullRelease.Version.ToString()))
            {
                // Refused: delete it so it is never applied, and try again at the next check.
                TryDelete(package);
                return UpdateState.Failed;
            }

            bool stale;
            lock (gate)
            {
                // Beta turned off while it downloaded or was being checked: drop it rather than make it ready.
                stale = isBeta && (!betaOn || betaGeneration != generation);
                if (!stale)
                {
                    ready = info.TargetFullRelease;
                    readyFrom = from;
                    readyIsBeta = isBeta;
                    readyPackage = package;
                    readyHash = hash;
                }
            }

            if (stale)
            {
                TryDelete(package);
                continue;
            }

            UpdateReady?.Invoke(this, EventArgs.Empty);
            return UpdateState.Ready;
        }

        FoundVersion = null;
        return UpdateState.Idle;
    }

    private static bool Verify(string package, string version)
    {
        var staging = Path.Combine(Path.GetTempPath(), "Omnishelf-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            return File.Exists(package) && UpdatePackageCheck.Check(package, staging, SignerOf, version).Count == 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Temp folder; Windows cleans it eventually.
            }
        }
    }

    private static SignerFacts? SignerOf(string file)
    {
        using var cert = Authenticode.ValidSigner(file);
        return cert is null ? null : SignerFacts.From(cert);
    }

    /// <summary>Called as the app closes: hands a verified update to Velopack, which applies it after exit (no restart).</summary>
    public void ApplyOnExit()
    {
        IUpdateFeed from;
        VelopackAsset asset;
        string? package;
        string? hash;
        lock (gate)
        {
            // Checked again here: a beta is never handed over once Beta is off, whatever raced before.
            if (readyFrom is null || ready is null || (readyIsBeta && !betaOn))
            {
                return;
            }

            from = readyFrom;
            asset = ready;
            package = readyPackage;
            hash = readyHash;
        }

        // The bytes handed to the installer must still be the ones checked: a package replaced since is never applied.
        try
        {
            if (package is null || hash is null || ReleaseManifest.HashOf(package) != hash)
            {
                if (package is not null)
                {
                    TryDelete(package);
                }

                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        try
        {
            from.ApplyAfterExit(asset);
        }
#pragma warning disable CA1031 // The update is retried next time; closing must not fail.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>A Velopack channel, and where it keeps downloaded packages, so the package can be checked before it is applied.</summary>
    private sealed class Manager(GithubSource source, UpdateOptions options) : UpdateManager(source, options), IUpdateFeed
    {
        public string? PackagesDir => Locator.PackagesDir;

        public Task<UpdateInfo?> CheckAsync() => CheckForUpdatesAsync();

        public Task DownloadAsync(UpdateInfo info, CancellationToken ct) => DownloadUpdatesAsync(info, null, ct);

        public void ApplyAfterExit(VelopackAsset asset) => WaitExitThenApplyUpdates(asset, silent: true, restart: false);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>One update channel (stable or beta): Velopack's UpdateManager in the app, a fake in tests.</summary>
internal interface IUpdateFeed
{
    bool IsInstalled { get; }

    string? PackagesDir { get; }

    Task<UpdateInfo?> CheckAsync();

    Task DownloadAsync(UpdateInfo info, CancellationToken ct);

    void ApplyAfterExit(VelopackAsset asset);
}

/// <summary>Where the update check is, for the Settings page.</summary>
public enum UpdateState
{
    /// <summary>Not an installed copy (a build folder or tests): updates are off.</summary>
    NotInstalled,
    Idle,
    Checking,
    UpToDate,
    Downloading,
    Ready,
    Failed,
}
