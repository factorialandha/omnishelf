using Omnishelf.Core.Host;

namespace Omnishelf.Core.Launch;

/// <summary>
/// Which files a user may add as a game ("Added by you"). Checked when the file is picked and again,
/// on its final path, before every launch, since a folder can become a junction later.
/// </summary>
public static class ManualExe
{
    /// <summary>
    /// Why <paramref name="path"/> can't be added or run, or null when it can. <paramref name="forbiddenRoots"/>
    /// are folders nothing may run from: Windows, our own install and data folder, and WindowsApps.
    /// </summary>
    public static string? Refusal(string? path, IEnumerable<string?> forbiddenRoots)
    {
        ArgumentNullException.ThrowIfNull(forbiddenRoots);
        if (WinPath.Canonicalize(path) is not { } exe)
        {
            return "Pick a file on this PC's own drives.";
        }

        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return "Only programs (.exe files) can be added.";
        }

        if (WinPath.GetDirectoryName(exe) is not { } folder || WinPath.GetDirectoryName(folder) is null)
        {
            return "Programs straight in a drive's top folder can't be added. Pick the game's own file in its folder.";
        }

        if (DenyList.IsDenied(exe))
        {
            return "Omnishelf doesn't run files from that folder.";
        }

        foreach (var root in forbiddenRoots)
        {
            if (WinPath.Canonicalize(root) is { } r && (WinPath.IsUnder(exe, r) || string.Equals(exe, r, StringComparison.OrdinalIgnoreCase)))
            {
                return "Omnishelf doesn't run programs from Windows' own folders or from its own folder.";
            }
        }

        return null;
    }
}
