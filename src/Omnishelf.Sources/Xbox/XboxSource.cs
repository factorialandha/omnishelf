using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Xbox;

/// <summary>
/// Xbox and Microsoft Store games. Packages come from the Windows package API only (no reads inside
/// WindowsApps). Windows decides what is a game: a package counts when Windows' own game list (the one
/// Game Bar uses) confirms it, it sits in a folder a drive's <c>.GamingRoot</c> lists, or it ships a
/// <c>MicrosoftGame.config</c>. The rules list only overrides that: its games are added (for a Windows
/// that doesn't know one) and its not-games removed. No Xbox sign-in.
/// </summary>
public sealed class XboxSource(XboxKnownGames? knownGames = null) : SourceBase
{
    private readonly XboxKnownGames known = knownGames ?? XboxKnownGames.Embedded;

    public override SourceId Id => SourceId.Xbox;

    public override string DisplayName => "Xbox";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"*:\.GamingRoot",
            @"**\MicrosoftGame.config",
            @"*:\*\*\Content\appxmanifest.xml",
            @"*:\*\*\*\Content\appxmanifest.xml",
        ],
        directories:
        [
            @"*:\*",
            @"*:\*\*",
        ],
        packages: true,
        driveRoots: true);

    public override SourceProbe Probe(IReadOnlyHost host) => new(true);

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var gamingRoots = GamingRootFolders(host);

        // GDK games live in <gaming root>\<game>\Content, but the package API reports their
        // WindowsApps path (a junction). Match the folder's manifest identity to the package instead.
        var manifestFolders = ManifestFamilies(host, gamingRoots, ct);
        var windowsGames = TryRead(host.FindGamePackageFamilies) ?? new HashSet<string>();
        foreach (var pkg in host.FindPackagesForCurrentUser())
        {
            ct.ThrowIfCancellationRequested();
            if (pkg.IsFramework || pkg.IsResource || !pkg.IsStoreSigned || pkg.AppIds.Count == 0 || known.IsKnownNotGame(pkg.FamilyName))
            {
                continue;
            }

            if (!IdPatterns.IsValid(Id, pkg.FamilyName))
            {
                continue;
            }

            var location = WinPath.Canonicalize(pkg.InstallLocation);
            if (manifestFolders.TryGetValue(pkg.FamilyName, out var contentFolder))
            {
                location = contentFolder;
            }

            var isGame = contentFolder is not null
                || windowsGames.Contains(pkg.FamilyName)
                || known.IsKnownGame(pkg.FamilyName)
                || (location is not null && gamingRoots.Any(r => WinPath.IsUnder(location, r)))
                || (location is not null && HasGameConfig(host, location));
            if (!isGame)
            {
                continue;
            }

            var appId = pkg.AppIds[0];
            yield return new DetectedGame(Id, pkg.FamilyName, (pkg.DisplayName ?? pkg.FamilyName).Trim(), location,
                new Dictionary<string, string> { ["appId"] = appId });
        }
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.PackageActivation($"{game.ExternalId}!{game.GetExtra("appId")}");

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) => [new WatchTarget.Packages()];

    private static bool HasGameConfig(IReadOnlyHost host, string location)
    {
        if (DenyList.IsDenied(WinPath.Combine(location, "MicrosoftGame.config")))
        {
            return false; // Under WindowsApps: Windows' game list (or the rules override) decides instead.
        }

        return host.FileExists(WinPath.Combine(location, "MicrosoftGame.config"));
    }

    /// <summary>Package family name to Content folder, for every game folder under a gaming root.</summary>
    private static Dictionary<string, string> ManifestFamilies(IReadOnlyHost host, List<string> gamingRoots, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in gamingRoots)
        {
            if (!host.DirectoryExists(root))
            {
                continue;
            }

            foreach (var gameFolder in TryRead(() => host.ListDirectories(root)) ?? [])
            {
                ct.ThrowIfCancellationRequested();
                var content = WinPath.Combine(gameFolder, "Content");
                var manifest = WinPath.Combine(content, "appxmanifest.xml");
                if (!host.FileExists(manifest))
                {
                    continue;
                }

                var identity = TryRead(() => PackageManifest.ParseIdentity(host.ReadAllText(manifest, PackageManifest.MaxBytes)));
                if (identity is not null)
                {
                    result.TryAdd(identity.FamilyName, content);
                }

                if (result.Count >= 2000)
                {
                    return result;
                }
            }
        }

        return result;
    }

    private static List<string> GamingRootFolders(IReadOnlyHost host)
    {
        var result = new List<string>();
        foreach (var drive in host.FixedDriveRoots())
        {
            var file = WinPath.Combine(drive, ".GamingRoot");
            if (WinPath.Canonicalize(file) is not { } f || !host.FileExists(f))
            {
                continue;
            }

            var folders = TryRead(() => GamingRoot.Parse(host.ReadAllBytes(f, GamingRoot.MaxBytes)));
            foreach (var folder in folders ?? [])
            {
                if (WinPath.Canonicalize(WinPath.Combine(drive, folder)) is { } full && WinPath.IsUnder(full, drive))
                {
                    result.Add(full);
                }
            }
        }

        return result;
    }
}
