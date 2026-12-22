using System.Runtime.CompilerServices;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources;

/// <summary>Shared plumbing: sources detect synchronously, the core consumes an async stream.</summary>
public abstract class SourceBase : ISource
{
    /// <summary>Default cap for a single launcher file.</summary>
    protected const long SmallFile = 1024 * 1024;

    public abstract SourceId Id { get; }

    public abstract string DisplayName { get; }

    public abstract ReadPolicy ReadPolicy { get; }

    public abstract SourceProbe Probe(IReadOnlyHost host);

    public async IAsyncEnumerable<DetectedGame> DetectAsync(IReadOnlyHost host, SourceProbe probe, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        foreach (var game in Detect(host, probe, ct))
        {
            ct.ThrowIfCancellationRequested();
            yield return game;
        }
    }

    protected abstract IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct);

    public virtual IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) => [];

    public abstract LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe);

    public virtual LaunchPlan? PlanOpenInLauncher(DetectedGame game, SourceProbe probe) => null;

    /// <summary>
    /// Runs a per-item parse and skips the item if its file is malformed, too large or denied, by our read policy
    /// (<see cref="ReadDeniedException"/>) or by Windows.
    /// </summary>
    protected static T? TryRead<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is Omnishelf.Formats.FormatException or IOException or UnauthorizedAccessException or FileTooLargeException)
        {
            return null;
        }
    }

    protected static string? FileIfExists(IReadOnlyHost host, string? path)
    {
        var p = WinPath.Canonicalize(path);
        return p is not null && host.FileExists(p) ? p : null;
    }
}
