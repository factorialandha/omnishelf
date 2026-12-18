using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Launch;

/// <summary>
/// How to start a game, as typed data. There is no free-form command line: the core checks a
/// plan with <see cref="LaunchPlanValidator"/> and then runs it without a shell (threat T1).
/// </summary>
public abstract record LaunchPlan
{
    private protected LaunchPlan() { }

    /// <summary>Hand a URI to its registered launcher. The scheme must be on the compiled-in list.</summary>
    public sealed record Uri(string Scheme, string Rest) : LaunchPlan
    {
        public override string ToString() => $"{Scheme}://{Rest}";
    }

    /// <summary>Run the launcher's own executable, found by the source's probe, with an argument list.</summary>
    public sealed record LauncherExe(string ExePath, IReadOnlyList<string> Args) : LaunchPlan
    {
        public override string ToString() => $"{ExePath} [{string.Join(", ", Args)}]";
    }

    /// <summary>Open a launcher's own window with no arguments ("Open in launcher" after a failed start).</summary>
    public sealed record OpenLauncher(string ExePath) : LaunchPlan
    {
        public override string ToString() => $"open {ExePath}";
    }

    /// <summary>Activate a Windows app package by its AUMID (Xbox and Microsoft Store).</summary>
    public sealed record PackageActivation(string Aumid) : LaunchPlan
    {
        public override string ToString() => $"activate {Aumid}";
    }

    /// <summary>
    /// Run a DRM-free game's own executable from inside its install folder. The UI shows the
    /// full path and asks once before the first launch.
    /// </summary>
    public sealed record GameExe(string ExePath, IReadOnlyList<string> Args, string WorkingDirectory) : LaunchPlan
    {
        public override string ToString() => $"{ExePath} [{string.Join(", ", Args)}]";
    }
}

/// <summary>The result of checking a plan. A rejected plan never runs.</summary>
public sealed record LaunchVerdict(bool Allowed, string? Reason, bool NeedsConfirmation = false)
{
    public static LaunchVerdict Ok(bool needsConfirmation = false) => new(true, null, needsConfirmation);

    public static LaunchVerdict Reject(string reason) => new(false, reason);
}

/// <summary>
/// A plan that passed <see cref="LaunchPlanValidator"/> (and the user's confirm, where one is
/// needed). Only <see cref="Launcher"/> can create one, so an executor cannot be handed an
/// unchecked plan by any other code path.
/// </summary>
public sealed class ValidatedPlan
{
    internal ValidatedPlan(LaunchPlan plan) => Plan = plan;

    public LaunchPlan Plan { get; }

    public override string ToString() => Plan.ToString();
}

/// <summary>
/// Checks who signed a launcher's executable. Implemented by the platform layer (Authenticode).
/// </summary>
public interface IPublisherCheck
{
    /// <summary>
    /// Opens the file so nobody can write, rename or delete it, then verifies its signature fresh (no
    /// cache). Returns the open handle when the signature is valid and its subject O or CN is exactly
    /// <paramref name="publisher"/>, else null. The caller holds it until the process has started.
    /// </summary>
    IDisposable? HoldIfSignedBy(string exePath, string publisher);
}

/// <summary>Runs a validated plan. Implemented by the platform layer.</summary>
public interface ILaunchExecutor
{
    Task ExecuteAsync(ValidatedPlan plan, CancellationToken ct);
}

/// <summary>Parts of the Steam client Omnishelf can open, each with one fixed link.</summary>
public enum SteamClientPart
{
    /// <summary>Steam Big Picture (steam://open/bigpicture).</summary>
    BigPicture,

    /// <summary>SteamVR, Steam's own VR app (steam://rungameid/250820).</summary>
    SteamVr,
}

/// <summary>Validates, then executes. The only path from a source's data to a new process.</summary>
/// <param name="publishers">
/// Checks launcher signatures for sources in <see cref="LaunchPlanValidator.PublisherBySource"/>. Without
/// one, those launchers are refused (fail closed).
/// </param>
public sealed class Launcher(ILaunchExecutor executor, IPublisherCheck? publishers = null)
{
    /// <summary>
    /// Opens a part of the Steam client (Big Picture, SteamVR) by its fixed link. Nothing from a scan goes
    /// into the link; Steam must have been found on this PC.
    /// </summary>
    public async Task<LaunchVerdict> OpenSteamAsync(SteamClientPart part, SourceProbe steam, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(steam);
        if (!steam.Installed)
        {
            return LaunchVerdict.Reject("Steam isn't installed");
        }

        LaunchPlan plan = part switch
        {
            SteamClientPart.BigPicture => new LaunchPlan.Uri("steam", "open/bigpicture"),
            SteamClientPart.SteamVr => new LaunchPlan.Uri("steam", "rungameid/250820"),
            _ => throw new ArgumentOutOfRangeException(nameof(part)),
        };
        // No validator here on purpose: the link is one of two compiled-in literals, chosen by enum; nothing
        // from a scan or the user reaches it. ValidatedPlan stays internal to Core.
        await executor.ExecuteAsync(new ValidatedPlan(plan), ct).ConfigureAwait(false);
        return LaunchVerdict.Ok();
    }

    public async Task<LaunchVerdict> LaunchAsync(LaunchPlan plan, DetectedGame game, SourceProbe probe, bool userConfirmed = false, CancellationToken ct = default)
    {
        var verdict = LaunchPlanValidator.Validate(plan, game, probe);
        if (!verdict.Allowed || (verdict.NeedsConfirmation && !userConfirmed))
        {
            return verdict;
        }

        // A launcher that lives where another local user could plant it (Riot's ProgramData list) runs
        // only when its exe is signed by its publisher.
        var exe = plan switch
        {
            LaunchPlan.LauncherExe l => l.ExePath,
            LaunchPlan.OpenLauncher o => o.ExePath,
            _ => null,
        };
        IDisposable? hold = null;
        if (exe is not null && LaunchPlanValidator.PublisherBySource.TryGetValue(game.Source.Value, out var publisher)
            && (hold = publishers?.HoldIfSignedBy(exe, publisher)) is null)
        {
            return LaunchVerdict.Reject($"the launcher isn't signed by {publisher}");
        }

        // The file stays open without write or delete sharing until the process has started, so it
        // can't be swapped between the check and the start.
        using (hold)
        {
            await executor.ExecuteAsync(new ValidatedPlan(plan), ct).ConfigureAwait(false);
        }

        return verdict;
    }
}
