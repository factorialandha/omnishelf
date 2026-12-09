using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Manual;

/// <summary>A game the user added by picking its .exe.</summary>
public sealed record ManualEntry(string Id, string Title, string ExePath);

/// <summary>
/// "Added by you": games the user picked with the file picker, kept in the library database. It may
/// only check that those exact files still exist (each path is a literal glob; paths can't hold '*').
/// A game runs exactly its file, with no arguments, after the usual first-run confirmation.
/// </summary>
public sealed class ManualSource : SourceBase
{
    private readonly IReadOnlyList<ManualEntry> entries;

    public ManualSource(IEnumerable<ManualEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        this.entries = [.. entries.Where(e => IdPatterns.IsValid(SourceId.Manual, e.Id) && WinPath.Canonicalize(e.ExePath) is not null)];
        ReadPolicy = ReadPolicy.Create(files: this.entries.Select(e => WinPath.Canonicalize(e.ExePath)!));
    }

    public override SourceId Id => SourceId.Manual;

    public override string DisplayName => "Added by you";

    public override ReadPolicy ReadPolicy { get; }

    public override SourceProbe Probe(IReadOnlyHost host) => new(Installed: true);

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (FileIfExists(host, e.ExePath) is { } exe && WinPath.GetDirectoryName(exe) is { } folder)
            {
                yield return new DetectedGame(SourceId.Manual, e.Id, e.Title, folder, new Dictionary<string, string> { ["exe"] = exe });
            }
        }
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe)
    {
        ArgumentNullException.ThrowIfNull(game);
        var exe = game.GetExtra("exe") ?? "";
        return new LaunchPlan.GameExe(exe, [], WinPath.GetDirectoryName(exe) ?? "");
    }

    /// <summary>A title from the file name ("hollow_knight.exe" becomes "hollow knight"); the user can rename it.</summary>
    public static string TitleFor(string exePath)
    {
        var name = WinPath.GetFileName(exePath);
        name = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        name = name.Replace('_', ' ').Trim();
        return name.Length == 0 ? "Game" : name;
    }
}
