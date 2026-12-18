using System.Diagnostics;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Tracking;

namespace Omnishelf.Platform.Windows;

/// <summary>Entry points into the Windows layer. The executor is only reachable wrapped in a <see cref="Launcher"/>.</summary>
public static class WindowsPlatform
{
    public static IRawHost CreateHost() => new WindowsRawHost();

    public static Launcher CreateLauncher() => new(new WindowsLaunchExecutor(), new WindowsPublisherCheck());

    public static SessionTracker CreateTracker() => new(new WindowsProcessSnapshot(), TimeProvider.System);

    /// <summary>
    /// Folders a game the user adds may never run from: Windows, our data folder
    /// (%LOCALAPPDATA%\Omnishelf), our install folder (Velopack's %LOCALAPPDATA%\OmnishelfApp, kept
    /// apart because its uninstall deletes it whole), the folder this copy runs from, and Store app packages.
    /// </summary>
    public static IReadOnlyList<string?> ForbiddenRunRoots() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omnishelf"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmnishelfApp"),
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WindowsApps"),
    ];

    /// <summary>Where a file really is, after links and junctions; null when it can't be opened or is on a share.</summary>
    public static string? FinalPathOf(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FinalPath.Of(fs.SafeFileHandle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when the file carries a mark of the web for the Internet or Restricted zone (ZoneId 3 or 4).
    /// Explorer would show SmartScreen for it; starting it ourselves doesn't, so the confirmation says so.
    /// </summary>
    public static bool IsFromInternet(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var fs = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > 4096)
            {
                return false;
            }

            using var reader = new StreamReader(fs);
            return ParseZone(reader.ReadToEnd()) is 3 or 4;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The ZoneId in a Zone.Identifier stream, or null.</summary>
    public static int? ParseZone(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var line in text.Split('\n'))
        {
            var l = line.Trim();
            if (l.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(l.AsSpan(7), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var zone))
            {
                return zone;
            }
        }

        return null;
    }

    /// <summary>Whether a process with this executable's name is running (used only to word messages).</summary>
    public static bool IsRunning(string exePath)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath));
        foreach (var p in processes)
        {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    /// <summary>The ids of running processes with this executable's name (to tell a launcher client's window from others).</summary>
    public static IReadOnlyCollection<int> ProcessIdsOf(string exePath)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath));
        var ids = new HashSet<int>();
        foreach (var p in processes)
        {
            ids.Add(p.Id);
            p.Dispose();
        }

        return ids;
    }

    /// <summary>
    /// Show a game's install folder in File Explorer. Only an existing, canonical, fully qualified
    /// folder is opened, and it is passed as one argument to explorer.exe from System32, never shell-executed.
    /// </summary>
    public static bool OpenFolder(string? path)
    {
        var folder = WinPath.Canonicalize(path);
        // explorer.exe splits its command line on commas (",/select," and friends), so refuse them.
        if (folder is null || folder.Contains(',', StringComparison.Ordinal) || !Directory.Exists(folder) || File.Exists(folder))
        {
            return false;
        }

        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var psi = new ProcessStartInfo(explorer) { UseShellExecute = false };
        psi.ArgumentList.Add(folder);
        using (Process.Start(psi))
        {
        }

        return true;
    }
}
