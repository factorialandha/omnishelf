using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;

namespace Omnishelf.Core.Sources;

/// <summary>
/// A source that can also list games the account owns but hasn't installed, from files the launcher
/// keeps on this PC (no sign-in, no network). Runs only when the user turns on "Show games I own but
/// haven't installed", inside its own <see cref="GuardedHost"/> built from <see cref="OwnedReadPolicy"/>.
/// </summary>
public interface IOwnedGamesSource : IInstallableSource
{
    /// <summary>What the owned-games read may touch, on top of nothing: the installed scan's policy is separate.</summary>
    ReadPolicy OwnedReadPolicy { get; }

    /// <summary>Owned games; the runner drops any that are also installed and marks the rest not installed.</summary>
    IEnumerable<DetectedGame> DetectOwned(IReadOnlyHost host, SourceProbe probe, CancellationToken ct);

    /// <summary>
    /// Counts from the last owned-games read, for the detection report (for example why catalog items
    /// were skipped). Never titles, IDs or paths. Null when the source has nothing to add.
    /// </summary>
    string? OwnedNote => null;

    /// <summary>
    /// Text for a failed owned-games read that the source knows carries no user data (its own fixed
    /// messages). Null keeps the report to the exception type.
    /// </summary>
    string? DescribeOwnedFailure(Exception error) => null;
}

/// <summary>
/// A source whose games can be listed as owned but not installed (from its own local files, or from an
/// optional account sign-in), and so needs an "Install in …" action.
/// </summary>
public interface IInstallableSource
{
    /// <summary>The launcher's install page for an owned game. Data only; validated like any plan.</summary>
    LaunchPlan? PlanInstall(DetectedGame game, SourceProbe probe);
}
