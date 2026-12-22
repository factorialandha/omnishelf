using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Detection;

public enum SourceStatus
{
    NotInstalled,
    Ok,
    Failed,
    TimedOut,
}

/// <summary>What one source returned. A failing source never stops the others loading.</summary>
public sealed record SourceResult(
    ISource Source,
    SourceStatus Status,
    SourceProbe Probe,
    IReadOnlyList<DetectedGame> Games,
    string? Error,
    TimeSpan Elapsed,
    IReadOnlyCollection<string> AccessLog)
{
    /// <summary>Reads the guard refused. Any entry here is a source bug, even if detection succeeded.</summary>
    public IReadOnlyCollection<string> DeniedLog { get; init; } = [];

    /// <summary>Games the source returned that failed the ID check, and were dropped.</summary>
    public int Rejected { get; init; }

    /// <summary>Why the owned-games read failed, when it ran and failed. Installed games are unaffected.</summary>
    public string? OwnedError { get; init; }

    /// <summary>The source's counts from the owned-games read (see <see cref="IOwnedGamesSource.OwnedNote"/>).</summary>
    public string? OwnedNote { get; init; }

    /// <summary>The games that aren't installed couldn't be read this time (see <see cref="Accounts.OwnedListKeeper"/>).</summary>
    public Accounts.OwnedLoss OwnedLoss { get; init; }

    /// <summary>After a loss: when the saved list shown instead was read. Null when there is none.</summary>
    public DateTimeOffset? OwnedListFrom { get; init; }
}

/// <summary>
/// Runs each source on its own task with a timeout, inside its own <see cref="GuardedHost"/>,
/// and catches everything (tech design, "Isolation").
/// </summary>
/// <param name="includeOwned">
/// Also list games the account owns but hasn't installed, for sources that can (the user's
/// "Show games I own but haven't installed" setting). Off by default: those files aren't read at all.
/// </param>
public sealed class DetectionRunner(IRawHost machine, TimeSpan? timeout = null, bool includeOwned = false)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>A source may return at most this many games; more is treated as hostile input.</summary>
    public const int MaxGamesPerSource = 20_000;

    private readonly TimeSpan timeout = timeout ?? DefaultTimeout;

    public async Task<IReadOnlyList<SourceResult>> RunAllAsync(IEnumerable<ISource> sources, CancellationToken ct = default)
    {
        var tasks = sources.Select(s => RunAsync(s, ct)).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task<SourceResult> RunAsync(ISource source, CancellationToken ct = default)
    {
        var host = new GuardedHost(machine, source.ReadPolicy);
        var started = System.Diagnostics.Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        var work = Task.Run(() => DetectCoreAsync(source, host, cts.Token), cts.Token);
        try
        {
            var finished = await Task.WhenAny(work, Task.Delay(timeout, ct)).ConfigureAwait(false);
            if (finished != work)
            {
                await cts.CancelAsync().ConfigureAwait(false);
                ObserveLater(work);
                return new SourceResult(source, SourceStatus.TimedOut, SourceProbe.NotInstalled, [], $"Timed out after {timeout.TotalSeconds:0} s", started.Elapsed, host.AccessLog) { DeniedLog = host.DeniedLog };
            }

            var (probe, games, rejected, ownedError, ownedDenied, ownedNote) = await work.ConfigureAwait(false);
            var status = probe.Installed ? SourceStatus.Ok : SourceStatus.NotInstalled;
            return new SourceResult(source, status, probe, games, null, started.Elapsed, host.AccessLog)
            {
                Rejected = rejected,
                DeniedLog = [.. host.DeniedLog, .. ownedDenied],
                OwnedError = ownedError,
                OwnedNote = ownedNote,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SourceResult(source, SourceStatus.TimedOut, SourceProbe.NotInstalled, [], $"Timed out after {timeout.TotalSeconds:0} s", started.Elapsed, host.AccessLog) { DeniedLog = host.DeniedLog };
        }
#pragma warning disable CA1031 // Isolation: one broken source must not take down the library.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return new SourceResult(source, SourceStatus.Failed, SourceProbe.NotInstalled, [], $"{ex.GetType().Name}: {ex.Message}", started.Elapsed, host.AccessLog) { DeniedLog = host.DeniedLog };
        }
    }

    private async Task<(SourceProbe, IReadOnlyList<DetectedGame>, int, string?, IReadOnlyCollection<string>, string?)> DetectCoreAsync(ISource source, GuardedHost host, CancellationToken ct)
    {
        var probe = source.Probe(host);
        if (!probe.Installed)
        {
            return (probe, [], 0, null, [], null);
        }

        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rejected = 0;
        await foreach (var game in source.DetectAsync(host, probe, ct).ConfigureAwait(false))
        {
            var title = TitleSanitizer.Clean(game.Title);
            if (game.Source != source.Id || !IdPatterns.IsValid(source.Id, game.ExternalId) || title is null || !seen.Add(game.ExternalId))
            {
                rejected++;
                continue;
            }

            games.Add(game with { Title = title });
            if (games.Count > MaxGamesPerSource)
            {
                throw new InvalidDataException($"More than {MaxGamesPerSource} games");
            }
        }

        string? ownedError = null;
        string? ownedNote = null;
        IReadOnlyCollection<string> ownedDenied = [];
        if (includeOwned && source is IOwnedGamesSource owned)
        {
            // Its own guard: the owned files are readable only here, and only with the setting on.
            var ownedHost = new GuardedHost(machine, owned.OwnedReadPolicy);
            var installedAt = games.Select((g, i) => (g.ExternalId, i)).ToDictionary(x => x.ExternalId, x => x.i, StringComparer.Ordinal);
            try
            {
                foreach (var game in owned.DetectOwned(ownedHost, probe, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    var title = TitleSanitizer.Clean(game.Title);
                    if (game.Source != source.Id || !IdPatterns.IsValid(source.Id, game.ExternalId) || title is null)
                    {
                        rejected++;
                        continue;
                    }

                    // Installed wins; an owned game is listed once and never as launchable. The owned read
                    // may carry the launcher's playtime (GOG keeps it only in its database): the installed
                    // copy takes what it doesn't already have.
                    if (!seen.Add(game.ExternalId))
                    {
                        if (installedAt.TryGetValue(game.ExternalId, out var i) && (game.PlaytimeMinutes is not null || game.LastPlayed is not null))
                        {
                            games[i] = games[i] with
                            {
                                PlaytimeMinutes = games[i].PlaytimeMinutes ?? game.PlaytimeMinutes,
                                LastPlayed = games[i].LastPlayed ?? game.LastPlayed,
                            };
                        }
                    }
                    else
                    {
                        games.Add(game with { Title = title, InstallPath = null, IsInstalled = false, SizeBytes = null });
                        if (games.Count > MaxGamesPerSource)
                        {
                            throw new InvalidDataException($"More than {MaxGamesPerSource} games");
                        }
                    }
                }
            }
#pragma warning disable CA1031 // Isolation: a broken owned list must not hide the installed games.
            catch (Exception ex) when (ex is not OperationCanceledException and not InvalidDataException)
#pragma warning restore CA1031
            {
                // Type only, unless the source vouches for its message: a message could carry a path
                // with the Steam account folder in it.
                ownedError = owned.DescribeOwnedFailure(ex) is { Length: > 0 and <= 200 } detail
                    ? $"{ex.GetType().Name}: {detail}"
                    : ex.GetType().Name;
            }

            ownedDenied = ownedHost.DeniedLog;
            ownedNote = owned.OwnedNote;
        }

        games.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return (probe, games, rejected, ownedError, ownedDenied, ownedNote);
    }

    private static void ObserveLater(Task task) =>
        task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
}
