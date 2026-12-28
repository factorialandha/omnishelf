using System.Globalization;
using System.Text;
using Omnishelf.Core.Host;

namespace Omnishelf.App.Services;

/// <summary>
/// The idle check's machine: one made-up Steam install with a fixed set of installed games and nothing else,
/// so the numbers don't depend on what the build machine has installed. Nothing on the real machine is read.
/// </summary>
internal sealed class IdleLibraryHost : IRawHost
{
    /// <summary>How many games the fixed library has: about a real mid-sized installed library.</summary>
    public const int Games = 60;

    private const string Root = @"C:\IdleCheck\Steam";
    private static readonly string Apps = Root + @"\steamapps";
    private readonly Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);

    public IdleLibraryHost()
    {
        Add(Root + @"\steam.exe", "MZ");
        Add(Apps + @"\libraryfolders.vdf", "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\IdleCheck\\\\Steam\"\n\t}\n}\n");
        for (var i = 1; i <= Games; i++)
        {
            var id = (100000 + i).ToString(CultureInfo.InvariantCulture);
            var name = string.Create(CultureInfo.InvariantCulture, $"Idle Game {i:000}");
            Add(
                $@"{Apps}\appmanifest_{id}.acf",
                $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"{name}\"\n\t\"SizeOnDisk\"\t\t\"1000\"\n}}\n");
        }
    }

    private void Add(string path, string text) => files[path] = Encoding.UTF8.GetBytes(text);

    public string? ReadRegistryString(RegistryHive hive, RegistryView view, string keyPath, string valueName) =>
        hive == RegistryHive.CurrentUser && keyPath.Equals(@"Software\Valve\Steam", StringComparison.OrdinalIgnoreCase)
            && valueName.Equals("SteamPath", StringComparison.OrdinalIgnoreCase) ? Root : null;

    public IReadOnlyList<string> ListRegistrySubKeys(RegistryHive hive, RegistryView view, string keyPath) => [];

    public bool FileExists(string path) => files.ContainsKey(path);

    public bool DirectoryExists(string path) => path.StartsWith(Root, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> ListFiles(string directory, string pattern)
    {
        var prefix = directory.TrimEnd('\\') + @"\";
        var (head, tail) = pattern.IndexOf('*', StringComparison.Ordinal) is var star and >= 0 ? (pattern[..star], pattern[(star + 1)..]) : (pattern, "");
        return [.. files.Keys.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && f[prefix.Length..] is var name && !name.Contains('\\', StringComparison.Ordinal)
            && name.StartsWith(head, StringComparison.OrdinalIgnoreCase) && name.EndsWith(tail, StringComparison.OrdinalIgnoreCase))];
    }

    public IReadOnlyList<string> ListDirectories(string directory) => [];

    public IReadOnlyList<(string Path, DateTimeOffset Modified)> ListFileTimes(string directory, string pattern) => [];

    public byte[] ReadAllBytes(string path, long maxBytes, Func<string, bool> acceptFinalPath)
    {
        if (!files.TryGetValue(path, out var bytes))
        {
            throw new FileNotFoundException("Not in the idle check's library.", path);
        }

        if (bytes.Length > maxBytes)
        {
            throw new FileTooLargeException(path, bytes.Length, maxBytes);
        }

        return acceptFinalPath(path) ? bytes : throw new ReadDeniedException(path);
    }

    public long? GetFileSize(string path) => files.TryGetValue(path, out var bytes) ? bytes.Length : null;

    public IReadOnlyList<string> FixedDriveRoots() => [@"C:\"];

    public string? GetKnownFolder(KnownFolder folder) => folder switch
    {
        KnownFolder.ProgramFiles => @"C:\IdleCheck\Program Files",
        KnownFolder.ProgramFilesX86 => @"C:\IdleCheck\Program Files (x86)",
        KnownFolder.ProgramData => @"C:\IdleCheck\ProgramData",
        _ => @"C:\IdleCheck\User",
    };

    public IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser() => [];

    public IReadOnlySet<string> FindGamePackageFamilies() => new HashSet<string>();
}
