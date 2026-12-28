using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Services;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Omnishelf.Library;
using Omnishelf.Platform.Windows;
using Omnishelf.Sources;
using Omnishelf.Sources.Manual;
using Omnishelf.Core.Host;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>The library: a shelf of recently played games, then every game sorted by name.</summary>
public sealed partial class LibraryViewModel : ObservableObject, IDisposable
{
    /// <summary>The shelf's length: the featured game plus covers, enough to run past the window's edge.</summary>
    private const int ShelfCount = 12;

    /// <summary>"Recently added" cards on TV Home.</summary>
    private const int RecentlyAddedCount = 3;
    private readonly Launcher launcher = WindowsPlatform.CreateLauncher();
    private readonly SessionTracker tracker = WindowsPlatform.CreateTracker();
    private readonly CancellationTokenSource lifetime = new();
    private readonly LibraryStore? store;
    private readonly string? storeError;

    // Library file work runs off the UI thread, one call at a time in the order it was asked for.
    private readonly object storeLock = new();
    private Task storeQueue = Task.CompletedTask;
    private bool storeClosed;
    private IReadOnlyDictionary<GameKey, GameStats> stats = new Dictionary<GameKey, GameStats>();
    private IReadOnlyList<SourceResult> lastResults = [];

    /// <summary>Games the user added, as stored; scanned by a <see cref="ManualSource"/> with the launchers.</summary>
    private IReadOnlyList<ManualEntry> manualEntries = [];

    /// <summary>Recently played installed games, newest first: the shelf's featured game is the first.</summary>
    public ObservableCollection<GameTileViewModel> Continue { get; } = [];

    /// <summary>The shelf's 2:3 covers after the featured game: the rest of the recent games, then the library by name.</summary>
    public ObservableCollection<GameTileViewModel> ShelfCovers { get; } = [];

    /// <summary>TV Home's "Recently added" strip: the games a scan found most recently.</summary>
    public ObservableCollection<GameTileViewModel> RecentlyAdded { get; } = [];

    public ObservableCollection<GameTileViewModel> AllGames { get; } = [];

    public ObservableCollection<SourceStatusViewModel> Sources { get; } = [];

    /// <summary>The empty state's list: launchers that are on this PC (or turned off, or failed), each with what it reported.</summary>
    public IReadOnlyList<SourceStatusViewModel> FoundSources => [.. Sources.Where(s => !s.IsAbsent)];

    /// <summary>Launchers not on this PC: tucked under "Not on this PC · 5" so they don't crowd the first decision.</summary>
    public IReadOnlyList<SourceStatusViewModel> AbsentSources => [.. Sources.Where(s => s.IsAbsent)];

    public bool HasFoundSources => Sources.Any(s => !s.IsAbsent);

    public bool HasAbsentSources => Sources.Any(s => s.IsAbsent);

    /// <summary>"Show 5 not on this PC" / "Hide 5 not on this PC".</summary>
    public string AbsentSourcesToggleText => Strings.Format(ShowAbsentSources ? Strings.HideXNotOnThisPc : Strings.ShowXNotOnThisPc, Sources.Count(s => s.IsAbsent));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AbsentSourcesToggleText))]
    public partial bool ShowAbsentSources { get; set; }

    [RelayCommand]
    private void ToggleAbsentSources() => ShowAbsentSources = !ShowAbsentSources;

    private void OnSourcesListed()
    {
        OnPropertyChanged(nameof(FoundSources));
        OnPropertyChanged(nameof(AbsentSources));
        OnPropertyChanged(nameof(HasFoundSources));
        OnPropertyChanged(nameof(HasAbsentSources));
        OnPropertyChanged(nameof(AbsentSourcesToggleText));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompactStatusText))]
    public partial string StatusText { get; set; } = Strings.LookingForGames;

    [ObservableProperty]
    public partial bool HasContinue { get; set; }

    /// <summary>Shown under the header when playtime cannot be saved, or the library file had to be replaced.</summary>
    public string? StoreNotice => store is null
        ? storeError ?? Strings.PlaytimeCantBeSavedRightNowOmnishelf
        : store.RecoveredFrom is not null
            ? Strings.OmnishelfsLibraryFileWasDamagedSoIt
            : null;

    public bool HasStoreNotice => StoreNotice is not null;

    private CoverCache? covers = CreateCovers(staging: BuildChannel.ForcesTestArtServer);
    private readonly Dictionary<GameKey, Bitmap?> coverBitmaps = [];
    private readonly HashSet<GameKey> coversLoading = [];

    public LibraryViewModel()
    {
        Sources.CollectionChanged += (_, _) => OnSourcesListed();
        WatchFilterSheetInputs();
        // An import added or forgotten changes the Launchers and accounts summary ("7 found · 1 imported").
        foreach (var account in Accounts)
        {
            account.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(AccountRowViewModel.Import) or nameof(AccountRowViewModel.IsAvailable))
                {
                    OnPropertyChanged(nameof(LaunchersGroupSummary));
                    NotifySignInTips();
                }
            };
        }

        (store, storeError) = OpenStore();
        if (store is not null)
        {
            try
            {
                LoadSettings(store);
                IsFirstRun = store.Stats().Count == 0;
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                // Defaults stand.
            }
        }

        Sources.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<SourceStatusViewModel>() ?? [])
            {
                row.PropertyChanged += (_, p) =>
                {
                    if (p.PropertyName == nameof(SourceStatusViewModel.IsEnabled))
                    {
                        OnPropertyChanged(nameof(SourcesSummary));
                        OnPropertyChanged(nameof(LaunchersGroupSummary));
                        OnPropertyChanged(nameof(HasSourceProblem));
                        OnPropertyChanged(nameof(SourcesNavName));
                    }
                };
            }

            OnPropertyChanged(nameof(SourcesSummary));
            OnPropertyChanged(nameof(LaunchersGroupSummary));
            OnPropertyChanged(nameof(HasSourceProblem));
            OnPropertyChanged(nameof(SourcesNavName));
            NotifySignInTips();
        };

        // Section, search, filter, TV and wall changes decide where the sign-in tips show.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Section) or nameof(SelectedFilter) or nameof(IsTvHome) or nameof(ShowWallNow) or nameof(IsTvMode) or nameof(IsSearching))
            {
                NotifySignInTips();
            }
        };
    }

    /// <summary>A launcher couldn't be read: a dot on Sources in the sidebar.</summary>
    public bool HasSourceProblem => Sources.Any(s => s.IsProblem);

    /// <summary>The Sources nav item's accessible name: the red dot is not colour-only.</summary>
    public string SourcesNavName => HasSourceProblem ? Strings.SettingsALauncherHasAProblem : Strings.Settings;

    // ---- Sidebar sections, launcher chips and sort ---------------------------------------------

    /// <summary>Which sidebar item is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle), nameof(ShowGames), nameof(ShowSourcesPage), nameof(ShowHiddenPage), nameof(ShowExplorePage), nameof(ShowShelf),
        nameof(ShowFilters), nameof(ShowLibraryGenres), nameof(ShowLibraryGenresOff), nameof(IsExploreSection), nameof(IsLibrarySection), nameof(IsRecentSection), nameof(IsFavouritesSection), nameof(IsSourcesSection), nameof(IsHiddenSection), nameof(IsNotInstalledSection), nameof(IsVrSection), nameof(ShowVrHeader), nameof(SearchPlaceholder), nameof(IsMoreSection), nameof(IsLibraryTab), nameof(IsRecentTab), nameof(IsFavouritesTab))]
    public partial LibrarySection Section { get; set; }

    partial void OnSectionChanged(LibrarySection value)
    {
        Selected = null;
        RebuildFilters();
        ApplySearch();
        if (value == LibrarySection.Explore)
        {
            _ = RefreshExploreAsync();
        }
    }

    public bool IsNotInstalledSection => Section == LibrarySection.NotInstalled;

    public bool IsLibrarySection => Section == LibrarySection.Library;

    public bool IsRecentSection => Section == LibrarySection.Recent;

    public bool IsFavouritesSection => Section == LibrarySection.Favourites;

    public bool IsSourcesSection => Section == LibrarySection.Sources;

    public bool IsHiddenSection => Section == LibrarySection.Hidden;

    public bool IsExploreSection => Section == LibrarySection.Explore;

    public bool IsVrSection => Section == LibrarySection.Vr;

    public string HeaderTitle => Section switch
    {
        LibrarySection.Recent => Strings.Recent,
        LibrarySection.Favourites => Strings.Favourites,
        LibrarySection.Sources => Strings.Settings,
        LibrarySection.Hidden => Strings.HiddenGames,
        LibrarySection.NotInstalled => Strings.NotInstalled,
        LibrarySection.Explore => Strings.Explore,
        LibrarySection.Vr => Strings.Vr,
        _ => Strings.Library,
    };

    /// <summary>The game grid (Library, Recent and Favourites), as opposed to the Sources and Hidden pages.</summary>
    public bool ShowGames => Section is LibrarySection.Library or LibrarySection.Recent or LibrarySection.Favourites or LibrarySection.NotInstalled or LibrarySection.Vr;

    /// <summary>The desktop Settings page; TV mode has its own (<see cref="IsTvSettingsTab"/>).</summary>
    public bool ShowSourcesPage => Section == LibrarySection.Sources && !IsTvMode;

    public bool ShowHiddenPage => Section == LibrarySection.Hidden;

    public bool ShowExplorePage => Section == LibrarySection.Explore;

    [RelayCommand]
    private void ShowSection(LibrarySection section)
    {
        if (section == LibrarySection.Sources && Section != LibrarySection.Sources)
        {
            // Narrow windows open Settings on its list of groups.
            IsSettingsListOpen = true;
        }

        Section = section;
        Selected = null;
        IsSearchOpen = false;
    }

    // ---- Bottom tab bar (narrow windows): Library, Recent, Favourites, Search, More -------------

    /// <summary>The Search tab is open: in the narrowest windows the search box shows under the heading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCompactSearch), nameof(IsLibraryTab), nameof(IsRecentTab), nameof(IsFavouritesTab), nameof(IsMoreSection))]
    public partial bool IsSearchOpen { get; set; }

    /// <summary>The search box shows in the narrowest windows while the Search tab is open or something is typed.</summary>
    public bool ShowCompactSearch => IsSearchOpen || IsSearching;

    public bool IsLibraryTab => IsLibrarySection && !IsSearchOpen;

    public bool IsRecentTab => IsRecentSection && !IsSearchOpen;

    public bool IsFavouritesTab => IsFavouritesSection && !IsSearchOpen;

    /// <summary>The More tab holds Explore, Not installed, Settings and Hidden, so it shows selected on those.</summary>
    public bool IsMoreSection => Section is LibrarySection.Explore or LibrarySection.NotInstalled or LibrarySection.Sources or LibrarySection.Hidden && !IsSearchOpen;

    /// <summary>The Search tab: searches the whole library, with the box focused.</summary>
    [RelayCommand]
    private void OpenSearch()
    {
        if (Section is not (LibrarySection.Library or LibrarySection.NotInstalled))
        {
            Section = LibrarySection.Library;
        }

        Selected = null;
        IsSearchOpen = true;
        FocusSearch();
    }

    /// <summary>All, each launcher that has games (with its count), and Favourites once there is one.</summary>
    public ObservableCollection<LauncherFilterViewModel> Filters { get; } = [];

    private LauncherFilterViewModel? filter;

    public bool ShowFilters => Section is LibrarySection.Library or LibrarySection.NotInstalled && ShowWall && !IsDetailOpen && Filters.Count > 1;

    /// <summary>The selected chip (two-way with the chip list).</summary>
    public LauncherFilterViewModel? SelectedFilter
    {
        get => filter;
        set
        {
            // The list clears its selection while the chips are rebuilt; that isn't a choice.
            if (value is not null && !ReferenceEquals(value, filter))
            {
                SelectFilter(value);
            }
        }
    }

    [RelayCommand]
    private void SelectFilter(LauncherFilterViewModel chosen)
    {
        foreach (var f in Filters)
        {
            f.IsSelected = ReferenceEquals(f, chosen);
        }

        filter = chosen;
        ApplySearch();
        RebuildLibraryGenreChips();
        OnPropertyChanged(nameof(ShowShelf));
        OnPropertyChanged(nameof(SelectedFilter));
    }

    private void RebuildFilters()
    {
        // The chips count what the open view shows: installed games, or the not-installed ones.
        // While searching, they count the matches, and launchers with none drop out.
        var key = GameTileViewModel.TitleKey(SearchText.Trim());
        List<GameTileViewModel> inView = Section == LibrarySection.NotInstalled ? notInstalledTiles : installedTiles;
        if (key.Length > 0)
        {
            // A Library search also lists the not-installed matches, so the chips count those too.
            var pool = Section == LibrarySection.Library ? installedTiles.Concat(notInstalledTiles) : inView;
            inView = [.. pool.Where(t => t.SortKey.Contains(key, StringComparison.CurrentCultureIgnoreCase))];
        }

        var wanted = new List<LauncherFilterViewModel> { new(Strings.All, null, false, inView.Count) };
        // Launchers by size, then the user's own added games ("Added") after them.
        // A merged tile counts under each launcher it's in.
        wanted.AddRange(inView
            .SelectMany(t => t.Alternates.Prepend(t).Select(c => (c.Game.Source, c.SourceName)).Distinct())
            .GroupBy(c => c.Source)
            .Select(g => new LauncherFilterViewModel(g.Key == SourceId.Manual ? Strings.Added : g.First().SourceName, g.Key, false, g.Count()))
            .OrderBy(f => f.Source == SourceId.Manual)
            .ThenByDescending(f => f.Count)
            .ThenBy(f => f.Label, StringComparer.CurrentCultureIgnoreCase));
        if (Section != LibrarySection.NotInstalled && inView.Any(t => t.IsFavourite))
        {
            wanted.Add(new LauncherFilterViewModel(Strings.Favourites, null, true, null));
        }

        // A search never takes away the chip the user picked: it stays, with 0, so the grid and the chips
        // agree and clearing the search finds it still chosen. Only a rescan falls back to All.
        if (key.Length > 0 && filter is { IsAll: false } chosen && !wanted.Any(f => f.SameAs(chosen)))
        {
            var chip = new LauncherFilterViewModel(chosen.Label, chosen.Source, chosen.IsFavourites, chosen.IsFavourites ? null : 0);
            wanted.Insert(chosen.IsFavourites ? wanted.Count : wanted.Count(f => !f.IsFavourites), chip);
        }

        var same = wanted.Count == Filters.Count && wanted.Zip(Filters).All(p => p.First.SameAs(p.Second) && p.First.Count == p.Second.Count);
        if (!same)
        {
            Filters.Clear();
            foreach (var f in wanted)
            {
                Filters.Add(f);
            }
        }

        // Keep the chosen chip across a rescan; if its launcher has no games now, go back to All.
        var keep = Filters.FirstOrDefault(f => filter is not null && f.SameAs(filter)) ?? Filters[0];
        foreach (var f in Filters)
        {
            f.IsSelected = ReferenceEquals(f, keep);
        }

        filter = keep;
        OnPropertyChanged(nameof(SelectedFilter));
        OnPropertyChanged(nameof(ShowFilters));
        RebuildLibraryGenreChips();
    }

    private const string SortSetting = "sort";

    /// <summary>How the grid is ordered; A–Z by default, kept between runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortLabel), nameof(SortText), nameof(SortByName), nameof(SortByLastPlayed), nameof(SortByMostPlayed), nameof(SortByRecentlyAdded))]
    public partial LibrarySort Sort { get; set; }

    partial void OnSortChanged(LibrarySort value)
    {
        ApplySearch();
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(SortSetting, value.ToString()), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    public string SortLabel => Strings.Format(Strings.SortX, SortName(Sort));

    /// <summary>The sort button's own text, next to its icon: "Name".</summary>
    public string SortText => SortName(Sort);

    public bool SortByName => Sort == LibrarySort.Name;

    public bool SortByLastPlayed => Sort == LibrarySort.LastPlayed;

    public bool SortByMostPlayed => Sort == LibrarySort.MostPlayed;

    public bool SortByRecentlyAdded => Sort == LibrarySort.RecentlyAdded;

    internal static string SortName(LibrarySort sort) => sort switch
    {
        LibrarySort.LastPlayed => Strings.LastPlayed,
        LibrarySort.MostPlayed => Strings.MostPlayed,
        LibrarySort.RecentlyAdded => Strings.RecentlyAdded,
        _ => Strings.Name,
    };

    /// <summary>Only the names of <see cref="LibrarySort"/> are accepted; anything else is A–Z.</summary>
    internal static LibrarySort ParseSort(string? saved) =>
        Enum.TryParse<LibrarySort>(saved, ignoreCase: false, out var sort) && Enum.IsDefined(sort) && saved == sort.ToString() ? sort : LibrarySort.Name;

    [RelayCommand]
    private void SetSort(LibrarySort sort) => Sort = sort;

    /// <summary>The controller's Menu button steps through the orders.</summary>
    [RelayCommand]
    private void NextSort() => Sort = (LibrarySort)(((int)Sort + 1) % Enum.GetValues<LibrarySort>().Length);

    /// <summary>Order a section's games; stable, so ties (and games never played) keep their A–Z order.</summary>
    internal static IEnumerable<GameTileViewModel> Ordered(IEnumerable<GameTileViewModel> pool, LibrarySort sort) => sort switch
    {
        LibrarySort.LastPlayed => pool.OrderByDescending(t => t.Game.LastPlayed ?? DateTimeOffset.MinValue),
        LibrarySort.MostPlayed => pool.OrderByDescending(t => t.Played),
        LibrarySort.RecentlyAdded => pool.OrderByDescending(t => t.Stats?.FirstSeen ?? DateTimeOffset.MinValue),
        _ => pool,
    };

    // ---- Random game -----------------------------------------------------------------------------

    /// <summary>Replaced in tests.</summary>
    internal static Func<int, int> PickIndex { get; set; } = Random.Shared.Next;

    public bool CanPickRandom => installedTiles.Count > 1;

    /// <summary>Opens the page of an installed game picked at random (from the chosen launcher, when one is).</summary>
    [RelayCommand]
    private void PickRandom()
    {
        List<GameTileViewModel> pool = [.. installedTiles.Where(t => filter is null || filter.Matches(t))];
        if (pool.Count == 0)
        {
            pool = installedTiles;
        }

        if (pool.Count == 0)
        {
            return;
        }

        // Not the same game twice in a row when there's a choice.
        var last = lastRandom;
        if (pool.Count > 1 && last is not null)
        {
            pool = [.. pool.Where(t => t.Key != last)];
        }

        var tile = pool[PickIndex(pool.Count)];
        lastRandom = tile.Key;
        Selected = tile;
    }

    private GameKey? lastRandom;

    /// <summary>"Search 37 games".</summary>
    public string SearchPlaceholder => (Section switch { LibrarySection.NotInstalled => notInstalledTiles.Count, LibrarySection.Vr => VrCount, _ => installedTiles.Count }) switch
    {
        0 when IsScanning => Strings.SearchGames,
        1 => Strings.Search1Game,
        var n => Strings.Format(Strings.SearchXGames, n),
    };

    public int LibraryCount => installedTiles.Count;

    /// <summary>The sidebar count, hidden while the first scan runs, so it never says 0 beside the loading tiles.</summary>
    public bool HasLibraryCount => !IsScanning || installedTiles.Count > 0;

    /// <summary>Games owned but not installed (only listed with the setting on).</summary>
    public int NotInstalledCount => notInstalledTiles.Count;

    public bool HasNotInstalled => notInstalledTiles.Count > 0;

    /// <summary>Recent or Favourites has nothing in it yet (not a search miss).</summary>
    public string? SectionEmptyText => !ShowWall || IsSearching || wallCount > 0 ? null : Section switch
    {
        LibrarySection.Recent => Strings.NothingPlayedYetGamesYouPlayFrom,
        LibrarySection.Favourites => Strings.NoFavouritesYetRightClickAGame,
        LibrarySection.Vr => Strings.NoVrGamesYet,
        LibrarySection.Library when installedTiles.Count == 0 => Strings.NoInstalledGamesGamesYouOwnBut,
        _ => filter is { IsFavourites: true } ? Strings.NoFavouritesYet : null,
    };

    public bool HasSectionEmptyText => SectionEmptyText is not null;

    // ---- TV mode and theme ----------------------------------------------------------------------

    /// <summary>Full screen, no sidebar, bigger tiles; F11 or "Exit TV mode" switches back.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTvHome), nameof(ShowWallNow), nameof(ShowHeader), nameof(ShowShelf), nameof(ShowSourcesPage), nameof(IsTvSettingsTab), nameof(ShowPlayHints), nameof(ShowAppsRow))]
    public partial bool IsTvMode { get; set; }

    partial void OnIsTvModeChanged(bool value)
    {
        if (!value)
        {
            IsPowerMenuOpen = false;
            IsTvSetupOpen = false;
            IsConsoleSession = false;
            IsSplashShowing = false;
            Keyboard.Close();
            RestoreDesktopDisplay();
        }

        // TV mode opens on Home; leaving it goes back to the library as it was.
        TvTab = TvTab.Home;
        OnTvTabChanged(TvTab.Home);
    }

    /// <summary>F11, the sidebar button, the menu item and Settings.</summary>
    [RelayCommand]
    private void ToggleTvMode() => IsTvMode = !IsTvMode;

    /// <summary>The TV mode tab, switched with LB and RB (or Page Up and Page Down).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTvHome), nameof(ShowWallNow), nameof(ShowHeader), nameof(ShowShelf), nameof(IsTvHomeTab), nameof(IsTvLibraryTab),
        nameof(IsTvFavouritesTab), nameof(IsTvExploreTab), nameof(IsTvNotInstalledTab), nameof(IsTvSearchTab), nameof(IsTvVrTab), nameof(IsTvSettingsTab), nameof(ShowPlayHints), nameof(ShowAppsRow))]
    public partial TvTab TvTab { get; set; }

    partial void OnTvTabChanged(TvTab value)
    {
        if (value != TvTab.Search)
        {
            Keyboard.Close();
        }

        if (value != TvTab.Search && SearchText.Length > 0)
        {
            SearchText = "";
        }

        Section = value switch
        {
            TvTab.Favourites => LibrarySection.Favourites,
            TvTab.Explore => LibrarySection.Explore,
            TvTab.NotInstalled => LibrarySection.NotInstalled,
            TvTab.Vr => LibrarySection.Vr,
            TvTab.Settings => LibrarySection.Sources,
            _ => LibrarySection.Library,
        };
        Selected = null;
        OnTvSettingsTabChanged(value == TvTab.Settings && IsTvMode);
        if (value == TvTab.Search)
        {
            FocusSearch();
        }
    }

    public bool IsTvHomeTab => TvTab == TvTab.Home;

    public bool IsTvLibraryTab => TvTab == TvTab.Library;

    public bool IsTvFavouritesTab => TvTab == TvTab.Favourites;

    public bool IsTvExploreTab => TvTab == TvTab.Explore;

    public bool IsTvNotInstalledTab => TvTab == TvTab.NotInstalled;

    public bool IsTvSearchTab => TvTab == TvTab.Search;

    public bool IsTvVrTab => TvTab == TvTab.Vr;

    /// <summary>TV Settings: the last tab (Menu's "All settings" opens it too).</summary>
    public bool IsTvSettingsTab => IsTvMode && TvTab == TvTab.Settings;

    /// <summary>The tabs in order; VR and Not installed only when there are such games. The tab text says what it is, the order is LB/RB's.</summary>
    public TvTab[] TvTabs =>
    [
        TvTab.Home, TvTab.Library, TvTab.Favourites,
        .. HasVr ? [TvTab.Vr] : Array.Empty<TvTab>(),
        TvTab.Explore,
        .. HasNotInstalled ? [TvTab.NotInstalled] : Array.Empty<TvTab>(),
        TvTab.Search, TvTab.Settings,
    ];

    [RelayCommand]
    private void ShowTvTab(TvTab tab) => TvTab = tab;

    /// <summary>RB: the next tab, stopping at the last.</summary>
    [RelayCommand]
    private void NextTvTab() => StepTvTab(1);

    /// <summary>LB: the previous tab, stopping at the first.</summary>
    [RelayCommand]
    private void PreviousTvTab() => StepTvTab(-1);

    private void StepTvTab(int step)
    {
        if (!IsTvMode)
        {
            return;
        }

        var tabs = TvTabs;
        var i = Math.Clamp(Math.Max(0, Array.IndexOf(tabs, TvTab)) + step, 0, tabs.Length - 1);
        TvTab = tabs[i];
    }

    /// <summary>TV Home: the hero, Continue playing and the wall. The header (search, chips) is for the other tabs.</summary>
    public bool IsTvHome => IsTvMode && TvTab == TvTab.Home && !IsSearching;

    /// <summary>The header with search, sort and launcher chips: always on the desktop, not on TV Home.</summary>
    /// <summary>The search and sort bar; the game page has its own hero with Back instead.</summary>
    public bool ShowHeader => (!IsTvMode || TvTab is not (TvTab.Home or TvTab.Settings)) && !IsDetailOpen;

    /// <summary>The shelf's featured game: the most recently played, shown 16:9 with "Continue · 2 hours ago".</summary>
    /// <summary>The shelf's wide card: the running game ("Now playing") if there is one, else the last played.</summary>
    public GameTileViewModel? ShelfFeatured => NowPlayingTile ?? Continue.FirstOrDefault();

    public bool HasShelfFeatured => ShelfFeatured is not null;

    public bool HasShelf => HasShelfFeatured || ShelfCovers.Count > 0;

    public bool HasRecentlyAdded => RecentlyAdded.Count > 0;

    /// <summary>The shelf game whose art fills the shelf's background: the one last focused, else the featured game.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShelfOnFeatured))]
    public partial GameTileViewModel? ShelfFocus { get; set; }

    /// <summary>The shelf is on its featured game: its title and meta line show under the ledge.</summary>
    public bool IsShelfOnFeatured => ShelfFocus is { } f && ReferenceEquals(f, ShelfFeatured);

    /// <summary>A tile got focus: when it is on the shelf, the shelf's background follows it.</summary>
    public void FocusTile(GameTileViewModel tile)
    {
        if (ReferenceEquals(tile, ShelfFeatured) || ShelfCovers.Contains(tile))
        {
            ShelfFocus = tile;
        }
    }

    /// <summary>
    /// A shelf tile was clicked or got Enter. On TV Home that plays it (A does the same, View opens its page);
    /// on the desktop, as everywhere else in the library, it opens the game's page.
    /// </summary>
    [RelayCommand]
    private async Task OpenShelfGameAsync(GameTileViewModel tile)
    {
        if (IsTvMode && tile.IsNowPlaying)
        {
            BackToGame();
        }
        else if (IsTvMode)
        {
            await PlayAsync(tile);
        }
        else
        {
            OpenGame(tile);
        }
    }

    /// <summary>Refill the shelf and the Recently added strip from the current tiles, changing only what differs.</summary>
    private void BuildShelf()
    {
        var featured = ShelfFeatured;
        var recent = Continue.Where(t => !ReferenceEquals(t, featured));
        var rest = installedTiles.Where(t => !Continue.Contains(t) && !ReferenceEquals(t, featured));
        SyncList(ShelfCovers, [.. recent.Concat(rest).Take(featured is null ? ShelfCount : ShelfCount - 1)]);
        SyncList(RecentlyAdded, [.. visibleTiles.Where(t => t.Stats?.FirstSeen is not null)
            .OrderByDescending(t => t.Stats!.FirstSeen).ThenBy(t => t.SortKey, StringComparer.CurrentCultureIgnoreCase).Take(RecentlyAddedCount)]);
        if (ShelfFocus is not { } focus || (!ReferenceEquals(focus, featured) && !ShelfCovers.Contains(focus)))
        {
            ShelfFocus = featured ?? ShelfCovers.FirstOrDefault();
        }

        foreach (var name in new[] { nameof(ShelfFeatured), nameof(HasShelfFeatured), nameof(IsShelfOnFeatured), nameof(HasShelf), nameof(HasRecentlyAdded), nameof(ShowShelf), nameof(ShowWallNow) })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>The window's theme changed: placeholders switch between their dark and light tints.</summary>
    public void SetDarkTheme(bool dark)
    {
        if (GameTileViewModel.DarkTheme == dark)
        {
            return;
        }

        GameTileViewModel.DarkTheme = dark;
        foreach (var tile in tileCache.Values.Concat(AllGames).Concat(Continue).Concat(HiddenGames).Append(Selected).OfType<GameTileViewModel>().Distinct())
        {
            tile.ThemeChanged();
        }
    }

    // ---- Favourites --------------------------------------------------------------------------

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleFavouriteAsync(GameTileViewModel tile)
    {
        if (store is null)
        {
            StatusText = Strings.FavouritesNeedTheLibraryFileWhichCouldnt;
            return;
        }

        var key = tile.Key;
        var favourite = !tile.IsFavourite;
        if (!await UseStoreAsync(st => st.SetFavourite(key, favourite), Strings.Format(Strings.CouldntUpdateFavouritesForXTheLibrary, tile.Title)))
        {
            return;
        }

        BuildRows();
        StatusText = favourite ? Strings.Format(Strings.XAddedToFavourites, tile.Title) : Strings.Format(Strings.XRemovedFromFavourites, tile.Title);
    }

    // ---- Which copy Play uses ------------------------------------------------------------------

    /// <summary>Pick <paramref name="copy"/> for Play among the open game's copies.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task UseForPlayAsync(GameTileViewModel copy) => SetPlayCopyAsync(copy);

    /// <summary>Let Play pick the open game's copy again (installed, then played last).</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task LetPlayChooseAsync(GameTileViewModel tile) => SetPlayCopyAsync(null, tile);

    private async Task SetPlayCopyAsync(GameTileViewModel? chosen, GameTileViewModel? within = null)
    {
        var group = Selected is { } page && (chosen ?? within) is { } t && (page == t || page.Alternates.Contains(t)) ? page : within ?? chosen;
        if (store is null || group is null)
        {
            return;
        }

        var keys = group.Alternates.Prepend(group).Select(c => c.Key).ToList();
        var title = group.Title;
        if (!await UseStoreAsync(st => st.SetPlayCopy(chosen?.Key, keys), Strings.Format(Strings.CouldntSaveCopyForX, title)))
        {
            return;
        }

        BuildRows();
        StatusText = chosen is null
            ? Strings.Format(Strings.PlayChoosesCopyOfXAgain, title)
            : Strings.Format(Strings.PlayNowUsesXCopyOfX, chosen.Edition is { } e ? Strings.Format(Strings.JoinDot, chosen.SourceName, e) : chosen.SourceName, title);
    }

    /// <summary>Launchers found on this PC first, then the rest, each group alphabetical; "Added by you" last.</summary>
    public static IEnumerable<SourceResult> InSettingsOrder(IEnumerable<SourceResult> results) =>
        results.OrderBy(r => r.Source.Id == SourceId.Manual)
            .ThenBy(r => r.Status == SourceStatus.NotInstalled)
            .ThenBy(r => r.Source.DisplayName, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>The sources strip in one line, for narrow windows: "8 games from 7 launchers · 1 problem".</summary>
    public string SourcesSummary
    {
        get
        {
            var games = Sources.Sum(s => s.GameCount);
            var launchers = Sources.Count(s => s.IsInstalled && s.IsLauncher);
            var off = Sources.Count(s => !s.IsEnabled);
            var problems = Sources.Count(s => s.IsProblem);
            var text = (games, launchers) switch
            {
                (1, 1) => Strings.SourcesSummaryOneOne,
                (1, _) => Strings.Format(Strings.SourcesSummaryOneGame, launchers),
                (_, 1) => Strings.Format(Strings.SourcesSummaryOneLauncher, games),
                _ => Strings.Format(Strings.SourcesSummary, games, launchers),
            };
            if (off > 0)
            {
                text = Strings.Format(Strings.SourcesSummaryTurnedOff, text, off);
            }

            return problems switch
            {
                0 => text,
                1 => Strings.Format(Strings.SourcesSummaryOneProblem, text),
                _ => Strings.Format(Strings.XXProblems, text, problems),
            };
        }
    }

    /// <summary>
    /// Covers come from the metadata proxy: the production Worker, or the staging one when "Use the test art
    /// server" is on in Settings. Only these two fixed addresses are ever used. Without one (tests), tiles keep their placeholders.
    /// </summary>
    private static CoverCache? CreateCovers(bool staging)
    {
        if (CoversOff)
        {
            return null;
        }

        var proxy = new Uri(staging ? MetadataProxy.StagingUrl : MetadataProxy.DefaultUrl);
        var folder = Services.AppData.In("art");
        // No redirects: the proxy never redirects, so one only ever means something is wrong.
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Omnishelf/0.1");
        return new CoverCache(http, proxy, folder);
    }

    /// <summary>Tests: no art server at all, so nothing is downloaded.</summary>
    internal static bool CoversOff { get; set; }

    /// <summary>The machine scans and the watcher read; the idle check swaps in its fixed library.</summary>
    internal static Func<Omnishelf.Core.Host.IRawHost> CreateHost { get; set; } = WindowsPlatform.CreateHost;

    // ---- Detection rule updates (signed; threat T6) ------------------------------------------------

    private const string RulesCheckedSetting = "rulesLastChecked";
    private const string RulesFailuresSetting = "rulesFailures";

    /// <summary>The rules in use; null only if the rules folder can't even be opened.</summary>
    private readonly Omnishelf.Rules.RulesStore? rules = OpenRules();

    private DateTimeOffset? rulesLastChecked;
    private int rulesFailures;
    private bool checkingRules;

    /// <summary>Replaced in tests; null turns checking off.</summary>
    internal static Func<Omnishelf.Rules.RulesFetcher?> CreateRulesFetcher { get; set; } = () =>
        Omnishelf.Rules.RulesFetcher.Configured(Environment.GetEnvironmentVariable("OMNISHELF_RULES_URL")) is { } url
            ? new Omnishelf.Rules.RulesFetcher(Omnishelf.Rules.RulesFetcher.CreateHandler(), url)
            : null;

    /// <summary>True once this build pins a rules key: only then is anything downloaded (and the Privacy line shown).</summary>
    public bool RulesUpdatesEnabled => rules?.CanAcceptDownloads == true;


    internal static Omnishelf.Rules.RulesStore? OpenRules()
    {
        try
        {
            var folder = Services.AppData.In("rules");
            return new Omnishelf.Rules.RulesStore(folder, Omnishelf.Rules.RulesKeys.Pinned, Omnishelf.Rules.RulesStore.BuiltInBytes());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or Omnishelf.Rules.RulesFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Once a day (later after failures: 1, 2, 4… days, at most a week), plus up to two hours of jitter so
    /// installs don't all ask at once. Never at start-up's critical path and never before a launch.
    /// </summary>
    internal static bool RulesCheckDue(DateTimeOffset? last, int failures, DateTimeOffset now, TimeSpan jitter)
    {
        if (last is not { } l || l > now)
        {
            return true;
        }

        var wait = TimeSpan.FromDays(Math.Min(Math.Pow(2, Math.Clamp(failures, 0, 3)), 7));
        return now - l >= wait + jitter;
    }

    private static readonly TimeSpan RulesJitter = TimeSpan.FromMinutes(Random.Shared.Next(0, 120));

    private async Task CheckRulesIfDueAsync()
    {
        if (rules is not { CanAcceptDownloads: true } store || checkingRules
            || !RulesCheckDue(rulesLastChecked, rulesFailures, DateTimeOffset.UtcNow, RulesJitter) || CreateRulesFetcher() is not { } fetcher)
        {
            return;
        }

        checkingRules = true;
        try
        {
            // Off the UI thread: the download, the signature check and the write.
            var result = await Task.Run(() => fetcher.CheckAsync(store, lifetime.Token)).ConfigureAwait(true);
            rulesFailures = result is null or Omnishelf.Rules.RulesAcceptResult.BadSignature or Omnishelf.Rules.RulesAcceptResult.BadFormat
                or Omnishelf.Rules.RulesAcceptResult.TooLarge or Omnishelf.Rules.RulesAcceptResult.WriteFailed
                ? rulesFailures + 1
                : 0;
            rulesLastChecked = DateTimeOffset.UtcNow;
            var stamp = rulesLastChecked.Value.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            var failures = rulesFailures.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await UseStoreAsync(
                st =>
                {
                    st.SetSetting(RulesCheckedSetting, stamp);
                    st.SetSetting(RulesFailuresSetting, failures);
                },
                Strings.CouldntSaveTheSettingTheLibraryFile).ConfigureAwait(true);

            if (result == Omnishelf.Rules.RulesAcceptResult.Accepted)
            {
                // New detection rules (say, the Xbox games list): look again with them.
                await RefreshCoreAsync(quiet: true).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
        finally
        {
            checkingRules = false;
        }
    }

    // ---- Cover art downloads ----------------------------------------------------------------------

    private const string CoversSetting = "downloadCovers";

    /// <summary>
    /// On by default: covers come from Omnishelf's server, which is sent the launcher and game ID (and the
    /// title for launchers without public art). Off, nothing is asked for; covers already saved still show.
    /// </summary>
    [ObservableProperty]
    public partial bool DownloadCovers { get; set; } = true;

    partial void OnDownloadCoversChanged(bool value)
    {
        OnPropertyChanged(nameof(CanChooseArtServer));
        if (loadingSetting)
        {
            return;
        }

        _ = UseStoreAsync(st => st.SetSetting(CoversSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        if (!value)
        {
            // Off means nothing more is sent: covers already on their way or queued stop now, not when they finish.
            StopArtDownloads();
        }
        else
        {
            // Games that showed a placeholder while downloads were off get another look.
            foreach (var key in coverBitmaps.Where(p => p.Value is null).Select(p => p.Key).ToList())
            {
                coverBitmaps.Remove(key);
            }

            _ = LoadCoversAsync([.. Continue, .. AllGames.Where(t => t.IsInstalled), .. installedTiles, .. HiddenGames]);
            _ = LoadLibraryGenresAsync();
        }

        RebuildLibraryGenreChips();
    }

    // ---- Which art server (Settings > Privacy) ---------------------------------------------------

    private const string ArtServerSetting = "artServer";

    /// <summary>
    /// Off by default: the production art server. On, the staging one, which runs the newest server code
    /// (from preview) and may be down while it's tested. Same requests, same data sent; covers already saved stay.
    /// </summary>
    [ObservableProperty]
    public partial bool UseStagingArtServer { get; set; }

    /// <summary>Preview builds always use the test art server; the switch shows it, checked and greyed.</summary>
    public static bool ArtServerFixed => BuildChannel.ForcesTestArtServer;

    public bool CanChooseArtServer => DownloadCovers && !ArtServerFixed;

    /// <summary>Cancelled when art downloads are turned off; every download from the art server uses it.</summary>
    private CancellationTokenSource? artDownloads;

    /// <summary>
    /// The token for one download from the art server: cancelled when downloads are turned off or the app
    /// closes. Reading saved art uses <see cref="lifetime"/> instead, so it keeps going.
    /// </summary>
    private CancellationToken ArtDownloadsToken => (artDownloads ??= CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)).Token;

    private void StopArtDownloads()
    {
        var stopping = artDownloads;
        artDownloads = null;
        if (stopping is null)
        {
            return;
        }

        stopping.Cancel();
        // Unlinked from the app's lifetime; its token stays readable (cancelled) for anything still holding it.
        stopping.Dispose();
    }

    /// <summary>Read out with the switch, so a screen reader says why it can't be turned off.</summary>
    public static string? ArtServerHelp => ArtServerFixed ? Strings.PreviewBuildsUseTestArtServer : null;

    partial void OnUseStagingArtServerChanged(bool value)
    {
        if (ArtServerFixed && !value)
        {
            UseStagingArtServer = true;
            return;
        }

        if (!CoversOff)
        {
            covers = CreateCovers(value);
        }

        if (loadingSetting)
        {
            return;
        }

        _ = UseStoreAsync(st => st.SetSetting(ArtServerSetting, value ? "staging" : "production"), "Couldn't save the setting: the library file is busy or read-only.");

        // Misses remembered from the other server (say, while staging was down) aren't trusted.
        var fresh = covers;
        _ = Task.Run(() =>
        {
            try
            {
                fresh?.ClearMisses();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A locked folder: the misses simply expire on their own.
            }
        });

        // Games still showing a placeholder get another look from the new server.
        foreach (var key in coverBitmaps.Where(p => p.Value is null).Select(p => p.Key).ToList())
        {
            coverBitmaps.Remove(key);
        }

        _ = LoadCoversAsync([.. Continue, .. AllGames.Where(t => t.IsInstalled), .. installedTiles, .. HiddenGames]);
        if (Section == LibrarySection.Explore)
        {
            _ = RefreshExploreAsync();
        }
    }

    // ---- Opt-in anonymous usage stats -----------------------------------------------------------

    private const string UsageStatsSetting = "usageStats";
    private const string StatsSentSetting = "statsLastSent";
    private const string StatsFailuresSetting = "statsFailures";

    /// <summary>Failures since the last summary, counted only while the setting is on.</summary>
    private Dictionary<string, int> statsFailures = new(StringComparer.Ordinal);

    /// <summary>Crash file; tests point it elsewhere.</summary>
    internal static string CrashFile { get; set; } = UsageStats.CrashFile;

    /// <summary>Counts one failure for the next summary (when it's on): never a title, path or message.</summary>
    internal void CountFailure(string kind, SourceId source)
    {
        if (!ShareUsageStats)
        {
            return;
        }

        var key = UsageStats.FailureKey(kind, source.Value);
        if (!UsageStats.IsFailureKey(key) || (!statsFailures.ContainsKey(key) && statsFailures.Count >= UsageStats.MaxFailureKinds))
        {
            return;
        }

        statsFailures[key] = Math.Min(statsFailures.GetValueOrDefault(key) + 1, UsageStats.MaxCount);
        var saved = UsageStats.FormatFailures(statsFailures);
        _ = UseStoreAsync(st => st.SetSetting(StatsFailuresSetting, saved), "Couldn't save the setting: the library file is busy or read-only.");
        OnPropertyChanged(nameof(StatsPreview));
    }

    /// <summary>Forget counted failures and crashes (after a summary, or when the setting goes off).</summary>
    private void ClearStatsRecords()
    {
        statsFailures = new(StringComparer.Ordinal);
        _ = UseStoreAsync(st => st.SetSetting(StatsFailuresSetting, ""), Strings.CouldntSaveTheSettingTheLibraryFile);
        try
        {
            File.Delete(CrashFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again after the next summary.
        }

        OnPropertyChanged(nameof(StatsPreview));
    }

    private DateTimeOffset? statsLastSent;
    private bool sendingStats;

    /// <summary>Off by default; on, one summary a week (exactly <see cref="StatsPreview"/>) goes to the proxy.</summary>
    [ObservableProperty]
    public partial bool ShareUsageStats { get; set; }

    partial void OnShareUsageStatsChanged(bool value)
    {
        if (loadingSetting)
        {
            return;
        }

        UsageStats.Enabled = value;
        _ = UseStoreAsync(st => st.SetSetting(UsageStatsSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        if (value)
        {
            _ = SendStatsIfDueAsync();
        }
        else
        {
            ClearStatsRecords();
        }
    }

    /// <summary>The summary as it would be sent now, shown under the setting.</summary>
    public string StatsPreview => UsageStats.Build(
        typeof(LibraryViewModel).Assembly.GetName().Version ?? new Version(0, 0, 0),
        Environment.OSVersion.Version,
        System.Runtime.InteropServices.RuntimeInformation.OSArchitecture,
        Sources.Where(r => r.IsLauncher && r.IsInstalled).Select(r => (r.Id, r.InstalledCount)),
        [.. StatsFeatures()],
        statsFailures,
        UsageStats.ReadCrashes(CrashFile));

    /// <summary>"Last sent: never" or the local date, under the summary.</summary>
    public string StatsLastSentText => statsLastSent is { } t
        ? Strings.Format(Strings.LastSentX, t.ToLocalTime().ToString("d MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture))
        : Strings.LastSentNever;

    private IEnumerable<string> StatsFeatures()
    {
        if (ShowOwnedGames)
        {
            yield return "owned";
        }

        if (MergeDuplicates)
        {
            yield return "merge";
        }

        if (KeepInTray)
        {
            yield return "tray";
        }

        if (manualEntries.Count > 0)
        {
            yield return "manual";
        }

    }

    /// <summary>After a scan, with the setting on and a week gone by: send the summary once.</summary>
    private async Task SendStatsIfDueAsync()
    {
        if (!ShareUsageStats || sendingStats || Sources.Count == 0 || !UsageStats.Due(statsLastSent, DateTimeOffset.UtcNow) || CoversOff)
        {
            return;
        }

        sendingStats = true;
        try
        {
            var summary = StatsPreview;
            // No redirects: a 307 must never re-post the summary to another host.
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Omnishelf/0.1");
            // Summaries always go to the production server, whichever art server is in use.
            await UsageStats.SendAsync(http, new Uri(MetadataProxy.DefaultUrl), summary, lifetime.Token).ConfigureAwait(true);

            // Sent or not, the next try is a week away: a summary is never retried on every scan, and
            // what it counted starts again from zero.
            ClearStatsRecords();
            statsLastSent = DateTimeOffset.UtcNow;
            OnPropertyChanged(nameof(StatsLastSentText));
            var stamp = statsLastSent.Value.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            await UseStoreAsync(st => st.SetSetting(StatsSentSetting, stamp), "Couldn't save the setting: the library file is busy or read-only.").ConfigureAwait(true);
        }
        finally
        {
            sendingStats = false;
        }
    }

    /// <summary>Load covers for these tiles in the background (four downloads at a time); each appears when ready.</summary>
    private async Task LoadCoversAsync(IReadOnlyList<GameTileViewModel> tiles)
    {
        var wanted = new List<GameTileViewModel>();
        foreach (var tile in tiles)
        {
            // Without the proxy only the user's own images load.
            if (covers is null && !CustomCovers.IsOurs(tile.Stats?.CustomCover))
            {
                continue;
            }

            if (coverBitmaps.TryGetValue(tile.Key, out var known))
            {
                tile.Cover = known;
            }
            else if (coversLoading.Add(tile.Key))
            {
                wanted.Add(tile);
            }
        }

        await Task.WhenAll(wanted.Select(LoadCoverAsync));
    }

    /// <summary>At most this many covers are read and decoded at once, off the UI thread.</summary>
    private readonly SemaphoreSlim coverDecodes = new(4);

    /// <summary>
    /// At most this many covers are downloaded at once. Separate from <see cref="coverDecodes"/>: a busy art server
    /// can hold these for minutes, and covers already saved must not wait behind them.
    /// </summary>
    private readonly SemaphoreSlim coverDownloads = new(4);

    /// <summary>
    /// Finding, downloading, reading and decoding happen on a worker thread (a cached cover used to be
    /// decoded on the UI thread, hundreds in one burst, which froze the window); tiles are only touched
    /// back on the UI thread. A cover already on this PC never waits for a download.
    /// </summary>
    private async Task LoadCoverAsync(GameTileViewModel tile)
    {
        var own = CustomCovers.PathOf(tile.Stats?.CustomCover);
        var game = tile.Game;
        Bitmap? bitmap;
        try
        {
            // Read once: the worker never touches the source, which is disposed when the app closes.
            var token = lifetime.Token;
            (bitmap, var found) = await DecodeSavedAsync(own, game, token).ConfigureAwait(true);
            while (!found && DownloadCovers)
            {
                var stopped = await DownloadCoverAsync(game, token).ConfigureAwait(true);
                (bitmap, found) = await DecodeSavedAsync(own, game, token).ConfigureAwait(true);

                // Stopped by downloads being turned off. Turned back on already: this tile is still marked
                // as loading, so the reload skipped it and it's asked for here, once. Still off: no cover yet,
                // and turning downloads on asks again.
                if (!stopped)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            coversLoading.Remove(tile.Key);
            return;
        }
        catch (ObjectDisposedException)
        {
            // The app is closing.
            return;
        }

        if (lifetime.IsCancellationRequested)
        {
            // Decoded as the app closed: nothing will show it.
            bitmap?.Dispose();
            return;
        }

        if (ImagesReleased && bitmap is not null)
        {
            // Let go while it loaded (the window went out of sight again): not kept; it loads again when the window
            // is back. The GC frees it.
            coversLoading.Remove(tile.Key);
            return;
        }

        coverBitmaps[tile.Key] = bitmap;
        coversLoading.Remove(tile.Key);
        foreach (var t in Continue.Concat(visibleTiles).Concat(HiddenGames).Where(t => t.Key == tile.Key))
        {
            t.Cover = bitmap;
        }

        if (Selected?.Key == tile.Key)
        {
            Selected.Cover = bitmap;
        }
    }

    /// <summary>
    /// Downloads this game's cover into the cache, if there is one. True when it was stopped because downloads
    /// were turned off (then it's asked for again when they're back on). <paramref name="ct"/> is cancelled only
    /// when the app closes.
    /// </summary>
    private async Task<bool> DownloadCoverAsync(DetectedGame game, CancellationToken ct)
    {
        await coverDownloads.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            // Read after the wait, not before: downloads may have been turned off, or the art server changed,
            // while this cover waited for a slot.
            if (covers is not { } cache)
            {
                return false;
            }

            if (!DownloadCovers)
            {
                return true;
            }

            var fetch = ArtDownloadsToken;
            await Task.Run(() => cache.GetAsync(game, fetch), fetch).ConfigureAwait(true);
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return true;
        }
        finally
        {
            coverDownloads.Release();
        }
    }

    /// <summary>The user's own or the saved cover, decoded, and whether there is one (it may not decode). Never goes online.</summary>
    private async Task<(Bitmap? Bitmap, bool Found)> DecodeSavedAsync(string? own, DetectedGame game, CancellationToken ct)
    {
        await coverDecodes.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            var cache = covers;
            return await Task.Run(() => FindAndDecodeAsync(own, cache, game, ct), ct).ConfigureAwait(true);
        }
        finally
        {
            coverDecodes.Release();
        }
    }

    private static async Task<(Bitmap? Bitmap, bool Found)> FindAndDecodeAsync(string? own, CoverCache? cache, DetectedGame game, CancellationToken ct)
    {
        var file = own is not null && File.Exists(own) ? own
            : cache is not null ? await cache.GetAsync(game, ct, download: false).ConfigureAwait(false)
            : null;
        if (file is null)
        {
            return (null, false);
        }

        // No new decodes start while the app closes.
        ct.ThrowIfCancellationRequested();
        return (Decode(file), true);

        static Bitmap? Decode(string file)
        {
            try
            {
                // Decoded at tile size (2x for high-DPI) so a big cover doesn't cost memory.
                using var stream = File.OpenRead(file);
                return Bitmap.DecodeToWidth(stream, 320);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>%LOCALAPPDATA%\Omnishelf\library.db. Without it the app still works, it just forgets playtime.</summary>
    private static (LibraryStore? Store, string? Error) OpenStore()
    {
        try
        {
            return (LibraryStore.Open(Services.AppData.In("library.db")), null);
        }
        catch (InvalidOperationException)
        {
            // Written by a newer Omnishelf; left untouched so updating again keeps its history.
            return (null, Strings.YourLibraryWasSavedByANewer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return (null, null);
        }
    }

    /// <summary>Watch launched games until the app closes, saving each session as it goes and when it ends.</summary>
    public async Task TrackAsync()
    {
        try
        {
            await tracker.RunAsync(
                s =>
                {
                    NoteUnsaved(s);
                    Dispatcher.UIThread.Post(() => OnSessionChanged(s));
                },
                lifetime.Token,
                SaveRunning);
        }
        catch (OperationCanceledException)
        {
            // App closing.
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        // Posted wall batches stop adding tiles to a closing window.
        wallFill++;
        watcher?.Dispose();
        watcher = null;
        lifetime.Cancel();
        StopArtDownloads();
        lifetime.Dispose();

        // Waits for a store call already running (they are short), and stops any still queued.
        lock (storeLock)
        {
            // The game may well be running still: its playtime so far is kept.
            SaveUnsaved();
            storeClosed = true;
            store?.Dispose();
        }

        covers?.Dispose();
        rules?.Dispose();
        foreach (var bitmap in coverBitmaps.Values)
        {
            bitmap?.Dispose();
        }
    }

    /// <summary>A launched game started, closed or failed to start (on the UI thread). TV mode hands it the foreground.</summary>
    public event EventHandler<PlaySession>? GameSessionChanged;

    /// <summary>The running processes of this game's launcher client, so TV mode can come back in front of it.</summary>
    public IReadOnlyCollection<int> LauncherProcessIds(DetectedGame game)
    {
        var exe = Continue.Concat(visibleTiles).FirstOrDefault(t => t.Game.Source == game.Source && t.Game.ExternalId == game.ExternalId)?.Result.Probe.LauncherExe;
        if (exe is null || !OperatingSystem.IsWindows())
        {
            return [];
        }

        // A VR game leaves SteamVR's window behind when it closes: Omnishelf may come back over it too.
        return game.Source == SourceId.Steam && game.Vr != VrSupport.None
            ? [.. WindowsPlatform.ProcessIdsOf(exe), .. SteamVrProcessIds()]
            : WindowsPlatform.ProcessIdsOf(exe);
    }

    /// <summary>
    /// A game Omnishelf started is starting or running. Then Omnishelf does no background work apart from the
    /// tracker's process check (every 30 s once the game is up): the watcher stops polling, the window coming
    /// back doesn't rescan, and update checks wait. Anything that changed meanwhile is picked up when it ends.
    /// </summary>
    public bool IsGameActive => tracker.Active.Any(x => x.IsActive);

    /// <summary>Raised when <see cref="IsGameActive"/> changes (on the UI thread), for the updater.</summary>
    public event EventHandler<bool>? GameActiveChanged;

    private bool gameWasActive;

    private void UpdateGameActive()
    {
        var active = IsGameActive;
        if (active == gameWasActive)
        {
            return;
        }

        gameWasActive = active;
        if (watcher is not null)
        {
            watcher.Paused = active;
        }

        GameActiveChanged?.Invoke(this, active);
    }

    private void OnSessionChanged(PlaySession s)
    {
        GameSessionChanged?.Invoke(this, s);
        UpdateGameActive();
        StatusText = Describe(s);
        SetState(s.Game, s.State switch
        {
            SessionState.Running => TileState.Running,
            SessionState.Starting => s.StartupWindow > SessionTracker.StartupWindow ? TileState.Waiting : TileState.Starting,
            _ => TileState.Idle,
        });
        if (SetPlayingSince(s.Game, s.State == SessionState.Running ? s.FirstSeen ?? DateTimeOffset.Now : null))
        {
            BuildShelf();
        }

        if (Overlay.Tile?.Game is { } shown && shown.Source == s.Game.Source && shown.ExternalId == s.Game.ExternalId)
        {
            if (s.State == SessionState.Running)
            {
                Overlay.Hide();
            }
            else if (s.State == SessionState.Failed && s.StartupWindow <= SessionTracker.StartupWindow)
            {
                CountFailure("launch:notstarted", s.Game.Source);
                Overlay.ShowError(Overlay.Tile, Strings.Format(Strings.XDidNotStartWithinTwoMinutes, s.Game.Title),
                    LaunchPlanValidator.OpenLauncherFor(s.Game, Overlay.Tile.Result.Probe) is not null);
            }
            else if (s.State == SessionState.Failed)
            {
                Overlay.Hide();
            }
        }

        if (s is { State: SessionState.Closed, FirstSeen: { } first, LastSeen: { } last } && store is not null)
        {
            SaveSessionAsync(GameKey.Of(s.Game), s.Game.Title, first, last).ContinueWith(
                t => System.Diagnostics.Trace.TraceError($"Saving a play session failed: {t.Exception}"),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
    }

    private async Task SaveSessionAsync(GameKey key, string title, DateTimeOffset first, DateTimeOffset last)
    {
        if (await UseStoreAsync(st => st.AddSession(key, first, last), Strings.Format(Strings.CouldntSavePlaytimeForXTheLibrary, title)))
        {
            unsaved.TryRemove(new((key, first), last));
            BuildRows();
        }
    }

    /// <summary>
    /// The file and arguments the user agreed to on an earlier launch. A short read under the store lock
    /// (it waits for a running background call). Any failure counts as not confirmed, so the user is asked.
    /// </summary>
    private string? StoredConfirmation(GameKey key)
    {
        if (store is null)
        {
            return null;
        }

        try
        {
            lock (storeLock)
            {
                return storeClosed ? null : store.ConfirmedExe(key);
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs one library-file call on a background thread, queued behind earlier ones, then reloads the
    /// per-game stats. Back on the UI thread it returns false (and says why in the status line) if the
    /// file failed, so the UI never waits on disk and a failure never crashes the app.
    /// </summary>
    private async Task<bool> UseStoreAsync(Action<LibraryStore> work, string failure)
    {
        if (store is null)
        {
            return false;
        }

        var run = storeQueue.ContinueWith(
            _ =>
            {
                lock (storeLock)
                {
                    if (storeClosed)
                    {
                        return null;
                    }

                    work(store);
                    return store.Stats();
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
        storeQueue = run;

        try
        {
            if (await run.ConfigureAwait(true) is not { } fresh)
            {
                return false;
            }

            stats = fresh;
            return true;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
        {
            StatusText = failure;
            return false;
        }
    }

    private static string Describe(PlaySession s) => s.State switch
    {
        SessionState.Running => Strings.Format(Strings.PlayingX, s.Game.Title),
        SessionState.Closed => Strings.Format(Strings.XClosedAfterX, s.Game.Title, Duration(s.Played)),
        // When the user had to press Play, running out of time most likely means they chose not to.
        SessionState.Failed when s.StartupWindow > SessionTracker.StartupWindow => Strings.Format(Strings.StoppedWaitingForX, s.Game.Title),
        SessionState.Failed => Strings.Format(Strings.XDidNotStartWithinTwoMinutesShort, s.Game.Title),
        _ => Strings.Format(Strings.StartingX, s.Game.Title),
    };

    /// <summary>"under a minute", "45 min", "2 h 5 min" (matches the detail page).</summary>
    internal static string Duration(TimeSpan t) => t.TotalMinutes switch
    {
        < 1 => Strings.UnderAMinute,
        < 60 => Strings.Format(Strings.XMin, (int)t.TotalMinutes),
        _ => t.Minutes == 0 ? Strings.Format(Strings.XH, (int)t.TotalHours) : Strings.Format(Strings.XHXMin, (int)t.TotalHours, t.Minutes),
    };

    [RelayCommand]
    public Task RefreshAsync() => RefreshCoreAsync(quiet: false);

    // ---- Live updates: rescan quietly when a launcher's files change ----------------------------

    private LibraryWatcher? watcher;
    private bool refreshing;
    private bool refreshPending;
    private DateTimeOffset lastScan = DateTimeOffset.MinValue;

    /// <summary>When the window comes back, rescan if the last scan is this old (Xbox, EA and Battle.net have nothing to watch).</summary>
    public static readonly TimeSpan ActivationRescanAge = TimeSpan.FromSeconds(20);

    /// <summary>The window was activated: catch changes nothing watches.</summary>
    public void OnWindowActivated()
    {
        // Before the first scan finishes there is nothing to refresh: the app starts that scan itself.
        if (!refreshing && !gameWasActive && lastScan != DateTimeOffset.MinValue && DateTimeOffset.UtcNow - lastScan > ActivationRescanAge)
        {
            _ = RefreshCoreAsync(quiet: true);
        }
    }

    private void OnWatcherChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(sender, watcher))
            {
                _ = RefreshCoreAsync(quiet: true);
            }
        });

    private void Rewatch(IEnumerable<SourceResult> scanned)
    {
        watcher?.Dispose();
        if (lifetime.IsCancellationRequested)
        {
            watcher = null;
            return;
        }

        watcher = new LibraryWatcher(CreateHost(), scanned.Select(r => (r.Source, r.Probe))) { Paused = gameWasActive };
        watcher.Changed += OnWatcherChanged;
    }

    /// <summary>
    /// One scan. Quiet scans (a watched change, the window coming back) keep the wall as it is, with no
    /// placeholder tiles or status text, and tiles are reused so focus and scroll stay put. A scan asked
    /// for while one runs is run once more afterwards, so the last change is never missed.
    /// </summary>
    private async Task RefreshCoreAsync(bool quiet)
    {
        if (refreshing)
        {
            refreshPending = true;
            return;
        }

        refreshing = true;
        try
        {
            do
            {
                refreshPending = false;
                await ScanOnceAsync(quiet).ConfigureAwait(true);
                quiet = true;
            }
            while (refreshPending && !lifetime.IsCancellationRequested);
        }
        finally
        {
            refreshing = false;
        }
    }

    private bool startTimed;

    private async Task ScanOnceAsync(bool quiet)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!quiet)
        {
            StatusText = Strings.LookingForGames;
            IsScanning = true;
        }

        try
        {
            // A launcher that is turned off isn't read at all: it gets an empty result, not a scan.
            var all = AllSources.Create(rules?.Current);
            var off = disabledSources.ToHashSet(StringComparer.Ordinal);
            var manual = new ManualSource(manualEntries);
            var toScan = all.Where(s => !off.Contains(s.Id.Value)).Append(manual).ToList();
            var scanned = await ScanWithProgressAsync(new DetectionRunner(CreateHost(), includeOwned: ShowOwnedGames), toScan, quiet);
            scanned = await KeepOwnedListsAsync(scanned, all.Where(s => off.Contains(s.Id.Value)).Select(s => s.Id).ToList());
            var byId = scanned.ToDictionary(r => r.Source.Id.Value, StringComparer.Ordinal);
            lastResults = ApplyAccounts([.. all.Append(manual).Select(s => byId.GetValueOrDefault(s.Id.Value)
                ?? new SourceResult(s, SourceStatus.NotInstalled, SourceProbe.NotInstalled, [], null, TimeSpan.Zero, []))]);
            lastScan = DateTimeOffset.UtcNow;
            Rewatch(scanned);
            foreach (var r in scanned)
            {
                if (r.Status is SourceStatus.Failed or SourceStatus.TimedOut)
                {
                    CountFailure(r.Status == SourceStatus.Failed ? "scan:failed" : "scan:timeout", r.Source.Id);
                }

                // Once a run, not once a scan: the same broken file fails every time.
                if (r.OwnedLoss != OwnedLoss.None && ownedLossCounted.Add(r.Source.Id))
                {
                    CountFailure(r.OwnedLoss == OwnedLoss.Failed ? "owned:failed" : "owned:empty", r.Source.Id);
                }
            }
        }
        finally
        {
            HasScannedOnce = true;
            IsScanning = false;
        }

        Sources.Clear();
        foreach (var r in InSettingsOrder(lastResults.Where(r => r.Source.Id != SourceId.Manual || r.Games.Count > 0)))
        {
            Sources.Add(new SourceStatusViewModel(r, !disabledSources.Contains(r.Source.Id.Value), OnSourceToggled));
        }

        var games = lastResults.SelectMany(r => r.Games).ToList();
        await UseStoreAsync(st => st.SyncDetected(games, DateTimeOffset.UtcNow), Strings.FoundYourGamesButCouldntUpdateThe);
        var count = BuildRows();
        Timings.Record(quiet ? "rescan-quiet" : "rescan", clock.Elapsed, count);
        if (!startTimed)
        {
            // The first scan's games are on screen now: cold start to library, process start included.
            startTimed = true;
            if (Timings.SinceProcessStart() is { } sinceStart)
            {
                Timings.Record("cold-start-to-library", sinceStart, count);
            }
        }
        if (!HasVr && Section == LibrarySection.Vr)
        {
            Section = LibrarySection.Library;
            if (TvTab == TvTab.Vr)
            {
                TvTab = TvTab.Library;
            }
        }

        if (!HasNotInstalled && Section == LibrarySection.NotInstalled)
        {
            Section = LibrarySection.Library;
            if (TvTab == TvTab.NotInstalled)
            {
                TvTab = TvTab.Library;
            }
        }

        if (!quiet || StatusText is null || IsCountStatus(StatusText))
        {
            // A quiet scan doesn't replace "Playing …" or an error, only the count.
            StatusText = CountStatus(count);
            countStatus = StatusText;
        }

        OnPropertyChanged(nameof(StatsPreview));
        _ = SendStatsIfDueAsync();
        _ = CheckRulesIfDueAsync();
    }

    // ---- The last good list of games that aren't installed ------------------------------------

    /// <summary>Where the lists are kept; tests point it elsewhere.</summary>
    internal static Func<OwnedListKeeper> CreateOwnedLists { get; set; } = () => new OwnedListKeeper(new AccountImportStore(Services.AppData.In("owned")));

    /// <summary>Launchers whose lost list was already counted for the usage summary since the app started.</summary>
    private readonly HashSet<SourceId> ownedLossCounted = [];

    /// <summary>Saves each launcher's good list, or falls back to it, on a worker thread. A turned-off launcher's list is deleted.</summary>
    private Task<List<SourceResult>> KeepOwnedListsAsync(List<SourceResult> scanned, List<SourceId> turnedOff)
    {
        var owned = ShowOwnedGames;
        var lists = CreateOwnedLists();
        return Task.Run(() =>
        {
            foreach (var source in turnedOff)
            {
                lists.Forget(source);
            }

            return scanned.Select(r => lists.Apply(r, owned, DateTimeOffset.UtcNow)).ToList();
        });
    }

    // ---- Start screen: which launchers have answered during a visible scan ---------------------

    /// <summary>One row per launcher being read, shown on the start screen during the first scan.</summary>
    public ObservableCollection<ScanRowViewModel> ScanRows { get; } = [];

    /// <summary>How many launchers have answered, 0 to 1, for the start screen's line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanProgressText))]
    public partial double ScanFraction { get; private set; }

    /// <summary>"3 of 7 launchers checked", for screen readers.</summary>
    public string ScanProgressText => Strings.Format(Strings.XLaunchersOfXChecked, ScanRows.Count(r => r.IsDone), ScanRows.Count);

    /// <summary>A scan has finished (or tiles were shown): the start screen never comes back after that.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartScreen), nameof(IsBusy))]
    public partial bool HasScannedOnce { get; private set; }

    /// <summary>
    /// The branded start screen: up while the first scan runs, so a slow launcher reads as progress
    /// rather than a frozen window. A console start shows the same content on its black splash instead.
    /// </summary>
    public bool ShowStartScreen => IsScanning && !HasScannedOnce && !IsSplashShowing && IsFirstRun && !IsStartSkipped;

    /// <summary>
    /// No game has ever been saved to the library file: the start screen is for this first run only.
    /// Later starts open on the library's placeholders, which fill in as the scan finishes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartScreen))]
    public partial bool IsFirstRun { get; internal set; } = true;

    /// <summary>The first scan has run past <see cref="StartSkipAfter"/>: "Show my library now" appears.</summary>
    [ObservableProperty]
    public partial bool CanSkipStartScreen { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartScreen))]
    public partial bool IsStartSkipped { get; private set; }

    /// <summary>How long the start screen waits before offering to show the library while launchers still answer.</summary>
    internal static readonly TimeSpan StartSkipAfter = TimeSpan.FromSeconds(8);

    [RelayCommand]
    private void SkipStartScreen() => IsStartSkipped = true;

    private async Task OfferStartSkipAsync()
    {
        try
        {
            await Task.Delay(StartSkipAfter, lifetime.Token).ConfigureAwait(true);
            CanSkipStartScreen = ShowStartScreen;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The app closed first.
        }
    }

    /// <summary>The start screen's one announced line: "Looking for your games", then "Found 58 games" when the scan ends.</summary>
    public string StartCaption => IsScanning ? Strings.LookingForYourGames : CountStatus(installedTiles.Count);

    /// <summary>Runs every source at once; on a visible scan each launcher's row fills in as it answers.</summary>
    private async Task<List<SourceResult>> ScanWithProgressAsync(DetectionRunner runner, List<ISource> sources, bool quiet)
    {
        if (!quiet)
        {
            if (!HasScannedOnce && IsFirstRun)
            {
                _ = OfferStartSkipAsync();
            }

            ScanRows.Clear();
            foreach (var s in sources.Where(s => s.Id != SourceId.Manual))
            {
                ScanRows.Add(new ScanRowViewModel(s.Id.Value, s.DisplayName));
            }

            ScanFraction = 0;
        }

        var results = new List<SourceResult>(sources.Count);
        await foreach (var done in Task.WhenEach(sources.Select(s => runner.RunAsync(s))))
        {
            var result = await done;
            results.Add(result);
            if (!quiet && ScanRows.FirstOrDefault(r => r.Id == result.Source.Id.Value) is { } row)
            {
                row.Finish(result);
                ScanFraction = ScanRows.Count == 0 ? 1 : (double)ScanRows.Count(r => r.IsDone) / ScanRows.Count;
            }
        }

        return results;
    }

    // ---- Library: search, hidden games, empty and scanning states -----------------------------

    private List<GameTileViewModel> visibleTiles = [];
    private List<GameTileViewModel> installedTiles = [];
    private List<GameTileViewModel> notInstalledTiles = [];

    private void SetVisible(List<GameTileViewModel> tiles)
    {
        visibleTiles = tiles;
        installedTiles = [.. tiles.Where(t => t.IsInstalled)];
        notInstalledTiles = [.. tiles.Where(t => !t.IsInstalled)];
        OnPropertyChanged(nameof(CanPickRandom));
        OnPropertyChanged(nameof(NotInstalledCount));
        OnPropertyChanged(nameof(HasNotInstalled));
        OnPropertyChanged(nameof(VrCount));
        OnPropertyChanged(nameof(HasVr));
        OnPropertyChanged(nameof(TvTabs));
        RaiseSteamChanged();

        // A rescan changed the library while Explore is open: rebuild from saved info (no lookups mid-pass).
        if (Section == LibrarySection.Explore && ExploreProgress is null)
        {
            _ = RefreshExploreAsync();
        }
    }

    private string? countStatus;

    private static string CountStatus(int count) => count switch { 0 => Strings.NoInstalledGamesFoundYet, 1 => Strings.N1Game, _ => Strings.Format(Strings.XGames, count) };

    /// <summary>The status line still shows the last scan's count, not "Playing …" or an error.</summary>
    private bool IsCountStatus(string? status) => status == countStatus;

    // ---- The "Show games I own but haven't installed" setting ------------------------------------

    private const string ShowOwnedSetting = "showOwnedGames";
    private const string WindowSetting = "window";
    private const string MergeSetting = "mergeDuplicates";

    /// <summary>The same game from different launchers shows once (on by default; titles decide).</summary>
    [ObservableProperty]
    public partial bool MergeDuplicates { get; set; } = true;

    partial void OnMergeDuplicatesChanged(bool value)
    {
        if (loadingSetting)
        {
            return;
        }

        _ = UseStoreAsync(st => st.SetSetting(MergeSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        BuildRows();
    }

    private const string TraySetting = "keepInTray";

    /// <summary>
    /// Closing the window leaves Omnishelf in the notification area, still timing games and watching for
    /// installs; Quit there (or in the menu) exits. Off by default.
    /// </summary>
    [ObservableProperty]
    public partial bool KeepInTray { get; set; }

    partial void OnKeepInTrayChanged(bool value)
    {
        OnPropertyChanged(nameof(StartAtSignInCaption));
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(TraySetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    // ---- Start at sign-in, and the first-close notice ----------------------------------------

    /// <summary>Replaced in tests; the real one writes the user's Run key, for an installed copy only.</summary>
    internal static Func<SignInStart> CreateSignInStart { get; set; } = () => new SignInStart(new SignInStart.RunKey(), InstalledExePath());

    private static string? InstalledExePath()
    {
        try
        {
            return Velopack.Locators.VelopackLocator.IsCurrentSet && Velopack.Locators.VelopackLocator.Current.CurrentlyInstalledVersion is not null
                ? Environment.ProcessPath
                : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private SignInStart? signInStart;

    private SignInStart SignIn => signInStart ??= CreateSignInStart();

    /// <summary>Shown only for an installed copy: a build run from a folder has no lasting path to start.</summary>
    public bool CanStartAtSignIn => SignIn.CanUse;

    /// <summary>
    /// Start Omnishelf when I sign in to Windows. Kept only in Windows (the Run key), never in Omnishelf's
    /// settings, so importing a settings file can't turn it on. With "keep running" on, it starts in the
    /// notification area; otherwise its window opens.
    /// </summary>
    public bool StartAtSignIn
    {
        get => SignIn.IsOn;
        set
        {
            if (value == SignIn.IsOn)
            {
                return;
            }

            if (!SignIn.Set(value))
            {
                StatusText = Strings.WindowsDidntAllowOmnishelfToChangeIts;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(StartAtSignInCaption));
            OnPropertyChanged(nameof(CanStartInTv));
        }
    }

    public string StartAtSignInCaption => KeepInTray
        ? Strings.ItStartsQuietlyInTheNotificationArea
        : Strings.ItsWindowOpensWhenYouSignIn;

    /// <summary>On start: if the sign-in entry is there but names another path, point it at this copy.</summary>
    internal void RepairSignInStart() => SignIn.Repair();

    // ---- Console start: straight into TV mode at sign-in -------------------------------------------

    private const string StartInTvSetting = "startInTv";

    /// <summary>
    /// "Start in TV mode": with start at sign-in on, Omnishelf opens full screen in TV mode, like a console
    /// (a borderless window over the taskbar, never topmost; Explorer keeps running underneath). It uses the
    /// same Run value and flag as start at sign-in, so only this setting decides. Kept out of settings
    /// export and import, like start at sign-in. Off by default.
    /// </summary>
    [ObservableProperty]
    public partial bool StartInTvAtSignIn { get; set; }

    partial void OnStartInTvAtSignInChanged(bool value)
    {
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(StartInTvSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    private const string RetiredTvPreviewSetting = "tvModePreview";

    /// <summary>
    /// Once, when TV mode left preview: "Start in TV mode" used to count only while the TV preview was on. If
    /// someone had it ticked but the preview off, they expect an ordinary start, so it's turned off rather than
    /// suddenly starting full screen. The old row is then marked so this never runs again.
    /// </summary>
    internal static void RetireTvPreviewSetting(LibraryStore st)
    {
        var preview = st.GetSetting(RetiredTvPreviewSetting);
        if (preview is null || preview == "retired")
        {
            return;
        }

        if (preview != "1" && st.GetSetting(StartInTvSetting) == "1")
        {
            st.SetSetting(StartInTvSetting, "0");
        }

        st.SetSetting(RetiredTvPreviewSetting, "retired");
    }

    /// <summary>Settings shows "Start in TV mode" under start at sign-in, usable only while that's on.</summary>
    public bool CanStartInTv => CanStartAtSignIn && StartAtSignIn;

    /// <summary>Whether a start from the Run key opens as a console session rather than as usual.</summary>
    public bool StartsAsConsole(bool startedAtSignIn) => startedAtSignIn && StartInTvAtSignIn;

    /// <summary>
    /// This run started at sign-in straight into TV mode. Then the way out is "Exit to desktop", which
    /// leaves TV mode and minimises the window so the desktop shows; B on Home doesn't leave TV mode.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExitTvLabel))]
    public partial bool IsConsoleSession { get; set; }

    /// <summary>Black, over everything, until the library is ready, so a console start never flashes the desktop.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartScreen))]
    public partial bool IsSplashShowing { get; set; }

    /// <summary>Opens a console session: TV mode, the splash first.</summary>
    internal void StartConsoleSession()
    {
        IsConsoleSession = true;
        IsSplashShowing = true;
        IsTvMode = true;
    }

    public string ExitTvLabel => IsConsoleSession ? Strings.ExitToDesktop : Strings.ExitTVMode;

    /// <summary>"Exit to desktop" in a console session: the window minimises so the desktop shows.</summary>
    public event EventHandler? DesktopRequested;

    /// <summary>Replaced in tests; the real one sleeps, restarts or shuts down Windows.</summary>
    internal static Func<IConsolePower> CreatePower { get; set; } = () => new WindowsConsolePower();

    private IConsolePower? power;

    private IConsolePower Power => power ??= CreatePower();

    /// <summary>The TV power menu (the Menu button, or the power icon in the TV bar).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTvPanelOpen))]
    public partial bool IsPowerMenuOpen { get; set; }

    /// <summary>The TV setup checklist: what Windows needs for a console start, as links to Settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTvPanelOpen))]
    public partial bool IsTvSetupOpen { get; set; }

    public bool IsTvPanelOpen => IsPowerMenuOpen || IsTvSetupOpen || IsDisplayConfirmOpen;

    /// <summary>Why the last power action didn't happen, shown in the power menu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPowerMessage))]
    public partial string? PowerMessage { get; set; }

    public bool HasPowerMessage => PowerMessage is not null;

    [RelayCommand]
    private void OpenPowerMenu()
    {
        if (!IsTvMode)
        {
            return;
        }

        PowerMessage = null;
        PowerConfirm = null;
        IsTvSetupOpen = false;
        FindTvScreen();
        ReadTvSettings();
        IsPowerMenuOpen = true;
    }

    [RelayCommand]
    private void ClosePowerMenu()
    {
        PowerConfirm = null;
        IsPowerMenuOpen = false;
    }

    partial void OnIsPowerMenuOpenChanged(bool value)
    {
        if (!value)
        {
            PowerConfirm = null;
        }
    }

    [RelayCommand]
    private void SleepPc() => RunPower(Power.Sleep, Strings.WindowsDidntLetOmnishelfPutThePC);

    [RelayCommand]
    private void RestartPc() => AskOrRun(PowerAction.Restart);

    [RelayCommand]
    private void ShutDownPc() => AskOrRun(PowerAction.ShutDown);

    /// <summary>Restart or shut down waiting for a yes; the question names a game Omnishelf started that's still running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPowerConfirm), nameof(PowerConfirmText), nameof(PowerConfirmLabel))]
    public partial PowerAction? PowerConfirm { get; set; }

    public bool IsPowerConfirm => PowerConfirm is not null;

    private string? confirmGame;

    public string PowerConfirmText => (PowerConfirm, confirmGame) switch
    {
        (PowerAction.Restart, { } game) => Strings.Format(Strings.XIsStillRunningRestartAnyway, game),
        (PowerAction.ShutDown, { } game) => Strings.Format(Strings.XIsStillRunningShutDownAnyway, game),
        (PowerAction.Restart, null) => Strings.RestartThisPC,
        (PowerAction.ShutDown, null) => Strings.ShutDownThisPC,
        _ => "",
    };

    public string PowerConfirmLabel => PowerConfirm == PowerAction.ShutDown ? Strings.ShutDown : Strings.Restart;

    /// <summary>The game Omnishelf started that is still running or starting, if any.</summary>
    private GameTileViewModel? RunningGame() => installedTiles.Concat(visibleTiles).FirstOrDefault(t => t.State != TileState.Idle);

    /// <summary>Restart and shut down always ask (one stray press on the sofa shouldn't turn the PC off), naming a running game if there is one.</summary>
    private void AskOrRun(PowerAction action)
    {
        confirmGame = RunningGame()?.Title;
        PowerMessage = null;
        PowerConfirm = action;
    }

    private void RunAction(PowerAction action)
    {
        PowerConfirm = null;
        if (action == PowerAction.Restart)
        {
            RunPower(Power.Restart, Strings.WindowsDidntLetOmnishelfRestartThePC);
        }
        else
        {
            RunPower(Power.ShutDown, Strings.WindowsDidntLetOmnishelfShutDownThe);
        }
    }

    [RelayCommand]
    private void ConfirmPower()
    {
        if (PowerConfirm is { } action)
        {
            RunAction(action);
        }
    }

    [RelayCommand]
    private void CancelPowerConfirm() => PowerConfirm = null;

    private void RunPower(Func<bool> action, string failed)
    {
        if (action())
        {
            IsPowerMenuOpen = false;
        }
        else
        {
            PowerMessage = failed;
        }
    }

    /// <summary>"Exit TV mode", or in a console session "Exit to desktop", which also minimises the window.</summary>
    [RelayCommand]
    private void ExitTv()
    {
        IsPowerMenuOpen = false;
        IsTvSetupOpen = false;
        var console = IsConsoleSession;
        IsTvMode = false;
        if (console)
        {
            DesktopRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void OpenTvSetup()
    {
        IsPowerMenuOpen = false;
        TvSetupStep = 1;
        IsTvSetupOpen = true;
    }

    [RelayCommand]
    private void CloseTvSetup() => IsTvSetupOpen = false;

    [RelayCommand]
    private void OpenSettingsPage(SettingsPage page)
    {
        if (!Power.OpenSettings(page))
        {
            StatusText = Strings.WindowsSettingsDidntOpen;
        }
    }

    /// <summary>Back from sleep: menus close and the library is read again (installs and running games may have changed).</summary>
    internal void OnResumed()
    {
        IsPowerMenuOpen = false;
        PowerMessage = null;
        _ = RefreshAsync();
    }

    private const string TrayNoticeSetting = "trayNoticeShown";

    private bool trayNoticeShown;

    /// <summary>True the first time closing hides the window into the notification area; then never again.</summary>
    public bool TakeFirstCloseNotice()
    {
        if (trayNoticeShown)
        {
            return false;
        }

        trayNoticeShown = true;
        _ = UseStoreAsync(st => st.SetSetting(TrayNoticeSetting, "1"), "Couldn't save the setting: the library file is busy or read-only.");
        return true;
    }

    /// <summary>Raised by Quit: the app exits even with <see cref="KeepInTray"/> on.</summary>
    public event EventHandler? QuitRequested;

    [RelayCommand]
    private void Quit() => QuitRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The narrowest window's single status line: the scan while it runs, then an update waiting, then the status.</summary>
    public string? CompactStatusText => IsScanning ? StatusText : UpdateNotice ?? StatusText;

    /// <summary>The version of a downloaded, verified update that installs when Omnishelf closes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateNotice), nameof(HasUpdateNotice), nameof(CompactStatusText))]
    public partial string? UpdateReadyVersion { get; set; }

    // "Quit", not "close": with tray mode, closing the window won't always exit.
    public string? UpdateNotice => UpdateReadyVersion is { } v ? Strings.Format(Strings.UpdateXReadyInstallsWhenYouQuit, v) : null;

    /// <summary>What's running, for the Sources page ("Version 0.1.1695").</summary>
    public static string AppVersionText { get; } =
        Strings.Format(Strings.VersionX, typeof(LibraryViewModel).Assembly.GetName().Version?.ToString(3) ?? Strings.VersionUnknown);

    public bool HasUpdateNotice => UpdateNotice is not null;

    // ---- Check for updates and the beta channel ------------------------------------------------

    private const string BetaUpdatesSetting = "betaUpdates";

    /// <summary>The app's updater, or null in tests: the Check for updates button and the beta switch use it.</summary>
    private Services.AppUpdater? updater;

    /// <summary>Connect the updater (the app does this at start); its state then shows on the Settings page.</summary>
    public void UseUpdater(Services.AppUpdater u, Action<Action> onUiThread)
    {
        updater = u;
        u.Beta = BetaUpdates;
        u.StateChanged += (_, _) => onUiThread(UpdateStatusChanged);
        // Beta turned off dropped a downloaded beta: its "installs when you quit" notice goes with it.
        u.UpdateCleared += (_, _) => onUiThread(() => UpdateReadyVersion = null);
        GameActiveChanged += (_, active) => u.Paused = active;
        UpdateStatusChanged();
    }

    private void UpdateStatusChanged()
    {
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(UpdatesAvailable));
        OnPropertyChanged(nameof(CheckButtonText));
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(IsCheckingForUpdates));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Beta updates: also install signed test builds from the beta branch. Off by default.</summary>
    [ObservableProperty]
    public partial bool BetaUpdates { get; set; }

    partial void OnBetaUpdatesChanged(bool value)
    {
        if (updater is not null)
        {
            updater.Beta = value;
        }

        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(BetaUpdatesSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
            // On: look for a beta now. Off: a stable update can now win (the dropped beta no longer blocks checks).
            _ = CheckForUpdatesAsync();
        }
    }

    public bool IsCheckingForUpdates => updater?.State is Services.UpdateState.Checking or Services.UpdateState.Downloading;

    public bool CanCheckForUpdates => updater?.State is Services.UpdateState.Idle or Services.UpdateState.UpToDate or Services.UpdateState.Failed;

    /// <summary>False in a copy that wasn't installed with Setup: then only the status line shows, no button or Beta switch.</summary>
    public bool UpdatesAvailable => updater?.State is { } st && st != Services.UpdateState.NotInstalled;

    /// <summary>The button's words: after a failed check, "Try again".</summary>
    public string CheckButtonText => updater?.State == Services.UpdateState.Failed ? Strings.TryAgain : Strings.CheckForUpdates;

    /// <summary>Under the version: what the last or current check found, in plain words.</summary>
    public string UpdateStatusText => updater is null ? NotInstalledText : updater.State switch
    {
        Services.UpdateState.NotInstalled => NotInstalledText,
        Services.UpdateState.Checking => Strings.CheckingForUpdates,
        Services.UpdateState.Downloading => Strings.Format(Strings.DownloadingVersionX, updater.FoundVersion),
        Services.UpdateState.Ready => Strings.Format(Strings.VersionXIsReadyInstallsWhenYou, updater.FoundVersion),
        Services.UpdateState.UpToDate => Strings.Format(Strings.YoureUpToDateCheckedX, Checked(updater.LastChecked)),
        Services.UpdateState.Failed => Strings.Format(Strings.CouldntCheckForUpdatesTriedX, Checked(updater.LastChecked)),
        _ => Strings.ChecksAutomaticallyEveryFewHours,
    };

    private static string NotInstalledText => Strings.UpdatesAreOffInThisCopyBecause;

    private static string Checked(DateTimeOffset? t)
    {
        if (t is not { } c)
        {
            return Strings.Never;
        }

        var local = c.ToLocalTime();
        if (DateTimeOffset.Now - c < TimeSpan.FromMinutes(1))
        {
            return Strings.JustNowLower;
        }

        return local.Date == DateTime.Today
            ? Strings.Format(Strings.TodayAtX, local)
            : local.ToString("d MMM 'at' t", System.Globalization.CultureInfo.CurrentCulture);
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        if (updater is null)
        {
            return;
        }

        try
        {
            await updater.CheckNowAsync(lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
    }
    private const string DisabledSourcesSetting = "disabledSources";

    /// <summary>Launchers the user turned off on the Sources page (source IDs). All are on by default.</summary>
    private IReadOnlyList<string> disabledSources = [];

    private void OnSourceToggled(SourceStatusViewModel row, bool on)
    {
        disabledSources = on
            ? [.. disabledSources.Where(id => id != row.Id)]
            : [.. disabledSources.Append(row.Id).Distinct()];
        var saved = string.Join(',', disabledSources);
        _ = UseStoreAsync(st => st.SetSetting(DisabledSourcesSetting, saved), "Couldn't save the setting: the library file is busy or read-only.");
        _ = RefreshAsync();
    }

    /// <summary>Only known source IDs are kept, so a damaged setting can't do more than leave a launcher on.</summary>
    internal static IReadOnlyList<string> ParseDisabledSources(string? saved) =>
        string.IsNullOrEmpty(saved)
            ? []
            : [.. saved.Split(',').Distinct().Where(id => AllSources.Create().Any(s => s.Id.Value == id))];

    /// <summary>The window's saved place, as <see cref="Views.WindowPlacement.Format"/> wrote it, or null.</summary>
    public string? SavedWindowPlacement { get; private set; }

    /// <summary>
    /// Saves the window's place now, on the calling thread: it runs as the window closes, when a queued
    /// write could be cut off. One small row, so the UI doesn't notice.
    /// </summary>
    public void SaveWindowPlacement(string placement)
    {
        if (store is null)
        {
            return;
        }

        try
        {
            lock (storeLock)
            {
                if (!storeClosed)
                {
                    store.SetSetting(WindowSetting, placement);
                    SavedWindowPlacement = placement;
                }
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            // The window opens at the default place next time.
        }
    }

    /// <summary>
    /// List games the account owns but this PC hasn't installed (Steam packages and games played here, Epic and GOG
    /// libraries). On by default; off means those launcher files are never read.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowOwnedGames { get; set; } = true;

    private bool loadingSetting;

    partial void OnShowOwnedGamesChanged(bool value)
    {
        if (loadingSetting)
        {
            return;
        }

        _ = UseStoreAsync(st => st.SetSetting(ShowOwnedSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        _ = RefreshAsync();
    }

    private void LoadSettings(LibraryStore st)
    {
        var saved = st.GetSetting(ShowOwnedSetting);
        loadingSetting = true;
        ShowOwnedGames = saved is null || saved == "1";
        RetireTvPreviewSetting(st);
        StartInTvAtSignIn = st.GetSetting(StartInTvSetting) == "1";
        BetaUpdates = st.GetSetting(BetaUpdatesSetting) == "1";
        MergeDuplicates = st.GetSetting(MergeSetting) != "0";
        Sort = ParseSort(st.GetSetting(SortSetting));
        KeepInTray = st.GetSetting(TraySetting) == "1";
        trayNoticeShown = st.GetSetting(TrayNoticeSetting) == "1";
        signInTipHidden = st.GetSetting(SignInTipSetting) == "1";
        ShareUsageStats = st.GetSetting(UsageStatsSetting) == "1";
        DownloadCovers = st.GetSetting(CoversSetting) != "0";
        UseStagingArtServer = ArtServerFixed || st.GetSetting(ArtServerSetting) == "staging";
        LoadSettingsGroups(st);
        LoadComeBackSettings(st);
        LoadAccessibility(st);
        LoadTvSettings(st);
        LoadExploreView(st.GetSetting(ExploreViewSetting));
        LoadExploreOrder(st.GetSetting(ExploreOrderSetting));
        dismissed.Clear();
        dismissed.AddRange(ParseDismissed(st.GetSetting(DismissedSetting)));
        OnPropertyChanged(nameof(DismissedCount));
        OnPropertyChanged(nameof(HasDismissed));
        OnPropertyChanged(nameof(DismissedText));
        markedOwned.Clear();
        markedOwned.AddRange(ParseMarkedOwned(st.GetSetting(MarkedOwnedSetting)));
        OnPropertyChanged(nameof(MarkedOwnedCount));
        OnPropertyChanged(nameof(HasMarkedOwned));
        OnPropertyChanged(nameof(MarkedOwnedText));
        rulesLastChecked = DateTimeOffset.TryParse(st.GetSetting(RulesCheckedSetting), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var checkedAt) ? checkedAt : null;
        rulesFailures = int.TryParse(st.GetSetting(RulesFailuresSetting), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rf) ? Math.Min(rf, 10) : 0;
        UsageStats.Enabled = ShareUsageStats;
        statsFailures = ShareUsageStats ? UsageStats.ParseFailures(st.GetSetting(StatsFailuresSetting)) : new(StringComparer.Ordinal);
        loadingSetting = false;
        statsLastSent = DateTimeOffset.TryParse(st.GetSetting(StatsSentSetting), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var sent) ? sent : null;
        SavedWindowPlacement = st.GetSetting(WindowSetting);
        disabledSources = ParseDisabledSources(st.GetSetting(DisabledSourcesSetting));
        manualEntries = [.. st.ManualGames().Select(m => new ManualEntry(m.Id, m.Title, m.ExePath))];

        // Images picked but never saved (the app closed mid-edit) are deleted.
        var used = st.Stats().Values.Select(s => s.CustomCover).ToList();
        var started = DateTime.UtcNow;
        _ = Task.Run(() => CustomCovers.Sweep(used, started));
    }

    // ---- Settings export and import -------------------------------------------------------------

    /// <summary>Raised by "Export settings…"; the window asks where and calls <see cref="ExportSettingsAsync"/>.</summary>
    public event EventHandler? ExportSettingsRequested;

    /// <summary>Raised by "Import settings…"; the window opens the file picker and calls <see cref="ImportSettingsAsync"/>.</summary>
    public event EventHandler? ImportSettingsRequested;

    [RelayCommand]
    private void ExportSettings() => ExportSettingsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ImportSettings() => ImportSettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The note under the export and import buttons: what the last one did.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackupNote))]
    public partial string? BackupNote { get; set; }

    public bool HasBackupNote => BackupNote is not null;

    /// <summary>The note says an export failed: it shows the neutral warning mark (never red).</summary>
    [ObservableProperty]
    public partial bool BackupNoteIsWarning { get; set; }

    partial void OnBackupNoteChanged(string? value) => BackupNoteIsWarning = false;

    private void WarnInBackupNote(string text)
    {
        BackupNote = text;
        BackupNoteIsWarning = true;
    }

    /// <summary>
    /// The settings file to write: the settings and each game's favourite, hidden and title choices. Made
    /// before the user picks where to save it, so nothing is opened (or overwritten) for a file that couldn't
    /// be imported. Null, with a note that says why and what to do, when it's over a settings file's limits.
    /// </summary>
    public byte[]? PrepareSettingsExport()
    {
        var export = SettingsBackup.Export(ShowOwnedGames, MergeDuplicates, Sort, disabledSources, stats);
        switch (export.Problem)
        {
            case SettingsExportProblem.TooManyGames:
                WarnInBackupNote(Strings.Format(Strings.SettingsExportTooManyGames, export.Games, SettingsBackup.MaxGames));
                return null;
            case SettingsExportProblem.TooBig:
                WarnInBackupNote(Strings.Format(Strings.SettingsExportTooBig, SettingsBackup.MaxBytes / (1024 * 1024)));
                return null;
            default:
                BackupNote = null;
                return export.Bytes;
        }
    }

    /// <summary>
    /// Writes a settings file made by <see cref="PrepareSettingsExport"/> to a local file: next to it first,
    /// then in its place, so a failed write leaves an earlier file there as it was.
    /// </summary>
    public async Task ExportSettingsToFileAsync(string path, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await file.WriteAsync(data).ConfigureAwait(true);
                await file.FlushAsync().ConfigureAwait(true);
            }

            File.Move(temp, path, overwrite: true);
            BackupNote = Strings.SettingsExported;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }

            WarnInBackupNote(Strings.CouldntWriteTheFileTryAnotherFolder);
        }
    }

    /// <summary>
    /// Writes a settings file made by <see cref="PrepareSettingsExport"/> to a place that isn't a local file
    /// (the picker gave only a stream). "Exported" shows only once every byte is written.
    /// </summary>
    public async Task ExportSettingsAsync(Func<Task<Stream>> open, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            await using var file = await open().ConfigureAwait(true);
            await file.WriteAsync(data).ConfigureAwait(true);
            await file.FlushAsync().ConfigureAwait(true);
            BackupNote = Strings.SettingsExported;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            WarnInBackupNote(Strings.CouldntWriteTheFileTryAnotherFolder);
        }
    }

    // ---- Detection report --------------------------------------------------------------------------

    /// <summary>Raised by "Create detection report…"; the window asks where and calls <see cref="WriteReportAsync"/>.</summary>
    public event EventHandler? ReportRequested;

    [RelayCommand(CanExecute = nameof(CanCreateReport))]
    private void CreateReport() => ReportRequested?.Invoke(this, EventArgs.Empty);

    private bool CanCreateReport() => !IsWritingReport;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateReportCommand))]
    public partial bool IsWritingReport { get; set; }

    /// <summary>The note under the report button: what the last report did.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReportNote))]
    public partial string? ReportNote { get; set; }

    public bool HasReportNote => ReportNote is not null;

    /// <summary>The local folder the last report was saved in, for "Show in folder"; null until one is saved there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowReportFolder))]
    public partial string? ReportFolder { get; set; }

    public bool CanShowReportFolder => ReportFolder is not null;

    [RelayCommand]
    private void ShowReportFolder() => WindowsPlatform.OpenFolder(ReportFolder);

    /// <summary>
    /// Scans every launcher that is turned on (owned games only when "Show games I own" is on) and writes the same plain-text report
    /// as <c>Omnishelf.exe --report</c> (titles and IDs, no paths, user names or account IDs) to the file <paramref name="open"/> opens.
    /// </summary>
    /// <param name="localPath">Where the file is, when it's on a local drive: "Show in folder" opens its folder.</param>
    public async Task WriteReportAsync(Func<Task<Stream>> open, string? localPath = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        IsWritingReport = true;
        ReportFolder = null;
        ReportNote = Strings.CreatingTheReport;
        try
        {
            await using var file = await open().ConfigureAwait(true);
            var off = disabledSources.ToHashSet(StringComparer.Ordinal);
            var all = AllSources.Create(rules?.Current);
            var owned = ShowOwnedGames;
            var text = await Task.Run(() => DetectionReportWriter.Build(
                all.Where(s => !off.Contains(s.Id.Value)).ToList(),
                [.. all.Where(s => off.Contains(s.Id.Value)).Select(s => s.DisplayName)], owned)).ConfigureAwait(true);
            await using var writer = new StreamWriter(file, new System.Text.UTF8Encoding(false));
            await writer.WriteAsync(text).ConfigureAwait(true);
            ReportNote = Strings.ReportSaved;
            ReportFolder = Path.GetDirectoryName(localPath) is { Length: > 0 } folder ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportNote = Strings.CouldntWriteTheFileTryAnotherFolder;
        }
        finally
        {
            IsWritingReport = false;
        }
    }

    /// <summary>
    /// Applies a settings file. Choices for games that aren't on this PC are left out; the rest replace
    /// what's here. Nothing in the file can add a game or point Omnishelf at a program.
    /// </summary>
    public async Task ImportSettingsAsync(Func<Task<Stream>> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        SettingsBackupData? data;
        try
        {
            await using var file = await open().ConfigureAwait(true);
            data = await Task.Run(() => SettingsBackup.Read(file)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupNote = Strings.CouldntReadTheFile;
            return;
        }

        if (data is null)
        {
            BackupNote = Strings.ThatIsntAnOmnishelfSettingsFile;
            return;
        }

        var settings = new Dictionary<string, string>();
        if (data.ShowOwnedGames is { } owned)
        {
            settings[ShowOwnedSetting] = owned ? "1" : "0";
        }

        if (data.MergeDuplicates is { } merge)
        {
            settings[MergeSetting] = merge ? "1" : "0";
        }

        if (data.Sort is { } sort)
        {
            settings[SortSetting] = sort.ToString();
        }

        if (data.DisabledSources is { } off)
        {
            settings[DisabledSourcesSetting] = string.Join(',', off);
        }

        var applied = 0;
        var saved = await UseStoreAsync(
            st => applied = st.ImportChoices(settings, data.Games),
            Strings.CouldntImportTheLibraryFileIsBusy);
        if (!saved)
        {
            BackupNote = Strings.CouldntImportTheLibraryFileIsBusy;
            return;
        }

        loadingSetting = true;
        if (data.ShowOwnedGames is { } o)
        {
            ShowOwnedGames = o;
        }

        if (data.MergeDuplicates is { } m)
        {
            MergeDuplicates = m;
        }

        if (data.Sort is { } so)
        {
            Sort = so;
        }

        loadingSetting = false;
        if (data.DisabledSources is { } d)
        {
            disabledSources = d;
        }


        var away = data.Games.Count - applied;
        var note = applied switch
        {
            0 => Strings.SettingsImported,
            1 => Strings.SettingsImportedWithChoicesFor1Game,
            _ => Strings.Format(Strings.SettingsImportedWithChoicesForXGames, applied),
        };
        BackupNote = away switch
        {
            0 => note,
            1 => Strings.Format(Strings.X1GameInTheFileIsnt, note),
            _ => Strings.Format(Strings.XXGamesInTheFileArent, note, away),
        };
        await RefreshAsync().ConfigureAwait(true);
    }

    // ---- Games the user adds ("Added by you") ---------------------------------------------------

    /// <summary>Folders an added game may never run from; tests replace it.</summary>
    internal static Func<IReadOnlyList<string?>> ForbiddenRunRoots { get; set; } = WindowsPlatform.ForbiddenRunRoots;

    /// <summary>Raised by "Add a game"; the window opens the file picker and calls <see cref="AddGameAsync"/>.</summary>
    public event EventHandler? AddGameRequested;

    [RelayCommand]
    private void AddGame() => AddGameRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Adds the .exe the user picked. Refused: not a local .exe, a drive's top folder, a denied folder,
    /// or Windows' own, Store apps' or Omnishelf's folders, checked on the path and where it really leads.
    /// </summary>
    public async Task AddGameAsync(string? path)
    {
        if (store is null)
        {
            StatusText = Strings.AddingGamesNeedsTheLibraryFileWhich;
            return;
        }

        var roots = ForbiddenRunRoots();
        var final = path is null ? null : WindowsPlatform.FinalPathOf(path);
        if ((ManualExe.Refusal(path, roots) ?? (final is null ? null : ManualExe.Refusal(final, roots))) is { } why)
        {
            StatusText = why;
            return;
        }

        var exe = WinPath.Canonicalize(path)!;
        if (manualEntries.Any(e => string.Equals(WinPath.Canonicalize(e.ExePath), exe, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = Strings.Format(Strings.XIsAlreadyInYourLibrary, WinPath.GetFileName(exe));
            return;
        }

        var game = new ManualGame(IdPatterns.NewManualId(), ManualSource.TitleFor(exe), exe);
        if (!await UseStoreAsync(st => st.AddManualGame(game, DateTimeOffset.UtcNow), Strings.Format(Strings.CouldntAddXTheLibraryFileIs, game.Title)))
        {
            return;
        }

        manualEntries = [.. manualEntries, new ManualEntry(game.Id, game.Title, game.ExePath)];
        await RefreshAsync();

        // Open its page, so it's clear where it went and the title can be fixed straight away.
        if (tileCache.GetValueOrDefault(new GameKey(SourceId.Manual, game.Id)) is { } added)
        {
            Selected = added;
        }

        StatusText = Strings.Format(Strings.AddedXItAsksOnceBeforeIts, game.Title);
    }

    /// <summary>Removes a game the user added, with its playtime. Adding it again asks before it runs again.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RemoveGameAsync(GameTileViewModel tile)
    {
        if (!tile.IsManual || store is null)
        {
            return;
        }

        var id = tile.Game.ExternalId;
        var cover = tile.Stats?.CustomCover;
        if (!await UseStoreAsync(st => st.RemoveManualGame(id), Strings.Format(Strings.CouldntRemoveXTheLibraryFileIs, tile.Title)))
        {
            return;
        }

        manualEntries = [.. manualEntries.Where(e => e.Id != id)];
        CustomCovers.Delete(cover);
        if (Selected?.Key == tile.Key)
        {
            Selected = null;
        }

        await RefreshAsync();
        StatusText = Strings.Format(Strings.RemovedXFromOmnishelfItsFilesWerent, tile.Title);
    }

    /// <summary>Search on the Library also finds games that aren't installed, listed after the installed ones.</summary>
    public ObservableCollection<GameTileViewModel> MoreGames { get; } = [];

    public bool HasMoreGames => moreCount > 0;

    public string MoreHeading => Strings.Format(Strings.NotInstalledDotX, moreCount);

    /// <summary>Searching the Library with installed matches: "Installed · 2" over them, beside "Not installed · 1".</summary>
    public bool ShowInstalledHeading => IsLibrarySearch && wallCount > 0;

    public string InstalledHeading => Strings.Format(Strings.InstalledDotX, wallCount);

    /// <summary>A search on the Library tab, which also lists the games that aren't installed.</summary>
    private bool IsLibrarySearch => IsSearching && Section == LibrarySection.Library;

    /// <summary>True while the first (or a manual) scan runs: the wall shows placeholder tiles.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowWall), nameof(ShowWallNow), nameof(ShowFilters), nameof(ShowLibraryGenres), nameof(ShowLibraryGenresOff), nameof(SearchPlaceholder), nameof(HasLibraryCount), nameof(CompactStatusText), nameof(ShowStartScreen), nameof(IsBusy), nameof(ShowSkeleton), nameof(StartCaption))]
    public partial bool IsScanning { get; set; } = true;

    /// <summary>Filters the wall by title as you type. The Continue row hides while searching.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(IsTvHome), nameof(ShowWallNow), nameof(ShowShelf), nameof(NoMatches), nameof(WallHeading), nameof(SectionEmptyText), nameof(HasSectionEmptyText), nameof(ShowCompactSearch), nameof(ShowVrHeader), nameof(ShowAppsRow))]
    public partial string SearchText { get; set; } = "";

    partial void OnSearchTextChanged(string value)
    {
        RebuildFilters();
        ApplySearch(typing: true);
    }

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>
    /// "All games · 37", "Steam · 27", or "Results for “dia” · 3" so it's clear the grid is filtered. A search
    /// counts every match, installed and not installed, after the launcher and genre filters.
    /// </summary>
    public string WallHeading => IsSearching
        ? Strings.Format(Strings.ResultsForXX, SearchText.Trim(), wallCount + moreCount)
        : Section switch
        {
            LibrarySection.Recent => Strings.Format(Strings.RecentlyPlayedX, wallCount),
            LibrarySection.Favourites => Strings.Format(Strings.FavouritesX, wallCount),
            LibrarySection.Vr => Strings.Format(Strings.VrDotX, wallCount),
            LibrarySection.NotInstalled when FilterLabel() is { } f => Strings.Format(Strings.XNotInstalledX, f, wallCount),
            LibrarySection.NotInstalled => Strings.Format(Strings.NotInstalledDotX, wallCount),
            _ when FilterLabel() is { } f => Strings.Format(Strings.JoinDot, f, wallCount),
            _ => Strings.Format(Strings.AllGamesX, wallCount),
        };

    /// <summary>"Shooter", "Steam" or "Shooter · Steam": the genre and launcher chips in use; null for neither.</summary>
    private string? FilterLabel()
    {
        var launcher = filter is { IsAll: false } f ? f.Label : null;
        return SelectedLibraryGenre is { } g ? (launcher is null ? g : Strings.Format(Strings.JoinDot, g, launcher)) : launcher;
    }

    /// <summary>The shelf: the Library's first view only, so it hides while filtering, searching and on the other tabs.</summary>
    public bool ShowShelf => HasShelf && !IsSearching && Section == LibrarySection.Library && filter is null or { IsAll: true } && SelectedLibraryGenre is null && (!IsTvMode || TvTab == TvTab.Home);

    /// <summary>No games at all after a scan: the empty state with the sources list and Rescan.</summary>
    public bool IsEmpty => !IsScanning && visibleTiles.Count == 0;

    /// <summary>
    /// Games are known: the wall shows them, also while a rescan runs (only the busy line says so), so a
    /// rescan never blanks the library.
    /// </summary>
    public bool ShowWall => visibleTiles.Count > 0;

    /// <summary>A scan runs and no games are known yet: the shelf and wall placeholders.</summary>
    public bool ShowSkeleton => IsScanning && visibleTiles.Count == 0;

    /// <summary>The wall, except on TV Home, where the shelf and Recently added take its place.</summary>
    public bool ShowWallNow => ShowWall && !(IsTvHome && HasShelf);

    public bool NoMatches => IsSearching && ShowWall && wallCount == 0 && moreCount == 0;

    /// <summary>A launcher or genre chip narrows the grid, so an empty search also offers Clear filters.</summary>
    public bool HasActiveFilters => SelectedLibraryGenre is not null || filter is { IsAll: false };

    /// <summary>"No games match “zzz”." or, with a chip on, "… with these filters.", above Clear search (and Clear filters).</summary>
    public string NoMatchesText => HasActiveFilters
        ? Strings.Format(Strings.NoGamesMatchXWithTheseFilters, SearchText.Trim())
        : Strings.Format(Strings.NoGamesMatchX, SearchText.Trim());

    /// <summary>The empty search's first way out: the search box empties and keeps focus.</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    /// <summary>The empty search's last way out: suggestions for games the library doesn't have.</summary>
    [RelayCommand]
    private void LookInExplore()
    {
        SearchText = "";
        ShowSection(LibrarySection.Explore);
    }

    /// <summary>Placeholder tiles shown while scanning.</summary>
    public IReadOnlyList<int> Skeletons { get; } = Enumerable.Range(0, 12).ToList();

    /// <summary>Games the user hid, each with Unhide. Shown from the header's "Hidden" button.</summary>
    public ObservableCollection<GameTileViewModel> HiddenGames { get; } = [];

    [ObservableProperty]
    public partial bool HasHidden { get; set; }

    public int HiddenCount => HiddenGames.Count;

    /// <summary>TV mode's on-screen keyboard; the window opens it on the search box or another text box.</summary>
    public TvKeyboardViewModel Keyboard { get; } = new();

    /// <summary>Raised for Ctrl+F; the window moves focus to the search box.</summary>
    public event EventHandler? SearchRequested;

    [RelayCommand]
    private void FocusSearch()
    {
        // In the narrowest window the box is hidden until the Search tab is open: Ctrl+F opens it.
        if (!IsTvMode && ShowGames)
        {
            IsSearchOpen = true;
        }

        SearchRequested?.Invoke(this, EventArgs.Empty);
    }


    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task HideAsync(GameTileViewModel tile) => SetHiddenAsync(tile, true);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task UnhideAsync(GameTileViewModel tile) => SetHiddenAsync(tile, false);

    private async Task SetHiddenAsync(GameTileViewModel tile, bool hidden)
    {
        if (store is null)
        {
            StatusText = Strings.HidingGamesNeedsTheLibraryFileWhich;
            return;
        }

        // A merged game hides (or comes back) with every copy, so another launcher's copy doesn't take its place.
        var keys = tile.Alternates.Prepend(tile).Select(t => t.Key).ToList();
        if (!await UseStoreAsync(st => keys.ForEach(k => st.SetHidden(k, hidden)), Strings.Format(hidden ? Strings.CouldntHideX : Strings.CouldntUnhideX, tile.Title)))
        {
            return;
        }

        if (hidden && Selected?.Key == tile.Key)
        {
            Selected = null;
        }

        BuildRows();
        StatusText = hidden ? Strings.Format(Strings.XIsHiddenFindItUnderHidden, tile.Title) : Strings.Format(Strings.XIsBackInTheLibrary, tile.Title);
        if (!HasHidden && Section == LibrarySection.Hidden)
        {
            Section = LibrarySection.Library;
        }
    }

    /// <summary>The grid: the open section, then the launcher chip, then the search, in the chosen order.</summary>
    /// <param name="typing">The search text changed: tiles go in a few at a time, so the next key never waits for them.</param>
    private void ApplySearch(bool typing = false)
    {
        var query = SearchText.Trim();
        var key = GameTileViewModel.TitleKey(query);
        IEnumerable<GameTileViewModel> pool = Section switch
        {
            LibrarySection.Recent => installedTiles.Where(t => t.Game.LastPlayed is not null).OrderByDescending(t => t.Game.LastPlayed),
            LibrarySection.Favourites => visibleTiles.Where(t => t.IsFavourite),
            // Installed first, then the ones to install, each in the chosen order.
            LibrarySection.Vr => Ordered(installedTiles.Where(t => t.IsVr && (filter is null || filter.Matches(t))), Sort)
                .Concat(Ordered(notInstalledTiles.Where(t => t.IsVr && (filter is null || filter.Matches(t))), Sort)),
            LibrarySection.NotInstalled => notInstalledTiles.Where(t => filter is null || filter.Matches(t)),
            _ => installedTiles.Where(t => filter is null || filter.Matches(t)),
        };

        if (Section is not LibrarySection.Recent and not LibrarySection.Vr)
        {
            pool = Ordered(pool, Sort);
        }

        bool Hit(GameTileViewModel t) => key.Length == 0 || t.SortKey.Contains(key, StringComparison.CurrentCultureIgnoreCase);
        var byGenre = Section is LibrarySection.Library or LibrarySection.NotInstalled;
        List<GameTileViewModel> wall = [.. pool.Where(t => Hit(t) && (!byGenre || GenreHit(t)))];

        // Searching the Library: installed matches first, then a "Not installed" group.
        List<GameTileViewModel> more = Section == LibrarySection.Library && key.Length > 0
            ? [.. notInstalledTiles.Where(t => (filter is null || filter.IsFavourites || filter.Matches(t)) && Hit(t) && GenreHit(t))]
            : [];
        FillWall(wall, more, typing);
        OnPropertyChanged(nameof(HasMoreGames));
        OnPropertyChanged(nameof(MoreHeading));
        OnPropertyChanged(nameof(ShowInstalledHeading));
        OnPropertyChanged(nameof(InstalledHeading));

        OnPropertyChanged(nameof(NoMatches));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(NoMatchesText));
        OnActiveFiltersChanged();
        OnPropertyChanged(nameof(WallHeading));
        OnPropertyChanged(nameof(SectionEmptyText));
        OnPropertyChanged(nameof(HasSectionEmptyText));
        OnPropertyChanged(nameof(LibraryGenreEmpty));
        OnPropertyChanged(nameof(HasLibraryGenreEmpty));
    }

    /// <summary>The wall's full length, which <see cref="AllGames"/> reaches once a staged fill ends.</summary>
    private int wallCount;

    /// <summary>The full length of <see cref="MoreGames"/>, reached with the wall's.</summary>
    private int moreCount;

    private int wallFill;

    /// <summary>A search's change to the grid, waiting for typing to rest.</summary>
    private Action? restingFill;

    /// <summary>
    /// New tiles added to the wall per UI frame. Each tile is a real control (the wall isn't virtualized),
    /// so switching to a section of hundreds used to build them all before the window could draw again.
    /// 0 adds them all at once (tests).
    /// </summary>
    internal static int WallBatch { get; set; } = 48;

    /// <summary>
    /// The same while the user types in the search box. Smaller, because each batch is how long a key can wait:
    /// one letter can match hundreds of games that aren't installed.
    /// </summary>
    internal const int TypingBatch = 8;

    /// <summary>
    /// How long typing rests before a search that changes many tiles redraws the grid. Quick typing then never
    /// builds the first letters' results only to throw them away. The headings and chips follow every key.
    /// </summary>
    internal static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(200);

    /// <summary>The wall doesn't have all its tiles yet, after a section switch or a search.</summary>
    [ObservableProperty]
    public partial bool IsWallFilling { get; private set; }

    /// <summary>
    /// The thin bar at the top runs for the wall: at once for a section switch. For a search only when the tiles
    /// take longer than <see cref="TypingBusyDelay"/>, so it never flickers while the user types.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsWallBusy { get; private set; }

    internal static readonly TimeSpan TypingBusyDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>Something visible is still loading: the thin accent bar at the top of the page.</summary>
    public bool IsBusy => (IsScanning && HasScannedOnce) || IsWallBusy || IsExploreLoading;

    /// <summary>Explore is reading its saved info from disk before it can show suggestions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsExploreLoading { get; private set; }

    /// <summary>
    /// The search box is being left for the grid: show the first results without waiting for the typing rest,
    /// so focus doesn't land on a tile that is about to go. Does nothing when no change is waiting.
    /// </summary>
    internal void ShowTypedResults()
    {
        var fill = restingFill;
        restingFill = null;
        fill?.Invoke();
    }

    /// <summary>
    /// Show <paramref name="wall"/> on the wall and <paramref name="more"/> in the search's "Not installed"
    /// group under it. When they need many new tiles, the first go in now and the rest follow in batches at
    /// background priority, so input and drawing go on between them. Batches only add at the end: no tile moves.
    /// While typing, a big change waits for a short rest first. A newer fill (another section, the next letter)
    /// stops an older one.
    /// </summary>
    private void FillWall(List<GameTileViewModel> wall, List<GameTileViewModel> more, bool typing)
    {
        var generation = ++wallFill;
        restingFill = null;
        IsWallBusy = false;
        wallCount = wall.Count;
        moreCount = more.Count;
        var batch = typing ? Math.Min(TypingBatch, WallBatch) : WallBatch;
        var fresh = Missing(AllGames, wall) + Missing(MoreGames, more);
        var changes = typing ? fresh + Missing(wall, AllGames) + Missing(more, MoreGames) : fresh;

        // An empty result clears the grid at once: old tiles under "No games match" would contradict it.
        if (batch <= 0 || changes <= batch * 2 || wall.Count + more.Count == 0)
        {
            SyncList(AllGames, wall);
            SyncList(MoreGames, more);
            IsWallFilling = false;
            return;
        }

        IsWallFilling = true;
        if (typing)
        {
            restingFill = StartTyped;
            DispatcherTimer.RunOnce(
                () =>
                {
                    if (generation == wallFill)
                    {
                        ShowTypedResults();
                    }
                },
                TypingPause,
                DispatcherPriority.Background);
        }
        else
        {
            IsWallBusy = true;
            Next();
        }

        void StartTyped()
        {
            DispatcherTimer.RunOnce(() => IsWallBusy |= generation == wallFill && IsWallFilling, TypingBusyDelay, DispatcherPriority.Background);
            Next();
        }

        void Next()
        {
            if (generation != wallFill)
            {
                return;
            }

            // The wall first; what's left of the batch goes to the group under it.
            var room = batch;
            SyncList(AllGames, Start(AllGames, wall, ref room));
            SyncList(MoreGames, AllGames.Count < wall.Count ? [] : Start(MoreGames, more, ref room));
            if (AllGames.Count < wall.Count || MoreGames.Count < more.Count)
            {
                Dispatcher.UIThread.Post(Next, DispatcherPriority.Background);
            }
            else
            {
                IsWallFilling = false;
                IsWallBusy = false;
            }
        }

        // How many of the wanted tiles aren't in the list.
        static int Missing(IEnumerable<GameTileViewModel> list, IEnumerable<GameTileViewModel> wanted)
        {
            var have = new HashSet<GameTileViewModel>(list, ReferenceEqualityComparer.Instance);
            return wanted.Count(t => !have.Contains(t));
        }

        // The wanted list from its start, up to the first new tile there is no room for.
        static List<GameTileViewModel> Start(IEnumerable<GameTileViewModel> shown, List<GameTileViewModel> wanted, ref int room)
        {
            var have = new HashSet<GameTileViewModel>(shown, ReferenceEqualityComparer.Instance);
            var step = new List<GameTileViewModel>(wanted.Count);
            foreach (var tile in wanted)
            {
                if (!have.Contains(tile) && room-- <= 0)
                {
                    room = 0;
                    break;
                }

                step.Add(tile);
            }

            return step;
        }
    }

    /// <summary>
    /// Make <paramref name="target"/> equal <paramref name="wanted"/> with removes, moves and inserts only
    /// where they differ, so the views keep the item containers (and focus) for items that stay.
    /// </summary>
    internal static void SyncList<T>(ObservableCollection<T> target, IReadOnlyList<T> wanted)
        where T : class
    {
        var keep = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], wanted[i]))
            {
                continue;
            }

            var at = -1;
            for (var j = i + 1; j < target.Count; j++)
            {
                if (ReferenceEquals(target[j], wanted[i]))
                {
                    at = j;
                    break;
                }
            }

            if (at >= 0)
            {
                target.Move(at, i);
            }
            else
            {
                target.Insert(i, wanted[i]);
            }
        }

        while (target.Count > wanted.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    /// <summary>Fill the Continue row and the wall from the last scan plus what the store has recorded.</summary>
    /// <summary>
    /// Tiles are kept per game and updated in place, and the rows change only where they differ, so a
    /// rescan, a finished session or hiding a game keeps the focused tile and the scroll position.
    /// </summary>
    private readonly Dictionary<GameKey, GameTileViewModel> tileCache = [];

    private int BuildRows()
    {
        var tiles = new List<GameTileViewModel>();
        var hidden = new List<GameTileViewModel>();
        var seen = new HashSet<GameKey>();
        foreach (var r in lastResults)
        {
            foreach (var g in r.Games)
            {
                var key = GameKey.Of(g);
                if (!seen.Add(key))
                {
                    continue;
                }

                var own = stats.GetValueOrDefault(key);

                // Prefer the launcher's own last-played time, but our sessions can be newer.
                var shown = g with { LastPlayed = Max(g.LastPlayed, own?.LastPlayed) };
                if (tileCache.TryGetValue(key, out var tile))
                {
                    tile.Update(shown, r, own);
                }
                else
                {
                    tile = new GameTileViewModel(shown, r, own);
                    tileCache[key] = tile;
                }

                tile.State = StateOf(g);
                (own is { Hidden: true } ? hidden : tiles).Add(tile);
            }
        }

        foreach (var gone in tileCache.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            tileCache.Remove(gone);
        }

        tiles = MergeDuplicates ? DuplicateMerge.Combine(tiles) : DuplicateMerge.Split(tiles);
        hidden = MergeDuplicates ? DuplicateMerge.Combine(hidden) : DuplicateMerge.Split(hidden);
        tiles.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.SortKey, b.SortKey));
        hidden.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.SortKey, b.SortKey));

        SetVisible(tiles);
        RebuildFilters();
        ApplySearch();
        SyncList(HiddenGames, hidden);

        HasHidden = HiddenGames.Count > 0;
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HiddenGamesText));

        SyncList(Continue, [.. installedTiles.Where(t => t.Game.LastPlayed is not null).OrderByDescending(t => t.Game.LastPlayed).Take(ShelfCount)]);

        HasContinue = Continue.Count > 0;
        NotifyCounts();

        // On-screen order: the shelf, then the grid top to bottom, then hidden games. Games that aren't
        // installed (hundreds, for a big Steam history) load only as their tiles scroll into view.
        coverLoad = LoadCoversAsync([.. Continue, .. ShelfCovers, .. RecentlyAdded, .. AllGames.Where(t => t.IsInstalled), .. installedTiles, .. hidden]);

        // Genres for the filter: saved info first, then the background lookup for the rest.
        _ = LoadLibraryGenresAsync();

        // Keep the open game page on the same game after a rescan or a finished session.
        if (Selected is { } open)
        {
            // The open copy may now sit under another copy's tile (the user picked that one for Play).
            Selected = tiles.Find(t => t.Key == open.Key) ?? tiles.Find(t => t.Alternates.Any(a => a.Key == open.Key)) ?? open;
        }

        return installedTiles.Count;
    }

    /// <summary>The window reports which tiles are on screen (plus a screen ahead); their covers load.</summary>
    public void LoadVisibleCovers(IReadOnlyList<GameTileViewModel> onScreen) => _ = LoadCoversAsync(onScreen);

    /// <summary>For tests and previews: show these tiles as if a scan had found them.</summary>
    internal void ShowTiles(IEnumerable<GameTileViewModel> tiles, IEnumerable<GameTileViewModel>? recent = null)
    {
        HasScannedOnce = true;
        IsScanning = false;
        SetVisible(MergeDuplicates ? DuplicateMerge.Combine(tiles) : DuplicateMerge.Split(tiles));
        RebuildFilters();
        ApplySearch();
        if (recent is not null)
        {
            SyncList(Continue, [.. recent.Take(ShelfCount)]);
            HasContinue = Continue.Count > 0;
        }

        NotifyCounts();
    }

    private void NotifyCounts()
    {
        BuildShelf();
        foreach (var name in new[] { nameof(ShowShelf), nameof(IsEmpty), nameof(ShowWall), nameof(ShowSkeleton), nameof(StartCaption), nameof(ShowWallNow), nameof(ShowFilters), nameof(ShowLibraryGenres), nameof(ShowLibraryGenresOff), nameof(SearchPlaceholder), nameof(LibraryCount), nameof(HasLibraryCount), nameof(WallHeading), nameof(SectionEmptyText), nameof(HasSectionEmptyText), nameof(TvTabs) })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>For tests and previews: a scan under way, the first (start screen) or a later one, with the first <paramref name="answered"/> launchers done.</summary>
    internal void PreviewScan(bool firstScan, IReadOnlyList<SourceResult> results, int answered)
    {
        HasScannedOnce = !firstScan;
        IsScanning = true;
        ScanRows.Clear();
        for (var i = 0; i < results.Count; i++)
        {
            var row = new ScanRowViewModel(results[i].Source.Id.Value, results[i].Source.DisplayName);
            if (i < answered)
            {
                row.Finish(results[i]);
            }

            ScanRows.Add(row);
        }

        ScanFraction = results.Count == 0 ? 0 : (double)Math.Min(answered, results.Count) / results.Count;
        NotifyCounts();
    }

    /// <summary>For tests and previews: the scan from <see cref="PreviewScan"/> is over; the tiles shown before come back.</summary>
    internal void EndPreviewScan()
    {
        HasScannedOnce = true;
        IsScanning = false;
        NotifyCounts();
    }

    /// <summary>For tests and previews: a finished scan that found nothing.</summary>
    internal void ShowNoGames() => ShowTiles([]);

    private TileState StateOf(DetectedGame g) =>
        tracker.Active.FirstOrDefault(s => s.Game.Source == g.Source && s.Game.ExternalId == g.ExternalId) switch
        {
            { State: SessionState.Running } => TileState.Running,
            { StartupWindow: var w } when w > SessionTracker.StartupWindow => TileState.Waiting,
            { } => TileState.Starting,
            null => TileState.Idle,
        };

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);

    // ---- Game page -------------------------------------------------------------------------

    /// <summary>The game whose page is open, or null on the library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen), nameof(ShowFilters), nameof(ShowLibraryGenres), nameof(ShowLibraryGenresOff), nameof(ShowHeader))]
    public partial GameTileViewModel? Selected { get; set; }

    public bool IsDetailOpen => Selected is not null;

    // A different page closes the editor, and an image picked but not saved is thrown away.
    partial void OnSelectedChanged(GameTileViewModel? oldValue, GameTileViewModel? newValue)
    {
        CancelEdit();
        if (newValue is not null && oldValue is not null && newValue.Key == oldValue.Key && Page is not null)
        {
            // The same game after a rescan: keep what the page has loaded.
            return;
        }

        pageLoad?.Cancel();
        pageLoad?.Dispose();
        pageLoad = null;
        if (newValue is null)
        {
            Page = null;
            return;
        }

        Page = new GamePageViewModel(newValue) { Menu = PageMenu(newValue), SignInStore = SignInRowFor(newValue.Game.Source) };
        pageLoad = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        // Downloads for the page stop when downloads are turned off; it keeps what's saved.
        _ = Page.LoadAsync(covers, DownloadCovers, pageLoad.Token, DownloadCovers ? ArtDownloadsToken : default);
    }

    private CancellationTokenSource? pageLoad;

    /// <summary>The game page's "…" menu, with only what applies to this game.</summary>
    private List<MenuEntry> PageMenu(GameTileViewModel tile)
    {
        var menu = new List<MenuEntry>();

        // Also here, for narrow windows, where the Play in VR button gives way to Play.
        if (tile.CanPlayInVr)
        {
            menu.Add(new(Strings.PlayInVr, Icons.Play, PlayInVrCommand, tile));
        }

        if (tile.HasInstallFolder && tile.IsInstalled)
        {
            menu.Add(new(Strings.OpenInstallFolder, Icons.Folder, OpenFolderCommand, tile));
        }

        menu.Add(new(Strings.EditTitleAndImage, Icons.Edit, EditGameCommand, tile));
        menu.AddRange(tile.Alternates.Select(a => new MenuEntry(a.AlternateLabel, a.IsInstalled ? Icons.Play : Icons.External, PlayCommand, a)));
        if (tile.CanHide || tile.IsManual)
        {
            menu.Add(MenuEntry.Separator);
            menu.Add(tile.IsManual
                ? new(Strings.RemoveFromOmnishelf, Icons.Remove, RemoveGameCommand, tile)
                : new(Strings.HideFromLibrary, Icons.Hide, HideCommand, tile));
        }

        return menu;
    }

    /// <summary>Line icons on a 16 px grid, drawn as strokes.</summary>
    internal static class Icons
    {
        public const string Folder = "M 2 4 L 6 4 L 7.5 5.5 L 14 5.5 L 14 13 L 2 13 Z";
        public const string Edit = "M 2.5 13.5 L 5 13.5 L 13 5.5 L 10.5 3 L 2.5 11 Z";
        public const string Play = "M 4.5 3 L 4.5 13 L 12.5 8 Z";
        public const string External = "M 9 2.5 L 13.5 2.5 L 13.5 7 M 13.5 2.5 L 7.5 8.5 M 12 9.5 L 12 13.5 L 2.5 13.5 L 2.5 4 L 6.5 4";
        public const string Hide = "M 2 2 L 14 14 M 7 4.2 A 6.5 6.5 0 0 1 14.5 8 A 8 8 0 0 1 12.5 10.5 M 4.3 5.2 A 8 8 0 0 0 1.5 8 A 6.5 6.5 0 0 0 10 11.3";
        public const string Remove = "M 3 4.5 L 13 4.5 M 6 4.5 L 6 2.5 L 10 2.5 L 10 4.5 M 4.5 4.5 L 5 13.5 L 11 13.5 L 11.5 4.5";
    }

    /// <summary>The open game page's details, art and stats, or null on the library.</summary>
    [ObservableProperty]
    public partial GamePageViewModel? Page { get; private set; }

    [RelayCommand]
    private void ToggleSummary()
    {
        if (Page is { } page)
        {
            page.ShowFullSummary = !page.ShowFullSummary;
        }
    }

    // ---- Edit a game's title and image ----------------------------------------------------------

    /// <summary>The game page's editor is open.</summary>
    [ObservableProperty]
    public partial bool IsEditing { get; private set; }

    [ObservableProperty]
    public partial string EditTitle { get; set; } = "";

    /// <summary>What happens to the image on Save: "New image: cover.png", "The default image comes back", or nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditCoverNote))]
    public partial string? EditCoverNote { get; private set; }

    public bool HasEditCoverNote => EditCoverNote is not null;

    /// <summary>The game has its own image (saved or just picked), so it can go back to the default.</summary>
    [ObservableProperty]
    public partial bool CanResetCover { get; private set; }

    private string? pendingCover;
    private bool pendingCoverReset;

    /// <summary>The picked image on the page's cover before Save, with a "Preview" tag.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditPreview))]
    public partial Bitmap? EditPreview { get; private set; }

    // The replaced preview's native memory goes once nothing shows it.
    partial void OnEditPreviewChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        if (oldValue is not null && !ReferenceEquals(oldValue, newValue))
        {
            Dispatcher.UIThread.Post(oldValue.Dispose, DispatcherPriority.Background);
        }
    }

    public bool HasEditPreview => EditPreview is not null;

    /// <summary>Raised by "Choose an image…"; the window opens the picker and calls <see cref="SetEditImageAsync"/>.</summary>
    public event EventHandler? ChooseCoverRequested;

    [RelayCommand]
    private void EditGame(GameTileViewModel tile)
    {
        if (!ReferenceEquals(Selected, tile))
        {
            Selected = tile;
        }

        CancelEdit();
        EditTitle = tile.Title;
        CanResetCover = CustomCovers.IsOurs(tile.Stats?.CustomCover);
        IsEditing = true;
    }

    [RelayCommand]
    private void ChooseCover() => ChooseCoverRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Bumped when the editor opens or closes, so an import that finishes late is thrown away.</summary>
    private int editSession;

    /// <summary>The image the user picked: copied as our own PNG now (off the UI thread), kept only if they save.</summary>
    public async Task SetEditImageAsync(string? path)
    {
        if (!IsEditing || path is null)
        {
            return;
        }

        var session = editSession;
        EditCoverNote = Strings.ReadingTheImage;
        var copy = await Task.Run(() => CustomCovers.Import(path));
        if (session != editSession || !IsEditing)
        {
            CustomCovers.Delete(copy);
            return;
        }

        if (copy is null)
        {
            EditCoverNote = Strings.ThatFileIsntAnImageOmnishelfCan;
            return;
        }

        CustomCovers.Delete(pendingCover);
        pendingCover = copy;
        pendingCoverReset = false;
        try
        {
            using var stream = File.OpenRead(CustomCovers.PathOf(copy)!);
            EditPreview = Bitmap.DecodeToWidth(stream, 320);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            EditPreview = null;
        }

        CanResetCover = true;
        EditCoverNote = Strings.Format(Strings.NewImageXSavedWhenYouPress, Path.GetFileName(path));
    }

    [RelayCommand]
    private void ResetCover()
    {
        CustomCovers.Delete(pendingCover);
        pendingCover = null;
        EditPreview = null;
        pendingCoverReset = true;
        CanResetCover = false;
        EditCoverNote = Strings.TheDefaultImageComesBackWhenYou;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        CustomCovers.Delete(pendingCover);
        pendingCover = null;
        pendingCoverReset = false;
        EditCoverNote = null;
        EditPreview = null;
        editSession++;
        IsEditing = false;
    }

    /// <summary>
    /// Saves the title (cleaned like a launcher's; empty or the launcher's own goes back to it) and the
    /// image. The old image file is deleted once the new one is stored.
    /// </summary>
    [RelayCommand]
    private async Task SaveEditAsync()
    {
        if (Selected is not { } tile || !IsEditing)
        {
            return;
        }

        if (store is null)
        {
            StatusText = Strings.EditingGamesNeedsTheLibraryFileWhich;
            return;
        }

        var key = tile.Key;
        var cleaned = TitleSanitizer.Clean(EditTitle.Trim());
        var title = cleaned is null || cleaned == tile.Game.Title ? null : cleaned;
        var oldCover = tile.Stats?.CustomCover;
        var newCover = pendingCover;
        var coverChanged = newCover is not null || pendingCoverReset;
        if (!await UseStoreAsync(st =>
            {
                st.SetCustomTitle(key, title);
                if (coverChanged)
                {
                    st.SetCustomCover(key, newCover);
                }
            }, Strings.Format(Strings.CouldntSaveYourChangesToXThe, tile.Title)))
        {
            return;
        }

        pendingCover = null;
        if (coverChanged)
        {
            CustomCovers.Delete(oldCover);
            coverBitmaps.Remove(key);
        }

        CancelEdit();
        BuildRows();
        if (coverChanged)
        {
            _ = LoadCoverAsync(tile);
        }

        StatusText = Strings.Format(Strings.SavedX, tile.Title);
    }

    [RelayCommand]
    private void OpenGame(GameTileViewModel tile) => Selected = tile;

    /// <summary>Esc, Close or Back: close the overlay first (a wait keeps going, shown on the tile), then the page, then clear the search.</summary>
    [RelayCommand]
    private void Back()
    {
        if (IsDisplayConfirmOpen)
        {
            RevertDisplay();
        }
        else if (Keyboard.IsOpen)
        {
            // B closes the TV keyboard and leaves the text as typed.
            Keyboard.Close();
        }
        else if (IsPowerConfirm)
        {
            PowerConfirm = null;
        }
        else if (IsPowerMenuOpen)
        {
            IsPowerMenuOpen = false;
        }
        else if (IsTvSetupOpen)
        {
            IsTvSetupOpen = false;
        }
        else if (IsFilterSheetOpen)
        {
            IsFilterSheetOpen = false;
        }
        else if (Overlay.IsVisible)
        {
            Overlay.Hide();
        }
        else if (IsEditing)
        {
            CancelEdit();
        }
        else if (Selected is not null)
        {
            Selected = null;
        }
        else if (SearchText.Length > 0 || !IsTvMode)
        {
            SearchText = "";
        }
        else if (TvTab != TvTab.Home)
        {
            TvTab = TvTab.Home;
        }
        else if (IsTvMode && NowPlayingTile is not null)
        {
            // Home, with a game running: B goes back to it.
            BackToGame();
        }
        else if (!IsConsoleSession)
        {
            IsTvMode = false;
        }
    }

    [RelayCommand]
    private void OpenFolder(GameTileViewModel tile)
    {
        if (!WindowsPlatform.OpenFolder(tile.Game.InstallPath))
        {
            StatusText = Strings.Format(Strings.TheInstallFolderForXCouldNot, tile.Title);
        }
    }

    // ---- Launching ---------------------------------------------------------------------------

    public LaunchOverlayViewModel Overlay { get; } = new();

    private GameTileViewModel? pendingConfirm;
    private string? pendingKey;

    /// <summary>
    /// Play, from any path (button, controller, keyboard). A game that is already starting, waiting or
    /// running is never launched again: its page opens instead.
    /// </summary>
    [RelayCommand]
    private Task PlayAsync(GameTileViewModel tile)
    {
        if (!tile.CanPlay)
        {
            Selected = tile;
            return Task.CompletedTask;
        }

        return tile.IsInstalled ? LaunchAsync(tile, agreedKey: null) : InstallAsync(tile);
    }

    /// <summary>Play in VR: a game that plays on screen or in VR, started in SteamVR mode.</summary>
    [RelayCommand]
    private Task PlayInVrAsync(GameTileViewModel tile)
    {
        if (!tile.CanPlay || !tile.CanPlayInVr)
        {
            Selected = tile;
            return Task.CompletedTask;
        }

        return LaunchAsync(tile, agreedKey: null, inVr: true);
    }

    /// <summary>
    /// "Install in Steam": opens the launcher's install page for a game the account owns. Only from
    /// this explicit click; the URI is validated like any launch, and nothing is tracked.
    /// </summary>
    private async Task InstallAsync(GameTileViewModel tile)
    {
        if (tile.Result.Source is not IInstallableSource owned || owned.PlanInstall(tile.Game, tile.Result.Probe) is not { } plan)
        {
            StatusText = Strings.Format(Strings.XCantOpenAnInstallPageFor, tile.SourceName, tile.Title);
            return;
        }

        LaunchVerdict verdict;
        try
        {
            verdict = await launcher.LaunchAsync(plan, tile.Game, tile.Result.Probe);
        }
        catch (Exception ex) when (LaunchMessages.IsLaunchFailure(ex))
        {
            CountFailure("install:error", tile.Game.Source);
            Overlay.ShowError(tile, Strings.Format(Strings.XDidntOpenIsItInstalledOpen, tile.SourceName, tile.Title), canOpenLauncher: false);
            return;
        }

        StatusText = verdict.Allowed
            ? Strings.Format(Strings.OpenedXInXInstallItThere, tile.Title, tile.SourceName)
            : Strings.Format(Strings.OmnishelfBlockedAnUnexpectedInstallLinkFor, tile.Title);
    }

    [RelayCommand]
    private Task TryAgainAsync() => Overlay.Tile is { } t ? LaunchAsync(t, agreedKey: null) : Task.CompletedTask;

    /// <summary>
    /// The user agreed to run exactly the file and arguments they were shown. The launch re-plans, and
    /// counts as confirmed only if the new plan is still that same file and arguments.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmRunAsync()
    {
        if (pendingConfirm is not { } tile || pendingKey is not { } key)
        {
            return;
        }

        // Remembered for next time; if saving fails the user is simply asked again on the next launch.
        var gameKey = tile.Key;
        await UseStoreAsync(st => st.SetConfirmedExe(gameKey, key), Strings.Format(Strings.CouldntRememberYourChoiceForXOmnishelf, tile.Title));
        await LaunchAsync(tile, agreedKey: key);
    }

    [RelayCommand]
    private async Task OpenInLauncherAsync()
    {
        if (Overlay.Tile is not { } tile || LaunchPlanValidator.OpenLauncherFor(tile.Game, tile.Result.Probe) is not { } plan)
        {
            return;
        }

        try
        {
            var verdict = await launcher.LaunchAsync(plan, tile.Game, tile.Result.Probe);
            if (verdict.Allowed)
            {
                Overlay.Hide();
                StatusText = Strings.Format(Strings.OpenedX, tile.SourceName);
            }
            else
            {
                CountFailure("launch:blocked", tile.Game.Source);
                Overlay.ShowError(tile, LaunchMessages.Blocked(tile, verdict), canOpenLauncher: false);
            }
        }
        catch (Exception ex) when (LaunchMessages.IsLaunchFailure(ex))
        {
            CountFailure("launch:error", tile.Game.Source);
            Overlay.ShowError(tile, LaunchMessages.ForLauncher(tile, ex), canOpenLauncher: false);
        }
    }

    [RelayCommand]
    private void StopWaiting()
    {
        if (Overlay.Tile is { } tile)
        {
            tracker.StopWaiting(tile.Game);
            UpdateGameActive();
            SetState(tile.Game, TileState.Idle);
            StatusText = Strings.Format(Strings.StoppedWaitingForX, tile.Title);
        }

        Overlay.Hide();
    }

    private async Task LaunchAsync(GameTileViewModel tile, string? agreedKey, bool inVr = false)
    {
        pendingConfirm = null;
        pendingKey = null;

        // An added game's file is checked again where it really leads, since a folder can become a junction.
        if (tile.IsManual && ManualRunRefusal(tile.Game.GetExtra("exe")) is { } refused)
        {
            Overlay.ShowError(tile, refused, canOpenLauncher: false);
            return;
        }

        var plan = (inVr ? Omnishelf.Sources.Steam.SteamSource.PlanVrLaunch(tile.Game) : null) ?? tile.Result.Source.PlanLaunch(tile.Game, tile.Result.Probe);
        var startsSteamVr = inVr || tile.Vr == VrSupport.Only;
        var canOpenLauncher = LaunchPlanValidator.OpenLauncherFor(tile.Game, tile.Result.Probe) is not null;

        // A DRM-free executable runs only once the user has agreed to that exact file and arguments,
        // just now or on an earlier launch. Anything else asks again.
        var confirmed = plan is LaunchPlan.GameExe exe
            && (ConfirmedRun.Matches(exe, agreedKey) || ConfirmedRun.Matches(exe, StoredConfirmation(tile.Key)));

        // Battle.net starts some games straight away and opens others on their page, where the user presses Play.
        var userFinishes = plan is LaunchPlan.LauncherExe && tile.Game.Source == SourceId.BattleNet;
        if (startsSteamVr)
        {
            Overlay.ShowStartingVr(tile);
        }
        else
        {
            Overlay.ShowStarting(tile, tile.Game.Source == SourceId.BattleNet && !IsClientRunning(tile)
                ? Strings.OpeningBattleNet // A cold start can take up to a minute.
                : Strings.Format(Strings.StartingX, tile.Title));
        }

        Overlay.ShowComeBackHint = TakeComeBackHint();

        // TV mode, with Omnishelf in front: let the launcher client, or the game it starts, come up in
        // front of the full-screen window (Windows keeps this to one foreground change, and the user's
        // next input ends it).
        if (OperatingSystem.IsWindows() && IsTvMode && WindowsForeground.ForegroundProcessId() == Environment.ProcessId)
        {
            WindowsForeground.AllowNextToTakeForeground();
        }

        LaunchVerdict verdict;
        try
        {
            verdict = await launcher.LaunchAsync(plan, tile.Game, tile.Result.Probe, userConfirmed: confirmed);
        }
        catch (Exception ex) when (LaunchMessages.IsLaunchFailure(ex))
        {
            CountFailure("launch:error", tile.Game.Source);
            Overlay.ShowError(tile, LaunchMessages.ForLaunch(tile, plan, ex), canOpenLauncher);
            return;
        }

        if (!verdict.Allowed)
        {
            CountFailure("launch:blocked", tile.Game.Source);
            Overlay.ShowError(tile, LaunchMessages.Blocked(tile, verdict), canOpenLauncher);
            return;
        }

        if (verdict.NeedsConfirmation && plan is LaunchPlan.GameExe toConfirm)
        {
            if (ConfirmedRun.Key(toConfirm) is not { } key)
            {
                Overlay.ShowError(tile, Strings.Format(Strings.OmnishelfCouldntCheckTheFileXStarts, tile.Title), canOpenLauncher);
                return;
            }

            pendingConfirm = tile;
            pendingKey = key;
            Overlay.ShowConfirm(tile, toConfirm.Args.Count == 0 ? toConfirm.ExePath : Strings.Format(Strings.Join, toConfirm.ExePath, string.Join(' ', toConfirm.Args)),
                WindowsPlatform.IsFromInternet(toConfirm.ExePath));
            return;
        }

        if (userFinishes)
        {
            tracker.Begin(tile.Game, SessionTracker.UserStartWindow);
            UpdateGameActive();
            SetState(tile.Game, TileState.Waiting);
            Overlay.ShowWaiting(tile, Strings.Format(Strings.OpeningXInBattleNet, tile.Title),
                Strings.IfTheGameDoesntStartByItself);
        }
        else
        {
            tracker.Begin(tile.Game);
            UpdateGameActive();
            SetState(tile.Game, TileState.Starting);
            Overlay.Hide();
            StatusText = Strings.Format(startsSteamVr ? Strings.StartingXInVr : Strings.StartingX, tile.Title);
        }
    }

    private static string? ManualRunRefusal(string? exe)
    {
        var roots = ForbiddenRunRoots();
        if (ManualExe.Refusal(exe, roots) is { } why)
        {
            return why;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        return WindowsPlatform.FinalPathOf(exe!) is { } final
            ? ManualExe.Refusal(final, roots)
            : Strings.TheGamesFileCouldNotBeFound;
    }

    /// <summary>Whether this game's own launcher client is already running (so we do not say "Opening").</summary>
    private static bool IsClientRunning(GameTileViewModel tile) =>
        tile.Result.Probe.LauncherExe is { } exe && WindowsPlatform.IsRunning(exe);

    /// <summary>Mark every tile of this game (Continue row and wall) with a launch state.</summary>
    /// <summary>Marks when the game's running session began, or clears it; true when "Now playing" changed.</summary>
    private bool SetPlayingSince(DetectedGame game, DateTimeOffset? since)
    {
        var changed = false;
        foreach (var t in Continue.Concat(visibleTiles).Where(t => t.Game.Source == game.Source && t.Game.ExternalId == game.ExternalId))
        {
            changed |= (t.PlayingSince is null) != (since is null);
            t.PlayingSince ??= since;
            if (since is null)
            {
                t.PlayingSince = null;
            }
        }

        return changed;
    }

    private void SetState(DetectedGame game, TileState state)
    {
        foreach (var t in Continue.Concat(visibleTiles).Where(t => t.Game.Source == game.Source && t.Game.ExternalId == game.ExternalId))
        {
            t.State = state;
        }
    }
}

/// <summary>TV mode's tabs, left to right.</summary>
public enum TvTab
{
    Home,
    Library,
    Favourites,
    Vr,
    Explore,
    NotInstalled,
    Search,
    Settings,
}

/// <summary>The sidebar's items.</summary>
public enum LibrarySection
{
    Library,
    Recent,
    Favourites,
    Sources,
    Hidden,
    NotInstalled,
    Explore,
    Vr,
}

/// <summary>The grid's orders, in the order the controller's Menu button steps through them.</summary>
public enum LibrarySort
{
    Name,
    LastPlayed,
    MostPlayed,
    RecentlyAdded,
}
