using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class LibraryStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 21, 20, 0, 0, TimeSpan.Zero);
    private static readonly DetectedGame Dota = new(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
    private static readonly DetectedGame Witcher = new(SourceId.Gog, "1207658924", "The Witcher", @"C:\GOG Games\Witcher");

    [Fact]
    public void New_database_is_at_the_current_schema()
    {
        using var store = LibraryStore.OpenInMemory();
        Assert.Equal(LibraryStore.SchemaVersion, store.UserVersion);
        Assert.Empty(store.Stats());
    }

    [Fact]
    public void Sessions_add_up_and_set_last_played()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota, Witcher], T0);
        store.AddSession(GameKey.Of(Dota), T0, T0.AddMinutes(30));
        store.AddSession(GameKey.Of(Dota), T0.AddHours(2), T0.AddHours(3));

        var stats = store.Stats();
        Assert.Equal(TimeSpan.FromMinutes(90), stats[GameKey.Of(Dota)].Played);
        Assert.Equal(2, stats[GameKey.Of(Dota)].Sessions);
        Assert.Equal(T0.AddHours(3), stats[GameKey.Of(Dota)].LastPlayed);
        Assert.Equal(T0, stats[GameKey.Of(Dota)].FirstPlayed);
        Assert.Null(stats[GameKey.Of(Witcher)].LastPlayed);
        Assert.Null(stats[GameKey.Of(Witcher)].FirstPlayed);
    }

    [Fact]
    public void Saving_a_session_again_moves_its_end_instead_of_adding_another()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota, Witcher], T0);
        store.AddSession(GameKey.Of(Witcher), T0, T0.AddMinutes(1));
        store.AddSession(GameKey.Of(Dota), T0, T0.AddMinutes(5));
        store.AddSession(GameKey.Of(Dota), T0, T0.AddMinutes(30));

        var stats = store.Stats();
        Assert.Equal(TimeSpan.FromMinutes(30), stats[GameKey.Of(Dota)].Played);
        Assert.Equal(1, stats[GameKey.Of(Dota)].Sessions);
        Assert.Equal(TimeSpan.FromMinutes(1), stats[GameKey.Of(Witcher)].Played);
    }

    [Fact]
    public void Rescan_updates_title_and_keeps_history()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        store.AddSession(GameKey.Of(Dota), T0, T0.AddMinutes(10));
        store.SyncDetected([Dota with { Title = "Dota 2 (renamed)" }], T0.AddDays(1));
        Assert.Equal(TimeSpan.FromMinutes(10), store.Stats()[GameKey.Of(Dota)].Played);
    }

    [Fact]
    public void Hidden_flag_round_trips_and_unknown_games_throw()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        store.SetHidden(GameKey.Of(Dota), true);
        Assert.True(store.Stats()[GameKey.Of(Dota)].Hidden);
        Assert.Throws<KeyNotFoundException>(() => store.SetHidden(GameKey.Of(Witcher), true));
    }

    [Fact]
    public void Favourite_round_trips_and_is_independent_of_hidden()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        Assert.False(store.Stats()[GameKey.Of(Dota)].Favourite);
        store.SetFavourite(GameKey.Of(Dota), true);
        store.SetHidden(GameKey.Of(Dota), true);
        Assert.True(store.Stats()[GameKey.Of(Dota)].Favourite);
        store.SetFavourite(GameKey.Of(Dota), false);
        Assert.False(store.Stats()[GameKey.Of(Dota)].Favourite);
        Assert.True(store.Stats()[GameKey.Of(Dota)].Hidden);
        Assert.Throws<KeyNotFoundException>(() => store.SetFavourite(GameKey.Of(Witcher), true));
    }

    [Fact]
    public void One_copy_is_picked_for_play_and_picking_another_or_none_clears_it()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota, Witcher], T0);
        var copies = new[] { GameKey.Of(Dota), GameKey.Of(Witcher) };
        store.SetPlayCopy(GameKey.Of(Dota), copies);
        Assert.True(store.Stats()[GameKey.Of(Dota)].PlayCopy);
        store.SetPlayCopy(GameKey.Of(Witcher), copies);
        Assert.False(store.Stats()[GameKey.Of(Dota)].PlayCopy);
        Assert.True(store.Stats()[GameKey.Of(Witcher)].PlayCopy);
        store.SetPlayCopy(null, copies);
        Assert.All(store.Stats().Values, s => Assert.False(s.PlayCopy));
    }

    [Fact]
    public void Sessions_for_unknown_games_or_backwards_times_are_ignored()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        store.AddSession(GameKey.Of(Witcher), T0, T0.AddMinutes(5));
        store.AddSession(GameKey.Of(Dota), T0.AddMinutes(5), T0);
        Assert.Equal(0, store.Stats()[GameKey.Of(Dota)].Sessions);
        Assert.False(store.Stats().ContainsKey(GameKey.Of(Witcher)));
    }

    [Fact]
    public void Hostile_ids_and_titles_are_stored_as_data()
    {
        using var store = LibraryStore.OpenInMemory();
        var evil = new DetectedGame(SourceId.Steam, "1'); DROP TABLE games;--", "Robert'); DROP TABLE sessions;--", null);
        store.SyncDetected([evil, Dota], T0);
        Assert.Equal(2, store.Stats().Count);
    }

    [Fact]
    public void File_database_persists_and_refuses_a_newer_schema()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omnishelf-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "library.db");
        try
        {
            using (var store = LibraryStore.Open(path))
            {
                store.SyncDetected([Dota], T0);
                store.AddSession(GameKey.Of(Dota), T0, T0.AddMinutes(1));
            }

            using (var again = LibraryStore.Open(path))
            {
                Assert.Equal(1, again.Stats()[GameKey.Of(Dota)].Sessions);
            }

            using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "PRAGMA user_version = 99;";
                cmd.ExecuteNonQuery();
            }

            Assert.Throws<InvalidOperationException>(() => LibraryStore.Open(path));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void Settings_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"omnishelf-settings-{Guid.NewGuid():N}.db");
        try
        {
            using (var store = LibraryStore.Open(path))
            {
                Assert.Null(store.GetSetting("showOwned"));
                store.SetSetting("showOwned", "0");
                store.SetSetting("showOwned", "1");
            }

            using (var store = LibraryStore.Open(path))
            {
                Assert.Equal("1", store.GetSetting("showOwned"));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public void An_import_applies_settings_and_choices_only_for_games_in_the_library()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        store.SetCustomTitle(GameKey.Of(Dota), "Mine");

        var applied = store.ImportChoices(
            new Dictionary<string, string> { ["sort"] = "MostPlayed" },
            [new GameChoice(GameKey.Of(Dota), true, true, null), new GameChoice(GameKey.Of(Witcher), true, false, "W")]);

        Assert.Equal(1, applied);
        Assert.Equal("MostPlayed", store.GetSetting("sort"));
        var stats = store.Stats();
        Assert.True(stats[GameKey.Of(Dota)].Favourite);
        Assert.True(stats[GameKey.Of(Dota)].Hidden);
        Assert.Equal("Mine", stats[GameKey.Of(Dota)].CustomTitle);
        Assert.False(stats.ContainsKey(GameKey.Of(Witcher)));
        Assert.Equal(T0, stats[GameKey.Of(Dota)].FirstSeen);
    }

    [Fact]
    public void Keeps_the_users_own_title_and_cover_across_rescans()
    {
        using var store = LibraryStore.OpenInMemory();
        store.SyncDetected([Dota], T0);
        store.SetCustomTitle(GameKey.Of(Dota), "DotA");
        store.SetCustomCover(GameKey.Of(Dota), @"C:\Users\Player\AppData\Local\Omnishelf\art\custom\a.png");
        store.SyncDetected([Dota with { Title = "Dota 2 (new)" }], T0.AddDays(1));

        var stats = store.Stats()[GameKey.Of(Dota)];
        Assert.Equal("DotA", stats.CustomTitle);
        Assert.EndsWith(@"custom\a.png", stats.CustomCover, StringComparison.Ordinal);

        store.SetCustomTitle(GameKey.Of(Dota), null);
        store.SetCustomCover(GameKey.Of(Dota), null);
        Assert.Null(store.Stats()[GameKey.Of(Dota)].CustomTitle);
        Assert.Null(store.Stats()[GameKey.Of(Dota)].CustomCover);
        Assert.Throws<KeyNotFoundException>(() => store.SetCustomTitle(GameKey.Of(Witcher), "x"));
    }
}
