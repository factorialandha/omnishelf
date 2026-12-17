using System.Text.RegularExpressions;
using Omnishelf.Core.Host;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Launch;

/// <summary>
/// Checks a plan before anything runs (tech design, "Launch and process tracking", step 1).
/// The scheme list and launcher executables are compiled in; rules bundles cannot add to them.
/// </summary>
public static partial class LaunchPlanValidator
{
    /// <summary>The only URI schemes the app will ever hand to Windows, by source.</summary>
    public static readonly IReadOnlyDictionary<string, string> SchemeBySource = new Dictionary<string, string>
    {
        ["steam"] = "steam",
        ["epic"] = "com.epicgames.launcher",
        ["ubisoft"] = "uplay",
        ["gog"] = "goggalaxy", // Install pages only: installed GOG games start through GalaxyClient.exe.
        ["amazon"] = "amazon-games",

        // Linux: Heroic and Lutris start what they installed, with their own Wine or Proton setup.
        ["heroic"] = "heroic",
        ["lutris"] = "lutris",
    };

    // Install pages for games the account owns but hasn't installed. Anchored at both ends (\z), and
    // nothing may follow Epic's action=install.
    [GeneratedRegex(@"^install/[0-9]{1,10}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex SteamInstall();

    [GeneratedRegex(@"^openGameView/[0-9]{1,20}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex GogInstall();

    [GeneratedRegex(@"^install/[0-9]{1,10}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex UbisoftInstall();

    [GeneratedRegex(@"^apps/[A-Za-z0-9_\-]{1,64}%3A[A-Za-z0-9_\-]{1,64}%3A[A-Za-z0-9_\-]{1,64}\?action=install\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex EpicInstall();

    /// <summary>The launcher executables a <see cref="LaunchPlan.LauncherExe"/> may name, by source.</summary>
    public static readonly IReadOnlyDictionary<string, string> LauncherExeBySource = new Dictionary<string, string>
    {
        ["gog"] = "GalaxyClient.exe",
        ["battlenet"] = "Battle.net.exe",
        ["ea"] = "EALauncher.exe",
        ["riot"] = "RiotClientServices.exe",
        ["rockstar"] = "Launcher.exe",
    };

    /// <summary>
    /// Launchers whose executable must carry a valid Authenticode signature from this publisher before
    /// anything starts it (checked by <see cref="Launcher"/>). Riot's client path comes from a file under
    /// ProgramData, which any local user can create on a PC without Riot.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> PublisherBySource = new Dictionary<string, string>
    {
        ["riot"] = "Riot Games, Inc.",
        ["rockstar"] = "Rockstar Games, Inc.",
    };

    private const int MaxArgs = 16;
    private const int MaxArgLength = 512;

    public static LaunchVerdict Validate(LaunchPlan plan, DetectedGame game, SourceProbe probe)
    {
        if (!IdPatterns.IsValid(game.Source, game.ExternalId))
        {
            return LaunchVerdict.Reject($"ID '{game.ExternalId}' does not match the {game.Source} pattern");
        }

        // A game that isn't installed can only open its launcher's install page.
        if (!game.IsInstalled)
        {
            return plan switch
            {
                LaunchPlan.Uri install => ValidateInstall(install, game),

                // Battle.net has no install URI: --exec="launch CODE" opens the game's page in the app,
                // where Install is (Phase 0: for most codes it only selects the game). Same checks as a launch.
                LaunchPlan.LauncherExe exe when game.Source == SourceId.BattleNet => ValidateLauncherExe(exe, game, probe),
                _ => LaunchVerdict.Reject("a game that isn't installed can only open its install page"),
            };
        }

        return plan switch
        {
            LaunchPlan.Uri uri => ValidateUri(uri, game),
            LaunchPlan.LauncherExe exe => ValidateLauncherExe(exe, game, probe),
            LaunchPlan.PackageActivation pkg => ValidatePackage(pkg, game),
            LaunchPlan.GameExe exe => ValidateGameExe(exe, game),
            LaunchPlan.OpenLauncher open => ValidateOpenLauncher(open, game, probe),
            _ => LaunchVerdict.Reject("unknown plan type"),
        };
    }

    private static LaunchVerdict ValidateUri(LaunchPlan.Uri plan, DetectedGame game)
    {
        if (!SchemeBySource.TryGetValue(game.Source.Value, out var scheme) || plan.Scheme != scheme)
        {
            return LaunchVerdict.Reject($"scheme '{plan.Scheme}' is not allowed for {game.Source}");
        }

        var expected = game.Source.Value switch
        {
            "steam" => $"rungameid/{game.ExternalId}",
            "ubisoft" => $"launch/{game.ExternalId}",
            "amazon" => $"play/{game.ExternalId}",
            "epic" => EpicRest(game),
            "heroic" => HeroicRest(game.ExternalId),
            "lutris" => $"rungameid/{game.ExternalId}",
            _ => null,
        };

        // Play in VR: Steam's "launch in SteamVR mode" link, only for a game Steam says plays in VR too.
        if (game.Source == SourceId.Steam && game.Vr == VrSupport.Optional && plan.Rest == $"launch/{game.ExternalId}/vr")
        {
            return LaunchVerdict.Ok();
        }

        return expected is not null && plan.Rest == expected
            ? LaunchVerdict.Ok()
            : LaunchVerdict.Reject("URI does not match the expected shape for this game");
    }

    /// <summary>Heroic's launch link for "&lt;runner&gt;.&lt;app name&gt;": <c>launch?appName=&lt;app name&gt;&amp;runner=&lt;runner&gt;</c>.</summary>
    public static string? HeroicRest(string externalId)
    {
        if (!IdPatterns.IsValid(SourceId.Heroic, externalId))
        {
            return null;
        }

        var dot = externalId.IndexOf('.', StringComparison.Ordinal);
        return $"launch?appName={externalId[(dot + 1)..]}&runner={externalId[..dot]}";
    }

    private static LaunchVerdict ValidateInstall(LaunchPlan.Uri plan, DetectedGame game)
    {
        if (!SchemeBySource.TryGetValue(game.Source.Value, out var scheme) || plan.Scheme != scheme)
        {
            return LaunchVerdict.Reject($"scheme '{plan.Scheme}' is not allowed for {game.Source}");
        }

        var (expected, pattern) = game.Source.Value switch
        {
            "steam" => ($"install/{game.ExternalId}", SteamInstall()),
            "gog" => ($"openGameView/{game.ExternalId}", GogInstall()),
            "ubisoft" => ($"install/{game.ExternalId}", UbisoftInstall()),
            "epic" => (EpicInstallRest(game), EpicInstall()),
            _ => ((string?)null, (Regex?)null),
        };

        return expected is not null && pattern is not null && plan.Rest == expected && pattern.IsMatch(plan.Rest)
            ? LaunchVerdict.Ok()
            : LaunchVerdict.Reject("URI does not match the install page shape for this game");
    }

    /// <summary>The install-page URI for an owned game, or null when the source has none.</summary>
    public static LaunchPlan.Uri? InstallUri(DetectedGame game) => game.Source.Value switch
    {
        "steam" => new LaunchPlan.Uri("steam", $"install/{game.ExternalId}"),
        "gog" => new LaunchPlan.Uri("goggalaxy", $"openGameView/{game.ExternalId}"),
        "ubisoft" => new LaunchPlan.Uri("uplay", $"install/{game.ExternalId}"),
        "epic" when EpicInstallRest(game) is { } rest => new LaunchPlan.Uri("com.epicgames.launcher", rest),
        _ => null,
    };

    /// <summary>Epic install path for an owned game: namespace, item and app, each 1–64 safe characters.</summary>
    public static string? EpicInstallRest(DetectedGame game)
    {
        var ns = game.GetExtra("namespace");
        var item = game.GetExtra("itemId");
        var app = game.ExternalId;
        return ns is null || item is null || !IdPatterns.IsShortEpicPart(ns) || !IdPatterns.IsShortEpicPart(item) || !IdPatterns.IsShortEpicPart(app)
            ? null
            : $"apps/{ns}%3A{item}%3A{app}?action=install";
    }

    /// <summary>Epic launch path; each part is pattern-checked and the colons are URL-encoded.</summary>
    public static string? EpicRest(DetectedGame game)
    {
        var ns = game.GetExtra("namespace");
        var item = game.GetExtra("itemId");
        var app = game.ExternalId;
        if (ns is null || item is null || !IdPatterns.IsEpicPart(ns) || !IdPatterns.IsEpicPart(item) || !IdPatterns.IsEpicPart(app))
        {
            return null;
        }

        return $"apps/{ns}%3A{item}%3A{app}?action=launch&silent=true";
    }

    private static LaunchVerdict ValidateLauncherExe(LaunchPlan.LauncherExe plan, DetectedGame game, SourceProbe probe)
    {
        if (!LauncherExeBySource.TryGetValue(game.Source.Value, out var exeName))
        {
            return LaunchVerdict.Reject($"{game.Source} does not launch through its own executable");
        }

        var exe = WinPath.Canonicalize(plan.ExePath);
        var probed = WinPath.Canonicalize(probe.LauncherExe);
        if (exe is null || probed is null || !string.Equals(exe, probed, StringComparison.OrdinalIgnoreCase))
        {
            return LaunchVerdict.Reject("executable is not the launcher found by the probe");
        }

        if (!string.Equals(WinPath.GetFileName(exe), exeName, StringComparison.OrdinalIgnoreCase))
        {
            return LaunchVerdict.Reject($"executable must be {exeName}");
        }

        if (!ArgsAreSafe(plan.Args))
        {
            return LaunchVerdict.Reject("arguments contain control characters or quotes, or are too long");
        }

        var expected = game.Source.Value switch
        {
            "gog" => GogArgs(game),
            "battlenet" => [$"--exec=launch {game.ExternalId}"],
            "ea" => [$"origin2://game/launch?offerIds={game.ExternalId}"],
            "riot" => RiotArgs(game),
            "rockstar" => RockstarArgs(game),
            _ => null,
        };

        return expected is not null && plan.Args.SequenceEqual(expected, StringComparer.Ordinal)
            ? LaunchVerdict.Ok()
            : LaunchVerdict.Reject("arguments do not match the expected shape for this game");
    }

    /// <summary>GOG Galaxy arguments, verified by research: autostart, game ID, run command, install path.</summary>
    public static IReadOnlyList<string>? GogArgs(DetectedGame game)
    {
        var path = WinPath.Canonicalize(game.InstallPath);
        if (path is null)
        {
            return null;
        }

        return ["/launchViaAutostart", $"/gameId={game.ExternalId}", "/command=runGame", $"/path={path}"];
    }

    /// <summary>Riot Client arguments: the product and patchline from the game's ID ("valorant.live").</summary>
    public static IReadOnlyList<string>? RiotArgs(DetectedGame game)
    {
        var dot = game.ExternalId.IndexOf('.', StringComparison.Ordinal);
        return dot <= 0 || !IdPatterns.IsValid(SourceId.Riot, game.ExternalId)
            ? null
            : [$"--launch-product={game.ExternalId[..dot]}", $"--launch-patchline={game.ExternalId[(dot + 1)..]}"];
    }

    /// <summary>Rockstar Games Launcher arguments: start the title installed in this folder.</summary>
    public static IReadOnlyList<string>? RockstarArgs(DetectedGame game)
    {
        var path = WinPath.Canonicalize(game.InstallPath);
        return path is null ? null : ["-launchTitleInFolder", path];
    }

    private static LaunchVerdict ValidatePackage(LaunchPlan.PackageActivation plan, DetectedGame game)
    {
        if (game.Source != SourceId.Xbox)
        {
            return LaunchVerdict.Reject("only Xbox games activate packages");
        }

        if (!IdPatterns.IsAumid(plan.Aumid) || !plan.Aumid.StartsWith(game.ExternalId + "!", StringComparison.Ordinal))
        {
            return LaunchVerdict.Reject("AUMID does not belong to this package");
        }

        return LaunchVerdict.Ok();
    }

    /// <summary>Launcher executables "Open in launcher" may start, by source (compiled in).</summary>
    public static readonly IReadOnlyDictionary<string, string> OpenableLauncherBySource = new Dictionary<string, string>
    {
        ["steam"] = "steam.exe",
        ["gog"] = "GalaxyClient.exe",
        ["ubisoft"] = "upc.exe",
        ["ea"] = "EALauncher.exe",
        ["battlenet"] = "Battle.net.exe",
        ["amazon"] = "Amazon Games.exe",
        ["riot"] = "RiotClientServices.exe",
        ["rockstar"] = "Launcher.exe",
    };

    /// <summary>An "Open in launcher" plan for this game's source, or null when there is none (Epic, Xbox).</summary>
    public static LaunchPlan.OpenLauncher? OpenLauncherFor(DetectedGame game, SourceProbe probe) =>
        probe.LauncherExe is { } exe && ValidateOpenLauncher(new LaunchPlan.OpenLauncher(exe), game, probe).Allowed
            ? new LaunchPlan.OpenLauncher(exe)
            : null;

    private static LaunchVerdict ValidateOpenLauncher(LaunchPlan.OpenLauncher plan, DetectedGame game, SourceProbe probe)
    {
        var exe = WinPath.Canonicalize(plan.ExePath);
        var probed = WinPath.Canonicalize(probe.LauncherExe);
        if (!OpenableLauncherBySource.TryGetValue(game.Source.Value, out var name)
            || exe is null || probed is null || !string.Equals(exe, probed, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(WinPath.GetFileName(exe), name, StringComparison.OrdinalIgnoreCase))
        {
            return LaunchVerdict.Reject("not this game's launcher");
        }

        return LaunchVerdict.Ok();
    }

    private static LaunchVerdict ValidateGameExe(LaunchPlan.GameExe plan, DetectedGame game)
    {
        // Only the client passes a Battle.net game the signed-in account; started on its own, the
        // game asks the user to log in again.
        if (game.Source == SourceId.BattleNet)
        {
            return LaunchVerdict.Reject("Battle.net games start through the Battle.net client");
        }

        // Only DRM-free sources (and games the user added) start a game's own executable.
        if (game.Source != SourceId.Gog && game.Source != SourceId.Itch && game.Source != SourceId.Manual)
        {
            return LaunchVerdict.Reject($"{game.Source} games start through their launcher");
        }

        var install = WinPath.Canonicalize(game.InstallPath);
        var exe = WinPath.Canonicalize(plan.ExePath);
        var dir = WinPath.Canonicalize(plan.WorkingDirectory);
        if (install is null || exe is null || dir is null)
        {
            return LaunchVerdict.Reject("paths are not canonical");
        }

        if (!WinPath.IsUnder(exe, install) || !WinPath.IsUnder(dir, install))
        {
            return LaunchVerdict.Reject("executable must sit inside the game's install folder");
        }

        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return LaunchVerdict.Reject("only .exe files run directly");
        }

        // A game the user added runs exactly the file they picked, with no arguments.
        if (game.Source == SourceId.Manual
            && (!string.Equals(exe, WinPath.Canonicalize(game.GetExtra("exe")), StringComparison.OrdinalIgnoreCase) || plan.Args.Count != 0))
        {
            return LaunchVerdict.Reject("executable is not the file the user added");
        }

        return ArgsAreSafe(plan.Args)
            ? LaunchVerdict.Ok(needsConfirmation: true)
            : LaunchVerdict.Reject("arguments contain control characters or quotes, or are too long");
    }

    private static bool ArgsAreSafe(IReadOnlyList<string> args)
    {
        if (args.Count > MaxArgs)
        {
            return false;
        }

        foreach (var a in args)
        {
            if (a.Length > MaxArgLength || a.Any(c => c < 0x20 || c == '"' || c == 0x7f))
            {
                return false;
            }
        }

        return true;
    }
}
