using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Gog;

/// <summary>
/// GOG: one registry key per game under <c>HKLM\SOFTWARE\GOG.com\Games</c> (32-bit view), and the
/// game's <c>goggame-&lt;id&gt;.info</c> to drop DLC and find the primary play task. Launches
/// through GOG Galaxy when installed, otherwise runs the DRM-free game's own exe after one confirm.
/// Galaxy's settings are never read; its library database only for owned games, when the user turns
/// that on (see <see cref="GalaxyLibrary"/>).
/// </summary>
public sealed class GogSource : SourceBase, IOwnedGamesSource
{
    private const string GamesKey = @"SOFTWARE\GOG.com\Games";
    private const string GalaxyKey = @"SOFTWARE\GOG.com\GalaxyClient\paths";

    public override SourceId Id => SourceId.Gog;

    public override string DisplayName => "GOG";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"**\GalaxyClient.exe",
            @"**\goggame-*.info",
        ],
        registry:
        [
            RegistryPrefix.Hklm(GamesKey),
            RegistryPrefix.Hklm(GalaxyKey),
        ]);

    private const string GalaxyDbGlob = @"*:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db";

    /// <summary>Owned games: Galaxy's library database, read into memory (a carve-out from the deny list).</summary>
    public ReadPolicy OwnedReadPolicy { get; } = ReadPolicy.Create(files: [GalaxyDbGlob]);

    public IEnumerable<DetectedGame> DetectOwned(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.ProgramData)) is not { } pd)
        {
            return [];
        }

        var db = WinPath.Combine(pd, "GOG.com", "Galaxy", "storage", "galaxy-2.0.db");
        if (!host.FileExists(db))
        {
            return [];
        }

        ct.ThrowIfCancellationRequested();
        return [.. GalaxyLibrary.Read(host.ReadAllBytes(db, GalaxyLibrary.MaxBytes))
            .Where(g => IdPatterns.IsDigits(g.ProductId))
            .Select(g => new DetectedGame(Id, g.ProductId, g.Title, null) { IsInstalled = false, PlaytimeMinutes = g.PlaytimeMinutes, LastPlayed = g.LastPlayed })];
    }

    public LaunchPlan? PlanInstall(DetectedGame game, SourceProbe probe) => LaunchPlanValidator.InstallUri(game);

    /// <inheritdoc/>
    public string? DescribeOwnedFailure(Exception error) => error is Omnishelf.Formats.FormatException f ? f.Message : null;

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var client = WinPath.Canonicalize(host.ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, GalaxyKey, "client"));
        var exe = client is null ? null : FileIfExists(host, WinPath.Combine(client, "GalaxyClient.exe"));
        var hasGames = host.ListRegistrySubKeys(RegistryHive.LocalMachine, RegistryView.Registry32, GamesKey).Count > 0;
        return exe is not null || hasGames ? new SourceProbe(true, client, exe) : SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        foreach (var id in host.ListRegistrySubKeys(RegistryHive.LocalMachine, RegistryView.Registry32, GamesKey).Take(5_000))
        {
            ct.ThrowIfCancellationRequested();
            if (!IdPatterns.IsDigits(id))
            {
                continue;
            }

            var key = $"{GamesKey}\\{id}";
            string? Get(string name) => host.ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, key, name);
            var path = WinPath.Canonicalize(Get("path"));
            if (path is null)
            {
                continue;
            }

            var infoPath = WinPath.Combine(path, $"goggame-{id}.info");
            var info = host.FileExists(infoPath) ? TryRead(() => JsonFormats.ParseGogInfo(host.ReadAllText(infoPath, SmallFile))) : null;
            if (info is not null && (info.PlayTasks.Count == 0 || (info.RootGameId is not null && info.RootGameId != id)))
            {
                continue; // DLC or extra content.
            }

            var title = (info?.Name ?? Get("gameName") ?? id).Trim();
            var extra = new Dictionary<string, string>();
            var task = info?.PlayTasks.FirstOrDefault(t => t.IsPrimary && t.Type == "FileTask") ?? info?.PlayTasks.FirstOrDefault(t => t.Type == "FileTask");
            if (task?.Path is not null)
            {
                extra["playTask"] = task.Path;
                if (task.Arguments is not null)
                {
                    extra["playArgs"] = task.Arguments;
                }

                if (task.WorkingDir is not null)
                {
                    extra["workingDir"] = task.WorkingDir;
                }
            }

            yield return new DetectedGame(Id, id, title, path, extra);
        }
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe)
    {
        if (probe.LauncherExe is not null && LaunchPlanValidator.GogArgs(game) is { } args)
        {
            return new LaunchPlan.LauncherExe(probe.LauncherExe, args);
        }

        // DRM-free fallback: the play task's exe, relative to the install folder.
        var install = game.InstallPath ?? "";
        var exe = WinPath.Combine(install, game.GetExtra("playTask") ?? "");
        var dir = game.GetExtra("workingDir") is { } wd ? WinPath.Combine(install, wd) : WinPath.GetDirectoryName(exe) ?? install;
        return new LaunchPlan.GameExe(exe, CommandLine.Split(game.GetExtra("playArgs")), dir);
    }

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        [new WatchTarget.RegistryKey(RegistryHive.LocalMachine, GamesKey)];
}
