using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Amazon;

/// <summary>
/// Amazon Games: the client keeps its installs in <c>%LOCALAPPDATA%\Amazon Games\Data\Games\Sql\GameInstallInfo.sqlite</c>
/// (table <c>DbSet</c>: Id, ProductTitle, InstallDirectory, Installed). The database is read into memory and
/// opened read-only with one fixed query (<see cref="SafeSqlite"/>). Games start with
/// <c>amazon-games://play/&lt;id&gt;</c>, so the client passes the signed-in account. File layout as in
/// Playnite's AmazonGamesLibrary (MIT); the code is our own. The client's other data stays denied.
/// </summary>
public sealed class AmazonSource : SourceBase
{
    public const string DatabaseName = "Amazon Games database";

    private const string InstallDbGlob = @"**\AppData\Local\Amazon Games\Data\Games\Sql\GameInstallInfo.sqlite";
    private static readonly string[] Columns = ["Id", "ProductTitle", "InstallDirectory", "Installed"];

    private const string Sql = "SELECT Id, ProductTitle, InstallDirectory FROM DbSet WHERE Installed = 1";

    public override SourceId Id => SourceId.Amazon;

    public override string DisplayName => "Amazon Games";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"**\AppData\Local\Amazon Games\App\Amazon Games.exe",
            InstallDbGlob,
        ],
        directories:
        [
            @"**\AppData\Local\Amazon Games\Data\Games\Sql",
        ]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        if (Root(host) is not { } root)
        {
            return SourceProbe.NotInstalled;
        }

        var exe = FileIfExists(host, WinPath.Combine(root, "App", "Amazon Games.exe"));
        var db = FileIfExists(host, Database(root));
        return exe is not null || db is not null ? new SourceProbe(true, WinPath.Combine(root, "App"), exe) : SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        if (Root(host) is not { } root || FileIfExists(host, Database(root)) is not { } path)
        {
            return [];
        }

        ct.ThrowIfCancellationRequested();
        return Read(host.ReadAllBytes(path, SafeSqlite.MaxBytes));
    }

    /// <summary>Installed games from the client's install database. Throws a FormatException when it can't be read safely.</summary>
    public static List<DetectedGame> Read(byte[] database)
    {
        using var db = SafeSqlite.Open(database, DatabaseName);
        if (!db.Tables("DbSet").Contains("DbSet") || !Columns.All(db.Columns("DbSet").Contains))
        {
            throw new Omnishelf.Formats.FormatException($"{DatabaseName} doesn't have the expected table");
        }

        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, title, dir) in db.Query(Sql, r => (r.Text(0), r.Text(1), r.Text(2))))
        {
            var install = WinPath.Canonicalize(dir);
            if (id is null || !IdPatterns.IsValid(SourceId.Amazon, id) || !seen.Add(id) || install is null)
            {
                continue;
            }

            games.Add(new DetectedGame(SourceId.Amazon, id, string.IsNullOrWhiteSpace(title) ? WinPath.GetFileName(install) : title.Trim(), install));
        }

        return games;
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.Uri("amazon-games", $"play/{game.ExternalId}");

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) =>
        probe.InstallRoot is { } app && WinPath.GetDirectoryName(app) is { } root
            ? [new WatchTarget.Folder(WinPath.Combine(root, "Data", "Games", "Sql"), "GameInstallInfo.sqlite*")]
            : [];

    private static string? Root(IReadOnlyHost host) =>
        WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.LocalApplicationData)) is { } local ? WinPath.Combine(local, "Amazon Games") : null;

    private static string Database(string root) => WinPath.Combine(root, "Data", "Games", "Sql", "GameInstallInfo.sqlite");
}
