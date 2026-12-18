using Omnishelf.Core.Host;

namespace Omnishelf.Core.Sources;

/// <summary>Something the core watches so it can rescan one source when it changes.</summary>
public abstract record WatchTarget
{
    private WatchTarget() { }

    public sealed record Folder(string Path, string Filter) : WatchTarget;
    public sealed record RegistryKey(RegistryHive Hive, string KeyPath) : WatchTarget;
    public sealed record Packages : WatchTarget;
}
