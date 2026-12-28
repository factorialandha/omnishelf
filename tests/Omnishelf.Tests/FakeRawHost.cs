using System.Text;
using Omnishelf.Core.Host;

namespace Omnishelf.Tests;

/// <summary>An in-memory Windows machine: registry, files and packages. Paths use Windows rules.</summary>
public sealed class FakeRawHost : IRawHost
{
    private readonly Dictionary<string, Dictionary<string, string>> registry = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<KnownFolder, string> knownFolders = new()
    {
        [KnownFolder.ProgramData] = @"C:\ProgramData",
        [KnownFolder.ProgramFiles] = @"C:\Program Files",
        [KnownFolder.ProgramFilesX86] = @"C:\Program Files (x86)",
        [KnownFolder.LocalApplicationData] = @"C:\Users\Player\AppData\Local",
        [KnownFolder.RoamingApplicationData] = @"C:\Users\Player\AppData\Roaming",
        [KnownFolder.UserProfile] = @"C:\Users\Player",
    };

    public List<InstalledPackage> Packages { get; } = [];

    public List<string> Drives { get; } = [@"C:\"];

    /// <summary>Every file path that was read, so tests can prove denied files were never touched.</summary>
    public List<string> FilesRead { get; } = [];

    public FakeRawHost Reg(RegistryHive hive, string key, string name, string value, RegistryView view = RegistryView.Registry64)
    {
        var k = Key(hive, view, key);
        if (!registry.TryGetValue(k, out var values))
        {
            registry[k] = values = new(StringComparer.OrdinalIgnoreCase);
        }

        values[name] = value;
        return this;
    }

    public FakeRawHost File(string path, string text) => File(path, Encoding.UTF8.GetBytes(text));

    public FakeRawHost File(string path, byte[] bytes)
    {
        files[path] = bytes;
        for (var dir = Parent(path); dir is not null; dir = Parent(dir))
        {
            directories.Add(dir);
        }

        return this;
    }

    public FakeRawHost Dir(string path)
    {
        for (var dir = path; dir is not null; dir = Parent(dir))
        {
            directories.Add(dir);
        }

        return this;
    }

    public string? ReadRegistryString(RegistryHive hive, RegistryView view, string keyPath, string valueName) =>
        registry.TryGetValue(Key(hive, view, keyPath), out var v) && v.TryGetValue(valueName, out var s) ? s : null;

    /// <summary>How many times subkeys were listed (the watcher's poll), to check nothing is read mid-game.</summary>
    public int RegistryReads => Volatile.Read(ref registryReads);

    private int registryReads;

    public IReadOnlyList<string> ListRegistrySubKeys(RegistryHive hive, RegistryView view, string keyPath)
    {
        Interlocked.Increment(ref registryReads);
        var prefix = Key(hive, view, keyPath) + "\\";
        return [.. registry.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..].Split('\\')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public bool FileExists(string path) => files.ContainsKey(path);

    public bool DirectoryExists(string path) => directories.Contains(path);

    public IReadOnlyList<string> ListFiles(string directory, string pattern)
    {
        var glob = new Glob(directory.TrimEnd('\\') + "\\" + pattern);
        return [.. files.Keys.Where(f => string.Equals(Parent(f), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && glob.IsMatch(f))];
    }

    /// <summary>When a file was last changed; files without an entry have no date to give.</summary>
    public Dictionary<string, DateTimeOffset> Modified { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<(string Path, DateTimeOffset Modified)> ListFileTimes(string directory, string pattern) =>
        [.. ListFiles(directory, pattern).Where(Modified.ContainsKey).Select(f => (f, Modified[f]))];

    public IReadOnlyList<string> ListDirectories(string directory) =>
        [.. directories.Where(d => string.Equals(Parent(d), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))];

    /// <summary>Symlinks: reading the key opens the value, as a link or junction would on Windows.</summary>
    public Dictionary<string, string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files that are there but that Windows won't let this user read.</summary>
    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public byte[] ReadAllBytes(string path, long maxBytes, Func<string, bool> acceptFinalPath)
    {
        if (Unreadable.Contains(path))
        {
            throw new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
        }

        var final = Links.TryGetValue(path, out var target) ? target : path;
        if (!files.TryGetValue(final, out var b))
        {
            throw new FileNotFoundException(path);
        }

        if (!acceptFinalPath(final))
        {
            throw new ReadDeniedException($"{path} resolves to {final}");
        }

        path = final;

        if (b.Length > maxBytes)
        {
            throw new FileTooLargeException(path, b.Length, maxBytes);
        }

        FilesRead.Add(path);
        return b;
    }

    public long? GetFileSize(string path) => files.TryGetValue(path, out var b) ? b.Length : null;

    public IReadOnlyList<string> FixedDriveRoots() => Drives;

    public string? GetKnownFolder(KnownFolder folder) => knownFolders.GetValueOrDefault(folder);

    public IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser() => Packages;

    /// <summary>What Windows' game list would confirm as games.</summary>
    public HashSet<string> GameFamilies { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> FindGamePackageFamilies() => GameFamilies;

    private static string Key(RegistryHive hive, RegistryView view, string key)
    {
        var v = view == RegistryView.Default ? RegistryView.Registry64 : view;
        return $"{hive}:{v}:{key.Replace('/', '\\').Trim('\\')}";
    }

    private static string? Parent(string path) => WinPath.GetDirectoryName(path) is { } p && p != path ? p : null;
}
