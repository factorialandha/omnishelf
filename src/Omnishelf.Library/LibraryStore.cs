using System.Globalization;
using Microsoft.Data.Sqlite;
using Omnishelf.Core.Sources;

namespace Omnishelf.Library;

/// <summary>A game's identity across scans: its source and the source's own ID.</summary>
public readonly record struct GameKey(SourceId Source, string ExternalId)
{
    public static GameKey Of(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return new(game.Source, game.ExternalId);
    }
}

/// <summary>One game's choices in a settings file: favourite, hidden and the user's own title (null leaves it).</summary>
public sealed record GameChoice(GameKey Key, bool Favourite, bool Hidden, string? Title);

/// <summary>A game the user added by picking an .exe.</summary>
public sealed record ManualGame(string Id, string Title, string ExePath);

/// <summary>What Omnishelf itself has recorded for a game.</summary>
public sealed record GameStats(TimeSpan Played, int Sessions, DateTimeOffset? LastPlayed, bool Hidden, bool Favourite = false)
{
    /// <summary>The title the user gave the game, if any.</summary>
    public string? CustomTitle { get; init; }

    /// <summary>The user's own cover image (a file Omnishelf wrote), if any.</summary>
    public string? CustomCover { get; init; }

    /// <summary>When a scan first found the game on this PC.</summary>
    public DateTimeOffset? FirstSeen { get; init; }

    /// <summary>When Omnishelf first saw the game played (its earliest session).</summary>
    public DateTimeOffset? FirstPlayed { get; init; }

    /// <summary>The user picked this copy for Play, over the same game's copies from other launchers.</summary>
    public bool PlayCopy { get; init; }
}

/// <summary>
/// The local library database (SQLite, one file per user). Holds games seen in scans, the user's
/// hide choices, and play sessions from <see cref="Core.Tracking.SessionTracker"/>. Every statement
/// is parameterised; nothing from a launcher file is ever spliced into SQL.
/// </summary>
public sealed class LibraryStore : IDisposable
{
    /// <summary>Bump with a new step in <see cref="Migrate"/>; never edit an old step.</summary>
    internal const int SchemaVersion = 7;

    /// <summary>How many pre-migration backups to keep next to the database.</summary>
    internal const int BackupsKept = 3;

    private const int SqliteCorrupt = 11;
    private const int SqliteNotADb = 26;

    private readonly SqliteConnection db;

    private LibraryStore(SqliteConnection db) => this.db = db;

    /// <summary>Set when the file was unreadable and was moved aside; playtime history starts again.</summary>
    public string? RecoveredFrom { get; private set; }

    /// <summary>
    /// Open or create the database at <paramref name="path"/>, upgrading its schema. Before an upgrade
    /// the old file is copied to <c>backups\</c> (the newest <see cref="BackupsKept"/> are kept). A
    /// corrupt file is renamed to <c>library.corrupt-*.db</c> and a fresh one is created.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file was written by a newer Omnishelf.</exception>
    public static LibraryStore Open(string path)
    {
        var full = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(folder);
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = full,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        try
        {
            return OpenConnection(connection, wal: true, backupFolder: Path.Combine(folder, "backups"));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteCorrupt or SqliteNotADb)
        {
            var aside = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(full)}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}.db");
            File.Move(full, aside);
            foreach (var extra in new[] { full + "-wal", full + "-shm" })
            {
                if (File.Exists(extra))
                {
                    File.Move(extra, aside + extra[full.Length..]);
                }
            }

            var store = OpenConnection(connection, wal: true, backupFolder: null);
            store.RecoveredFrom = aside;
            return store;
        }
    }

    /// <summary>A private in-memory database, for tests.</summary>
    internal static LibraryStore OpenInMemory() =>
        OpenConnection(new SqliteConnectionStringBuilder { DataSource = ":memory:", Pooling = false }.ToString(), wal: false, backupFolder: null);

    private static LibraryStore OpenConnection(string connectionString, bool wal, string? backupFolder)
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        try
        {
            Exec(db, wal ? "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;" : "PRAGMA foreign_keys=ON;");
            Migrate(db, backupFolder);
            return new LibraryStore(db);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    internal int UserVersion => Convert.ToInt32(Scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);

    private static void Migrate(SqliteConnection db, string? backupFolder)
    {
        using var get = db.CreateCommand();
        get.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(get.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
        {
            throw new InvalidOperationException($"The library was written by a newer Omnishelf (schema {version}).");
        }

        if (version == SchemaVersion)
        {
            return;
        }

        if (version > 0 && backupFolder is not null)
        {
            Backup(db, backupFolder, version);
        }

        using var tx = db.BeginTransaction();
        if (version < 1)
        {
            Exec(db, """
                CREATE TABLE games (
                    source      TEXT NOT NULL,
                    external_id TEXT NOT NULL,
                    title       TEXT NOT NULL,
                    install_path TEXT,
                    first_seen  TEXT NOT NULL,
                    last_seen   TEXT NOT NULL,
                    hidden      INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (source, external_id)
                ) WITHOUT ROWID;
                CREATE TABLE sessions (
                    id          INTEGER PRIMARY KEY,
                    source      TEXT NOT NULL,
                    external_id TEXT NOT NULL,
                    started     TEXT NOT NULL,
                    ended       TEXT NOT NULL,
                    seconds     INTEGER NOT NULL CHECK (seconds >= 0),
                    FOREIGN KEY (source, external_id) REFERENCES games (source, external_id) ON DELETE CASCADE
                );
                CREATE INDEX sessions_by_game ON sessions (source, external_id);
                """, tx);
        }

        if (version < 2)
        {
            // The executable the user agreed to run for a DRM-free game; asked again if it changes.
            Exec(db, "ALTER TABLE games ADD COLUMN confirmed_exe TEXT;", tx);
        }

        if (version < 3)
        {
            // Games the user starred, shown under Favourites.
            Exec(db, "ALTER TABLE games ADD COLUMN favourite INTEGER NOT NULL DEFAULT 0;", tx);
        }

        if (version < 4)
        {
            // Small user settings, such as "Show games I own but haven't installed".
            Exec(db, "CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;", tx);
        }

        if (version < 5)
        {
            // Games the user added by picking an .exe ("Added by you").
            Exec(db, "CREATE TABLE manual_games (id TEXT PRIMARY KEY, title TEXT NOT NULL, exe_path TEXT NOT NULL, added TEXT NOT NULL) WITHOUT ROWID;", tx);
        }

        if (version < 6)
        {
            // The user's own title and cover image for a game (a file in our art folder).
            Exec(db, "ALTER TABLE games ADD COLUMN custom_title TEXT; ALTER TABLE games ADD COLUMN custom_cover TEXT;", tx);
        }

        if (version < 7)
        {
            // The copy the user picked for Play when a game is in several launchers.
            Exec(db, "ALTER TABLE games ADD COLUMN play_copy INTEGER NOT NULL DEFAULT 0;", tx);
        }

        Exec(db, $"PRAGMA user_version = {SchemaVersion};", tx);
        tx.Commit();
    }

    /// <summary>Record the games a scan found. New games are added; known ones get a fresh title, path and last-seen time.</summary>
    public void SyncDetected(IEnumerable<DetectedGame> games, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(games);
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO games (source, external_id, title, install_path, first_seen, last_seen)
            VALUES ($source, $id, $title, $path, $now, $now)
            ON CONFLICT (source, external_id) DO UPDATE
            SET title = excluded.title, install_path = excluded.install_path, last_seen = excluded.last_seen;
            """;
        var source = cmd.Parameters.Add("$source", SqliteType.Text);
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        var title = cmd.Parameters.Add("$title", SqliteType.Text);
        var path = cmd.Parameters.Add("$path", SqliteType.Text);
        cmd.Parameters.AddWithValue("$now", Stamp(now));
        foreach (var g in games)
        {
            source.Value = g.Source.Value;
            id.Value = g.ExternalId;
            title.Value = g.Title;
            path.Value = (object?)g.InstallPath ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>The games the user added, oldest first.</summary>
    public IReadOnlyList<ManualGame> ManualGames()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, title, exe_path FROM manual_games ORDER BY added, id;";
        using var r = cmd.ExecuteReader();
        var list = new List<ManualGame>();
        while (r.Read())
        {
            list.Add(new ManualGame(r.GetString(0), r.GetString(1), r.GetString(2)));
        }

        return list;
    }

    /// <summary>Add a game the user picked. The caller has checked the path (ManualSource.CheckExe).</summary>
    public void AddManualGame(ManualGame game, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(game);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO manual_games (id, title, exe_path, added) VALUES ($id, $title, $exe, $now);";
        cmd.Parameters.AddWithValue("$id", game.Id);
        cmd.Parameters.AddWithValue("$title", game.Title);
        cmd.Parameters.AddWithValue("$exe", game.ExePath);
        cmd.Parameters.AddWithValue("$now", Stamp(now));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Remove a game the user added, with its playtime.</summary>
    public void RemoveManualGame(string id)
    {
        using var tx = db.BeginTransaction();
        foreach (var sql in new[]
        {
            "DELETE FROM sessions WHERE source = 'manual' AND external_id = $id;",
            "DELETE FROM games WHERE source = 'manual' AND external_id = $id;",
            "DELETE FROM manual_games WHERE id = $id;",
        })
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>Copy the database with VACUUM INTO before a migration, keeping the newest few copies.</summary>
    private static void Backup(SqliteConnection db, string folder, int version)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"library-v{version}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.db");
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "VACUUM INTO $target;";
            cmd.Parameters.AddWithValue("$target", target);
            cmd.ExecuteNonQuery();
        }

        foreach (var old in new DirectoryInfo(folder).GetFiles("library-v*.db").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(BackupsKept))
        {
            old.Delete();
        }
    }

    /// <summary>What the user agreed to run directly for this game (a ConfirmedRun key: canonical exe and arguments), if any.</summary>
    public string? ConfirmedExe(GameKey key)
    {
        using var cmd = Command("SELECT confirmed_exe FROM games WHERE source = $source AND external_id = $id;", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Remember what the user agreed to run directly for this game (a ConfirmedRun key).</summary>
    public void SetConfirmedExe(GameKey key, string exePath)
    {
        using var cmd = Command("UPDATE games SET confirmed_exe = $exe WHERE source = $source AND external_id = $id;", key);
        cmd.Parameters.AddWithValue("$exe", exePath);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Hide or show a game (for example a Store app the Xbox rules let through).</summary>
    public void SetHidden(GameKey key, bool hidden)
    {
        using var cmd = Command("UPDATE games SET hidden = $hidden WHERE source = $source AND external_id = $id;", key);
        cmd.Parameters.AddWithValue("$hidden", hidden ? 1 : 0);
        if (cmd.ExecuteNonQuery() == 0)
        {
            throw new KeyNotFoundException($"No game {key.Source}/{key.ExternalId} in the library.");
        }
    }

    /// <summary>Star or unstar a game (Favourites).</summary>
    public void SetFavourite(GameKey key, bool favourite)
    {
        using var cmd = Command("UPDATE games SET favourite = $favourite WHERE source = $source AND external_id = $id;", key);
        cmd.Parameters.AddWithValue("$favourite", favourite ? 1 : 0);
        if (cmd.ExecuteNonQuery() == 0)
        {
            throw new KeyNotFoundException($"No game {key.Source}/{key.ExternalId} in the library.");
        }
    }

    /// <summary>
    /// Pick the copy Play uses among one game's copies (<paramref name="copies"/>), or null to let Play
    /// choose again. Clears the pick on every other copy, in one transaction.
    /// </summary>
    public void SetPlayCopy(GameKey? chosen, IReadOnlyCollection<GameKey> copies)
    {
        ArgumentNullException.ThrowIfNull(copies);
        using var tx = db.BeginTransaction();
        foreach (var key in copies)
        {
            using var clear = Command("UPDATE games SET play_copy = 0 WHERE source = $source AND external_id = $id;", key);
            clear.Transaction = tx;
            clear.ExecuteNonQuery();
        }

        if (chosen is { } c)
        {
            using var set = Command("UPDATE games SET play_copy = 1 WHERE source = $source AND external_id = $id;", c);
            set.Transaction = tx;
            if (set.ExecuteNonQuery() == 0)
            {
                throw new KeyNotFoundException($"No game {c.Source}/{c.ExternalId} in the library.");
            }
        }

        tx.Commit();
    }

    /// <summary>Give a game the user's own title, or null to go back to the launcher's.</summary>
    public void SetCustomTitle(GameKey key, string? title) => SetText(key, "custom_title", title);

    /// <summary>Give a game the user's own cover (a file Omnishelf wrote), or null to go back to the default art.</summary>
    public void SetCustomCover(GameKey key, string? file) => SetText(key, "custom_cover", file);

    private void SetText(GameKey key, string column, string? value)
    {
        // The column name is one of two constants above, never input.
        using var cmd = Command($"UPDATE games SET {column} = $value WHERE source = $source AND external_id = $id;", key);
        cmd.Parameters.AddWithValue("$value", (object?)value ?? DBNull.Value);
        if (cmd.ExecuteNonQuery() == 0)
        {
            throw new KeyNotFoundException($"No game {key.Source}/{key.ExternalId} in the library.");
        }
    }

    /// <summary>A stored setting, or null when it was never set.</summary>
    public string? GetSetting(string key)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Applies an imported settings file in one transaction, so a failure leaves nothing half-done.
    /// Choices for games not in the library are left out. Returns how many games' choices were applied.
    /// </summary>
    public int ImportChoices(IReadOnlyDictionary<string, string> settings, IEnumerable<GameChoice> games)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(games);
        using var tx = db.BeginTransaction();
        foreach (var (key, value) in settings)
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.ExecuteNonQuery();
        }

        using var update = db.CreateCommand();
        update.Transaction = tx;
        update.CommandText = """
            UPDATE games SET favourite = $favourite, hidden = $hidden, custom_title = COALESCE($title, custom_title)
            WHERE source = $source AND external_id = $id;
            """;
        var favourite = update.Parameters.Add("$favourite", SqliteType.Integer);
        var hidden = update.Parameters.Add("$hidden", SqliteType.Integer);
        var title = update.Parameters.Add("$title", SqliteType.Text);
        var source = update.Parameters.Add("$source", SqliteType.Text);
        var id = update.Parameters.Add("$id", SqliteType.Text);
        var applied = 0;
        foreach (var g in games)
        {
            favourite.Value = g.Favourite ? 1 : 0;
            hidden.Value = g.Hidden ? 1 : 0;
            title.Value = (object?)g.Title ?? DBNull.Value;
            source.Value = g.Key.Source.Value;
            id.Value = g.Key.ExternalId;
            applied += update.ExecuteNonQuery();
        }

        tx.Commit();
        return applied;
    }

    /// <summary>
    /// Store one play session, or, when the session that started then is already stored (saved while the game
    /// was still running), its new end. Zero-length or backwards sessions are ignored.
    /// </summary>
    public void AddSession(GameKey key, DateTimeOffset started, DateTimeOffset ended)
    {
        if (ended <= started)
        {
            return;
        }

        using var cmd = Command("""
            UPDATE sessions SET ended = $ended, seconds = $seconds
            WHERE source = $source AND external_id = $id AND started = $started;
            INSERT INTO sessions (source, external_id, started, ended, seconds)
            SELECT $source, $id, $started, $ended, $seconds
            WHERE changes() = 0 AND EXISTS (SELECT 1 FROM games WHERE source = $source AND external_id = $id);
            """, key);
        cmd.Parameters.AddWithValue("$started", Stamp(started));
        cmd.Parameters.AddWithValue("$ended", Stamp(ended));
        cmd.Parameters.AddWithValue("$seconds", (long)(ended - started).TotalSeconds);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Playtime, session count, last played, and the hidden and favourite flags for every known game.</summary>
    public IReadOnlyDictionary<GameKey, GameStats> Stats()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT g.source, g.external_id, g.hidden,
                   COALESCE(SUM(s.seconds), 0), COUNT(s.id), MAX(s.ended), g.favourite, g.custom_title, g.custom_cover, g.first_seen, MIN(s.started), g.play_copy
            FROM games g LEFT JOIN sessions s ON s.source = g.source AND s.external_id = g.external_id
            GROUP BY g.source, g.external_id;
            """;
        var result = new Dictionary<GameKey, GameStats>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = new GameKey(new SourceId(r.GetString(0)), r.GetString(1));
            result[key] = new GameStats(
                TimeSpan.FromSeconds(r.GetInt64(3)),
                r.GetInt32(4),
                r.IsDBNull(5) || !DateTimeOffset.TryParse(r.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last) ? null : last,
                r.GetInt64(2) != 0,
                r.GetInt64(6) != 0)
            {
                CustomTitle = r.IsDBNull(7) ? null : r.GetString(7),
                CustomCover = r.IsDBNull(8) ? null : r.GetString(8),
                FirstSeen = DateTimeOffset.TryParse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen) ? seen : null,
                FirstPlayed = !r.IsDBNull(10) && DateTimeOffset.TryParse(r.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var first) ? first : null,
                PlayCopy = r.GetInt64(11) != 0,
            };
        }

        return result;
    }

    public void Dispose() => db.Dispose();

    private SqliteCommand Command(string sql, GameKey key)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$source", key.Source.Value);
        cmd.Parameters.AddWithValue("$id", key.ExternalId);
        return cmd;
    }

    private object? Scalar(string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static void Exec(SqliteConnection db, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Stamp(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
