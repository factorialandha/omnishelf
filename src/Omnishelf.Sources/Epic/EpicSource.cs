using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Epic;

/// <summary>
/// Epic Games Launcher: one JSON <c>.item</c> manifest per install under ProgramData, with
/// <c>LauncherInstalled.dat</c> as a second source of catalog IDs. Never opens <c>Saved\</c>.
/// Epic's rebuilt launcher keeps its files elsewhere and removes the old ones when it takes over, so both
/// places are read (see EpicSource.NewLauncher.cs) and a game found in both is listed once.
/// </summary>
public sealed partial class EpicSource : SourceBase, IOwnedGamesSource
{
    public override SourceId Id => SourceId.Epic;

    public override string DisplayName => "Epic Games";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"*:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item",
            @"*:\ProgramData\Epic\UnrealEngineLauncher\LauncherInstalled.dat",
            CatalogCacheGlob, // Existence only, so a launcher with nothing installed still counts.
            InstallLogGlob,
            PreviousInstallLogGlob,
            NewCatalogGlob,
            KeptManifestGlob,
        ],
        directories:
        [
            @"*:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests",
        ]);

    private const string CatalogCacheGlob = @"*:\ProgramData\Epic\EpicGamesLauncher\Data\Catalog\catcache.bin";

    /// <summary>Owned games: the launcher's catalog cache of the account's library (base64 JSON).</summary>
    public ReadPolicy OwnedReadPolicy { get; } = ReadPolicy.Create(
        files: [CatalogCacheGlob, NewCatalogGlob, LibraryGlob],
        directories: [AccountsGlob]);

    public IEnumerable<DetectedGame> DetectOwned(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var (games, failure) = ReadOwned(host, ct);
        foreach (var game in games)
        {
            yield return game;
        }

        // After the games that were read: with one launcher's list lost, the last good list fills the gap.
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    private (List<DetectedGame> Games, Exception? Failure) ReadOwned(IReadOnlyHost host, CancellationToken ct)
    {
        OwnedNote = null;
        var scans = new List<(string Name, EpicCatalogScan Scan)>();
        var notes = new List<string>();
        Exception? failure = null;

        // One launcher's unreadable list doesn't hide the other's games.
        Scan("new launcher", () => ScanNewLibrary(host, notes));
        Scan("old launcher", () => CatalogCache(host) is { } cache && host.FileExists(cache)
            ? JsonFormats.ScanEpicCatalogCache(host.ReadAllBytes(cache, JsonFormats.MaxCatalogCacheBytes))
            : null);
        if (scans.Count == 0)
        {
            return ([], failure);
        }

        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var badIds = 0;
        var badParts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in scans.SelectMany(s => s.Scan.Games))
        {
            ct.ThrowIfCancellationRequested();
            // Which part failed is counted for the report, never its value.
            var bad = new[] { (IdPatterns.IsShortEpicPart(g.AppName), "app name"), (IdPatterns.IsShortEpicPart(g.Namespace), "namespace"), (IdPatterns.IsShortEpicPart(g.ItemId), "item ID"), (g.Title.Length > 0, "title") }
                .Where(p => !p.Item1).Select(p => p.Item2).ToList();
            if (bad.Count > 0)
            {
                badIds++;
                foreach (var part in bad)
                {
                    badParts[part] = badParts.GetValueOrDefault(part) + 1;
                }

                continue;
            }

            if (seen.Add(g.AppName))
            {
                games.Add(new DetectedGame(Id, g.AppName, g.Title, null,
                    new Dictionary<string, string> { ["namespace"] = g.Namespace, ["itemId"] = g.ItemId })
                {
                    IsInstalled = false,
                });
            }
        }

        var described = string.Join("; ", scans.Select(s => s.Name == "old launcher" ? s.Scan.Describe() : $"{s.Name}: {s.Scan.Describe()}").Concat(notes));
        OwnedNote = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{described}; {badIds} failed the ID check")
            + (badParts.Count == 0 ? "" : " (" + string.Join(", ", badParts.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.Key} {p.Value}"))) + ")");
        return (games, failure);

        void Scan(string name, Func<EpicCatalogScan?> read)
        {
            try
            {
                if (read() is { } scan)
                {
                    scans.Add((name, scan));
                }
            }
            catch (Exception ex) when (ex is Omnishelf.Formats.FormatException or IOException or UnauthorizedAccessException)
            {
                failure = ex;
                notes.Add($"{name}'s list unreadable");
            }
        }
    }

    /// <inheritdoc/>
    public string? OwnedNote { get; private set; }

    /// <inheritdoc/>
    public string? DescribeOwnedFailure(Exception error) => error is Omnishelf.Formats.FormatException f ? f.Message : null;

    public LaunchPlan? PlanInstall(DetectedGame game, SourceProbe probe) => LaunchPlanValidator.InstallUri(game);

    private static string? CatalogCache(IReadOnlyHost host) =>
        WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.ProgramData)) is { } pd
            ? WinPath.Combine(pd, "Epic", "EpicGamesLauncher", "Data", "Catalog", "catcache.bin")
            : null;

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var (manifests, installedDat) = Paths(host);
        var old = manifests is not null
            && (host.DirectoryExists(manifests) || host.FileExists(installedDat!) || (CatalogCache(host) is { } cc && host.FileExists(cc)));
        newLauncher = NewLauncher(host) is { } root && HasNewLauncher(host, root) ? root : null;
        return old || newLauncher is not null
            ? new SourceProbe(true, old ? manifests : newLauncher) { IsPreview = newLauncher is not null }
            : SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        // The new launcher's record of a game wins: it is the one that took the install over.
        var log = ReadInstallLog(host);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in NewLauncherGames(host, log, ct))
        {
            if (listed.Add(game.ExternalId))
            {
                yield return game;
            }
        }

        foreach (var game in OldLauncherGames(host, ct))
        {
            if (!listed.Contains(game.ExternalId) && !RemovedByNewLauncher(log, game))
            {
                yield return game;
            }
        }
    }

    private IEnumerable<DetectedGame> OldLauncherGames(IReadOnlyHost host, CancellationToken ct)
    {
        var (manifests, installedDat) = Paths(host);
        var catalog = new Dictionary<string, EpicInstalledEntry>(StringComparer.Ordinal);
        if (installedDat is not null && host.FileExists(installedDat))
        {
            var entries = TryRead(() => JsonFormats.ParseEpicLauncherInstalled(host.ReadAllText(installedDat, 4 * SmallFile)));
            foreach (var e in entries ?? [])
            {
                if (e.AppName is not null)
                {
                    catalog[e.AppName] = e;
                }
            }
        }

        if (manifests is null || !host.DirectoryExists(manifests))
        {
            yield break;
        }

        foreach (var file in host.ListFiles(manifests, "*.item"))
        {
            ct.ThrowIfCancellationRequested();
            var m = TryRead(() => JsonFormats.ParseEpicManifest(host.ReadAllText(file, SmallFile)));
            if (m?.AppName is null || m.IsIncompleteInstall || !IsGame(m))
            {
                continue;
            }

            catalog.TryGetValue(m.AppName, out var fromDat);
            var ns = m.CatalogNamespace ?? fromDat?.NamespaceId;
            var item = m.CatalogItemId ?? fromDat?.ItemId;
            var path = WinPath.Canonicalize(m.InstallLocation ?? fromDat?.InstallLocation);
            if (ns is null || item is null || path is null || !IdPatterns.IsEpicPart(ns) || !IdPatterns.IsEpicPart(item))
            {
                continue;
            }

            yield return new DetectedGame(Id, m.AppName, (m.DisplayName ?? m.AppName).Trim(), path,
                new Dictionary<string, string> { ["namespace"] = ns, ["itemId"] = item })
            {
                SizeBytes = m.InstallSize,
            };
        }
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.Uri("com.epicgames.launcher", LaunchPlanValidator.EpicRest(game) ?? "");

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        [
            .. probe.InstallRoot is { } manifests && manifests != newLauncher ? [new WatchTarget.Folder(manifests, "*.item")] : Array.Empty<WatchTarget>(),
            .. newLauncher is { } root ? [new WatchTarget.Folder(root, InstallLogName)] : Array.Empty<WatchTarget>(),
        ];

    /// <summary>Add-ons, Unreal Engine and engine plugins are not games; DLC points at a different main app.</summary>
    internal static bool IsGame(EpicManifest m)
    {
        if (m.MainGameAppName is not null && !string.Equals(m.MainGameAppName, m.AppName, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in m.AppCategories)
        {
            if (c is "plugins" or "plugins/engine" || (c == "addons" && !m.AppCategories.Contains("addons/launchable")))
            {
                return false;
            }
        }

        return true;
    }

    private static (string? Manifests, string? InstalledDat) Paths(IReadOnlyHost host)
    {
        var programData = host.GetKnownFolder(KnownFolder.ProgramData);
        if (WinPath.Canonicalize(programData) is not { } pd)
        {
            return (null, null);
        }

        return (WinPath.Combine(pd, "Epic", "EpicGamesLauncher", "Data", "Manifests"),
                WinPath.Combine(pd, "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat"));
    }
}
