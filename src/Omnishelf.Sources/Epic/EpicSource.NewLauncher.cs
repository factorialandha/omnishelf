using System.Globalization;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Epic;

/// <summary>
/// Epic's rebuilt launcher (a preview since October 2026): everything is in one folder under local app data.
/// Installed games are in <c>installations.jsonl</c>, names and categories in <c>catalog-cache.json</c>, and
/// each account's library in <c>library-cache.json</c>. Launch and install links are the old launcher's.
/// </summary>
public sealed partial class EpicSource
{
    private const string InstallLogName = "installations.jsonl";
    private const string NewRootGlob = @"**\AppData\Local\com.epicgames.eglv2";
    private const string InstallLogGlob = NewRootGlob + @"\" + InstallLogName;
    private const string PreviousInstallLogGlob = InstallLogGlob + ".prev";
    private const string NewCatalogGlob = NewRootGlob + @"\cache\prod\catalog-cache.json";
    private const string KeptManifestGlob = NewRootGlob + @"\import-scan\v1-items\*.item";
    private const string AccountsGlob = NewRootGlob + @"\cache\prod\account";
    private const string LibraryGlob = AccountsGlob + @"\*\library-cache.json";

    /// <summary>Epic's own namespace for Unreal Engine builds.</summary>
    private const string EngineNamespace = "ue";

    /// <summary>The new launcher's folder, as the last probe found it.</summary>
    private string? newLauncher;

    private static string? NewLauncher(IReadOnlyHost host) =>
        WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.LocalApplicationData)) is { } local
            ? WinPath.Combine(local, "com.epicgames.eglv2")
            : null;

    private static string NewCatalog(string root) => WinPath.Combine(root, "cache", "prod", "catalog-cache.json");

    private static bool HasNewLauncher(IReadOnlyHost host, string root) =>
        InstallLogs(root).Any(host.FileExists) || host.FileExists(NewCatalog(root));

    // The launcher keeps the copy it replaced, which stands in while the log itself is missing or half written.
    private static string[] InstallLogs(string root) =>
        [WinPath.Combine(root, InstallLogName), WinPath.Combine(root, InstallLogName + ".prev")];

    private static IReadOnlyList<EpicInstallation> ReadInstallLog(IReadOnlyHost host)
    {
        if (NewLauncher(host) is not { } root)
        {
            return [];
        }

        foreach (var file in InstallLogs(root))
        {
            if (host.FileExists(file) && TryRead(() => JsonFormats.ParseEpicInstallLog(host.ReadAllText(file, JsonFormats.MaxInstallLogBytes))) is { } log)
            {
                return log;
            }
        }

        return [];
    }

    private IEnumerable<DetectedGame> NewLauncherGames(IReadOnlyHost host, IReadOnlyList<EpicInstallation> log, CancellationToken ct)
    {
        var installed = log.Where(i => i.Installed && !i.IsPart && i.Namespace != EngineNamespace).ToList();
        if (installed.Count == 0 || NewLauncher(host) is not { } root)
        {
            yield break;
        }

        var catalogFile = NewCatalog(root);
        var wanted = installed.Select(i => i.ItemId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var catalog = host.FileExists(catalogFile)
            ? TryRead(() => JsonFormats.ParseEpicCatalogDetails(host.ReadAllBytes(catalogFile, JsonFormats.MaxNewCatalogBytes), wanted))
            : null;
        foreach (var i in installed)
        {
            ct.ThrowIfCancellationRequested();
            if (i.AppName is not { } app || i.Namespace is not { } ns || i.ItemId is not { } item || WinPath.Canonicalize(i.Directory) is not { } path
                || !IdPatterns.IsEpicPart(app) || !IdPatterns.IsEpicPart(ns) || !IdPatterns.IsEpicPart(item))
            {
                continue;
            }

            var details = catalog?.GetValueOrDefault(item);
            var kept = details?.Title is null ? KeptManifest(host, root, i.InstallationId) : null;
            if ((details is not null && !IsGame(details)) || (kept is not null && !IsGame(kept)))
            {
                continue;
            }

            yield return new DetectedGame(Id, app, (details?.Title ?? kept?.DisplayName ?? WinPath.GetFileName(path)).Trim(), path,
                new Dictionary<string, string> { ["namespace"] = ns, ["itemId"] = item })
            {
                SizeBytes = kept?.InstallSize,
            };
        }
    }

    /// <summary>The old launcher's manifest, which the new one keeps for a game it took over.</summary>
    private static EpicManifest? KeptManifest(IReadOnlyHost host, string root, string installationId)
    {
        if (!IdPatterns.IsShortEpicPart(installationId))
        {
            return null;
        }

        var file = WinPath.Combine(root, "import-scan", "v1-items", installationId + ".item");
        return host.FileExists(file) ? TryRead(() => JsonFormats.ParseEpicManifest(host.ReadAllText(file, SmallFile))) : null;
    }

    /// <summary>The old launcher's rule, plus engine builds, which its manifests mark as plugins.</summary>
    private static bool IsGame(EpicCatalogDetails d) =>
        d.Categories.Contains("addons/launchable")
        || (!d.IsAddOn && !d.Categories.Any(c => c is "plugins" or "engines"
            || c.StartsWith("plugins/", StringComparison.Ordinal) || c.StartsWith("engines/", StringComparison.Ordinal)));

    /// <summary>
    /// True for a game the new launcher uninstalled from the folder the old launcher's leftover manifest still
    /// names. The same game in another folder is the old launcher's own install.
    /// </summary>
    private static bool RemovedByNewLauncher(IReadOnlyList<EpicInstallation> log, DetectedGame game) =>
        log.Any(i => i.Deleted && i.AppName == game.ExternalId
            && string.Equals(WinPath.Canonicalize(i.Directory), game.InstallPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Every signed-in account's library, sorted into games by the catalog. Null when the new launcher has no
    /// library list. The account folder's name is an account ID: it is never kept, logged or shown.
    /// </summary>
    private static EpicCatalogScan? ScanNewLibrary(IReadOnlyHost host, List<string> notes)
    {
        if (NewLauncher(host) is not { } root)
        {
            return null;
        }

        var accounts = WinPath.Combine(root, "cache", "prod", "account");
        if (!host.DirectoryExists(accounts))
        {
            return null;
        }

        var files = host.ListDirectories(accounts).Select(a => WinPath.Combine(a, "library-cache.json")).Where(host.FileExists).ToList();
        if (files.Count == 0)
        {
            return null;
        }

        var library = files.SelectMany(f => JsonFormats.ParseEpicLibrary(host.ReadAllBytes(f, JsonFormats.MaxInstallLogBytes))).ToList();
        var scan = JsonFormats.ScanEpicLibrary(library, host.ReadAllBytes(NewCatalog(root), JsonFormats.MaxNewCatalogBytes), out var unknown);
        if (unknown > 0)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"{unknown} library entries not in the catalog"));
        }

        return scan;
    }
}
