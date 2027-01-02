using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Core;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// The library's genre filter: IGDB genres from the same per-game info Explore uses, as a row of chips
/// under the "All games · N" heading, AND-ed with the launcher chips and the search. The info is looked up
/// in the background after a scan (one paced run at a time, only while covers and game info download),
/// so the filter fills in without opening Explore. Genre names are only ever shown as text.
/// </summary>
public sealed partial class LibraryViewModel
{
    /// <summary>Fewer known genres than this and the row hides: a filter with one or two choices isn't one.</summary>
    internal const int MinLibraryGenres = 3;

    /// <summary>Each game's genres, from saved or freshly looked-up Explore info. Games IGDB has nothing for are absent.</summary>
    private readonly Dictionary<GameKey, IReadOnlyList<string>> knownGenres = [];

    private readonly Lock lookupLock = new();
    private Task? exploreLookup;
    private bool lookupAgain;
    private Task coverLoad = Task.CompletedTask;
    private bool showAllLibraryGenres;
    private List<(string Name, int Count)> libraryGenreCounts = [];
    private CancellationTokenSource? genreRead;

    /// <summary>A batch of the shared lookup run came back (keys of the games asked about; null where IGDB has none). The bool is "last batch".</summary>
    private event Action<IReadOnlyDictionary<GameKey, ExploreInfo?>, bool>? ExploreLookedUp;

    /// <summary>The genre chips under the heading: All, then genres in view by how many games have them, then More.</summary>
    public ObservableCollection<LibraryGenreChipViewModel> LibraryGenreChips { get; } = [];

    /// <summary>The chosen genre; null for All. Kept while a game page is open, not between runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLibraryGenre), nameof(LibraryGenreEmpty), nameof(HasLibraryGenreEmpty), nameof(ShowShelf), nameof(WallHeading))]
    public partial string? SelectedLibraryGenre { get; private set; }

    public bool HasLibraryGenre => SelectedLibraryGenre is not null;

    /// <summary>The library page's width, from the view: how many chips fit in two rows.</summary>
    [ObservableProperty]
    public partial double LibraryWidth { get; set; }

    partial void OnLibraryWidthChanged(double value) => BuildLibraryGenreChips();

    /// <summary>The genre row shows: the Library or Not installed grid, downloads on, and at least three genres known.</summary>
    public bool ShowLibraryGenres => GenreSection && DownloadCovers && knownGenres.Values.SelectMany(g => g).Distinct(StringComparer.Ordinal).Count() >= MinLibraryGenres;

    /// <summary>Downloads are off, so there are no genres: a line pointing at Settings > Privacy instead of the row.</summary>
    public bool ShowLibraryGenresOff => GenreSection && !DownloadCovers && visibleTiles.Count > 0;

    /// <summary>"120 games don't have genre info yet…", while under half the library has it.</summary>
    public string? LibraryGenresMissing
    {
        get
        {
            if (!ShowLibraryGenres)
            {
                return null;
            }

            var all = visibleTiles.Count;
            var missing = visibleTiles.Count(t => !knownGenres.ContainsKey(t.Key));
            return missing * 2 <= all ? null
                : missing == 1 ? Strings.OneGameHasNoGenreInfoYet : Strings.Format(Strings.XGamesHaveNoGenreInfoYet, missing);
        }
    }

    public bool HasLibraryGenresMissing => LibraryGenresMissing is not null;

    /// <summary>"No Shooter games from Epic Games." with Clear filters; null unless the genre left the grid empty.</summary>
    public string? LibraryGenreEmpty => SelectedLibraryGenre is not { } genre || !GenreSection || IsSearching || wallCount > 0 ? null
        : filter is { IsAll: false, IsFavourites: false } f ? Strings.Format(Strings.NoXGamesFromX, genre, f.Label)
        : Strings.Format(Strings.NoXGames, genre);

    public bool HasLibraryGenreEmpty => LibraryGenreEmpty is not null;

    private bool GenreSection => Section is LibrarySection.Library or LibrarySection.NotInstalled && ShowWall && !IsDetailOpen;

    /// <summary>The genre filter: true for every game when no genre is chosen.</summary>
    private bool GenreHit(GameTileViewModel t) =>
        SelectedLibraryGenre is not { } g || (GenresOf(t) is { } list && list.Contains(g, StringComparer.Ordinal));

    /// <summary>A tile's genres; a merged tile has those of any of its copies.</summary>
    private IReadOnlyList<string>? GenresOf(GameTileViewModel t)
    {
        if (knownGenres.TryGetValue(t.Key, out var own) || t.Alternates.Count == 0)
        {
            return own;
        }

        foreach (var a in t.Alternates)
        {
            if (knownGenres.TryGetValue(a.Key, out var other))
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>A genre chip: that genre only, All (null) for every genre, or More / Fewer genres.</summary>
    [RelayCommand]
    private void SelectLibraryGenre(LibraryGenreChipViewModel? chip)
    {
        if (chip is { IsMore: true })
        {
            showAllLibraryGenres = !showAllLibraryGenres;
            BuildLibraryGenreChips();
            return;
        }

        SelectedLibraryGenre = chip?.Name;
        ApplySearch();
        RebuildLibraryGenreChips();
        LibraryGenrePicked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>TV: a genre chip has focus, so the hint bar says A FILTER.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlayHints))]
    public partial bool IsLibraryGenreFocused { get; set; }

    /// <summary>TV: a chip was picked, so focus goes back to the first cover.</summary>
    internal event EventHandler? LibraryGenrePicked;

    /// <summary>The empty state's button: genre back to All and the launcher back to All.</summary>
    [RelayCommand]
    private void ClearLibraryFilters()
    {
        SelectedLibraryGenre = null;
        if (Filters.Count > 0)
        {
            SelectedFilter = Filters[0];
        }

        ApplySearch();
        RebuildLibraryGenreChips();
    }

    /// <summary>Settings > Privacy, from the "turn on cover art" line.</summary>
    [RelayCommand]
    private void OpenPrivacySettings()
    {
        Section = LibrarySection.Sources;
        OpenSettingsGroup(SettingsGroup.Privacy);
    }

    /// <summary>Counts the genres of what the grid would show for the open section, launcher chip and search.</summary>
    private void RebuildLibraryGenreChips()
    {
        var key = GameTileViewModel.TitleKey(SearchText.Trim());
        IEnumerable<GameTileViewModel> inView = Section == LibrarySection.NotInstalled ? notInstalledTiles : installedTiles;
        inView = inView.Where(t => (filter is null || filter.Matches(t)) && (key.Length == 0 || t.SortKey.Contains(key, StringComparison.CurrentCultureIgnoreCase)));
        libraryGenreCounts = [.. inView
            .SelectMany(t => GenresOf(t) ?? [])
            .GroupBy(g => g, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count()))
            .OrderByDescending(g => g.Item2)
            .ThenBy(g => g.Key, StringComparer.CurrentCulture)];
        BuildLibraryGenreChips();
        OnPropertyChanged(nameof(ShowLibraryGenres));
        OnPropertyChanged(nameof(ShowLibraryGenresOff));
        OnPropertyChanged(nameof(LibraryGenresMissing));
        OnPropertyChanged(nameof(HasLibraryGenresMissing));
        OnPropertyChanged(nameof(LibraryGenreEmpty));
        OnPropertyChanged(nameof(HasLibraryGenreEmpty));
    }

    private void BuildLibraryGenreChips()
    {
        var genre = SelectedLibraryGenre;
        var shown = libraryGenreCounts.ToList();
        if (genre is not null && !shown.Any(g => g.Name == genre))
        {
            // The chosen genre stays (with 0), so it's clear why the grid is empty; others at 0 drop out.
            shown.Insert(0, (genre, 0));
        }

        // Two rows at most, like Explore: about 150 px a chip with its count (220 in TV mode); the last place is More.
        var width = LibraryWidth > 0 ? LibraryWidth : 1000;
        var perRow = Math.Max(2, (int)(width / (IsTvMode ? 220 : 150)));
        var cap = (perRow * 2) - 2;
        var more = !showAllLibraryGenres && shown.Count > cap + 1;
        if (more)
        {
            var at = genre is null ? -1 : shown.FindIndex(g => g.Name == genre);
            var chosen = at >= cap ? shown[at] : default;
            shown = [.. shown.Take(cap)];
            if (at >= cap)
            {
                // The chosen genre stays in view even when it came from More.
                shown[^1] = chosen;
            }
        }

        var wanted = new List<LibraryGenreChipViewModel> { Chip(null, null) };
        wanted.AddRange(shown.Select(g => Chip(g.Name, g.Count)));
        if (more || (showAllLibraryGenres && libraryGenreCounts.Count > cap + 1))
        {
            wanted.Add(LibraryGenreChips.FirstOrDefault(c => c.IsMore && c.IsExpanded == showAllLibraryGenres)
                ?? new LibraryGenreChipViewModel(null, null, isMore: true, expanded: showAllLibraryGenres));
        }

        SyncList(LibraryGenreChips, wanted);

        LibraryGenreChipViewModel Chip(string? name, int? count)
        {
            var chip = LibraryGenreChips.FirstOrDefault(c => !c.IsMore && c.Name == name && c.Count == count) ?? new LibraryGenreChipViewModel(name, count);
            chip.IsSelected = name == genre;
            return chip;
        }
    }

    /// <summary>Genres arrived (saved files read, or a lookup batch): record them and refresh the row and, if filtering, the grid.</summary>
    internal void OnGenresFound(IReadOnlyDictionary<GameKey, ExploreInfo?> found)
    {
        var changed = false;
        foreach (var (key, info) in found)
        {
            if (info is { Game.Genres.Count: > 0 } i)
            {
                if (!knownGenres.TryGetValue(key, out var old) || !old.SequenceEqual(i.Game.Genres, StringComparer.Ordinal))
                {
                    knownGenres[key] = i.Game.Genres;
                    changed = true;
                }
            }
        }

        if (!changed)
        {
            return;
        }

        RebuildLibraryGenreChips();
        if (SelectedLibraryGenre is not null)
        {
            ApplySearch();
        }
    }

    /// <summary>
    /// After a scan: read saved info for games whose genres aren't known yet (on a worker thread, hundreds of
    /// small files), then start the lookup run for the rest.
    /// </summary>
    private async Task LoadLibraryGenresAsync()
    {
        if (covers is not { } cache)
        {
            return;
        }

        genreRead?.Cancel();
        genreRead?.Dispose();
        var run = genreRead = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var tiles = visibleTiles.Concat(HiddenGames).SelectMany(t => t.Alternates.Prepend(t)).DistinctBy(t => t.Key).Where(t => !knownGenres.ContainsKey(t.Key)).ToList();
        try
        {
            var games = tiles.Select(t => t.Game).ToList();
            var saved = await Task.Run(
                async () =>
                {
                    var found = new ExploreInfo?[games.Count];
                    for (var i = 0; i < games.Count; i++)
                    {
                        found[i] = cache.HasExplore(games[i]) ? await cache.GetExploreAsync(games[i], run.Token, download: false).ConfigureAwait(false) : null;
                    }

                    return found;
                },
                run.Token).ConfigureAwait(true);
            OnGenresFound(tiles.Select((t, i) => (t.Key, saved[i])).ToDictionary(x => x.Key, x => x.Item2));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _ = EnsureExploreLookup();
    }

    /// <summary>
    /// The one lookup run for missing Explore info, shared by Explore and the genre filter. Asked for while
    /// one is going, it doesn't start a second: the running one goes round once more at the end instead.
    /// </summary>
    internal Task EnsureExploreLookup()
    {
        // The app calls this on the UI thread; the lock keeps it to one run when tests call it from others.
        lock (lookupLock)
        {
            if (exploreLookup is { IsCompleted: false } running)
            {
                lookupAgain = true;
                return running;
            }

            return exploreLookup = LookUpExploreAsync();
        }
    }

    private async Task LookUpExploreAsync()
    {
        var ct = lifetime.Token;
        try
        {
            // After the cover queue: covers are what the user sees first.
            await coverLoad.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A cover failing doesn't stop the lookups; the type is logged so a quiet stop can be traced.
            System.Diagnostics.Trace.TraceError($"Cover load before the Explore lookup failed: {ex.GetType().Name}");
        }

        try
        {
            do
            {
                lookupAgain = false;
                if (!DownloadCovers)
                {
                    break;
                }

                // Turning downloads off also stops a batch waiting for its turn or on its way.
                using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, ArtDownloadsToken);
                await LookUpOnceAsync(run.Token).ConfigureAwait(true);
            }
            while (lookupAgain && DownloadCovers && !ct.IsCancellationRequested);
        }
        catch (OperationCanceledException)
        {
            // The app is closing, or downloads were turned off.
        }
        catch (ObjectDisposedException)
        {
            // The app closed while the lookup waited.
        }
        finally
        {
            ExploreProgress = null;
        }
    }

    private async Task LookUpOnceAsync(CancellationToken ct)
    {
        if (covers is not { } cache || !DownloadCovers)
        {
            return;
        }

        // The whole library, most played first so Explore is useful early; saved info and recent misses are skipped.
        var now = DateTimeOffset.Now;
        var library = visibleTiles.Concat(HiddenGames).DistinctBy(t => t.Key).ToList();
        var shares = SharesPlaytime(library);
        var order = library
            .Where(t => cache.NeedsExplore(t.Game))
            .OrderByDescending(t => Recommender.Weight(Owned(t, null, shares), now))
            .ThenBy(t => t.SortKey, StringComparer.Ordinal)
            .ToList();
        var batched = true;
        for (var i = 0; i < order.Count;)
        {
            // Turning downloads off stops a run between batches.
            if (!DownloadCovers)
            {
                return;
            }

            // When the proxy said "wait" (a 429 or Retry-After), say so and how long, and finish later.
            while (cache.PausedFor is var left && left > TimeSpan.Zero)
            {
                ExploreProgress = left > TimeSpan.FromMinutes(1)
                    ? Strings.Format(Strings.ArtServerBusyTryingAgainInAboutXMin, i, order.Count, (int)Math.Ceiling(left.TotalMinutes))
                    : Strings.Format(Strings.ArtServerBusyTryingAgainSoon, i, order.Count);
                await Task.Delay(left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
                if (!DownloadCovers)
                {
                    return;
                }
            }

            var started = DateTimeOffset.UtcNow;
            var size = batched ? CoverCache.ExploreBatchSize : 2;
            var batch = order.Skip(i).Take(size).ToList();
            ExploreProgress = Strings.Format(Strings.LookingAtXOfXGames, i + batch.Count, order.Count);
            var found = new Dictionary<GameKey, ExploreInfo?>();
            if (batched)
            {
                var answer = await cache.GetExploreBatchAsync([.. batch.Select(t => t.Game)], ct).ConfigureAwait(true);
                if (answer is null)
                {
                    // An older proxy: carry on one game per request.
                    batched = false;
                    continue;
                }

                foreach (var t in batch)
                {
                    found[t.Key] = answer.GetValueOrDefault(t.Game);
                }
            }
            else
            {
                var answer = await Task.WhenAll(batch.Select(t => cache.GetExploreAsync(t.Game, ct))).ConfigureAwait(true);
                for (var j = 0; j < batch.Count; j++)
                {
                    found[batch[j].Key] = answer[j];
                }
            }

            i += batch.Count;
            var last = i >= order.Count;
            OnGenresFound(found);
            ExploreLookedUp?.Invoke(found, last);

            // Space requests out so they never use up the proxy's limit that covers share.
            var spare = ExplorePace - (DateTimeOffset.UtcNow - started);
            if (!last && spare > TimeSpan.Zero)
            {
                await Task.Delay(spare, ct).ConfigureAwait(true);
            }
        }
    }

    /// <summary>Tests: a cover cache talking to a fake proxy.</summary>
    internal void UseCoversForTest(CoverCache cache) => covers = cache;

    /// <summary>Tests: load covers for these tiles, as scrolling them into view does.</summary>
    internal Task LoadCoversForTest(IReadOnlyList<GameTileViewModel> tiles) => LoadCoversAsync(tiles);

    /// <summary>Tests: covers still being found, downloaded or decoded.</summary>
    internal int CoversLoadingForTest => coversLoading.Count;

    /// <summary>Tests: forget every genre, as before any info was read.</summary>
    internal void ClearGenresForTest()
    {
        knownGenres.Clear();
        SelectedLibraryGenre = null;
        RebuildLibraryGenreChips();
        ApplySearch();
    }

    /// <summary>Tests: genres for a game as if its Explore info had been read.</summary>
    internal void SetGenresForTest(GameKey key, params string[] genres) =>
        OnGenresFound(new Dictionary<GameKey, ExploreInfo?> { [key] = new ExploreInfo(new ExploreGame(1, "x", null, null, genres, [], [], [], null, 0, null), []) });
}

/// <summary>A library genre chip: one genre with its count, All (no name), or More / Fewer genres.</summary>
public sealed partial class LibraryGenreChipViewModel(string? name, int? count, bool isMore = false, bool expanded = false) : ObservableObject
{
    public string? Name { get; } = name;

    public int? Count { get; } = count;

    public bool IsMore { get; } = isMore;

    public bool IsExpanded { get; } = expanded;

    public string Label => IsMore ? (IsExpanded ? Strings.FewerGenres : Strings.MoreGenres) : Name ?? Strings.AllGenres;

    public bool HasCount => Count is not null && !IsMore;

    public string AccessibleName => IsMore ? Label
        : Name is null ? Strings.ShowAllGenres
        : Count == 1 ? Strings.Format(Strings.FilterNameOneGame, Name) : Strings.Format(Strings.FilterNameGames, Name, Count ?? 0);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
