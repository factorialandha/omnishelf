using Microsoft.Data.Sqlite;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class OpenLauncherTests
{
    private static readonly SourceProbe SteamProbe = new(true, @"C:\Steam", @"C:\Steam\steam.exe");
    private static readonly DetectedGame Dota = new(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");

    [Fact]
    public void Open_in_launcher_uses_the_probed_client()
    {
        var plan = LaunchPlanValidator.OpenLauncherFor(Dota, SteamProbe);
        Assert.NotNull(plan);
        Assert.Equal(@"C:\Steam\steam.exe", plan!.ExePath);
        Assert.True(LaunchPlanValidator.Validate(plan, Dota, SteamProbe).Allowed);
    }

    [Theory]
    [InlineData(@"C:\Steam\evil.exe")]
    [InlineData(@"C:\Other\steam.exe")]
    [InlineData(@"C:\Steam\..\Steam\steam.exe\..\cmd.exe")]
    public void Open_in_launcher_rejects_anything_but_the_probed_client(string exe)
    {
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.OpenLauncher(exe), Dota, SteamProbe).Allowed);
    }

    [Fact]
    public void Open_in_launcher_rejects_a_probe_with_the_wrong_file_name()
    {
        var probe = new SourceProbe(true, @"C:\Steam", @"C:\Steam\cmd.exe");
        Assert.Null(LaunchPlanValidator.OpenLauncherFor(Dota, probe));
    }

    [Fact]
    public void Sources_without_a_client_executable_have_no_open_in_launcher()
    {
        var game = new DetectedGame(SourceId.Xbox, "Microsoft.Game_8wekyb3d8bbwe", "Game", @"C:\XboxGames\Game");
        Assert.Null(LaunchPlanValidator.OpenLauncherFor(game, new SourceProbe(true, null, @"C:\Steam\steam.exe")));
        Assert.Null(LaunchPlanValidator.OpenLauncherFor(Dota, SourceProbe.NotInstalled));
    }
}

public sealed class LibraryStoreV2Tests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 21, 20, 0, 0, TimeSpan.Zero);
    private static readonly DetectedGame Dota = new(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-store-").FullName;

    private string DbPath => Path.Combine(folder, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void Confirmed_exe_round_trips()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        Assert.Null(store.ConfirmedExe(GameKey.Of(Dota)));
        store.SetConfirmedExe(GameKey.Of(Dota), @"C:\Games\dota2.exe");
        Assert.Equal(@"C:\Games\dota2.exe", store.ConfirmedExe(GameKey.Of(Dota)));
    }

    [Fact]
    public void Version_1_file_is_backed_up_then_upgraded_and_keeps_history()
    {
        WriteVersion1(DbPath);

        using (var store = LibraryStore.Open(DbPath))
        {
            Assert.Equal(LibraryStore.SchemaVersion, store.UserVersion);
            Assert.Equal(TimeSpan.FromMinutes(30), store.Stats()[GameKey.Of(Dota)].Played);
            Assert.False(store.Stats()[GameKey.Of(Dota)].Favourite);
            store.SetFavourite(GameKey.Of(Dota), true);
            Assert.Null(store.RecoveredFrom);
        }

        var backup = Assert.Single(Directory.GetFiles(Path.Combine(folder, "backups"), "library-v1-*.db"));
        using var check = new SqliteConnection($"Data Source={backup};Pooling=False");
        check.Open();
        using var cmd = check.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public void Current_file_opens_without_a_backup()
    {
        using (LibraryStore.Open(DbPath))
        {
        }

        using (LibraryStore.Open(DbPath))
        {
        }

        Assert.False(Directory.Exists(Path.Combine(folder, "backups")));
    }

    [Fact]
    public void Corrupt_file_is_moved_aside_and_a_fresh_library_starts()
    {
        File.WriteAllBytes(DbPath, Enumerable.Repeat((byte)0x5A, 8192).ToArray());

        using var store = LibraryStore.Open(DbPath);
        Assert.NotNull(store.RecoveredFrom);
        Assert.True(File.Exists(store.RecoveredFrom));
        Assert.Empty(store.Stats());
    }

    [Fact]
    public void Newer_schema_is_refused_and_left_untouched()
    {
        using (var db = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {LibraryStore.SchemaVersion + 1};";
            cmd.ExecuteNonQuery();
        }

        Assert.Throws<InvalidOperationException>(() => LibraryStore.Open(DbPath));
        Assert.Single(Directory.GetFiles(folder, "*.db"));
    }

    private static void WriteVersion1(string path)
    {
        using var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE games (source TEXT NOT NULL, external_id TEXT NOT NULL, title TEXT NOT NULL, install_path TEXT,
                first_seen TEXT NOT NULL, last_seen TEXT NOT NULL, hidden INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (source, external_id)) WITHOUT ROWID;
            CREATE TABLE sessions (id INTEGER PRIMARY KEY, source TEXT NOT NULL, external_id TEXT NOT NULL,
                started TEXT NOT NULL, ended TEXT NOT NULL, seconds INTEGER NOT NULL CHECK (seconds >= 0),
                FOREIGN KEY (source, external_id) REFERENCES games (source, external_id) ON DELETE CASCADE);
            CREATE INDEX sessions_by_game ON sessions (source, external_id);
            INSERT INTO games VALUES ('steam', '570', 'Dota 2', 'C:\Steam\steamapps\common\dota 2 beta', '2026-11-21T20:00:00.0000000+00:00', '2026-11-21T20:00:00.0000000+00:00', 0);
            INSERT INTO sessions (source, external_id, started, ended, seconds) VALUES ('steam', '570', '2026-11-21T20:00:00.0000000+00:00', '2026-11-21T20:30:00.0000000+00:00', 1800);
            PRAGMA user_version = 1;
            """;
        cmd.ExecuteNonQuery();
    }
}
