using System.Text.RegularExpressions;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Rules;

namespace Omnishelf.Sources.Rockstar;

/// <summary>
/// Rockstar Games Launcher. Games are found two ways, so every install shows up even without a rule:
/// the launcher's installed-programs entries, whose uninstall command names the title ID
/// (<c>Launcher.exe … -uninstall=gta5</c>), and, for titles the rules bundle maps to one, the
/// <c>InstallFolder</c> value under <c>HKLM\SOFTWARE\Rockstar Games\&lt;key&gt;</c>. The rules bundle only adds
/// data: proper names and the exe that proves an install. Games start through the launcher
/// (<c>Launcher.exe -launchTitleInFolder &lt;folder&gt;</c>), which handles sign-in. Approach and title list
/// from Playnite's RockstarGamesLibrary (MIT); the code is our own.
/// </summary>
public sealed partial class RockstarSource : SourceBase
{
    private const string RockstarKey = @"SOFTWARE\Rockstar Games";
    private const string LauncherName = "Rockstar Games Launcher";

    /// <summary>
    /// Uninstall "titles" that are Rockstar's own software, not games: the launcher itself (seen on a real
    /// PC: <c>-uninstall=launcher</c>) and the Social Club runtime.
    /// </summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.Ordinal) { "launcher", "rgl", "socialclub", "social_club" };

    private readonly IReadOnlyList<RockstarTitle> titles;

    /// <param name="titles">Titles from the rules bundle in use; the built-in bundle's when not given.</param>
    public RockstarSource(IReadOnlyList<RockstarTitle>? titles = null)
    {
        this.titles = titles ?? RulesStore.BuiltInBundle.RockstarTitles;
        ReadPolicy = ReadPolicy.Create(
            files: [@"**\Launcher.exe", .. this.titles.Select(t => @"**\" + t.Exe.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase)],
            registry: [RegistryPrefix.Hklm(RockstarKey), RegistryPrefix.Uninstall]);
    }

    [GeneratedRegex(@"(?:Launcher|uninstall)\.exe.+uninstall=([a-z0-9_]{1,32})\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex UninstallTitle();

    public override SourceId Id => SourceId.Rockstar;

    public override string DisplayName => "Rockstar Games";

    public override ReadPolicy ReadPolicy { get; }

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var fromEntry = UninstallEntries.Read(host, k => k.Contains("Rockstar", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(e => e.DisplayName?.Trim() == LauncherName)?.InstallLocation?.Trim('"', ' ');
        foreach (var dir in new[] { fromEntry, LauncherFolderFromRegistry(host) })
        {
            var root = WinPath.Canonicalize(dir);
            if (root is not null && FileIfExists(host, WinPath.Combine(root, "Launcher.exe")) is { } exe)
            {
                return new SourceProbe(true, root, exe);
            }
        }

        return SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var byId = titles.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var found = new Dictionary<string, DetectedGame>(StringComparer.Ordinal);

        // Installed-programs entries: these find titles the rules don't know yet, too.
        foreach (var e in UninstallEntries.Read(host))
        {
            ct.ThrowIfCancellationRequested();
            if (e.UninstallString is not { } cmd || UninstallTitle().Match(cmd) is not { Success: true } m)
            {
                continue;
            }

            var id = m.Groups[1].Value.ToLowerInvariant();
            var install = WinPath.Canonicalize(e.InstallLocation?.Trim('"', ' '));
            if (!IdPatterns.IsValid(Id, id) || install is null || found.ContainsKey(id) || NotGames.Contains(id)
                || e.DisplayName?.Trim() == LauncherName
                || (probe.InstallRoot is { } launcher && string.Equals(install, WinPath.Canonicalize(launcher), StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var known = byId.GetValueOrDefault(id);
            if (known is not null && !HasExe(host, install, known))
            {
                continue; // A leftover entry: the game's exe isn't there.
            }

            var title = known?.Name ?? e.DisplayName?.Trim();
            if (!string.IsNullOrEmpty(title))
            {
                found[id] = new DetectedGame(Id, id, title, install);
            }
        }

        // Registry InstallFolder values, for titles the rules map to a key.
        foreach (var t in titles.Where(t => t.RegistryKey is not null && !found.ContainsKey(t.Id)))
        {
            ct.ThrowIfCancellationRequested();
            var install = WinPath.Canonicalize(host.ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, $"{RockstarKey}\\{t.RegistryKey}", "InstallFolder"));
            if (install is not null && HasExe(host, install, t))
            {
                found[t.Id] = new DetectedGame(Id, t.Id, t.Name, install);
            }
        }

        return found.Values.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase);
    }

    private static bool HasExe(IReadOnlyHost host, string install, RockstarTitle title)
    {
        var exe = WinPath.Canonicalize(WinPath.Combine(install, title.Exe.Replace('/', '\\')));
        return exe is not null && WinPath.IsUnder(exe, install) && host.FileExists(exe);
    }

    private static string? LauncherFolderFromRegistry(IReadOnlyHost host)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            if (host.ReadRegistryString(RegistryHive.LocalMachine, view, $"{RockstarKey}\\Launcher", "InstallFolder") is { Length: > 0 } dir)
            {
                return dir;
            }
        }

        return null;
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.LauncherExe(probe.LauncherExe ?? "", LaunchPlanValidator.RockstarArgs(game) ?? []);

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        [new WatchTarget.RegistryKey(RegistryHive.LocalMachine, RockstarKey)];
}
