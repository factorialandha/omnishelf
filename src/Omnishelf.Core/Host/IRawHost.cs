namespace Omnishelf.Core.Host;

/// <summary>
/// Unrestricted, read-only access to the machine. Implemented by the platform layer and
/// by test fakes. Sources never see this type: they get an <see cref="IReadOnlyHost"/>
/// that enforces their <see cref="ReadPolicy"/>.
/// </summary>
public interface IRawHost
{
    string? ReadRegistryString(RegistryHive hive, RegistryView view, string keyPath, string valueName);

    IReadOnlyList<string> ListRegistrySubKeys(RegistryHive hive, RegistryView view, string keyPath);

    bool FileExists(string path);

    bool DirectoryExists(string path);

    /// <summary>Lists entries directly inside <paramref name="directory"/> matching a simple * pattern.</summary>
    IReadOnlyList<string> ListFiles(string directory, string pattern);

    IReadOnlyList<string> ListDirectories(string directory);

    /// <summary>
    /// The files directly inside <paramref name="directory"/> matching a simple * pattern, with when each was last
    /// changed. Taken from the folder's listing: no file is opened.
    /// </summary>
    IReadOnlyList<(string Path, DateTimeOffset Modified)> ListFileTimes(string directory, string pattern);

    /// <summary>
    /// Reads a whole file, opened read-only with sharing that never blocks the launcher. After opening and
    /// before reading, the host resolves the handle's final path (after symlinks, junctions and mount points)
    /// and passes it to <paramref name="acceptFinalPath"/>; when that returns false nothing is read.
    /// </summary>
    /// <exception cref="FileTooLargeException">The file is bigger than <paramref name="maxBytes"/>.</exception>
    /// <exception cref="ReadDeniedException">The final path was refused, or could not be resolved to a local path.</exception>
    byte[] ReadAllBytes(string path, long maxBytes, Func<string, bool> acceptFinalPath);

    long? GetFileSize(string path);

    /// <summary>Fixed drive roots, such as C:\.</summary>
    IReadOnlyList<string> FixedDriveRoots();

    /// <summary>A known folder such as ProgramData or LocalApplicationData.</summary>
    string? GetKnownFolder(KnownFolder folder);

    IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser();

    /// <summary>
    /// Package family names that Windows itself counts as games for the current user (the game list Game
    /// Bar uses: entries confirmed by the system or the user). Read-only; empty where the API is missing.
    /// </summary>
    IReadOnlySet<string> FindGamePackageFamilies();
}

public enum KnownFolder
{
    ProgramData,
    LocalApplicationData,
    RoamingApplicationData,
    UserProfile,
    ProgramFilesX86,
    ProgramFiles,
}

public sealed class FileTooLargeException(string path, long size, long max)
    : IOException($"File is {size} bytes, over the {max} byte cap: {path}");
