using System.Text.RegularExpressions;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.BattleNet;

/// <summary>
/// Battle.net: installed-programs entries whose uninstall command carries <c>--uid=</c> are the
/// read for titles; <c>product.db</c> decides what is installed when it can be read (Phase 0 found stale
/// uninstall entries and a flavor with none). Codes must be in the shipped product table.
/// Battle.net must already be running before <c>--exec="launch CODE"</c> works; the platform
/// launcher starts it first.
/// </summary>
public sealed partial class BattleNetSource : SourceBase, IInstallableSource
{
    [GeneratedRegex(@"--uid=([A-Za-z0-9_\-]{1,64})", RegexOptions.CultureInvariant, 100)]
    private static partial Regex UidArg();

    public override SourceId Id => SourceId.BattleNet;

    public override string DisplayName => "Battle.net";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"**\Battle.net.exe",
            @"*:\ProgramData\Battle.net\Agent\product.db",
        ],
        registry: [RegistryPrefix.Uninstall]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var candidates = new List<string?>();
        foreach (var e in UninstallEntries.Read(host, k => k.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)))
        {
            if (WinPath.Canonicalize(e.InstallLocation) is { } dir)
            {
                candidates.Add(WinPath.Combine(dir, "Battle.net.exe"));
            }
        }

        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.ProgramFilesX86)) is { } pf86)
        {
            candidates.Add(WinPath.Combine(pf86, "Battle.net", "Battle.net.exe"));
        }

        foreach (var c in candidates)
        {
            if (FileIfExists(host, c) is { } exe)
            {
                return new SourceProbe(true, WinPath.GetDirectoryName(exe), exe);
            }
        }

        return SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        // Uninstall entries give the nicest titles but go stale (Phase 0: a removed WoW Classic
        // still had one) and miss some flavors (WoW _forever_ has none).
        var fromUninstall = new Dictionary<string, DetectedGame>(StringComparer.Ordinal);
        foreach (var e in UninstallEntries.Read(host))
        {
            ct.ThrowIfCancellationRequested();
            if (e.UninstallString is null || !e.UninstallString.Contains("Battle.net", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var m = UidArg().Match(e.UninstallString);
            var product = m.Success ? BattleNetProducts.ByUid(m.Groups[1].Value) : null;
            var path = WinPath.Canonicalize(e.InstallLocation);
            if (product is null || path is null)
            {
                continue;
            }

            fromUninstall.TryAdd(product.Code, new DetectedGame(Id, product.Code, (e.DisplayName ?? product.Title).Trim(), path));
        }

        // product.db is what the Battle.net agent itself installs and updates, so when it can be
        // read it decides what is installed; uninstall entries only supply titles.
        var fromDb = FromProductDb(host);
        if (fromDb is null)
        {
            return fromUninstall.Values;
        }

        return fromDb.Select(g => fromUninstall.TryGetValue(g.ExternalId, out var u) ? g with { Title = u.Title } : g).ToList();
    }

    /// <summary>
    /// Every game starts through the client, the way its own Play button does. The client hands
    /// the game the signed-in account; a game started from its own executable gets no sign-in and
    /// asks the user to log in again (seen on 0.1.1716, 2026-12-01).
    /// </summary>
    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.LauncherExe(probe.LauncherExe ?? "", [$"--exec=launch {game.ExternalId}"]);

    /// <summary>
    /// A game the account owns (from the optional Battle.net sign-in) that isn't installed: the same
    /// <c>--exec="launch CODE"</c>, which opens the game's page in the app, where Install is.
    /// </summary>
    public LaunchPlan? PlanInstall(DetectedGame game, SourceProbe probe) =>
        probe.LauncherExe is { } exe ? new LaunchPlan.LauncherExe(exe, [$"--exec=launch {game.ExternalId}"]) : null;

    /// <summary>Installs from product.db, or null when it is missing or unreadable.</summary>
    private List<DetectedGame>? FromProductDb(IReadOnlyHost host)
    {
        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.ProgramData)) is not { } pd)
        {
            return null;
        }

        var db = WinPath.Combine(pd, "Battle.net", "Agent", "product.db");
        if (!host.FileExists(db))
        {
            return null;
        }

        var installs = TryRead(() => BattleNetProductDb.Parse(host.ReadAllBytes(db, 4 * SmallFile)));
        if (installs is null)
        {
            return null;
        }

        var result = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in installs)
        {
            // The table filters out Battle.net's own components (agent, bna, battle.net).
            var product = BattleNetProducts.ByUid(i.Uid) ?? BattleNetProducts.ByCode(i.ProductCode);
            var path = WinPath.Canonicalize(i.InstallPath);
            if (product is not null && path is not null && seen.Add(product.Code))
            {
                // WoW flavors share one install path; the flavor folder keeps them (and their playtime) apart.
                if (i.Flavor is { } flavor && WinPath.Canonicalize(WinPath.Combine(path, flavor)) is { } flavored && WinPath.IsUnder(flavored, path))
                {
                    path = flavored;
                }

                result.Add(new DetectedGame(Id, product.Code, product.Title, path));
            }
        }

        return result;
    }
}
