using Omnishelf.Core.Host;

namespace Omnishelf.Platform.Linux;

/// <summary>
/// Read-only access to a Linux PC, in the app's Windows path form: <c>/home/me</c> is <c>Z:\home\me</c>
/// (<see cref="WinPath.FromPosix"/>), so the guarded host's path rules, read policies and deny list apply
/// unchanged. There is no registry and no package list. Files open read-only; there are no write methods.
/// Wrapped in a GuardedHost before any source sees it.
/// </summary>
public sealed class LinuxRawHost : IRawHost
{
    private const int MaxEntries = 10_000;

    private static readonly EnumerationOptions ListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
    };

    /// <summary>Folders: links are skipped, so a listing never leaves the folder it was asked about.</summary>
    private static readonly EnumerationOptions DirectoryListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private readonly Func<string, string?> env;

    public LinuxRawHost()
        : this(Environment.GetEnvironmentVariable)
    {
    }

    internal LinuxRawHost(Func<string, string?> env) => this.env = env;

    public string? ReadRegistryString(RegistryHive hive, RegistryView view, string keyPath, string valueName) => null;

    public IReadOnlyList<string> ListRegistrySubKeys(RegistryHive hive, RegistryView view, string keyPath) => [];

    public bool FileExists(string path) => WinPath.ToPosix(path) is { } p && File.Exists(p);

    public bool DirectoryExists(string path) => WinPath.ToPosix(path) is { } p && Directory.Exists(p);

    public IReadOnlyList<string> ListFiles(string directory, string pattern) =>
        WinPath.ToPosix(directory) is { } p && Directory.Exists(p)
            ? [.. Directory.EnumerateFiles(p, pattern, ListOptions).Select(WinPath.FromPosix).OfType<string>().Take(MaxEntries)]
            : [];

    public IReadOnlyList<string> ListDirectories(string directory) =>
        WinPath.ToPosix(directory) is { } p && Directory.Exists(p)
            ? [.. Directory.EnumerateDirectories(p, "*", DirectoryListOptions).Select(WinPath.FromPosix).OfType<string>().Take(MaxEntries)]
            : [];

    public byte[] ReadAllBytes(string path, long maxBytes, Func<string, bool> acceptFinalPath)
    {
        ArgumentNullException.ThrowIfNull(acceptFinalPath);
        var posix = WinPath.ToPosix(path) ?? throw new ReadDeniedException($"{path} is not on the Linux drive");
        using var fs = new FileStream(posix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

        // The path the open handle really points at, after every link (threat T3), as the kernel reports it.
        var final = FinalPath(fs.SafeFileHandle);
        if (final is null || !acceptFinalPath(final))
        {
            throw new ReadDeniedException($"{path} resolves to {final ?? "an unresolvable path"}");
        }

        if (fs.Length > maxBytes)
        {
            throw new FileTooLargeException(path, fs.Length, maxBytes);
        }

        var buffer = new byte[fs.Length];
        fs.ReadExactly(buffer);
        return buffer;
    }

    /// <summary>Where an open file really is, from <c>/proc/self/fd</c>, in Z:\ form; null when that can't be read.</summary>
    internal static string? FinalPath(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        try
        {
            var link = new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget;
            return WinPath.FromPosix(link);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public long? GetFileSize(string path)
    {
        if (WinPath.ToPosix(path) is not { } p)
        {
            return null;
        }

        var fi = new FileInfo(p);
        return fi.Exists ? fi.Length : null;
    }

    /// <summary>None: no source scans whole drives on Linux.</summary>
    public IReadOnlyList<string> FixedDriveRoots() => [];

    /// <summary>
    /// XDG folders: local data is <c>$XDG_DATA_HOME</c> (<c>~/.local/share</c>), roaming is
    /// <c>$XDG_CONFIG_HOME</c> (<c>~/.config</c>). Windows-only folders (ProgramData, Program Files) are null.
    /// </summary>
    public string? GetKnownFolder(KnownFolder folder)
    {
        var home = env("HOME");
        var posix = folder switch
        {
            KnownFolder.UserProfile => home,
            KnownFolder.LocalApplicationData => Xdg("XDG_DATA_HOME", home, ".local/share"),
            KnownFolder.RoamingApplicationData => Xdg("XDG_CONFIG_HOME", home, ".config"),
            _ => null,
        };
        return WinPath.FromPosix(posix);
    }

    private string? Xdg(string name, string? home, string fallback)
    {
        var value = env(name);
        if (!string.IsNullOrEmpty(value) && value[0] == '/')
        {
            return value;
        }

        return string.IsNullOrEmpty(home) ? null : home.TrimEnd('/') + "/" + fallback;
    }

    public IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser() => [];

    public IReadOnlySet<string> FindGamePackageFamilies() => new HashSet<string>();
}
