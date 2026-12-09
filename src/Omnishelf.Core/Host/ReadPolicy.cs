namespace Omnishelf.Core.Host;

/// <summary>
/// What one source may read: file globs, folders it may list, registry key prefixes,
/// and whether it may query Windows packages or list drive roots. Anything else is refused.
/// </summary>
public sealed class ReadPolicy
{
    public IReadOnlyList<Glob> Files { get; init; } = [];
    public IReadOnlyList<Glob> Directories { get; init; } = [];
    public IReadOnlyList<RegistryPrefix> RegistryKeys { get; init; } = [];
    public bool Packages { get; init; }
    public bool DriveRoots { get; init; }

    public static ReadPolicy Create(
        IEnumerable<string>? files = null,
        IEnumerable<string>? directories = null,
        IEnumerable<RegistryPrefix>? registry = null,
        bool packages = false,
        bool driveRoots = false) => new()
        {
            Files = [.. (files ?? []).Select(p => new Glob(p))],
            Directories = [.. (directories ?? []).Select(p => new Glob(p))],
            RegistryKeys = [.. registry ?? []],
            Packages = packages,
            DriveRoots = driveRoots,
        };

    public bool AllowsFile(string canonicalPath) => Files.Any(g => g.IsMatch(canonicalPath));

    public bool AllowsDirectory(string canonicalPath) => Directories.Any(g => g.IsMatch(canonicalPath));

    public bool AllowsRegistry(RegistryHive hive, string keyPath)
    {
        var key = NormalizeKey(keyPath);
        return RegistryKeys.Any(r => r.Hive == hive && (string.Equals(key, r.Prefix, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(r.Prefix + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    internal static string NormalizeKey(string keyPath) => keyPath.Replace('/', '\\').Trim('\\');
}

public sealed record RegistryPrefix(RegistryHive Hive, string Prefix)
{
    public string Prefix { get; } = ReadPolicy.NormalizeKey(Prefix);

    public static RegistryPrefix Hkcu(string prefix) => new(RegistryHive.CurrentUser, prefix);

    public static RegistryPrefix Hklm(string prefix) => new(RegistryHive.LocalMachine, prefix);

    /// <summary>The installed-programs list, read by several sources.</summary>
    public static readonly RegistryPrefix Uninstall = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
}
