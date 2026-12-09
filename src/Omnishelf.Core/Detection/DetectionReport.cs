using System.Globalization;
using System.Text;
using Omnishelf.Core.Host;

namespace Omnishelf.Core.Detection;

/// <summary>
/// A plain-text account of one detection run, for checking detection against what is really on a PC
/// (<c>Omnishelf.exe --report file.txt</c>). It lists each source's status and every game with its ID,
/// title, installed or owned, and whether its install folder exists, so ghost entries stand out. It never
/// includes paths, user names or account IDs: install folders are reduced to present or missing.
/// </summary>
public static class DetectionReport
{
    /// <param name="ownedRead">False when "Show games I own" is off and owned games weren't read: the report says so.</param>
    /// <param name="turnedOff">Launchers turned off in Settings: listed by name and not read.</param>
    public static string Build(IReadOnlyList<SourceResult> results, Func<string, bool> folderExists, DateTimeOffset now,
        IReadOnlyCollection<string>? turnedOff = null, bool ownedRead = true)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine(inv, $"Omnishelf detection report, {now.ToString("yyyy-MM-dd HH:mm zzz", inv)}");
        sb.AppendLine("It lists your launchers and the titles of the games found. Paths, user names and account IDs are left out.");
        sb.AppendLine("\"folder missing\" means the launcher lists a game whose install folder isn't there.");
        if (!ownedRead)
        {
            sb.AppendLine("Owned games: off in Settings, not read. Only installed games are listed.");
        }

        foreach (var name in turnedOff ?? [])
        {
            sb.AppendLine();
            sb.AppendLine(inv, $"== {name}: turned off in Settings, not read");
        }

        foreach (var r in results)
        {
            var installed = r.Games.Count(g => g.IsInstalled);
            var owned = r.Games.Count - installed;
            sb.AppendLine();
            sb.AppendLine(inv, $"== {r.Source.DisplayName}: {Describe(r)}");
            sb.AppendLine(inv, $"   {installed} installed, {owned} owned not installed, {r.Rejected} rejected, {r.DeniedLog.Count} reads refused, {r.Elapsed.TotalMilliseconds:0} ms");
            if (r.OwnedError is { } ownedError)
            {
                sb.AppendLine(inv, $"   owned games: failed ({ownedError})");
            }
            else if (r.OwnedNote is { } ownedNote)
            {
                sb.AppendLine(inv, $"   owned games: {ownedNote}");
            }

            foreach (var g in r.Games.OrderBy(g => !g.IsInstalled).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase))
            {
                // Only a canonical local drive path is checked: a UNC or device path from a launcher file
                // would make Windows connect to that host (and offer the user's credentials), so it is never touched.
                var local = WinPath.Canonicalize(g.InstallPath);
                var state = !g.IsInstalled
                    ? "owned"
                    : string.IsNullOrEmpty(g.InstallPath) ? "installed, no folder given"
                    : local is null ? "installed, folder not local"
                    : folderExists(local) ? "installed" : "installed, folder missing";
                var size = g.SizeBytes is { } b ? $", {b / (1024.0 * 1024 * 1024):0.0} GB" : "";
                var played = g.LastPlayed is { } t ? $", last played {t.ToString("yyyy-MM-dd", inv)}" : "";
                sb.AppendLine(inv, $"   [{state}] {g.Title} (id {g.ExternalId}{size}{played})");
            }
        }

        return sb.ToString();
    }

    private static string Describe(SourceResult r) => r.Status switch
    {
        SourceStatus.NotInstalled => "launcher not found",
        SourceStatus.Ok => r.Probe.Version is { } v ? $"ok, launcher {v}" : "ok",
        SourceStatus.TimedOut => "timed out",
        // Type only: an exception message could carry a path.
        _ => $"failed ({r.Error?.Split(':')[0] ?? "unknown"})",
    };
}
