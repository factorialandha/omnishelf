using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Epic;

/// <summary>
/// Epic Games Launcher: one JSON <c>.item</c> manifest per install under ProgramData, with
/// <c>LauncherInstalled.dat</c> as a second source of catalog IDs. Never opens <c>Saved\</c>.
/// </summary>
public sealed class EpicSource : SourceBase, IOwnedGamesSource
{
    public override SourceId Id => SourceId.Epic;

    public override string DisplayName => "Epic Games";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"*:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item",
            @"*:\ProgramData\Epic\UnrealEngineLauncher\LauncherInstalled.dat",
            CatalogCacheGlob, // Existence only, so a launcher with nothing installed still counts.
        ],
        directories:
        [
            @"*:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests",
        ]);

    private const string CatalogCacheGlob = @"*:\ProgramData\Epic\EpicGamesLauncher\Data\Catalog\catcache.bin";

    /// <summary>Owned games: the launcher's catalog cache of the account's library (base64 JSON).</summary>
    public ReadPolicy OwnedReadPolicy { get; } = ReadPolicy.Create(files: [CatalogCacheGlob]);

    public IEnumerable<DetectedGame> DetectOwned(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        if (CatalogCache(host) is not { } cache || !host.FileExists(cache))
        {
            return [];
        }

        var games = new List<DetectedGame>();
        var scan = JsonFormats.ScanEpicCatalogCache(host.ReadAllBytes(cache, JsonFormats.MaxCatalogCacheBytes));
        var badIds = 0;
        var badParts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in scan.Games)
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

            games.Add(new DetectedGame(Id, g.AppName, g.Title, null,
                new Dictionary<string, string> { ["namespace"] = g.Namespace, ["itemId"] = g.ItemId })
            {
                IsInstalled = false,
            });
        }

        OwnedNote = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{scan.Describe()}; {badIds} failed the ID check")
            + (badParts.Count == 0 ? "" : " (" + string.Join(", ", badParts.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.Key} {p.Value}"))) + ")");
        return games;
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
        if (manifests is null)
        {
            return SourceProbe.NotInstalled;
        }

        return host.DirectoryExists(manifests) || host.FileExists(installedDat!) || (CatalogCache(host) is { } cc && host.FileExists(cc))
            ? new SourceProbe(true, manifests)
            : SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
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
        probe.InstallRoot is null ? [] : [new WatchTarget.Folder(probe.InstallRoot, "*.item")];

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
