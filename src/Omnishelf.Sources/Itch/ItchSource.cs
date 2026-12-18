using System.Text.Json;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Itch;

/// <summary>
/// itch.io: the itch app's own database, <c>%APPDATA%\itch\db\butler.db</c>, lists every install ("cave")
/// with its game, install folder and the executables butler found in it ("verdict"). The database is
/// read into memory and opened read-only with fixed queries on three tables (<see cref="SafeSqlite"/>);
/// its profiles table, which holds the account's API key, is never queried. itch.io games are DRM-free,
/// so a game starts from its own exe inside its install folder, after one confirm. Table layout from
/// butler's models (MIT); the code is our own. Playnite's ItchioLibrary talks to a running butler instead,
/// which a source may not do (sources never start processes).
/// </summary>
public sealed class ItchSource : SourceBase
{
    public const string DatabaseName = "itch database";

    private const string DbGlob = @"**\AppData\Roaming\itch\db\butler.db";
    private const int MaxVerdictLength = 256 * 1024;
    private const int MaxCandidates = 64;

    private const string Sql =
        "SELECT c.game_id, g.title, g.classification, l.path, c.install_folder_name, c.custom_install_folder, c.verdict " +
        "FROM caves c LEFT JOIN games g ON g.id = c.game_id LEFT JOIN install_locations l ON l.id = c.install_location_id";

    public override SourceId Id => SourceId.Itch;

    public override string DisplayName => "itch.io";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            DbGlob,
            @"**\AppData\Local\itch\itch.exe",
        ]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        var app = WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.LocalApplicationData)) is { } local ? WinPath.Combine(local, "itch") : null;
        var exe = app is null ? null : FileIfExists(host, WinPath.Combine(app, "itch.exe"));
        var db = Database(host);
        return exe is not null || db is not null ? new SourceProbe(true, app) : SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        if (Database(host) is not { } path)
        {
            return [];
        }

        ct.ThrowIfCancellationRequested();
        return Read(host.ReadAllBytes(path, SafeSqlite.MaxBytes));
    }

    /// <summary>Installed games (classification "game") with a Windows executable. Throws a FormatException when the database can't be read safely.</summary>
    public static List<DetectedGame> Read(byte[] database)
    {
        using var db = SafeSqlite.Open(database, DatabaseName);
        if (db.Tables("caves", "games", "install_locations").Count != 3)
        {
            throw new Omnishelf.Formats.FormatException($"{DatabaseName} doesn't have the expected tables");
        }

        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (gameId, title, kind, location, folderName, custom, verdict) in db.Query(Sql, r => (r.Number(0), r.Text(1), r.Text(2), r.Text(3), r.Text(4), r.Text(5), r.Text(6))))
        {
            if (gameId is not { } gid || gid <= 0 || (kind is not null && kind != "game"))
            {
                continue;
            }

            var id = gid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var install = InstallFolder(location, folderName, custom);
            if (install is null || seen.Contains(id) || Executable(verdict, install) is not { } exe)
            {
                continue;
            }

            seen.Add(id); // Only the first install of a game is shown.
            var extra = new Dictionary<string, string> { ["exe"] = exe };
            games.Add(new DetectedGame(SourceId.Itch, id, string.IsNullOrWhiteSpace(title) ? WinPath.GetFileName(install) : title.Trim(), install, extra));
        }

        return games;
    }

    /// <summary>The cave's custom folder, or its install location joined with its folder name (one plain segment).</summary>
    internal static string? InstallFolder(string? location, string? folderName, string? custom)
    {
        if (!string.IsNullOrWhiteSpace(custom))
        {
            return WinPath.Canonicalize(custom);
        }

        if (WinPath.Canonicalize(location) is not { } root || string.IsNullOrWhiteSpace(folderName) || !IsPlainSegment(folderName))
        {
            return null;
        }

        return WinPath.Canonicalize(WinPath.Combine(root, folderName));
    }

    /// <summary>
    /// The first Windows candidate in butler's verdict that is an .exe inside the install folder, as a
    /// canonical full path; null when there is none. The verdict's basePath is ignored: the folder comes
    /// from the cave itself.
    /// </summary>
    internal static string? Executable(string? verdict, string install)
    {
        if (string.IsNullOrEmpty(verdict) || verdict.Length > MaxVerdictLength)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(verdict, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("candidates", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var c in list.EnumerateArray().Take(MaxCandidates))
            {
                if (c.ValueKind != JsonValueKind.Object
                    || !c.TryGetProperty("flavor", out var flavor) || flavor.ValueKind != JsonValueKind.String || flavor.GetString() != "windows"
                    || !c.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String || p.GetString() is not { Length: > 0 and <= 400 } rel
                    || !rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    || rel.Split('/', '\\').Any(s => s.Length == 0 || s is "." or ".." || s.Contains(':', StringComparison.Ordinal)))
                {
                    continue;
                }

                var exe = WinPath.Canonicalize(WinPath.Combine(install, rel.Replace('/', '\\')));
                if (exe is not null && WinPath.IsUnder(exe, install))
                {
                    return exe;
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static bool IsPlainSegment(string name) =>
        name.Length <= 255 && name.Trim() == name && name is not "." and not ".." && name.IndexOfAny(['\\', '/', ':']) < 0 && !name.Any(char.IsControl);

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe)
    {
        var exe = game.GetExtra("exe") ?? "";
        return new LaunchPlan.GameExe(exe, [], WinPath.GetDirectoryName(exe) ?? game.InstallPath ?? "");
    }

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) => [];

    private static string? Database(IReadOnlyHost host) =>
        WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.RoamingApplicationData)) is { } roaming
            ? FileIfExists(host, WinPath.Combine(roaming, "itch", "db", "butler.db"))
            : null;
}
