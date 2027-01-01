using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Core.Sources;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Explore: games the player might enjoy, from everything in the library (every launcher, installed or not,
/// hidden games too). Each game's IGDB tags and similar games come through the metadata proxy, up to 20 games
/// a request (store ID and title only, like covers, and only while art downloads are on); the scoring runs
/// here, so play time never leaves the PC.
/// </summary>
public sealed partial class LibraryViewModel
{
    private const string DismissedSetting = "exploreDismissed";

    /// <summary>IGDB IDs the player marked "I own this" (bought elsewhere, or a store Omnishelf can't list). Not in settings export.</summary>
    private const string MarkedOwnedSetting = "exploreOwned";

    /// <summary>
    /// Least time per batch of lookups. A batch of 20 games costs the proxy's upstream limit (20 a minute,
    /// shared with covers) one request, so 10 a minute leave room for covers: 200 games take about 1 minute.
    /// An older proxy without batches gets one game per request, spaced the same way as two a batch.
    /// Shorter in tests.
    /// </summary>
    internal static TimeSpan ExplorePace { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>Most "Not interested" games remembered; the oldest go first.</summary>
    internal const int MaxDismissed = 500;

    /// <summary>Most "I own this" games remembered; the oldest go first.</summary>
    internal const int MaxMarkedOwned = 1_000;

    private readonly List<long> dismissed = [];
    private readonly List<long> markedOwned = [];
    private readonly Dictionary<long, Bitmap?> suggestionCovers = [];
    private CancellationTokenSource? exploreRun;

    public ObservableCollection<SuggestionViewModel> Suggestions { get; } = [];

    public ObservableCollection<BacklogPickViewModel> BacklogPicks { get; } = [];

    public bool HasSuggestions => Suggestions.Count > 0;

    public bool HasBacklogPicks => BacklogPicks.Count > 0;

    /// <summary>"Your taste: Role-playing (RPG) · Action · Single player", from the profile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTaste), nameof(ShowTaste))]
    public partial string? Taste { get; private set; }

    public bool HasTaste => Taste is not null;

    /// <summary>"Looking at 12 of 40 games…" while lookups run; null when done.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExploreProgress), nameof(ShowExploreProgress))]
    public partial string? ExploreProgress { get; private set; }

    public bool HasExploreProgress => ExploreProgress is not null;

    /// <summary>Why the page is empty, when it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExploreEmpty), nameof(ShowExploreEmpty))]
    public partial string? ExploreEmpty { get; private set; }

    public bool HasExploreEmpty => ExploreEmpty is not null;

    /// <summary>"Mostly picked from Hades, 120 h played", when one game drives most suggestions; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeedNote), nameof(ShowSeedNote))]
    public partial string? SeedNote { get; private set; }

    public bool HasSeedNote => SeedNote is not null;

    /// <summary>TV: a New to you card has focus, so the hint bar shows X and B, not Play and Details.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlayHints))]
    public partial bool IsSuggestionFocused { get; set; }

    public bool ShowPlayHints => !IsSuggestionFocused && !IsExploreControlFocused && !IsLibraryGenreFocused && !IsSignInTipFocused && !IsTvSettingsTab;

    /// <summary>How long a hidden card offers Undo before it goes.</summary>
    internal static TimeSpan UndoWindow { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>Games hidden from Explore with Not interested (Settings can bring them all back).</summary>
    public int DismissedCount => dismissed.Count;

    public bool HasDismissed => dismissed.Count > 0;

    public string DismissedText => Strings.Format(dismissed.Count == 1 ? Strings.OneGameHiddenFromExplore : Strings.XGamesHiddenFromExplore, dismissed.Count);

    /// <summary>Games marked "I own this" on an Explore card (Settings can unmark them all).</summary>
    public int MarkedOwnedCount => markedOwned.Count;

    public bool HasMarkedOwned => markedOwned.Count > 0;

    public string MarkedOwnedText => Strings.Format(markedOwned.Count == 1 ? Strings.OneGameMarkedAsOwnedInExplore : Strings.XGamesMarkedAsOwnedInExplore, markedOwned.Count);

    /// <summary>Builds the page from saved info at once, then looks up what's missing (if downloads are on) and rebuilds as it arrives.</summary>
    internal async Task RefreshExploreAsync()
    {
        exploreRun?.Cancel();
        exploreRun?.Dispose();
        var run = exploreRun = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var ct = run.Token;
        if (IsListView)
        {
            _ = LoadDiscoverAsync();
        }

        var owned = visibleTiles.Concat(HiddenGames).DistinctBy(t => t.Key).ToList();
        var now = DateTimeOffset.Now;
        var infos = new Dictionary<GameKey, ExploreInfo?>();
        if (covers is null)
        {
            ExploreEmpty = Strings.ExploreNeedsOmnishelfsArtServer;
            ApplyExplore(owned, infos, now);
            return;
        }

        try
        {
            // Saved info is one small file per game, hundreds for a big library: read them on a worker
            // thread, so opening Explore doesn't hold the window up.
            var cache = covers;
            var games = owned.Select(t => t.Game).ToList();
            IsExploreLoading = true;
            ExploreInfo?[] saved;
            try
            {
                saved = await Task.Run(
                    async () =>
                    {
                        var found = new ExploreInfo?[games.Count];
                        for (var i = 0; i < games.Count; i++)
                        {
                            found[i] = await cache.GetExploreAsync(games[i], ct, download: false).ConfigureAwait(false);
                        }

                        return found;
                    },
                    ct).ConfigureAwait(true);
            }
            finally
            {
                if (ReferenceEquals(run, exploreRun))
                {
                    IsExploreLoading = false;
                }
            }

            if (!ReferenceEquals(run, exploreRun))
            {
                // A newer run started meanwhile: its result is the one to show.
                return;
            }

            for (var i = 0; i < owned.Count; i++)
            {
                infos[owned[i].Key] = saved[i];
            }

            ApplyExplore(owned, infos, now);
            if (!DownloadCovers)
            {
                return;
            }

            // The one lookup run (shared with the library's genre filter) fills in what's missing; the page
            // rebuilds every 40 or so games, so it fills in rather than jumping on every batch.
            var rebuilt = 0;
            var seen = 0;
            void Found(IReadOnlyDictionary<GameKey, ExploreInfo?> batch, bool last)
            {
                if (!ReferenceEquals(run, exploreRun))
                {
                    return;
                }

                foreach (var (key, info) in batch)
                {
                    infos[key] = info;
                }

                seen += batch.Count;
                if (last || seen - rebuilt >= 40)
                {
                    rebuilt = seen;
                    ApplyExplore(owned, infos, now);
                }
            }

            ExploreLookedUp += Found;
            try
            {
                await EnsureExploreLookup().WaitAsync(ct).ConfigureAwait(true);
            }
            finally
            {
                ExploreLookedUp -= Found;
            }

            ApplyExplore(owned, infos, now);
        }
        catch (OperationCanceledException)
        {
            // A newer pass or the app closing took over.
        }
    }

    /// <summary>The key the recommender uses for a tile: its launcher and store ID.</summary>
    internal static string OwnedKey(GameTileViewModel t) => t.Key.ToString();

    /// <summary>
    /// A tile as the recommender sees it. Merged copies count together: the longest playtime and the latest date
    /// of any copy, and the playtime is known only when every copy's launcher shares it.
    /// </summary>
    internal static OwnedGame Owned(GameTileViewModel t, ExploreInfo? info, IReadOnlySet<SourceId> sharesPlaytime)
    {
        IReadOnlyList<GameTileViewModel> copies = [t, .. t.Alternates];
        return new(OwnedKey(t), t.Title, copies.Max(c => c.Played), copies.Max(c => c.Game.LastPlayed ?? c.Stats?.LastPlayed), t.IsFavourite, info)
        {
            PlaytimeKnown = copies.All(c => sharesPlaytime.Contains(c.Game.Source)),
        };
    }

    /// <summary>
    /// The launchers that gave a playtime for at least one game (Steam, GOG, or a signed-in store). For those, a
    /// game without one is unplayed; for the rest (Ubisoft Connect, EA…) no playtime says nothing.
    /// One game's playtime speaks for the whole launcher, so an account import should bring playtime for every
    /// game the player has played, or for none: a partial one would make the others look unplayed. Ubisoft's is
    /// partial (some of its games keep no playtime), so it never counts.
    /// </summary>
    internal static HashSet<SourceId> SharesPlaytime(IEnumerable<GameTileViewModel> tiles) =>
        [.. tiles.SelectMany(t => t.Alternates.Prepend(t)).Where(t => t.PlayedFromLauncher && t.Game.Source != SourceId.Ubisoft).Select(t => t.Game.Source)];

    private void ApplyExplore(List<GameTileViewModel> owned, Dictionary<GameKey, ExploreInfo?> infos, DateTimeOffset now)
    {
        var visible = visibleTiles.DistinctBy(OwnedKey).ToDictionary(OwnedKey, t => t, StringComparer.Ordinal);
        var shares = SharesPlaytime(owned);
        var games = owned.Select(t => Owned(t, infos.GetValueOrDefault(t.Key), shares)).ToList();
        var result = Recommender.Recommend(games, dismissed.Concat(markedOwned).ToHashSet(), now);
        ShowRecommendations(result, visible.GetValueOrDefault, games, now);

        ExploreEmpty = Suggestions.Count > 0 || BacklogPicks.Count > 0 ? null
            : covers is null ? Strings.ExploreNeedsOmnishelfsArtServer
            : !games.Any(g => Recommender.Weight(g, now) > 0) ? Strings.PlaySomeGamesFirstExploreLearnsFrom
            : !DownloadCovers ? Strings.TurnOnArtDownloadsInSettingsTo
            : ExploreProgress is not null ? null
            : Strings.NothingToSuggestYetIgdbHas;
    }

    /// <summary>Shows a result on the page; backlog picks only for games still in the library (tileFor finds them by key).</summary>
    /// <remarks>With <paramref name="owned"/>, the taste profile is rebuilt from it and every card shows its match.</remarks>
    internal void ShowRecommendations(Recommendations result, Func<string, GameTileViewModel?> tileFor, List<OwnedGame>? owned = null, DateTimeOffset? now = null)
    {
        if (owned is not null)
        {
            exploreOwned = owned;
            SetTasteProfile(TasteProfile.From(owned, now ?? DateTimeOffset.Now));
        }

        var taste = tasteProfile;
        // A card just hidden stays (with Undo) until its few seconds are up.
        var seed = ExploreText.CommonSeed(result.NewToYou);
        SeedNote = seed is null ? null : ExploreText.SeedNote(seed);
        var wanted = result.NewToYou
            .Select(s => Suggestions.FirstOrDefault(x => x.Suggestion == s && x.CommonSeed == seed?.Game && x.HasMatch == (taste is not null))
                ?? new SuggestionViewModel(s, seed?.Game, match: taste?.Score(s.Game, s.ListedBy)))
            .ToList();
        if (taste is not null)
        {
            // Best match first: play time counts most, and the more criteria a game matches the higher it goes.
            wanted = [.. wanted.Select((w, i) => (w, i)).OrderByDescending(x => x.w.Match!.Value.Value).ThenBy(x => x.i).Select(x => x.w)];
        }

        foreach (var gone in Suggestions.Where(x => x.IsDismissed && !wanted.Contains(x)).ToList())
        {
            var at = Math.Min(Suggestions.IndexOf(gone), wanted.Count);
            wanted.Insert(at, gone);
        }

        SyncList(Suggestions, wanted);
        SyncList(BacklogPicks, [.. result.Backlog
            .Select(b => (b, tile: tileFor(b.Owned.Key)))
            .Where(x => x.tile is not null)
            .Select(x => BacklogPicks.FirstOrDefault(p => p.Tile == x.tile && p.Pick == x.b) ?? new BacklogPickViewModel(x.tile!, x.b, taste?.Score(x.b.Owned.Info!.Game)))]);
        Taste = result.Taste.Count == 0 ? null : Strings.Format(Strings.YourTasteX, string.Join(Strings.DotSeparator, result.Taste));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(HasBacklogPicks));
        if (Suggestions.Count > 0 || BacklogPicks.Count > 0)
        {
            ExploreEmpty = null;
        }

        tasteGenres = [.. result.TasteGenres];
        UpdateExploreCards();
        RefreshSalesIfShown();
        _ = LoadSuggestionCoversAsync([.. Suggestions]);
        _ = LoadCoversAsync([.. BacklogPicks.Select(b => b.Tile)]);
    }

    private async Task LoadSuggestionCoversAsync(IReadOnlyList<SuggestionViewModel> list)
    {
        if (covers is null)
        {
            return;
        }

        foreach (var s in list)
        {
            if (s.Cover is not null)
            {
                continue;
            }

            if (suggestionCovers.TryGetValue(s.IgdbId, out var known))
            {
                s.Cover = known;
                continue;
            }

            if (s.Suggestion.Game.Cover is not { } id)
            {
                continue;
            }

            try
            {
                // Found and decoded on a worker thread; only the card is touched here.
                var cache = covers;
                var download = DownloadCovers;
                var token = lifetime.Token;
                // A download stops when downloads are turned off; reading a saved cover doesn't.
                var fetch = download ? ArtDownloadsToken : token;
                var bitmap = await Task.Run(
                    async () => await cache.GetImageAsync(IgdbImage.Cover, id, fetch, download).ConfigureAwait(false) is { } file ? DecodeCover(file) : null,
                    token).ConfigureAwait(true);
                if (ImagesReleased && bitmap is not null)
                {
                    // The window went out of sight while it loaded: it loads again when the window is back.
                    continue;
                }

                suggestionCovers[s.IgdbId] = bitmap;
                s.Cover = bitmap;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static Bitmap? DecodeCover(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return Bitmap.DecodeToWidth(stream, 320);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Not interested: the game is remembered (in the library file) and stays out of Explore. Its card shows
    /// "Hidden from Explore" with Undo for <see cref="UndoWindow"/>, then goes.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task DismissSuggestionAsync(SuggestionViewModel suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        Remember(dismissed, suggestion.IgdbId, MaxDismissed);
        suggestion.IsMarkedOwned = false;
        suggestion.IsDismissed = true;
        SaveDismissed();
        return RemoveAfterUndoWindowAsync(suggestion);
    }

    /// <summary>
    /// I own this: the player has the game somewhere Omnishelf can't see (another account, a disc, a store it
    /// can't list without a sign-in). It stays out of suggestions like Not interested; it adds nothing to the
    /// library and nothing launchable. The card says so, with Undo, then goes.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task MarkSuggestionOwnedAsync(SuggestionViewModel suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        Remember(markedOwned, suggestion.IgdbId, MaxMarkedOwned);
        suggestion.IsMarkedOwned = true;
        suggestion.IsDismissed = true;
        SaveMarkedOwned();
        return RemoveAfterUndoWindowAsync(suggestion);
    }

    private static void Remember(List<long> list, long id, int max)
    {
        list.Remove(id);
        list.Add(id);
        if (list.Count > max)
        {
            list.RemoveRange(0, list.Count - max);
        }
    }

    private async Task RemoveAfterUndoWindowAsync(SuggestionViewModel suggestion)
    {
        try
        {
            await Task.Delay(UndoWindow, lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (suggestion.IsDismissed)
        {
            Suggestions.Remove(suggestion);
            ExploreCards.Remove(suggestion);
            OnPropertyChanged(nameof(HasSuggestions));
            UpdateExploreCards();
        }
    }

    /// <summary>Undo on a just-hidden card: it comes back where it was.</summary>
    [RelayCommand]
    private void UndoDismiss(SuggestionViewModel suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        if (dismissed.Remove(suggestion.IgdbId))
        {
            SaveDismissed();
        }

        if (markedOwned.Remove(suggestion.IgdbId))
        {
            SaveMarkedOwned();
        }

        suggestion.IsDismissed = false;
        suggestion.IsMarkedOwned = false;
    }

    /// <summary>Settings: every game hidden with Not interested can show in Explore again.</summary>
    [RelayCommand]
    private void BringBackDismissed()
    {
        dismissed.Clear();
        SaveDismissed();
        foreach (var s in Suggestions.Concat(ExploreCards))
        {
            s.IsDismissed = false;
        }

        UpdateExploreCards();

        if (Section == LibrarySection.Explore && ExploreProgress is null)
        {
            _ = RefreshExploreAsync();
        }
    }

    /// <summary>Settings: every game marked "I own this" can show in Explore again.</summary>
    [RelayCommand]
    private void UnmarkOwned()
    {
        markedOwned.Clear();
        SaveMarkedOwned();
        foreach (var s in Suggestions.Concat(ExploreCards).Where(s => s.IsMarkedOwned))
        {
            s.IsDismissed = false;
            s.IsMarkedOwned = false;
        }

        UpdateExploreCards();

        if (Section == LibrarySection.Explore && ExploreProgress is null)
        {
            _ = RefreshExploreAsync();
        }
    }

    private void SaveMarkedOwned()
    {
        OnPropertyChanged(nameof(MarkedOwnedCount));
        OnPropertyChanged(nameof(HasMarkedOwned));
        OnPropertyChanged(nameof(MarkedOwnedText));
        var saved = string.Join(',', markedOwned.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _ = UseStoreAsync(st => st.SetSetting(MarkedOwnedSetting, saved), Strings.CouldntSaveTheSettingTheLibraryFile);
    }

    private void SaveDismissed()
    {
        OnPropertyChanged(nameof(DismissedCount));
        OnPropertyChanged(nameof(HasDismissed));
        OnPropertyChanged(nameof(DismissedText));
        var saved = string.Join(',', dismissed.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _ = UseStoreAsync(st => st.SetSetting(DismissedSetting, saved), Strings.CouldntSaveTheSettingTheLibraryFile);
    }

    /// <summary>Reads the saved "Not interested" list: positive IGDB IDs only, at most <see cref="MaxDismissed"/>.</summary>
    internal static List<long> ParseDismissed(string? saved) => ParseIds(saved, MaxDismissed);

    /// <summary>Reads the saved "I own this" list: positive IGDB IDs only, at most <see cref="MaxMarkedOwned"/>.</summary>
    internal static List<long> ParseMarkedOwned(string? saved) => ParseIds(saved, MaxMarkedOwned);

    private static List<long> ParseIds(string? saved, int max) =>
        [.. (saved ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0 ? id : 0)
            .Where(id => id > 0).Distinct().TakeLast(max)];
}
