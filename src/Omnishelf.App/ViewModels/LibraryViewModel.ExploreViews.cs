using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>Explore's four views: suggestions from the player's own games, then two lists that are the same for everyone.</summary>
public enum ExploreView
{
    ForYou,
    New,
    Upcoming,

    /// <summary>For you's suggestions that are discounted right now (IsThereAnyDeal through the proxy).</summary>
    Sale,
}

/// <summary>
/// Explore's view switch (For you · New · Upcoming) and genre filter chips. New and Upcoming are the proxy's
/// shared lists (PC games out in the last 90 days, or due in the next year, most followed on IGDB first);
/// nothing about the player is sent for them. Games the player owns, hid or marked as owned are left out here,
/// on the PC, and the "Fits your taste" line comes from the same taste profile as For you.
/// </summary>
public sealed partial class LibraryViewModel
{
    private const string ExploreViewSetting = "exploreView";

    /// <summary>Skeleton cards while a list loads.</summary>
    public static IReadOnlyList<int> ExploreSkeletons { get; } = [1, 2, 3, 4];

    private readonly Dictionary<(DiscoverKind Kind, long? Genre), IReadOnlyList<DiscoverGame>> discoverLists = [];
    private readonly Dictionary<long, SuggestionViewModel> discoverCards = [];
    private IReadOnlyList<Genre>? igdbGenres;
    private List<OwnedGame> exploreOwned = [];
    private List<string> tasteGenres = [];
    private CancellationTokenSource? discoverRun;
    private TasteProfile? tasteProfile;
    private const string ExploreOrderSetting = "exploreOrder";
    private bool showAllGenres;

    /// <summary>The cards on the page: For you's suggestions or the New or Upcoming list, filtered by the chosen genre.</summary>
    public ObservableCollection<SuggestionViewModel> ExploreCards { get; } = [];

    /// <summary>"Already on your shelf" picks of the chosen genre (For you only).</summary>
    public ObservableCollection<BacklogPickViewModel> ShownBacklogPicks { get; } = [];

    /// <summary>The genre chips that show: All, then the genres with games in this view, taste genres first.</summary>
    public ObservableCollection<GenreChipViewModel> GenreChips { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsForYouView), nameof(IsNewView), nameof(IsUpcomingView), nameof(IsSaleView), nameof(IsListView), nameof(CardsKicker), nameof(CardsLead),
        nameof(ShowExploreEmpty), nameof(ShowTaste), nameof(ShowSeedNote), nameof(ShowBacklog), nameof(ShowExploreProgress), nameof(ShowOrder), nameof(ShowOrderHint))]
    public partial ExploreView ExploreView { get; private set; }

    public bool IsForYouView => ExploreView == ExploreView.ForYou;

    public bool IsNewView => ExploreView == ExploreView.New;

    public bool IsUpcomingView => ExploreView == ExploreView.Upcoming;

    public bool IsSaleView => ExploreView == ExploreView.Sale;

    /// <summary>New or Upcoming: the proxy's shared lists.</summary>
    public bool IsListView => IsNewView || IsUpcomingView;

    /// <summary>The player has played enough for a taste profile: cards show their match, and New and Upcoming can go best match first.</summary>
    public bool HasTasteProfile => tasteProfile is not null;

    /// <summary>New and Upcoming: best match first (the default) or most followed on IGDB first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMostFollowedOrder), nameof(IsBestMatchOrderShown), nameof(OrderHint), nameof(CardsLead))]
    public partial bool BestMatchOrder { get; private set; } = true;

    /// <summary>The order in use: best match only when there is a profile to match against.</summary>
    public bool IsBestMatchOrderShown => BestMatchOrder && HasTasteProfile;

    public bool IsMostFollowedOrder => !IsBestMatchOrderShown;

    /// <summary>The Order switch shows in New and Upcoming once there's a profile.</summary>
    public bool ShowOrder => IsListView && HasTasteProfile;

    /// <summary>TV hint bar: "ORDER: BEST MATCH" beside Y.</summary>
    public string OrderHint => IsBestMatchOrderShown ? Strings.OrderCapsBestMatch : Strings.OrderCapsMostFollowed;

    /// <summary>TV: Y on the switch or chips changes the order (on a card, Y is still I own this).</summary>
    public bool ShowOrderHint => IsExploreControlFocused && ShowOrder;

    partial void OnIsExploreControlFocusedChanged(bool value) => OnPropertyChanged(nameof(ShowOrderHint));

    private void SetTasteProfile(TasteProfile? profile)
    {
        tasteProfile = profile;
        OnPropertyChanged(nameof(HasTasteProfile));
        OnPropertyChanged(nameof(ShowOrder));
        OnPropertyChanged(nameof(ShowOrderHint));
        OnPropertyChanged(nameof(IsBestMatchOrderShown));
        OnPropertyChanged(nameof(IsMostFollowedOrder));
        OnPropertyChanged(nameof(OrderHint));
        OnPropertyChanged(nameof(CardsLead));
        BuildGenreChips();
    }

    private void LoadExploreOrder(string? saved) => BestMatchOrder = saved != "followed";

    /// <summary>New and Upcoming: best match first (true) or most followed first.</summary>
    [RelayCommand]
    private void SetExploreOrder(bool bestMatch)
    {
        if (BestMatchOrder == bestMatch)
        {
            return;
        }

        BestMatchOrder = bestMatch;
        _ = UseStoreAsync(st => st.SetSetting(ExploreOrderSetting, bestMatch ? "match" : "followed"), Strings.CouldntSaveTheSettingTheLibraryFile);
        UpdateExploreCards();
    }

    /// <summary>TV: Y flips the order.</summary>
    [RelayCommand]
    private void ToggleExploreOrder() => SetExploreOrder(!BestMatchOrder);

    /// <summary>The chosen genre's name; null for All.</summary>
    [ObservableProperty]
    public partial string? SelectedGenre { get; private set; }

    /// <summary>The page's width, from the view: how many chips fit in two rows.</summary>
    [ObservableProperty]
    public partial double ExploreWidth { get; set; }

    partial void OnExploreWidthChanged(double value) => BuildGenreChips();

    /// <summary>A list is loading and there's nothing to show yet: skeleton cards.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowExploreSkeletons))]
    public partial bool IsDiscoverLoading { get; private set; }

    /// <summary>Skeleton cards: New or Upcoming is loading, or For you is still reading its saved info with no cards yet.</summary>
    public bool ShowExploreSkeletons => IsDiscoverLoading || ((IsForYouView || IsSaleView) && IsExploreLoading && ExploreCards.Count == 0);

    partial void OnIsExploreLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowExploreSkeletons));

    /// <summary>New or Upcoming has nothing to show, and why; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiscoverEmpty))]
    public partial string? DiscoverEmpty { get; private set; }

    public bool HasDiscoverEmpty => DiscoverEmpty is not null;

    /// <summary>"No upcoming Strategy games right now.", with Show all genres; null when the genre has games.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGenreEmpty))]
    public partial string? GenreEmpty { get; private set; }

    public bool HasGenreEmpty => GenreEmpty is not null;

    /// <summary>TV: the view switch or a genre chip has focus, so the hint bar says A SELECT.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlayHints))]
    public partial bool IsExploreControlFocused { get; set; }

    public bool HasExploreCards => ExploreCards.Count > 0;

    public bool HasGenreChips => GenreChips.Count > 1;

    public bool ShowExploreEmpty => IsForYouView && HasExploreEmpty;

    public bool ShowTaste => IsForYouView && HasTaste;

    public bool ShowSeedNote => IsForYouView && HasSeedNote && SelectedGenre is null;

    public bool ShowBacklog => IsForYouView && ShownBacklogPicks.Count > 0;

    /// <summary>For you, and On sale (which checks For you's suggestions), say how far the lookups are.</summary>
    public bool ShowExploreProgress => (IsForYouView || IsSaleView) && HasExploreProgress;

    public string CardsKicker => ExploreView switch
    {
        ExploreView.New => Strings.NewOnPcCaps,
        ExploreView.Upcoming => Strings.ComingSoonCaps,
        ExploreView.Sale => Strings.OnSaleNowCaps,
        _ => Strings.NewToYou,
    };

    public string CardsLead => ExploreView switch
    {
        ExploreView.New => IsBestMatchOrderShown ? Strings.OutInTheLast90DaysBestMatch : Strings.OutInTheLast90DaysMostFollowed,
        ExploreView.Upcoming => IsBestMatchOrderShown ? Strings.DueInTheNextYearBestMatch : Strings.DueInTheNextYearMostFollowed,
        ExploreView.Sale => Strings.PickedForYouOnSale,
        _ => Strings.GamesYouDontOwnPickedFromWhatYouPlay,
    };

    /// <summary>Reads the saved view (For you when there's none or it's unknown).</summary>
    internal static ExploreView ParseExploreView(string? saved) => saved switch
    {
        "new" => ExploreView.New,
        "upcoming" => ExploreView.Upcoming,
        "sale" => ExploreView.Sale,
        _ => ExploreView.ForYou,
    };

    private void LoadExploreView(string? saved) => ExploreView = ParseExploreView(saved);

    [RelayCommand]
    private void SetExploreView(ExploreView view)
    {
        if (!Enum.IsDefined(view))
        {
            return;
        }

        var changed = view != ExploreView;
        ExploreView = view;
        SelectedGenre = null;
        showAllGenres = false;
        if (changed)
        {
            var saved = view switch { ExploreView.New => "new", ExploreView.Upcoming => "upcoming", ExploreView.Sale => "sale", _ => "forYou" };
            _ = UseStoreAsync(st => st.SetSetting(ExploreViewSetting, saved), Strings.CouldntSaveTheSettingTheLibraryFile);
        }

        ShowExploreView();
    }

    /// <summary>A genre chip: filters the cards to that genre; All (null) shows every genre.</summary>
    [RelayCommand]
    private void SelectGenre(GenreChipViewModel? chip)
    {
        if (chip?.IsMore == true)
        {
            showAllGenres = !showAllGenres;
            BuildGenreChips();
            return;
        }

        SelectedGenre = chip?.Name;
        ShowExploreView();
    }

    /// <summary>The empty state's button: back to every genre.</summary>
    [RelayCommand]
    private void ShowAllGenreCards() => SelectGenre(null);

    /// <summary>Shows the current view: For you at once from what's known, New and Upcoming after their list loads.</summary>
    private void ShowExploreView()
    {
        if (IsForYouView)
        {
            discoverRun?.Cancel();
            IsDiscoverLoading = false;
            DiscoverEmpty = null;
            UpdateExploreCards();
        }
        else if (IsSaleView)
        {
            discoverRun?.Cancel();
            saleTask = LoadSalesAsync();
        }
        else
        {
            _ = LoadDiscoverAsync();
        }
    }

    private async Task LoadDiscoverAsync()
    {
        discoverRun?.Cancel();
        discoverRun?.Dispose();
        var run = discoverRun = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var ct = run.Token;
        var kind = ExploreView == ExploreView.New ? DiscoverKind.New : DiscoverKind.Upcoming;
        var genre = SelectedGenre;
        GenreEmpty = null;
        DiscoverEmpty = null;
        if (covers is null)
        {
            DiscoverEmpty = discoverLists.ContainsKey((kind, null)) ? null : Strings.ExploreNeedsOmnishelfsArtServer;
            UpdateExploreCards();
            return;
        }

        // Downloads stop when downloads are turned off; the saved lists are used from then on.
        var cache = covers;
        using var online = DownloadCovers ? CancellationTokenSource.CreateLinkedTokenSource(ct, ArtDownloadsToken) : null;
        async Task<T?> Get<T>(Func<CancellationToken, bool, Task<T?>> get)
            where T : class
        {
            if (online is { IsCancellationRequested: false })
            {
                try
                {
                    return await get(online.Token, true).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Downloads were turned off: fall through to the saved copy.
                }
            }

            return await get(ct, false).ConfigureAwait(true);
        }

        try
        {
            if (!discoverLists.ContainsKey((kind, null)) || genre is not null)
            {
                // Keep the cards there are while a genre loads; skeletons only when there's nothing at all.
                IsDiscoverLoading = !discoverLists.ContainsKey((kind, null));
                if (!discoverLists.ContainsKey((kind, null)))
                {
                    ExploreCards.Clear();
                }

                UpdateExploreCards();
                if (await Get((t, d) => cache.GetDiscoverAsync(kind, null, t, d)).ConfigureAwait(true) is { } all)
                {
                    discoverLists[(kind, null)] = all;
                }

                // A genre's own list holds more of it than the shared top 40; its ID comes from IGDB's genre list.
                if (genre is not null && ct is { IsCancellationRequested: false })
                {
                    igdbGenres ??= await Get((t, d) => cache.GetGenresAsync(t, d)).ConfigureAwait(true);
                    if (igdbGenres?.FirstOrDefault(g => g.Name == genre) is { } known
                        && await Get((t, d) => cache.GetDiscoverAsync(kind, known.Id, t, d)).ConfigureAwait(true) is { } byGenre)
                    {
                        discoverLists[(kind, known.Id)] = byGenre;
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            IsDiscoverLoading = false;
            DiscoverEmpty = discoverLists.ContainsKey((kind, null)) ? null
                : !DownloadCovers ? Strings.TurnOnArtDownloadsInSettingsTo
                : Strings.CouldntGetThisListFromOmnishelfsArtServer;
            UpdateExploreCards();
        }
        catch (OperationCanceledException)
        {
            // Another view or genre took over.
        }
    }

    /// <summary>Tests: a list as the proxy would send it, without a proxy.</summary>
    internal void SetDiscoverList(DiscoverKind kind, long? genre, IReadOnlyList<DiscoverGame> list, IReadOnlyList<Genre>? genres = null)
    {
        discoverLists[(kind, genre)] = list;
        igdbGenres = genres ?? igdbGenres;
        UpdateExploreCards();
    }

    /// <summary>Fills the page's cards, backlog picks, chips and empty states for the view and genre.</summary>
    private void UpdateExploreCards()
    {
        var genre = SelectedGenre;
        List<SuggestionViewModel> cards;
        List<string> chipSource;
        if (IsSaleView)
        {
            // Best match first, like For you; a card just hidden stays with Undo.
            var now = DateTimeOffset.Now;
            var onSale = Suggestions.Where(s => SaleFor(s.IgdbId, now) is not null || (s.IsDismissed && ExploreCards.Contains(s))).ToList();
            foreach (var s in onSale)
            {
                s.Deal = SaleFor(s.IgdbId, now) ?? s.Deal;
            }

            cards = [.. onSale.Where(s => genre is null || HasGenre(s.Suggestion.Game, genre) || (s.IsDismissed && ExploreCards.Contains(s)))];
            SyncList(ShownBacklogPicks, []);
            chipSource = [.. onSale.Where(s => !s.IsDismissed).SelectMany(s => s.Suggestion.Game.Genres)];
        }
        else if (IsForYouView)
        {
            // Prices show only in On sale.
            foreach (var s in Suggestions)
            {
                s.Deal = null;
            }

            // A card just hidden stays, with Undo, even if the filter would drop it.
            cards = [.. Suggestions.Where(s => genre is null || HasGenre(s.Suggestion.Game, genre) || (s.IsDismissed && ExploreCards.Contains(s)))];
            SyncList(ShownBacklogPicks, [.. BacklogPicks.Where(b => genre is null || (b.Pick.Owned.Info is { } i && HasGenre(i.Game, genre)))]);
            chipSource = [.. Suggestions.Where(s => !s.IsDismissed).SelectMany(s => s.Suggestion.Game.Genres)
                .Concat(BacklogPicks.SelectMany(b => b.Pick.Owned.Info?.Game.Genres ?? []))];
        }
        else
        {
            var kind = IsNewView ? DiscoverKind.New : DiscoverKind.Upcoming;
            var hidden = dismissed.Concat(markedOwned).ToHashSet();
            var all = discoverLists.GetValueOrDefault((kind, null)) ?? [];
            var id = genre is null ? null : igdbGenres?.FirstOrDefault(g => g.Name == genre)?.Id;
            var listed = id is { } gid && discoverLists.TryGetValue((kind, gid), out var own) ? own : all;
            var picks = DiscoverList.Pick(listed, exploreOwned, hidden, tasteGenres, tasteProfile, IsBestMatchOrderShown)
                .Where(p => genre is null || HasGenre(p.Listed.Game, genre)).ToList();
            cards = [.. picks.Select(p => DiscoverCard(p, kind))];
            cards.AddRange(ExploreCards.Where(c => c.IsDismissed && c.Listed is not null && !cards.Contains(c)));
            SyncList(ShownBacklogPicks, []);
            chipSource = [.. DiscoverList.Pick(all, exploreOwned, hidden, tasteGenres).SelectMany(p => p.Listed.Game.Genres)];
        }

        SyncList(ExploreCards, cards);
        BuildGenreChips(chipSource);
        GenreEmpty = genre is not null && cards.Count == 0 && !IsDiscoverLoading
            ? Strings.Format(ExploreView switch
            {
                ExploreView.New => Strings.NoNewXGamesRightNow,
                ExploreView.Upcoming => Strings.NoUpcomingXGamesRightNow,
                ExploreView.Sale => Strings.NoXGamesOnSaleRightNow,
                _ => Strings.NoXSuggestionsRightNow,
            }, genre)
            : null;
        if (!IsForYouView && genre is null && cards.Count == 0 && !IsDiscoverLoading && DiscoverEmpty is null
            && (!IsSaleView || (salesChecked && !HasExploreProgress)))
        {
            DiscoverEmpty = IsSaleView ? (Suggestions.Any(s => !s.IsDismissed) ? Strings.NoneOnSaleRightNow : Strings.SaleNeedsSuggestions)
                : IsNewView ? Strings.NothingNewToShowRightNow : Strings.NothingUpcomingToShowRightNow;
        }
        else if (cards.Count > 0)
        {
            DiscoverEmpty = null;
        }

        OnPropertyChanged(nameof(HasExploreCards));
        OnPropertyChanged(nameof(ShowExploreSkeletons));
        OnPropertyChanged(nameof(ShowBacklog));
        OnPropertyChanged(nameof(ShowSeedNote));
        OnPropertyChanged(nameof(ShowTaste));
        OnPropertyChanged(nameof(ShowExploreEmpty));
        OnPropertyChanged(nameof(ShowExploreProgress));
        _ = LoadSuggestionCoversAsync([.. ExploreCards]);
    }

    private static bool HasGenre(ExploreGame g, string genre) => g.Genres.Contains(genre, StringComparer.Ordinal);

    /// <summary>One card per listed game, kept across rebuilds so its cover and Undo state stay.</summary>
    private SuggestionViewModel DiscoverCard(DiscoverPick pick, DiscoverKind kind)
    {
        if (discoverCards.TryGetValue(pick.Listed.Game.IgdbId, out var card) && card.Listed == pick && card.ListKind == kind)
        {
            return card;
        }

        card = new SuggestionViewModel(new Suggestion(pick.Listed.Game, 0, []), listed: pick, listKind: kind);
        discoverCards[pick.Listed.Game.IgdbId] = card;
        return card;
    }

    private List<string> chipGenres = [];

    private void BuildGenreChips(List<string>? source = null)
    {
        if (source is not null)
        {
            // Taste genres first (most played first), then by how many cards have them, then by name.
            var counts = source.GroupBy(g => g, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            chipGenres = [.. counts.Keys
                .OrderBy(g => tasteGenres.IndexOf(g) is var at && at >= 0 ? at : int.MaxValue)
                .ThenByDescending(g => counts[g])
                .ThenBy(g => g, StringComparer.CurrentCulture)];
        }

        var genre = SelectedGenre;
        var emptyGenre = genre is not null && !chipGenres.Contains(genre, StringComparer.Ordinal);
        if (emptyGenre)
        {
            // Kept, so it's clear what's chosen, but marked "(0)": that's why the list is empty.
            chipGenres.Insert(0, genre!);
        }

        // Two rows at most: about 130 px a chip on the desktop, 200 in TV mode; the last place is More.
        // The Order switch sits at the end of the chip rows when there's room (from 720 px), so it takes its width.
        var width = ExploreWidth > 0 ? ExploreWidth : 1000;
        if (ShowOrder && width >= 720)
        {
            width -= IsTvMode ? 440 : 280;
        }

        var perRow = Math.Max(2, (int)(width / (IsTvMode ? 200 : 130)));
        var cap = (perRow * 2) - 2;
        var shown = chipGenres.ToList();
        var more = !showAllGenres && shown.Count > cap + 1;
        if (more)
        {
            var at = genre is null ? -1 : shown.IndexOf(genre);
            shown = [.. shown.Take(cap)];
            if (at >= cap)
            {
                // The chosen genre stays in view even when it came from More.
                shown[^1] = genre!;
            }
        }

        var wanted = new List<GenreChipViewModel> { Chip(null) };
        wanted.AddRange(shown.Select(Chip));
        if (more || (showAllGenres && chipGenres.Count > cap + 1))
        {
            wanted.Add(GenreChips.FirstOrDefault(c => c.IsMore && c.IsExpanded == showAllGenres) ?? new GenreChipViewModel(null, isMore: true, expanded: showAllGenres));
        }

        SyncList(GenreChips, wanted);
        OnPropertyChanged(nameof(HasGenreChips));

        GenreChipViewModel Chip(string? name)
        {
            var chip = GenreChips.FirstOrDefault(c => !c.IsMore && c.Name == name) ?? new GenreChipViewModel(name);
            chip.IsSelected = name == genre;
            chip.IsEmpty = emptyGenre && name == genre;
            return chip;
        }
    }
}

/// <summary>A genre filter chip: one genre, All (no name), or More / Fewer genres.</summary>
public sealed partial class GenreChipViewModel(string? name, bool isMore = false, bool expanded = false) : ObservableObject
{
    public string? Name { get; } = name;

    public bool IsMore { get; } = isMore;

    public bool IsExpanded { get; } = expanded;

    public string Label => IsMore ? (IsExpanded ? Strings.FewerGenres : Strings.MoreGenres)
        : IsEmpty ? Strings.Format(Strings.XNoGames, Name) : Name ?? Strings.AllGenres;

    public string AccessibleName => IsMore ? Label : Name is null ? Strings.ShowAllGenres : Strings.Format(Strings.ShowOnlyXGames, Name);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>The chosen genre has no games in this view: "Puzzle (0)", greyed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial bool IsEmpty { get; set; }
}
