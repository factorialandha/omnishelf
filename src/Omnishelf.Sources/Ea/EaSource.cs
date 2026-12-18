using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Ea;

/// <summary>
/// EA app, built for this project (no reference implementation covers it). The EA app's own
/// encrypted install list is never read or decrypted. Instead: installed-programs
/// entries from EA, then each game's <c>__Installer\installerdata.xml</c> for its content IDs.
/// Launch hands <c>origin2://game/launch?offerIds=…</c> to <c>EALauncher.exe</c>.
/// </summary>
public sealed class EaSource : SourceBase
{
    private const string EaDesktopKey = @"SOFTWARE\Electronic Arts\EA Desktop";

    public override SourceId Id => SourceId.Ea;

    public override string DisplayName => "EA app";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"**\EALauncher.exe",
            @"**\__Installer\installerdata.xml",
        ],
        registry:
        [
            RegistryPrefix.Uninstall,
            RegistryPrefix.Hklm(EaDesktopKey),
        ]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var candidates = new List<string?>();
        var clientPath = host.ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, EaDesktopKey, "ClientPath");
        if (WinPath.Canonicalize(clientPath) is { } cp && WinPath.GetDirectoryName(cp) is { } dir)
        {
            candidates.Add(WinPath.Combine(dir, "EALauncher.exe"));
        }

        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.ProgramFiles)) is { } pf)
        {
            candidates.Add(WinPath.Combine(pf, "Electronic Arts", "EA Desktop", "EA Desktop", "EALauncher.exe"));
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
        foreach (var entry in UninstallEntries.Read(host))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Publisher is null || !entry.Publisher.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = WinPath.Canonicalize(entry.InstallLocation);
            if (path is null)
            {
                continue;
            }

            var xmlPath = WinPath.Combine(path, "__Installer", "installerdata.xml");
            if (!host.FileExists(xmlPath))
            {
                continue; // The EA app itself and other EA software have no installer data.
            }

            var data = TryRead(() => XmlFormats.ParseEaInstallerData(host.ReadAllText(xmlPath, 2 * SmallFile)));
            if (data is null || data.ContentIds.Count == 0)
            {
                continue;
            }

            var offerIds = string.Join(',', data.ContentIds);
            var title = (entry.DisplayName ?? data.Title ?? WinPath.GetFileName(path)).Trim();
            yield return new DetectedGame(Id, offerIds, title, path);
        }
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.LauncherExe(probe.LauncherExe ?? "", [$"origin2://game/launch?offerIds={game.ExternalId}"]);
}
