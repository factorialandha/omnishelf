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
            // Linux (Z:\ is the Linux file system): the client's start script marks a Steam folder.
            @"Z:\**\steam.sh",
            @"**\steamapps\libraryfolders.vdf",
            @"**\steamapps\appmanifest_*.acf",
            @"**\userdata\*\config\localconfig.vdf",
            // Only for the installed games' VR flags (common/openvrsupport, onlyvrsupport); bounded reader.
            @"**\appcache\appinfo.vdf",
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

        var appinfo = WinPath.Combine(root, "appcache", "appinfo.vdf");
        if (wanted.Count == 0 || !host.FileExists(appinfo))
        {
            OwnedNote = packageNote;
            return [];
        }

        ct.ThrowIfCancellationRequested();
        var info = SteamAppInfo.Read(host.ReadAllBytes(appinfo, SteamAppInfo.MaxBytes), wanted);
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
            $"{packageNote ?? $"{packages} packages listing {packageApps.Count} apps"}; {fromPlayed} apps played here; {games.Count} games, {notGames} DLC/tools/test clients/other skipped, {wanted.Count - info.Count} not in the app info cache");
        return games;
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

        return ProbeLinux(host);
    }

    /// <summary>
    /// Steam's folders on Linux, under the home folder: the native client's, the older link to it, and the
    /// Flatpak's. The first with Steam's start script wins. On Windows the home folder is a C:\ path and none exist.
    /// </summary>
    internal static readonly string[] LinuxRoots =
    [
        ".local/share/Steam",
        ".steam/debian-installation",
        ".steam/steam",
        ".steam/root",
        ".var/app/com.valvesoftware.Steam/.local/share/Steam",
        ".var/app/com.valvesoftware.Steam/data/Steam",
    ];

    private static SourceProbe ProbeLinux(IReadOnlyHost host)
    {
        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.UserProfile)) is not { } home || char.ToUpperInvariant(home[0]) != WinPath.LinuxDrive)
        {
            return SourceProbe.NotInstalled;
        }

        foreach (var relative in LinuxRoots)
        {
            if (WinPath.Canonicalize(WinPath.Combine(home, relative.Split('/'))) is { } root && FileIfExists(host, WinPath.Combine(root, "steam.sh")) is { } script)
            {
                return new SourceProbe(true, root, script);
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

        // On Linux the client's folder can be listed twice, through a link and by its real path.
        var seen = new HashSet<string>(StringComparer.Ordinal);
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
                if (game is null || !seen.Add(game.ExternalId))
                {
                    continue;
                }

                found.Add(lastPlayed.TryGetValue(game.ExternalId, out var p) ? game with { LastPlayed = p.LastPlayed, PlaytimeMinutes = p.Minutes } : game);
            }
        }

        SteamVrInstalled = steamVr;
        ct.ThrowIfCancellationRequested();
        var vr = ReadVr(host, root, found);
        foreach (var game in found)
        {
            yield return vr.TryGetValue(game.ExternalId, out var v) ? game with { Extra = VrExtras(v) } : game;
        }
    }

    /// <summary>
    /// The last VR read: the cache file, its size, the app IDs asked for and what they said. The file
    /// can be tens of MB and every rescan asks again, so it is parsed again only when its size changes
    /// or a newly installed game wasn't asked for yet.
    /// </summary>
    private (string Path, long Size, HashSet<uint> Asked, Dictionary<string, SteamVrSupport> Vr)? vrCache;

    /// <summary>
    /// VR support for the installed games, from the app info cache. Not there, or unreadable: no VR
    /// badges, and the games still list and play as before.
    /// </summary>
    private Dictionary<string, SteamVrSupport> ReadVr(IReadOnlyHost host, string root, List<DetectedGame> games)
    {
        var result = new Dictionary<string, SteamVrSupport>(StringComparer.Ordinal);
        var appinfo = WinPath.Combine(root, "appcache", "appinfo.vdf");
        var wanted = games.Select(g => uint.TryParse(g.ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0u).Where(id => id != 0).ToHashSet();
        if (wanted.Count == 0 || !host.FileExists(appinfo))
        {
            return result;
        }

        var size = host.GetFileSize(appinfo);
        if (size is { } known && vrCache is { } c && c.Size == known && string.Equals(c.Path, appinfo, StringComparison.OrdinalIgnoreCase) && wanted.IsSubsetOf(c.Asked))
        {
            return c.Vr;
        }

        var info = TryRead(() => SteamAppInfo.Read(host.ReadAllBytes(appinfo, SteamAppInfo.MaxBytes), wanted));
        foreach (var (id, entry) in info ?? new Dictionary<uint, SteamAppInfoEntry>())
        {
            if (entry.Vr != SteamVrSupport.None)
            {
                result[id.ToString(CultureInfo.InvariantCulture)] = entry.Vr;
            }
        }

        vrCache = info is not null && size is { } s ? (appinfo, s, wanted, result) : null;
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
        var linux = char.ToUpperInvariant(root[0]) == WinPath.LinuxDrive;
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

            var value = node.IsObject ? node.GetString("path") : node.Value;

            // Steam on Linux writes Linux paths; they are read in Z:\ form, and only for a Steam found there.
            var path = linux && value is ['/', ..] ? WinPath.FromPosix(value) : WinPath.Canonicalize(value);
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
