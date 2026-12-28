using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Ubisoft;

/// <summary>
/// Ubisoft Connect: one key per game under <c>HKLM\SOFTWARE\Ubisoft\Launcher\Installs</c>
/// (32-bit view first, then 64-bit), value <c>InstallDir</c>. Titles come from the game's
/// installed-programs entry (<c>Uplay Install &lt;id&gt;</c>, written by Ubisoft Connect), falling back to
/// the folder name. Launch with <c>uplay://launch/&lt;id&gt;</c>.
/// <para>
/// Owned but not installed: Ubisoft Connect keeps no readable list of owned games (its ownership cache
/// is an undocumented blob and stays on the deny list). What it does keep is a cloud-save folder per game
/// played on this PC, <c>savegames\&lt;account&gt;\&lt;product id&gt;</c>. Only those folder names are
/// listed, never a save file, and the account folder's name is never kept. Names come from the client's
/// product cache. On a shared PC the folders can come from another account, so these games are marked
/// as found from cloud saves.
/// </para>
/// <para>
/// Last played: Ubisoft Connect shares no playtime in a readable file, but it keeps a small file per game played,
/// <c>%LOCALAPPDATA%\Ubisoft Game Launcher\spool\&lt;account&gt;\&lt;product id&gt;.spool</c>, and changes it when the
/// game is played. Only the file's name and date are taken from the folder listing; it is never opened, and
/// the account folder's name is never kept.
/// </para>
/// </summary>
public sealed class UbisoftSource : SourceBase, IOwnedGamesSource
{
    /// <summary>The <see cref="DetectedGame.Extra"/> key that marks an owned game found from cloud-save folders.</summary>
    public const string FoundByKey = "foundBy";

    public const string FoundByCloudSaves = "cloudSaves";

    private const int MaxAccounts = 16;
    private const int MaxSaveFolders = 2_000;

    private const string LauncherKey = @"SOFTWARE\Ubisoft\Launcher";
    private const string InstallsKey = LauncherKey + @"\Installs";
    private const string UninstallPrefix = "Uplay Install ";
    private const int MaxTitleLength = 200;
    private const string PlayFileSuffix = ".spool";

    private static readonly string[] PlayFolders =
        [@"**\AppData\Local\Ubisoft Game Launcher\spool", @"**\AppData\Local\Ubisoft Game Launcher\spool\*"];

    public override SourceId Id => SourceId.Ubisoft;

    public override string DisplayName => "Ubisoft Connect";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files: [@"**\upc.exe"],
        directories: PlayFolders,
        registry: [RegistryPrefix.Hklm(LauncherKey), RegistryPrefix.Uninstall]);

    /// <summary>
    /// Lists the save folders and reads the product cache, both under the launcher's own folder (the code
    /// builds every path from the canonical registry InstallDir). No file in <c>savegames</c> is readable.
    /// </summary>
    public ReadPolicy OwnedReadPolicy { get; } = ReadPolicy.Create(
        files: [@"**\cache\configuration\configurations"],
        directories: [@"**\savegames", @"**\savegames\*", .. PlayFolders]);

    /// <summary>
    /// The product cache alone, for the optional sign-in: each game's space ID, which Ubisoft's statistics know
    /// it by. Runs only once the user has signed in.
    /// </summary>
    private static readonly ReadPolicy SpaceIdPolicy = ReadPolicy.Create(files: [@"**\cache\configuration\configurations"]);

    /// <summary>Product ID to space ID for <paramref name="ids"/>; empty when the cache isn't there.</summary>
    public static IReadOnlyDictionary<string, string> SpaceIds(IRawHost machine, SourceProbe probe, IReadOnlySet<string> ids)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (WinPath.Canonicalize(probe.InstallRoot) is not { } root || WinPath.GetDirectoryName(root) is null)
        {
            return new Dictionary<string, string>();
        }

        var host = new GuardedHost(machine, SpaceIdPolicy);
        var cache = WinPath.Combine(root, "cache", "configuration", "configurations");
        return host.FileExists(cache)
            ? Omnishelf.Formats.UbisoftConfigurations.ReadSpaceIds(host.ReadAllBytes(cache, Omnishelf.Formats.UbisoftConfigurations.MaxBytes), ids)
            : new Dictionary<string, string>();
    }

    private int unnamed;

    /// <inheritdoc/>
    public string? OwnedNote => unnamed > 0 ? $"{unnamed} cloud-save folders had no name in the product cache and were skipped" : null;

    /// <inheritdoc/>
    public string? DescribeOwnedFailure(Exception error) => error is Omnishelf.Formats.FormatException f ? f.Message : null;

    public IEnumerable<DetectedGame> DetectOwned(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        unnamed = 0;
        var root = WinPath.Canonicalize(probe.InstallRoot);
        if (root is null || WinPath.GetDirectoryName(root) is null)
        {
            return []; // No launcher folder, or a drive root.
        }

        var saves = WinPath.Combine(root, "savegames");
        if (!host.DirectoryExists(saves))
        {
            return [];
        }

        // Union across account folders; the account folder names themselves are dropped here.
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var account in host.ListDirectories(saves).Take(MaxAccounts))
        {
            ct.ThrowIfCancellationRequested();
            if (!WinPath.IsUnder(account, saves))
            {
                continue;
            }

            foreach (var folder in host.ListDirectories(account).Take(MaxSaveFolders))
            {
                var id = WinPath.GetFileName(folder);
                if (WinPath.IsUnder(folder, account) && IdPatterns.IsValid(Id, id) && ids.Count < MaxSaveFolders)
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0)
        {
            return [];
        }

        var cache = WinPath.Combine(root, "cache", "configuration", "configurations");
        var names = host.FileExists(cache)
            ? Omnishelf.Formats.UbisoftConfigurations.ReadNames(host.ReadAllBytes(cache, Omnishelf.Formats.UbisoftConfigurations.MaxBytes), ids)
            : [];

        var played = LastPlayed(host);
        var found = new List<DetectedGame>();
        foreach (var id in ids)
        {
            if (names.TryGetValue(id, out var name))
            {
                found.Add(new DetectedGame(Id, id, name, null, new Dictionary<string, string> { [FoundByKey] = FoundByCloudSaves })
                {
                    IsInstalled = false,
                    LastPlayed = played.TryGetValue(id, out var last) ? last : null,
                });
            }
            else
            {
                unnamed++;
            }
        }

        return found;
    }

    /// <summary>Ubisoft Connect's install page for the game: <c>uplay://install/&lt;id&gt;</c>, pattern-checked.</summary>
    public LaunchPlan? PlanInstall(DetectedGame game, SourceProbe probe) => LaunchPlanValidator.InstallUri(game);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            var dir = WinPath.Canonicalize(host.ReadRegistryString(RegistryHive.LocalMachine, view, LauncherKey, "InstallDir"));
            var exe = dir is null ? null : FileIfExists(host, WinPath.Combine(dir, "upc.exe"));
            if (exe is not null)
            {
                return new SourceProbe(true, dir, exe);
            }
        }

        return SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var titles = Titles(host);
        var played = LastPlayed(host);
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            foreach (var id in host.ListRegistrySubKeys(RegistryHive.LocalMachine, view, InstallsKey).Take(5_000))
            {
                ct.ThrowIfCancellationRequested();
                if (!IdPatterns.IsValid(Id, id) || !seen.Add(id))
                {
                    continue;
                }

                var path = WinPath.Canonicalize(host.ReadRegistryString(RegistryHive.LocalMachine, view, $"{InstallsKey}\\{id}", "InstallDir"));
                if (path is null)
                {
                    continue;
                }

                yield return new DetectedGame(Id, id, titles.GetValueOrDefault(id) ?? WinPath.GetFileName(path), path)
                {
                    LastPlayed = played.TryGetValue(id, out var last) ? last : null,
                };
            }
        }
    }

    /// <summary>
    /// Game id to about when it was last played here, the latest across this PC's Ubisoft accounts. A bonus:
    /// if the folder can't be listed, the games are still found, without dates.
    /// </summary>
    private static Dictionary<string, DateTimeOffset> LastPlayed(IReadOnlyHost host)
    {
        var played = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.LocalApplicationData)) is not { } local)
        {
            return played;
        }

        var spool = WinPath.Combine(local, "Ubisoft Game Launcher", "spool");
        try
        {
            if (!host.DirectoryExists(spool))
            {
                return played;
            }

            // A clock set wrong can leave a date in the future; that isn't when the game was played.
            var latest = DateTimeOffset.UtcNow.AddDays(1);
            foreach (var account in host.ListDirectories(spool).Take(MaxAccounts))
            {
                foreach (var (path, modified) in host.ListFileTimes(account, "*" + PlayFileSuffix).Take(MaxSaveFolders))
                {
                    var name = WinPath.GetFileName(path);
                    var id = name.EndsWith(PlayFileSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^PlayFileSuffix.Length] : "";
                    if (IdPatterns.IsValid(SourceId.Ubisoft, id) && modified.Year >= 2009 && modified <= latest
                        && (!played.TryGetValue(id, out var known) || modified > known))
                    {
                        played[id] = modified;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException and not ReadDeniedException)
        {
            // Windows wouldn't list it.
        }

        return played;
    }

    /// <summary>Game id to display name, from the "Uplay Install &lt;id&gt;" entries. Names are shown as text only.</summary>
    private Dictionary<string, string> Titles(IReadOnlyHost host)
    {
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in UninstallEntries.Read(host, k => k.StartsWith(UninstallPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            var id = e.KeyName[UninstallPrefix.Length..].Trim();
            var name = e.DisplayName?.Trim();
            if (IdPatterns.IsValid(Id, id) && !string.IsNullOrEmpty(name) && name.Length <= MaxTitleLength && !name.Any(Unsafe))
            {
                titles.TryAdd(id, name);
            }
        }

        return titles;
    }

    /// <summary>Control characters, and invisible format characters such as bidi overrides (U+202E), except the zero-width joiner.</summary>
    private static bool Unsafe(char c) =>
        char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format && c != '\u200D';

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.Uri("uplay", $"launch/{game.ExternalId}");

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        [new WatchTarget.RegistryKey(RegistryHive.LocalMachine, InstallsKey)];
}
