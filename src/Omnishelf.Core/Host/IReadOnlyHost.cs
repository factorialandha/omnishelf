namespace Omnishelf.Core.Host;

/// <summary>
/// The only way a source reaches the machine. Same shape as <see cref="IRawHost"/> but every
/// call is checked against the source's <see cref="ReadPolicy"/> and the global deny list,
/// and there are no write methods at all.
/// </summary>
public interface IReadOnlyHost
{
    string? ReadRegistryString(RegistryHive hive, RegistryView view, string keyPath, string valueName);
    IReadOnlyList<string> ListRegistrySubKeys(RegistryHive hive, RegistryView view, string keyPath);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    IReadOnlyList<string> ListFiles(string directory, string pattern);
    IReadOnlyList<string> ListDirectories(string directory);

    /// <summary>
    /// The files directly inside <paramref name="directory"/> matching a simple * pattern, with when each was last
    /// changed. Taken from the folder's listing: no file is opened.
    /// </summary>
    IReadOnlyList<(string Path, DateTimeOffset Modified)> ListFileTimes(string directory, string pattern);

    /// <summary>Reads a file as UTF-8 text, capped at <paramref name="maxBytes"/>.</summary>
    string ReadAllText(string path, long maxBytes);
    byte[] ReadAllBytes(string path, long maxBytes);
    long? GetFileSize(string path);
    IReadOnlyList<string> FixedDriveRoots();
    string? GetKnownFolder(KnownFolder folder);
    IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser();
    IReadOnlySet<string> FindGamePackageFamilies();
}

/// <summary>Thrown when a source tries to read something outside its policy. Always a bug.</summary>
public sealed class ReadDeniedException(string what) : UnauthorizedAccessException($"Read denied by policy: {what}");
