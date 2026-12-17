using System.Globalization;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Lutris;

/// <summary>
/// Lutris (Linux): its games database, <c>pga.db</c> (native or Flatpak), lists every game it installed, with
/// Wine, Proton or native runners, and the clients of other stores (Battle.net, EA app, Ubisoft Connect) set up
/// in it. Opened read-only from memory with one fixed query (<see cref="SafeSqlite"/>). Lutris keeps playtime
/// and last played there too. Games start through Lutris's own <c>lutris:rungameid/N</c> link.
/// Written for this project from the database's tables; no Lutris code is used.
/// </summary>
public sealed class LutrisSource : SourceBase
{
    public const string DatabaseName = "Lutris database";

    /// <summary>Lutris's data folders under the home folder: the native app's, then the Flatpak's.</summary>
    internal static readonly string[] DataRoots =
    [
        ".local/share/lutris",
        ".var/app/net.lutris.Lutris/data/lutris",
    ];

    private static readonly string[] RequiredColumns = ["id", "name", "directory", "installed", "lastplayed", "playtime"];

    private const string Sql =
        "SELECT id, name, directory, installed, lastplayed, CAST(COALESCE(playtime, 0) * 60 AS INTEGER) FROM games";

    public override SourceId Id => SourceId.Lutris;

    public override string DisplayName => "Lutris";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"Z:\**\lutris\pga.db",
        ]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.UserProfile)) is not { } home || char.ToUpperInvariant(home[0]) != WinPath.LinuxDrive)
        {
            return SourceProbe.NotInstalled;
        }

        foreach (var relative in DataRoots)
        {
            if (WinPath.Canonicalize(WinPath.Combine(home, relative.Split('/'))) is { } root && FileIfExists(host, WinPath.Combine(root, "pga.db")) is not null)
            {
                return new SourceProbe(true, root);
            }
        }

        return SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var db = WinPath.Combine(probe.InstallRoot!, "pga.db");
        ct.ThrowIfCancellationRequested();
        return Read(host.ReadAllBytes(db, SafeSqlite.MaxBytes));
    }

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        probe.InstallRoot is null ? [] : [new WatchTarget.Folder(probe.InstallRoot, "pga.db")];

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.Uri("lutris", $"rungameid/{game.ExternalId}");

    /// <summary>Installed games, with playtime and last played. Throws a FormatException when the database can't be read safely.</summary>
    public static List<DetectedGame> Read(byte[] database)
    {
        using var db = SafeSqlite.Open(database, DatabaseName);
        var columns = db.Columns("games");
        if (!RequiredColumns.All(columns.Contains))
        {
            throw new Omnishelf.Formats.FormatException($"{DatabaseName} doesn't have the expected columns");
        }

        var games = new List<DetectedGame>();
        foreach (var (id, name, directory, installed, lastPlayed, minutes) in db.Query(Sql, r => (r.Number(0), r.Text(1), r.Text(2), r.Number(3), r.Number(4), r.Number(5))))
        {
            if (id is not { } gid || gid <= 0 || installed != 1 || TitleSanitizer.Clean(name) is not { } title)
            {
                continue;
            }

            var game = new DetectedGame(SourceId.Lutris, gid.ToString(CultureInfo.InvariantCulture), title, directory is ['/', ..] ? WinPath.FromPosix(directory) : null)
            {
                LastPlayed = lastPlayed is > 0 and < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed.Value) : null,
                PlaytimeMinutes = minutes is > 0 and < int.MaxValue ? (int)minutes.Value : null,
            };
            games.Add(game);
        }

        return games;
    }
}
