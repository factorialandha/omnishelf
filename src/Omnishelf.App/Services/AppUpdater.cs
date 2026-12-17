using System.Runtime.InteropServices;
using Omnishelf.Platform.Windows;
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
    private Manager? stable;
    private Manager? beta;
    private Manager? readyFrom;
    private VelopackAsset? ready;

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

    /// <summary>
    /// The update channels: stable is "win-x64" (or "win-arm64"), from GitHub releases; beta is "win-x64-beta",
    /// from prereleases built on the beta branch. With beta on, both are checked and the newer wins, so a
    /// stable release newer than the last beta still arrives. Linux copies read "linux-x64" (none are published
    /// yet), never a Windows channel.
    /// </summary>
    public static string Channel(bool beta) =>
        (HostPlatform.IsLinux ? "linux" : "win") + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-arm64" : "-x64") + (beta ? "-beta" : "");

    private static Manager Create(bool beta) =>
        new(new GithubSource(RepoUrl, accessToken: null, prerelease: beta),
            new UpdateOptions { AllowVersionDowngrade = false, ExplicitChannel = Channel(beta) });

    /// <summary>Beta updates (the Settings switch). Turning it off keeps the beta installed until stable passes it.</summary>
    public bool Beta { get; set; }

    public UpdateState State { get; private set; }

    /// <summary>When the last check finished, whatever its result.</summary>
    public DateTimeOffset? LastChecked { get; private set; }

    /// <summary>The version being downloaded, or downloaded and ready.</summary>
    public string? FoundVersion { get; private set; }

    /// <summary>A verified update is downloaded and will be applied when the app closes.</summary>
    public bool IsUpdateReady => ready is not null;

    public string? ReadyVersion => ready?.Version.ToString();

    /// <summary>Raised (on a background thread) when an update is downloaded and verified.</summary>
    public event EventHandler? UpdateReady;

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
            while (!ct.IsCancellationRequested && ready is null)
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
        if (!installed || ready is not null)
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
        var candidates = new List<(Manager From, UpdateInfo Info)>();
        if (await stable!.CheckForUpdatesAsync().ConfigureAwait(false) is { IsDowngrade: false } s)
        {
            candidates.Add((stable, s));
        }

        if (Beta)
        {
            beta ??= Create(beta: true);
            if (await beta.CheckForUpdatesAsync().ConfigureAwait(false) is { IsDowngrade: false } b)
            {
                candidates.Add((beta, b));
            }
        }

        if (candidates.Count == 0)
        {
            return UpdateState.UpToDate;
        }

        var (from, info) = candidates.MaxBy(c => c.Info.TargetFullRelease.Version);
        FoundVersion = info.TargetFullRelease.Version.ToString();
        SetState(UpdateState.Downloading);
        await from.DownloadUpdatesAsync(info, null, ct).ConfigureAwait(false);
        var package = Path.Combine(from.PackagesDir ?? throw new InvalidOperationException("No packages folder"), info.TargetFullRelease.FileName);
        if (!Verify(package))
        {
            // Refused: delete it so it is never applied, and try again at the next check.
            TryDelete(package);
            return UpdateState.Failed;
        }

        ready = info.TargetFullRelease;
        readyFrom = from;
        UpdateReady?.Invoke(this, EventArgs.Empty);
        return UpdateState.Ready;
    }

    private static bool Verify(string package)
    {
        var staging = Path.Combine(Path.GetTempPath(), "Omnishelf-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            return File.Exists(package) && UpdatePackageCheck.Check(package, staging, SignerOf).Count == 0;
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
        if (readyFrom is null || ready is null)
        {
            return;
        }

        try
        {
            readyFrom.WaitExitThenApplyUpdates(ready, silent: true, restart: false);
        }
#pragma warning disable CA1031 // The update is retried next time; closing must not fail.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Exposes where Velopack keeps downloaded packages, so the package can be checked before it is applied.</summary>
    private sealed class Manager(GithubSource source, UpdateOptions options) : UpdateManager(source, options)
    {
        public string? PackagesDir => Locator.PackagesDir;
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
