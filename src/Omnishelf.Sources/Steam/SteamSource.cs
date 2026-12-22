using System.Globalization;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Steam;

/// <summary>
/// Steam: <c>libraryfolders.vdf</c> lists libraries, one <c>appmanifest_&lt;appid&gt;.acf</c> per game,
/// last played from <c>localconfig.vdf</c>. Never opens <c>config.vdf</c> or <c>loginusers.vdf</c>.
/// Written for this project from the research report's description of the format.
/// </summary>
public sealed class SteamSource : SourceBase, IOwnedGamesSource
{
    /// <summary>Steam's "fully installed" state flag.</summary>
    private const int StateFullyInstalled = 4;

    /// <summary>SteamVR's app ID. It is a tool, not a game: it shows as its own entry (Start SteamVR), never in the library.</summary>
    public const string SteamVrAppId = "250820";

    /// <summary>App IDs that are tools or redistributables, not games. Extended by rules later.</summary>
    private static readonly HashSet<string> NonGames =
    [
        "228980", // Steamworks Common Redistributables
        SteamVrAppId,
    ];

    /// <summary>
    /// Steam tools by name (Phase 0 found Proton, Steam Linux Runtime and SteamVR listed as games).
    /// Names, not IDs, because each new Proton or runtime version gets a new app ID.
    /// </summary>
    internal static bool IsToolName(string name) =>
        name.StartsWith("Proton ", StringComparison.Ordinal)
        || name.Equals("Proton", StringComparison.Ordinal)
        || name.StartsWith("Steam Linux Runtime", StringComparison.Ordinal)
        || name.Equals("SteamVR", StringComparison.Ordinal)
        || name.StartsWith("Steamworks Common Redistributables", StringComparison.Ordinal);

    /// <summary>
    /// Public test, beta and playtest clients Steam lists as their own apps of type game ("New World
    /// Public Test Realm", "PlanetSide 2 - Test"). Owned-only: an installed one still shows.
    /// </summary>
    internal static bool IsTestClientName(string name)
    {
        var n = name.Trim();
        return n.Contains("Public Test", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Test Server", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Test Client", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Test Realm", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Experimental Server", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Experimental Branch", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith(" - Test", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith(" PTS", StringComparison.Ordinal)
            || n.EndsWith(" Playtest", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith(" Beta", StringComparison.OrdinalIgnoreCase);
    }

    public override SourceId Id => SourceId.Steam;

    public override string DisplayName => "Steam";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"**\steam.exe",
            @"**\steamapps\libraryfolders.vdf",
            @"**\steamapps\appmanifest_*.acf",
            @"**\userdata\*\config\localconfig.vdf",
            // Only for the installed games' VR flags (common/openvrsupport, onlyvrsupport); bounded reader.
            @"**\appcache\appinfo.vdf",
            @"**\appcache\appinfo\appinfo_*.vdf",
        ],
        directories:
        [
            @"**\steamapps",
            @"**\userdata",
        ],
        registry:
        [
            RegistryPrefix.Hkcu(@"Software\Valve\Steam"),
            RegistryPrefix.Hklm(@"SOFTWARE\Valve\Steam"),
        ]);

    /// <summary>
    /// Owned games: every app in the packages (licences) Steam keeps in <c>packageinfo.vdf</c>, plus
    /// the apps this PC's Steam accounts have run (<c>localconfig.vdf</c>, for playtime and for anything
    /// the package cache misses), named and typed from Steam's app info cache. Only apps the cache calls
    /// a game are kept, so DLC, tools and soundtracks drop out. Package 0 is Steam's own and is skipped.
    /// The account folder name is used to find the file and never kept.
    /// </summary>
    public ReadPolicy OwnedReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"**\userdata\*\config\localconfig.vdf",
            @"**\appcache\appinfo.vdf",
            @"**\appcache\appinfo\appinfo_*.vdf",
            @"**\appcache\packageinfo.vdf",
        ],
        directories:
        [
            @"**\userdata",
        ]);

    /// <summary>Counts from the last owned read, for the report. Never titles or IDs.</summary>
    public string? OwnedNote { get; private set; }

    public IEnumerable<DetectedGame> DetectOwned(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        OwnedNote = null;
        if (probe.InstallRoot is not { } root)
        {
            return [];
        }

        var played = ReadLastPlayed(host, root, includeNeverPlayed: true);
        var wanted = played.Keys.Select(k => uint.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0u).Where(id => id != 0).ToHashSet();
        var fromPlayed = wanted.Count;

        ct.ThrowIfCancellationRequested();
        var (packages, packageApps, packageNote) = ReadPackageApps(host, root);
        wanted.UnionWith(packageApps);

        var files = AppInfoFiles(host, root, wanted);
        if (wanted.Count == 0 || files.Count == 0)
        {
            OwnedNote = packageNote;
            return [];
        }

        var (info, unreadable) = ReadAppInfo(host, files, wanted, ct);
        var games = new List<DetectedGame>();
        int notGames = 0;
        foreach (var (id, entry) in info)
        {
            var appId = id.ToString(CultureInfo.InvariantCulture);
            if (entry.Name is not { Length: > 0 } name || !string.Equals(entry.Type, "game", StringComparison.OrdinalIgnoreCase)
                || NonGames.Contains(appId) || IsToolName(name) || IsTestClientName(name))
            {
                notGames++;
                continue;
            }

            // TryGetValue: a localconfig key like "0730" parses to 730 but isn't the dictionary's key.
            var (lp, minutes) = played.TryGetValue(appId, out var p) ? p : default;
            games.Add(new DetectedGame(Id, appId, name.Trim(), null, VrExtras(entry.Vr)) { LastPlayed = lp, PlaytimeMinutes = minutes, IsInstalled = false });
        }

        OwnedNote = string.Create(
            CultureInfo.InvariantCulture,
            $"{packageNote ?? $"{packages} packages listing {packageApps.Count} apps"}; {fromPlayed} apps played here; {games.Count} games, {notGames} DLC/tools/test clients/other skipped, {wanted.Count - info.Count} not in the app info cache{(unreadable > 0 ? $"; {unreadable} app info files unreadable" : "")}");
        return games;
    }

    /// <summary>
    /// The app info cache files that can name <paramref name="wanted"/>, with their sizes. Steam split
    /// <c>appinfo.vdf</c> into 256 files in the <c>appinfo</c> folder in December 2026, and can leave the old
    /// file behind, empty. An old file with something in it comes last, for a Steam that went back to it.
    /// </summary>
    private static List<(string Path, long Size, bool IsShard)> AppInfoFiles(IReadOnlyHost host, string root, HashSet<uint> wanted)
    {
        var files = new List<(string Path, long Size, bool IsShard)>();
        foreach (var shard in wanted.Select(SteamAppInfo.ShardOf).Distinct().Order())
        {
            Add(WinPath.Combine(root, "appcache", "appinfo", string.Create(CultureInfo.InvariantCulture, $"appinfo_{shard:x2}.vdf")), isShard: true);
        }

        Add(WinPath.Combine(root, "appcache", "appinfo.vdf"), isShard: false);
        return files;

        void Add(string path, bool isShard)
        {
            if (host.FileExists(path) && host.GetFileSize(path) is { } size and > 0)
            {
                files.Add((path, size, isShard));
            }
        }
    }

    /// <summary>
    /// What the cache says about <paramref name="wanted"/>. An unreadable file costs only the apps in it
    /// (Steam may be writing it) and is counted; when no file can be read, the last failure is thrown.
    /// </summary>
    private static (Dictionary<uint, SteamAppInfoEntry> Info, int Unreadable) ReadAppInfo(
        IReadOnlyHost host, List<(string Path, long Size, bool IsShard)> files, HashSet<uint> wanted, CancellationToken ct)
    {
        var info = new Dictionary<uint, SteamAppInfoEntry>();
        var unreadable = 0;
        long total = 0;
        foreach (var (path, _, isShard) in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // One cap for the whole cache, however many files it is in.
                var bytes = host.ReadAllBytes(path, SteamAppInfo.MaxBytes - total);
                total += bytes.Length;
                foreach (var (id, entry) in isShard ? SteamAppInfo.ReadShard(bytes, wanted) : SteamAppInfo.Read(bytes, wanted))
                {
                    info.TryAdd(id, entry);
                }
            }
            catch (Exception ex) when (ex is Omnishelf.Formats.FormatException or IOException or UnauthorizedAccessException)
            {
                unreadable++;
                if (unreadable == files.Count)
                {
                    throw;
                }
            }
        }

        return (info, unreadable);
    }

    /// <summary>
    /// App IDs from the package cache. A missing or unreadable cache is not an error: the played list
    /// still works, and the note says why the package list is empty.
    /// </summary>
    private static (int Packages, HashSet<uint> Apps, string? Note) ReadPackageApps(IReadOnlyHost host, string root)
    {
        var path = WinPath.Combine(root, "appcache", "packageinfo.vdf");
        if (!host.FileExists(path))
        {
            return (0, [], "no package cache");
        }

        IReadOnlyDictionary<uint, IReadOnlyList<uint>> packages;
        try
        {
            packages = SteamPackageInfo.Read(host.ReadAllBytes(path, SteamPackageInfo.MaxBytes));
        }
        catch (Omnishelf.Formats.FormatException)
        {
            return (0, [], "package cache unreadable");
        }

        var apps = new HashSet<uint>();
        foreach (var (packageId, ids) in packages)
        {
            if (packageId != 0)
            {
                apps.UnionWith(ids);
            }
        }

        return (packages.Count, apps, null);
    }

    public LaunchPlan? PlanInstall(DetectedGame game, SourceProbe probe) => LaunchPlanValidator.InstallUri(game);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var candidates = new[]
        {
            host.ReadRegistryString(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath"),
            host.ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath"),
        };

        foreach (var c in candidates)
        {
            var root = WinPath.Canonicalize(c);
            if (root is null)
            {
                continue;
            }

            var exe = FileIfExists(host, WinPath.Combine(root, "steam.exe"));
            if (exe is not null)
            {
                return new SourceProbe(true, root, exe);
            }
        }

        return SourceProbe.NotInstalled;
    }

    /// <summary>
    /// Whether SteamVR was installed at the last scan (its app manifest says fully installed). Start
    /// SteamVR shows only then.
    /// </summary>
    public bool SteamVrInstalled { get; private set; }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var root = probe.InstallRoot!;
        var lastPlayed = ReadLastPlayed(host, root, includeNeverPlayed: false);
        var found = new List<DetectedGame>();
        var steamVr = false;
        foreach (var library in LibraryFolders(host, root))
        {
            ct.ThrowIfCancellationRequested();
            var steamapps = WinPath.Combine(library, "steamapps");
            if (!host.DirectoryExists(steamapps))
            {
                continue;
            }

            foreach (var file in host.ListFiles(steamapps, "appmanifest_*.acf"))
            {
                if (WinPath.GetFileName(file).Equals($"appmanifest_{SteamVrAppId}.acf", StringComparison.OrdinalIgnoreCase))
                {
                    steamVr |= TryRead<object>(() => IsFullyInstalled(host, file)) is true;
                    continue;
                }

                var game = TryRead(() => ReadManifest(host, file, steamapps));
                if (game is null)
                {
                    continue;
                }

                found.Add(lastPlayed.TryGetValue(game.ExternalId, out var p) ? game with { LastPlayed = p.LastPlayed, PlaytimeMinutes = p.Minutes } : game);
            }
        }

        SteamVrInstalled = steamVr;
        ct.ThrowIfCancellationRequested();
        var vr = ReadVr(host, root, found, ct);
        foreach (var game in found)
        {
            yield return vr.TryGetValue(game.ExternalId, out var v) ? game with { Extra = VrExtras(v) } : game;
        }
    }

    /// <summary>
    /// The last VR read: the cache files and their sizes, and what they said. The cache can be tens of
    /// MB and every rescan asks again, so it is parsed again only when a file's size changes or other
    /// games are installed.
    /// </summary>
    private (List<(string Path, long Size, bool IsShard)> Files, HashSet<uint> Asked, Dictionary<string, SteamVrSupport> Vr)? vrCache;

    /// <summary>
    /// VR support for the installed games, from the app info cache. Not there, or unreadable: no VR
    /// badges, and the games still list and play as before.
    /// </summary>
    private Dictionary<string, SteamVrSupport> ReadVr(IReadOnlyHost host, string root, List<DetectedGame> games, CancellationToken ct)
    {
        var result = new Dictionary<string, SteamVrSupport>(StringComparer.Ordinal);
        var wanted = games.Select(g => uint.TryParse(g.ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0u).Where(id => id != 0).ToHashSet();
        var files = AppInfoFiles(host, root, wanted);
        if (files.Count == 0)
        {
            return result;
        }

        if (vrCache is { } c && wanted.IsSubsetOf(c.Asked) && files.All(c.Files.Contains))
        {
            return c.Vr;
        }

        var unreadable = 0;
        var info = TryRead(() =>
        {
            (var read, unreadable) = ReadAppInfo(host, files, wanted, ct);
            return read;
        });
        foreach (var (id, entry) in info ?? [])
        {
            if (entry.Vr != SteamVrSupport.None)
            {
                result[id.ToString(CultureInfo.InvariantCulture)] = entry.Vr;
            }
        }

        vrCache = info is not null && unreadable == 0 ? (files, wanted, result) : null;
        return result;
    }

    private static Dictionary<string, string>? VrExtras(SteamVrSupport vr) => vr switch
    {
        SteamVrSupport.Only => new(StringComparer.Ordinal) { [VrExtra.Key] = VrExtra.Only },
        SteamVrSupport.Optional => new(StringComparer.Ordinal) { [VrExtra.Key] = VrExtra.Optional },
        _ => null,
    };

    private static bool IsFullyInstalled(IReadOnlyHost host, string file)
    {
        var app = VdfReader.Parse(host.ReadAllText(file, 256 * 1024))["AppState"];
        return int.TryParse(app?.GetString("StateFlags"), NumberStyles.None, CultureInfo.InvariantCulture, out var flags) && (flags & StateFullyInstalled) != 0;
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.Uri("steam", $"rungameid/{game.ExternalId}");

    /// <summary>
    /// Play in VR, for a game that plays on screen or in VR: Steam's own "launch in SteamVR mode" link,
    /// which starts SteamVR first. Null for any other game. A VR-only game uses Play, and Steam starts
    /// SteamVR for it by itself.
    /// </summary>
    public static LaunchPlan? PlanVrLaunch(DetectedGame game) =>
        game.Source == SourceId.Steam && game.IsInstalled && game.Vr == VrSupport.Optional
            ? new LaunchPlan.Uri("steam", $"launch/{game.ExternalId}/vr")
            : null;

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        probe.InstallRoot is null
            ? []
            : [
                new WatchTarget.Folder(WinPath.Combine(probe.InstallRoot, "steamapps"), "*.acf"),
                // Steam rewrites this on every install, in any library, so other drives are covered too.
                new WatchTarget.Folder(WinPath.Combine(probe.InstallRoot, "steamapps"), "libraryfolders.vdf"),
            ];

    /// <summary>The Steam root plus every library listed in <c>libraryfolders.vdf</c> (both old and new layouts).</summary>
    internal static IReadOnlyList<string> LibraryFolders(IReadOnlyHost host, string root)
    {
        var result = new List<string> { root };
        var vdfPath = WinPath.Combine(root, "steamapps", "libraryfolders.vdf");
        if (!host.FileExists(vdfPath))
        {
            return result;
        }

        var vdf = TryRead(() => VdfReader.Parse(host.ReadAllText(vdfPath, SmallFile)));
        var folders = vdf?["libraryfolders"];
        foreach (var (key, node) in folders?.Children ?? [])
        {
            if (!key.All(char.IsAsciiDigit))
            {
                continue;
            }

            var path = WinPath.Canonicalize(node.IsObject ? node.GetString("path") : node.Value);
            if (path is not null && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(path);
            }
        }

        return result;
    }

    private DetectedGame? ReadManifest(IReadOnlyHost host, string file, string steamapps)
    {
        var app = VdfReader.Parse(host.ReadAllText(file, 256 * 1024))["AppState"];
        var appId = app?.GetString("appid");
        var name = app?.GetString("name");
        var installDir = app?.GetString("installdir");
        if (appId is null || name is null || installDir is null || NonGames.Contains(appId) || IsToolName(name))
        {
            return null;
        }

        if (!int.TryParse(app!.GetString("StateFlags"), NumberStyles.None, CultureInfo.InvariantCulture, out var flags) || (flags & StateFullyInstalled) == 0)
        {
            return null;
        }

        // installdir is a folder name; anything that climbs out of steamapps\common is refused.
        var common = WinPath.Combine(steamapps, "common");
        var path = WinPath.Canonicalize(WinPath.Combine(common, installDir));
        if (path is null || !WinPath.IsUnder(path, common) || string.Equals(path, common, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        long? size = long.TryParse(app.GetString("SizeOnDisk"), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : null;
        return new DetectedGame(Id, appId, name.Trim(), path) { SizeBytes = size };
    }

    /// <summary>
    /// Last played per app ID, the latest across every local Steam account. With
    /// <paramref name="includeNeverPlayed"/>, apps listed without a time are kept with <see cref="DateTimeOffset.MinValue"/>.
    /// Only Software/Valve/Steam/apps is walked.
    /// </summary>
    private static Dictionary<string, (DateTimeOffset? LastPlayed, int? Minutes)> ReadLastPlayed(IReadOnlyHost host, string root, bool includeNeverPlayed)
    {
        var result = new Dictionary<string, (DateTimeOffset? LastPlayed, int? Minutes)>(StringComparer.Ordinal);
        var userdata = WinPath.Combine(root, "userdata");
        if (!host.DirectoryExists(userdata))
        {
            return result;
        }

        foreach (var account in host.ListDirectories(userdata).Take(32))
        {
            var cfg = WinPath.Combine(account, "config", "localconfig.vdf");
            if (!WinPath.GetFileName(account).All(char.IsAsciiDigit) || !host.FileExists(cfg))
            {
                continue;
            }

            var vdf = TryRead(() => VdfReader.Parse(host.ReadAllText(cfg, 32 * 1024 * 1024)));
            var apps = vdf?.Get("UserLocalConfigStore", "Software", "Valve", "Steam", "apps");
            foreach (var (appId, node) in apps?.Children ?? [])
            {
                DateTimeOffset? played = null;
                if (long.TryParse(node.GetString("LastPlayed"), NumberStyles.None, CultureInfo.InvariantCulture, out var unix) && unix > 0 && unix < 32_503_680_000)
                {
                    played = DateTimeOffset.FromUnixTimeSeconds(unix);
                }

                // Total minutes, as Steam shows it; more than 100 years of play is not a real figure.
                int? minutes = int.TryParse(node.GetString("Playtime"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is > 0 and < 52_560_000 ? m : null;
                if (played is null && minutes is null && !(includeNeverPlayed && appId.Length is > 0 and <= 10 && appId.All(char.IsAsciiDigit)))
                {
                    continue;
                }

                // Several Steam accounts on one PC: the latest date and the biggest total win.
                var prev = result.GetValueOrDefault(appId);
                result[appId] = (Later(prev.LastPlayed, played), Bigger(prev.Minutes, minutes));
            }
        }

        return result;
    }

    private static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private static int? Bigger(int? a, int? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
}
