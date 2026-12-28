using Microsoft.Win32;
using Omnishelf.Core.Host;
using Windows.ApplicationModel;
using Windows.Gaming.Preview.GamesEnumeration;
using Windows.Management.Deployment;
using CoreHive = Omnishelf.Core.Host.RegistryHive;
using CoreView = Omnishelf.Core.Host.RegistryView;
using WinHive = Microsoft.Win32.RegistryHive;
using WinView = Microsoft.Win32.RegistryView;

namespace Omnishelf.Platform.Windows;

/// <summary>
/// Read-only access to this PC. Registry keys open with KEY_READ only; files open with
/// FileAccess.Read and sharing that never blocks a launcher; there are no write methods.
/// Wrapped in a GuardedHost before any source sees it.
/// </summary>
public sealed class WindowsRawHost : IRawHost
{
    private static readonly EnumerationOptions ListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
    };

    /// <summary>Folders and file dates: links and junctions are skipped, so a listing never leaves the folder it was asked about.</summary>
    private static readonly EnumerationOptions DirectoryListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    public string? ReadRegistryString(CoreHive hive, CoreView view, string keyPath, string valueName)
    {
        using var key = Open(hive, view, keyPath);
        return key?.GetValue(valueName, null, RegistryValueOptions.None) switch
        {
            string s => s,
            int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    public IReadOnlyList<string> ListRegistrySubKeys(CoreHive hive, CoreView view, string keyPath)
    {
        using var key = Open(hive, view, keyPath);
        return key?.GetSubKeyNames() ?? [];
    }

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> ListFiles(string directory, string pattern) =>
        Directory.Exists(directory) ? [.. Directory.EnumerateFiles(directory, pattern, ListOptions).Take(10_000)] : [];

    public IReadOnlyList<string> ListDirectories(string directory) =>
        Directory.Exists(directory) ? [.. Directory.EnumerateDirectories(directory, "*", DirectoryListOptions).Take(10_000)] : [];

    public IReadOnlyList<(string Path, DateTimeOffset Modified)> ListFileTimes(string directory, string pattern) =>
        Directory.Exists(directory)
            ? [.. new DirectoryInfo(directory).EnumerateFiles(pattern, DirectoryListOptions).Take(10_000)
                .Select(f => (f.FullName, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)))]
            : [];

    public byte[] ReadAllBytes(string path, long maxBytes, Func<string, bool> acceptFinalPath)
    {
        ArgumentNullException.ThrowIfNull(acceptFinalPath);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        var final = FinalPath.Of(fs.SafeFileHandle);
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

    public long? GetFileSize(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? fi.Length : null;
    }

    public IReadOnlyList<string> FixedDriveRoots() =>
        [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName)];

    public string? GetKnownFolder(KnownFolder folder) => folder switch
    {
        KnownFolder.ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        KnownFolder.LocalApplicationData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        KnownFolder.RoamingApplicationData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        KnownFolder.UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        KnownFolder.ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        KnownFolder.ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        _ => null,
    };

    public IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser()
    {
        // Packages exist only on Windows; elsewhere (the headless UI tests) WinRT isn't even loaded.
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var result = new List<InstalledPackage>();
        var pm = new PackageManager();

        // Empty user SID means the current user; no elevation needed.
        foreach (var p in pm.FindPackagesForUser(string.Empty))
        {
            try
            {
                var appIds = new List<string>();
                foreach (var entry in p.GetAppListEntries())
                {
                    var aumid = entry.AppUserModelId;
                    var bang = aumid.IndexOf('!', StringComparison.Ordinal);
                    if (bang > 0)
                    {
                        appIds.Add(aumid[(bang + 1)..]);
                    }
                }

                string? location = null;
                try
                {
                    location = p.InstalledLocation?.Path;
                }
                catch (IOException)
                {
                    // Package on a drive that is not connected.
                }

                result.Add(new InstalledPackage(
                    p.Id.FamilyName,
                    p.Id.FullName,
                    location,
                    p.DisplayName,
                    appIds,
                    p.IsFramework,
                    p.IsResourcePackage,
                    p.SignatureKind == PackageSignatureKind.Store)
                {
                    LogoPath = null, // Logos come later through the package API, never by reading WindowsApps.
                });
            }
#pragma warning disable CA1031 // One broken package must not hide the rest.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        return result;
    }

    /// <summary>
    /// The game list Game Bar uses (Windows.Gaming.Preview.GamesEnumeration), checked on a real PC to work
    /// from an unpackaged app. Only entries Windows or the user confirmed count ("Candidate" is every Start
    /// menu app), and only their package family names are kept: desktop entries (exe paths Game Mode saw)
    /// are play history, not an install list. Entries for uninstalled games have no display info; reading
    /// it throws, so it is never read. Blocks for at most 5 s, so call it off the UI thread (sources' Detect
    /// runs on the scan worker); on a timeout the call is cancelled so a hung Game Bar service can't pile up
    /// one pending call per rescan.
    /// </summary>
    public IReadOnlySet<string> FindGamePackageFamilies()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
        {
            return result;
        }

        IReadOnlyList<GameListEntry> entries;
        try
        {
            var op = GameList.FindAllAsync();
            var task = op.AsTask();
            if (!task.Wait(TimeSpan.FromSeconds(5)))
            {
                op.Cancel();
                return result;
            }

            entries = task.Result;
        }
#pragma warning disable CA1031 // Missing on older Windows, or refused: the other Xbox signals still work.
        catch (Exception)
#pragma warning restore CA1031
        {
            return result;
        }

        foreach (var entry in entries)
        {
            try
            {
                if (entry.Category is not (GameListCategory.ConfirmedBySystem or GameListCategory.ConfirmedByUser))
                {
                    continue;
                }

                if (entry.Properties.TryGetValue("PackageFamilyName", out var value) && value is string family
                    && family.Length is > 0 and <= 255)
                {
                    result.Add(family);
                }

                if (result.Count >= 5000)
                {
                    break;
                }
            }
#pragma warning disable CA1031 // One broken entry must not hide the rest.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        return result;
    }

    private static RegistryKey? Open(CoreHive hive, CoreView view, string keyPath)
    {
        var winHive = hive == CoreHive.CurrentUser ? WinHive.CurrentUser : WinHive.LocalMachine;
        var winView = view switch
        {
            CoreView.Registry32 => WinView.Registry32,
            CoreView.Registry64 => WinView.Registry64,
            _ => WinView.Default,
        };

        using var baseKey = RegistryKey.OpenBaseKey(winHive, winView);
        return baseKey.OpenSubKey(keyPath, writable: false);
    }
}
