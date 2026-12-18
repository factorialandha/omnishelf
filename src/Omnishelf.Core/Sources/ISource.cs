using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;

namespace Omnishelf.Core.Sources;

/// <summary>
/// One launcher. A source detects and describes games; it never starts a process,
/// writes a file or opens a network connection. The core owns every side effect.
/// </summary>
public interface ISource
{
    SourceId Id { get; }

    /// <summary>Human-readable name for the Sources panel.</summary>
    string DisplayName { get; }

    /// <summary>
    /// What this source may read. The core wraps the machine in a <see cref="GuardedHost"/>
    /// built from this policy before calling any other member.
    /// </summary>
    ReadPolicy ReadPolicy { get; }

    SourceProbe Probe(IReadOnlyHost host);

    IAsyncEnumerable<DetectedGame> DetectAsync(IReadOnlyHost host, SourceProbe probe, CancellationToken ct);

    IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe);

    /// <summary>Data only. The core validates it with <see cref="LaunchPlanValidator"/> and runs it.</summary>
    LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe);

    LaunchPlan? PlanOpenInLauncher(DetectedGame game, SourceProbe probe);
}
