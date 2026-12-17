using System.Globalization;
using System.Text;
using Omnishelf.Core.Host;
using Omnishelf.Core.Tracking;

namespace Omnishelf.Platform.Linux;

/// <summary>
/// Running processes from <c>/proc</c>, with each one's program in Z:\ form. A Windows game under Wine or
/// Proton runs as a Wine loader, so for those the Windows path Wine gives as the command's first word is
/// used, when it is on the Z: drive (the rest of the Linux file system), which is where Steam, Heroic and
/// Lutris libraries are. Read-only: only each process's own link and command line are read.
/// </summary>
internal sealed class LinuxProcessSnapshot : IProcessSnapshot
{
    private const int MaxCmdline = 8192;

    public IReadOnlyList<RunningProcess> Capture()
    {
        var result = new List<RunningProcess>();
        IEnumerable<string> dirs;
        try
        {
            dirs = Directory.EnumerateDirectories("/proc");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var dir in dirs)
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            if (ImagePathOf(pid) is { } image)
            {
                result.Add(new RunningProcess(pid, image, null));
            }
        }

        return result;
    }

    /// <summary>The process's program in Z:\ form, or the Windows program a Wine loader runs; null when neither can be read.</summary>
    internal static string? ImagePathOf(int pid)
    {
        string? exe;
        try
        {
            exe = new FileInfo($"/proc/{pid}/exe").LinkTarget;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (exe is null)
        {
            return null;
        }

        if (IsWineLoader(exe) && WineProgram(ReadCmdline(pid)) is { } windows)
        {
            return windows;
        }

        return WinPath.FromPosix(exe);
    }

    internal static bool IsWineLoader(string exe)
    {
        var name = Path.GetFileName(exe);
        return name is "wine" or "wine64" or "wine-preloader" or "wine64-preloader";
    }

    /// <summary>The first word of a Wine command line, when it is a Z:\ path or a Linux path. Other drives (inside a prefix) aren't matched.</summary>
    internal static string? WineProgram(string? cmdline)
    {
        if (string.IsNullOrEmpty(cmdline))
        {
            return null;
        }

        var first = cmdline.Split('\0', 2)[0];
        if (first.Length > 0 && first[0] == '/')
        {
            return WinPath.FromPosix(first);
        }

        var p = WinPath.Canonicalize(first);
        return p is not null && char.ToUpperInvariant(p[0]) == WinPath.LinuxDrive ? p : null;
    }

    private static string? ReadCmdline(int pid)
    {
        try
        {
            using var fs = new FileStream($"/proc/{pid}/cmdline", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[MaxCmdline];
            var n = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Encoding.UTF8.GetString(buffer, 0, n);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
