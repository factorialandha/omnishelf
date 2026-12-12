using System.Runtime.InteropServices;
using System.Text;
using SQLitePCL;

namespace Omnishelf.Sources;

/// <summary>
/// A launcher's SQLite database, opened from bytes held in memory (the bytes come through the guarded
/// host; SQLite never opens a file). Hardened after security review: read-only deserialize,
/// defensive mode, untrusted schema, no extensions, no attached databases, a step budget, length limits,
/// and only fixed queries written in this app. Used by GOG Galaxy, Amazon Games and itch.io.
/// </summary>
public sealed class SafeSqlite : IDisposable
{
    public const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>VM steps allowed across all queries before SQLite is told to stop.</summary>
    public const long MaxSteps = 10_000_000;

    private const int StepsPerCallback = 1000;
    private const int MaxRows = 50_000;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Lock InitLock = new();
    private static bool initialised;

    private readonly string name;
    private readonly sqlite3 db;
    private GCHandle pin;
    private long steps;

    private SafeSqlite(string name, sqlite3 db, GCHandle pin)
    {
        this.name = name;
        this.db = db;
        this.pin = pin;
    }

    /// <summary>
    /// Opens <paramref name="database"/> read-only. <paramref name="name"/> goes into error messages
    /// ("Galaxy database"), which must never carry data from the file.
    /// Throws <see cref="Omnishelf.Formats.FormatException"/> when the bytes can't be opened safely.
    /// </summary>
    public static SafeSqlite Open(byte[] database, string name)
    {
        if (database.Length is 0 or > MaxBytes)
        {
            throw new Omnishelf.Formats.FormatException($"{name} is empty or too large");
        }

        database = WithoutWal(database);
        EnsureInitialised();
        var pin = GCHandle.Alloc(database, GCHandleType.Pinned);
        sqlite3? db = null;
        try
        {
            Check(raw.sqlite3_open_v2(":memory:", out db, raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE | raw.SQLITE_OPEN_NOMUTEX, null), name, "open");
            Harden(db, name);

            // Read-only, and SQLite neither frees nor resizes our buffer.
            Check(raw.sqlite3_deserialize(db, "main", pin.AddrOfPinnedObject(), database.Length, database.Length, raw.SQLITE_DESERIALIZE_READONLY), name, "load");

            var result = new SafeSqlite(name, db, pin);
            raw.sqlite3_progress_handler(db, StepsPerCallback, _ => (result.steps += StepsPerCallback) > MaxSteps ? 1 : 0, null);
            return result;
        }
        catch
        {
            db?.Dispose();
            pin.Free();
            throw;
        }
    }

    /// <summary>Which of <paramref name="names"/> exist as real tables (not views).</summary>
    public HashSet<string> Tables(params string[] names)
    {
        var all = Query("SELECT name FROM sqlite_schema WHERE type = 'table'", r => r.Text(0));
        return all.OfType<string>().Where(n => names.Contains(n, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Column names of a table that <see cref="Tables"/> found. <paramref name="table"/> must be a fixed name from this app.</summary>
    public HashSet<string> Columns(string table)
    {
        if (!table.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new ArgumentException("Table names are fixed identifiers.", nameof(table));
        }

        return Query($"SELECT name FROM pragma_table_info('{table}')", r => r.Text(0)).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Runs one fixed query and maps each row. Caps rows at 50,000.</summary>
    public List<T> Query<T>(string sql, Func<Row, T> map)
    {
        Check(raw.sqlite3_prepare_v2(db, sql, out var stmt), name, "query");
        using (stmt)
        {
            var rows = new List<T>();
            while (true)
            {
                var rc = raw.sqlite3_step(stmt);
                if (rc == raw.SQLITE_DONE)
                {
                    return rows;
                }

                Check(rc == raw.SQLITE_ROW ? raw.SQLITE_OK : rc, name, "query");
                if (rows.Count >= MaxRows)
                {
                    throw new Omnishelf.Formats.FormatException($"{name} has too many rows");
                }

                rows.Add(map(new Row(stmt)));
            }
        }
    }

    public void Dispose()
    {
        db.Dispose();
        if (pin.IsAllocated)
        {
            pin.Free();
        }
    }

    /// <summary>
    /// Galaxy keeps its database in WAL mode (header bytes 18 and 19 are 2), which an in-memory
    /// copy can't open. A copy marked as rollback-journal reads the same pages. Rows the launcher hasn't
    /// checkpointed yet live in the -wal file and are missed until it does.
    /// </summary>
    internal static byte[] WithoutWal(byte[] database)
    {
        if (database.Length < 100 || (database[18] != 2 && database[19] != 2))
        {
            return database;
        }

        var copy = (byte[])database.Clone();
        copy[18] = 1;
        copy[19] = 1;
        return copy;
    }

    private static void EnsureInitialised()
    {
        lock (InitLock)
        {
            if (!initialised)
            {
                Batteries_V2.Init();
                initialised = true;
            }
        }
    }

    private static void Harden(sqlite3 db, string name)
    {
        // Defensive: no writes to the schema or shadow tables, even through a crafted file.
        Check(raw.sqlite3_db_config(db, raw.SQLITE_DBCONFIG_DEFENSIVE, 1, out _), name, "defensive");
        Check(raw.sqlite3_db_config(db, raw.SQLITE_DBCONFIG_TRUSTED_SCHEMA, 0, out _), name, "trusted_schema");
        Check(raw.sqlite3_db_config(db, raw.SQLITE_DBCONFIG_ENABLE_LOAD_EXTENSION, 0, out _), name, "extensions");
        Check(raw.sqlite3_exec(db, "PRAGMA trusted_schema = OFF"), name, "trusted_schema");

        // No string or blob over 1 MB, a small SQL and expression budget; the database itself is capped above.
        raw.sqlite3_limit(db, raw.SQLITE_LIMIT_LENGTH, 1024 * 1024);
        raw.sqlite3_limit(db, raw.SQLITE_LIMIT_SQL_LENGTH, 4096);
        raw.sqlite3_limit(db, raw.SQLITE_LIMIT_EXPR_DEPTH, 32);
        raw.sqlite3_limit(db, raw.SQLITE_LIMIT_ATTACHED, 0);
    }

    private static void Check(int rc, string name, string what)
    {
        if (rc != raw.SQLITE_OK)
        {
            // The SQLite message names no file (there is none) and carries no data.
            throw new Omnishelf.Formats.FormatException($"{name}: {what} failed ({rc})");
        }
    }

    public readonly struct Row(sqlite3_stmt stmt)
    {
        public string? Text(int column)
        {
            if (raw.sqlite3_column_type(stmt, column) == raw.SQLITE_NULL)
            {
                return null;
            }

            var bytes = raw.sqlite3_column_blob(stmt, column);
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Some titles were written as Windows-1252 (a lone 0xAE for the registered sign).
                return Encoding.Latin1.GetString(bytes);
            }
        }

        public long? Number(int column) =>
            raw.sqlite3_column_type(stmt, column) == raw.SQLITE_INTEGER ? raw.sqlite3_column_int64(stmt, column) : null;
    }
}
