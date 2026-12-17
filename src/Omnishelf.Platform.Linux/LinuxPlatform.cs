using System.Diagnostics;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Tracking;

namespace Omnishelf.Platform.Linux;

/// <summary>Entry points into the Linux layer, the same shape as the Windows one. Paths in and out are in Z:\ form.</summary>
public static class LinuxPlatform
{
    public static IRawHost CreateHost() => new LinuxRawHost();

    public static Launcher CreateLauncher() => new(new LinuxLaunchExecutor(), new LinuxPublisherCheck());

    public static SessionTracker CreateTracker() => new(new LinuxProcessSnapshot(), TimeProvider.System);

    /// <summary>Folders a game the user adds may never run from: system folders, our data folder and the folder this copy runs from.</summary>
    public static IReadOnlyList<string?> ForbiddenRunRoots()
    {
        var host = new LinuxRawHost();
        var data = host.GetKnownFolder(KnownFolder.LocalApplicationData);
        return
        [
            WinPath.FromPosix("/usr"),
            WinPath.FromPosix("/bin"),
            WinPath.FromPosix("/sbin"),
            WinPath.FromPosix("/etc"),
            WinPath.FromPosix("/proc"),
            WinPath.FromPosix("/sys"),
            WinPath.FromPosix("/dev"),
            data is null ? null : WinPath.Combine(data, "Omnishelf"),
            WinPath.FromPosix(AppContext.BaseDirectory),
        ];
    }

    /// <summary>Where a file really is, after links, in Z:\ form; null when it can't be opened.</summary>
    public static string? FinalPathOf(string path)
    {
        if (WinPath.ToPosix(path) is not { } posix)
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(posix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return LinuxRawHost.FinalPath(fs.SafeFileHandle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Linux files carry no mark of the web.</summary>
    public static bool IsFromInternet(string path) => false;

    /// <summary>Whether a process with this program's name is running (used only to word messages).</summary>
    public static bool IsRunning(string exePath) => ProcessIdsOf(exePath).Count > 0;

    /// <summary>The ids of running processes with this program's name.</summary>
    public static IReadOnlyCollection<int> ProcessIdsOf(string exePath)
    {
        var name = Path.GetFileNameWithoutExtension(WinPath.GetFileName(exePath));
        var ids = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName(name))
        {
            ids.Add(p.Id);
            p.Dispose();
        }

        return ids;
    }

    /// <summary>Shows a folder in the desktop's file manager. Only an existing, canonical folder, as one argument to xdg-open.</summary>
    public static bool OpenFolder(string? path)
    {
        var posix = WinPath.ToPosix(path);
        if (posix is null || !Directory.Exists(posix))
        {
            return false;
        }

        try
        {
            LinuxLaunchExecutor.Start("xdg-open", [posix], null);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
