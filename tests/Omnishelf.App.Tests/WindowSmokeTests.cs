using Omnishelf.App.Theme;
using Avalonia;
using Avalonia.Automation;
using Omnishelf.App.Services;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Omnishelf.App.Input;
using Omnishelf.App.ViewModels;
using Omnishelf.Library;
using Omnishelf.App.Views;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Sources;
using Omnishelf.Sources.Ubisoft;
using Xunit;

namespace Omnishelf.App.Tests;

[Collection("App folders")]
public sealed class WindowSmokeTests
{
    /// <summary>
    /// The main window loads its XAML and every style and token applies, then the game page and each
    /// launch overlay state render. A wrong resource type or binding only fails at run time, so this
    /// catches it in CI. Avalonia can be set up once per process, so the whole check is one test.
    /// Set OMNISHELF_SCREENSHOTS to a folder to save a frame of each state for UI review.
    /// </summary>
    [Fact]
    public void Main_window_game_page_and_overlays_render() => UiThread.Run(Render);

    private static void Render()
    {
        // No cover downloads from a test.
        LibraryViewModel.CoversOff = true;
        LibraryViewModel.CrashFile = Path.Combine(Path.GetTempPath(), $"omnishelf-smoke-crash-{Guid.NewGuid():N}.txt");
        var accountsFolder = Path.Combine(Path.GetTempPath(), $"omnishelf-smoke-accounts-{Guid.NewGuid():N}");
        LibraryViewModel.CreateAccountImports = () => new Omnishelf.Core.Accounts.AccountImportStore(accountsFolder);
        var ownedFolder = accountsFolder + "-owned";
        LibraryViewModel.CreateOwnedLists = () => new Omnishelf.Core.Accounts.OwnedListKeeper(new Omnishelf.Core.Accounts.AccountImportStore(ownedFolder));
        LibraryViewModel.RevertFile = new DisplayRevertFile(Path.Combine(Path.GetTempPath(), $"omnishelf-smoke-revert-{Guid.NewGuid():N}"));
        LibraryViewModel.CreateTvSystem = () => new FakeTvSystem();

        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        // The bundled Plex fonts load from the app's resources in both weights the theme uses, so the
        // UI never silently falls back to a system font (Avalonia falls back to Inter without an error).
        foreach (var (key, name, stretch, weights) in new[]
        {
            ("BodyFont", "IBM Plex Sans", FontStretch.Normal, new[] { FontWeight.Normal, FontWeight.SemiBold }),
            ("CondensedFont", "IBM Plex Sans Cond", FontStretch.Condensed, new[] { FontWeight.SemiBold }),
        })
        {
            Assert.True(Application.Current!.TryGetResource(key, null, out var res));
            var family = Assert.IsType<FontFamily>(res);
            foreach (var weight in weights)
            {
                Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(family, FontStyle.Normal, weight), out var face), $"{key} {weight}");
                Assert.StartsWith(name, face.FamilyName, StringComparison.Ordinal);
                Assert.Equal(weight, face.Weight);
                Assert.Equal(stretch, face.Stretch);
                Assert.Equal(FontSimulations.None, face.FontSimulations);
            }
        }

        // Tokens are set per theme, so a bad value in only one theme must fail too.
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var bare = new MainWindow { Width = 1280, Height = 800 };
            bare.Show();
            Assert.True(bare.IsVisible);
            bare.Close();

            // The library as the app shows it: nothing open, no overlay.
            var runKey = new SignInStartTests.FakeRunKey();
            LibraryViewModel.CreateSignInStart = () => new SignInStart(runKey, @"C:\Users\Sam\AppData\Local\Omnishelf\current\Omnishelf.exe");
            using var vm = new LibraryViewModel();
            var window = new MainWindow { Width = 1280, Height = 800, DataContext = vm };
            window.Show();
            Assert.False(vm.IsDetailOpen);
            Assert.False(vm.Overlay.IsVisible);
            Capture(window, $"library-{theme}");

            Assert.True(vm.IsScanning);

            // The first run's scan: the start screen covers the window, each launcher's line filling in as it answers.
            vm.IsFirstRun = true;
            Assert.True(vm.ShowStartScreen);
            Assert.True(window.FindControl<Border>("StartScreen")!.IsEffectivelyVisible);
            var scanResults = ScanPreview();
            vm.PreviewScan(firstScan: true, scanResults, answered: 3);
            Settle();
            Assert.Equal(["27 games", "21 games", "1 game", null, null, null, null], vm.ScanRows.Take(7).Select(r => r.Detail));
            Assert.Equal("3 of " + scanResults.Count + " launchers checked", vm.ScanProgressText);
            Assert.False(vm.IsBusy);
            Capture(window, $"start-screen-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"narrow-start-screen-{theme}");
            window.Width = 1280;

            // A slow first scan offers "Show my library now" (after 8 s), which opens the placeholders.
            vm.CanSkipStartScreen = true;
            Settle();
            Capture(window, $"start-screen-skip-{theme}");
            vm.SkipStartScreenCommand.Execute(null);
            Assert.False(vm.ShowStartScreen);
            Assert.True(vm.ShowSkeleton);

            // Later starts (games already saved) skip the start screen and open on the placeholders.
            vm.IsFirstRun = false;
            vm.PreviewScan(firstScan: true, scanResults, answered: 3);
            Assert.False(vm.ShowStartScreen);
            Assert.True(vm.ShowSkeleton);

            // A scan with no games known yet, after the first: the shelf and wall skeleton, with the busy line along the top.
            vm.PreviewScan(firstScan: false, scanResults, answered: 3);
            Settle();
            Assert.False(vm.ShowStartScreen);
            Assert.False(window.FindControl<Border>("StartScreen")!.IsEffectivelyVisible);
            Assert.True(vm.IsBusy);
            Capture(window, $"scanning-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"narrow-scanning-{theme}");
            window.Width = 1280;

            foreach (var source in AllSources.Create())
            {
                var status = source.Id == SourceId.Steam ? SourceStatus.Ok : SourceStatus.NotInstalled;
                vm.Sources.Add(new SourceStatusViewModel(new SourceResult(source, status, SourceProbe.NotInstalled, [], null, TimeSpan.Zero, [])));
            }

            vm.ShowNoGames();
            Assert.True(vm.IsEmpty);
            // Add a game and Rescan come first; launchers found are listed, the absent ones fold behind one line.
            Assert.Equal(["Steam"], vm.FoundSources.Select(s => s.Name));
            Assert.True(vm.HasAbsentSources);
            Assert.False(vm.ShowAbsentSources);
            Assert.StartsWith("Show ", vm.AbsentSourcesToggleText, StringComparison.Ordinal);
            Settle();
            Assert.True(window.FindControl<Button>("EmptyAddGame")!.IsEffectivelyVisible);
            Capture(window, $"empty-{theme}");
            vm.ToggleAbsentSourcesCommand.Execute(null);
            Assert.StartsWith("Hide ", vm.AbsentSourcesToggleText, StringComparison.Ordinal);
            Settle();
            Capture(window, $"empty-absent-open-{theme}");
            vm.ToggleAbsentSourcesCommand.Execute(null);
            window.Width = 360;
            Settle();
            Capture(window, $"w360-empty-{theme}");
            window.Width = 1280;

            // A wall with covers (portrait, a landscape Steam header that must be centre-cropped, very light
            // and very dark art for badge contrast), a placeholder, and each launch badge, from real sources.
            var wall = new[]
            {
                (Tile(SourceId.Steam, "504230", "Celeste", @"C:\Steam\steamapps\common\Celeste", SourceProbe.NotInstalled, DateTimeOffset.Now.AddDays(-3)), TileState.Idle, Art(320, 480, 0xFF3B5BA5)),
                (Tile(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta", SourceProbe.NotInstalled, DateTimeOffset.Now.AddMinutes(-1)), TileState.Running, Art(920, 430, 0xFF8E2C2C)),
                (Tile(SourceId.Epic, "Min", "Hades", @"C:\Epic Games\Hades", SourceProbe.NotInstalled, DateTimeOffset.Now.AddHours(-2)), TileState.Starting, Art(320, 480, 0xFFF2F0E8)),
                (Tile(SourceId.BattleNet, "fen", "Diablo IV", @"C:\Program Files (x86)\Diablo IV", SourceProbe.NotInstalled), TileState.Waiting, Art(320, 480, 0xFF0A0A0A)),
                (Tile(SourceId.Xbox, "Mobius.OuterWilds_8wekyb3d8bbwe", "Outer Wilds", @"C:\XboxGames\Outer Wilds\Content", SourceProbe.NotInstalled, DateTimeOffset.Now.AddDays(-12)), TileState.Idle, null),
                (Tile(SourceId.Gog, "1453375253", "Stardew Valley", @"C:\GOG Games\Stardew Valley", SourceProbe.NotInstalled), TileState.Idle, Art(320, 480, 0xFF3F7F3F)),
                (Tile(SourceId.Ubisoft, "635", "Far Cry 5", @"C:\Ubisoft\Far Cry 5", SourceProbe.NotInstalled), TileState.Idle, Art(320, 480, 0xFF7A5C2E)),
                (Tile(SourceId.Ea, "Origin.OFR.50.0004321", "Star Wars Jedi: Survivor", @"C:\EA Games\Jedi Survivor", SourceProbe.NotInstalled), TileState.Idle, Art(320, 480, 0xFF2E4A6B)),
            };
            foreach (var (t, state, art) in wall)
            {
                t.State = state;
                t.Cover = art;
            }

            // When scans first found some of them, and Celeste's playtime: TV Home's "Recently added" and the shelf's meta line.
            foreach (var (i, seen, played) in new[] { (0, 0, 22.0), (5, -2, 0.0), (3, -1, 0.0) })
            {
                var t = wall[i].Item1;
                t.Update(t.Game, t.Result, new GameStats(TimeSpan.FromHours(played), played > 0 ? 9 : 0, null, false) { FirstSeen = DateTimeOffset.Now.AddDays(seen) });
            }

            // The sources page matches the wall: each launcher reports the games shown for it.
            vm.Sources.Clear();
            var results = AllSources.Create().Select(source =>
            {
                var games = wall.Select(w => w.Item1.Game).Where(g => g.Source == source.Id).ToList();
                var found = games.Count > 0 ? SourceStatus.Ok : SourceStatus.NotInstalled; // As on a real PC: not every launcher is there.
                return new SourceResult(source, found, found == SourceStatus.Ok ? new SourceProbe(true) : SourceProbe.NotInstalled, games, null, TimeSpan.Zero, []);
            });
            foreach (var r in LibraryViewModel.InSettingsOrder(results))
            {
                vm.Sources.Add(new SourceStatusViewModel(r));
            }

            // Found launchers first, alphabetical; the ones not on this PC after them, also alphabetical.
            Assert.Equal(["Battle.net", "EA app", "Epic Games", "GOG", "Steam", "Ubisoft Connect", "Xbox", "Amazon Games", "itch.io", "Riot Games", "Rockstar Games"], vm.Sources.Select(s => s.Name));
            Assert.Equal("Not found on this PC", vm.Sources[^1].Summary);

            var recent = wall.Select(w => w.Item1).Where(t => t.Game.LastPlayed is not null).OrderByDescending(t => t.Game.LastPlayed).ToList();
            vm.ShowTiles(wall.Select(w => w.Item1), recent);
            Assert.True(vm.ShowWall);
            Assert.True(vm.ShowShelf);
            Assert.Same(recent[0], vm.ShelfFeatured);
            Assert.Equal(recent.Skip(1).Concat(vm.AllGames.Where(t => !recent.Contains(t))).Select(t => t.Title), vm.ShelfCovers.Select(t => t.Title));
            Assert.Equal("All games · 8", vm.WallHeading);
            Settle();
            Capture(window, $"wall-{theme}");

            // Memory: a style is only tried on the controls of the page that uses it. Every style tried on a
            // control costs it a few hundred bytes, even when it never applies (about 67 per control before
            // page styles were scoped, about 30 after); a style left global by mistake shows here.
            var perControl = StylesTriedPerControl(window);
            Assert.True(perControl < 40, $"{perControl:0.0} styles tried per control");

            // Out of sight for a while: covers are let go (colour and grey), and come back with the window.
            vm.ReleaseImages();
            Assert.True(vm.ImagesReleased);
            // ...except the art the window opens on (TV backdrop and hero, the featured game), so coming back
            // from a game never shows an empty hero.
            var openOn = new[] { vm.ShelfFocus, vm.ShelfFeatured }.OfType<GameTileViewModel>().ToList();
            Assert.NotEmpty(openOn);
            Assert.All(openOn, t => Assert.NotNull(t.Cover));
            Assert.All(wall.Where(w => !openOn.Contains(w.Item1)), w => Assert.Null(w.Item1.Cover));
            Assert.All(wall.Where(w => !openOn.Contains(w.Item1)), w => Assert.Null(w.Item1.GreyCover));
            // A released tile keeps its cell and shows its placeholder title on its tint.
            Assert.All(wall.Where(w => !openOn.Contains(w.Item1)), w => Assert.False(string.IsNullOrEmpty(w.Item1.PlaceholderTitle)));
            vm.RestoreImages();
            Assert.False(vm.ImagesReleased);
            foreach (var (t, _, art) in wall)
            {
                t.Cover = art; // Test covers don't come from the cache: put them back for the shots below.
            }

            Settle();

            // Store sign-in tip: sign-in stores are on this PC and nothing is imported, so it shows above All games.
            vm.ResetSignInTip(); // Each theme's run shares one library file, and the last run hid it with X.
            Settle();
            Assert.True(vm.ShowSignInTip);
            Assert.Equal(["Xbox", "Epic Games", "GOG", "Battle.net"], vm.SignInTipStores.Select(a => a.Name));
            Assert.Equal("Sign in to Xbox, Epic Games, GOG or Battle.net to add every game you own, with playtime. Optional; Omnishelf never stays signed in.", vm.SignInTipText);
            var tip = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("signin-tip") && !b.Classes.Contains("tv-signin-tip"));
            Assert.True(tip.IsEffectivelyVisible);
            Assert.DoesNotContain(tip.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("accent"));
            Assert.Contains(tip.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == "Hide this tip");
            Capture(window, $"signin-tip-{theme}");
            var wideWidth = window.Width;
            window.Width = 360;
            Settle();
            // Narrow: the tip is one line with Sign in… and ✕, so the shelf and a full grid row fit the first screen.
            Assert.False(tip.IsEffectivelyVisible);
            var tipLine = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("signin-tip-line"));
            Assert.True(tipLine.IsEffectivelyVisible);
            var tipText = tipLine.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.True(tipText.Bounds.Height < 24, $"one line, got {tipText.Bounds.Height}");
            Assert.True(tipLine.Bounds.Height <= 60, $"one row, got {tipLine.Bounds.Height}");
            var firstTile = window.GetVisualDescendants().OfType<CoverGrid>().Single(g => g.Classes.Contains("wall") && g.IsEffectivelyVisible).Children[0];
            window.Height = 800;
            Settle();
            Assert.True(firstTile.TranslatePoint(new Point(0, firstTile.Bounds.Height), window)!.Value.Y <= 800 - 56,
                "a full grid row shows above the tab bar at 360 x 800");
            Capture(window, $"w360-signin-tip-{theme}");
            window.Width = wideWidth;
            Settle();

            // Library genres (IGDB, from Explore's info): a chip row under the heading, most games first, with counts.
            // Picking one filters the grid AND-ed with the launcher chip; the heading names it; the shelf hides.
            Assert.False(vm.ShowLibraryGenres); // Nothing known yet.
            foreach (var (i, genres) in new[]
            {
                (0, new[] { "Platform", "Indie" }), (1, new[] { "MOBA", "Strategy" }), (2, new[] { "Role-playing (RPG)", "Indie" }),
                (3, new[] { "Role-playing (RPG)" }), (4, new[] { "Adventure", "Puzzle", "Indie" }), (5, new[] { "Simulator", "Indie", "Role-playing (RPG)" }),
                (6, new[] { "Shooter", "Adventure" }),
            })
            {
                vm.SetGenresForTest(wall[i].Item1.Key, genres);
            }

            Settle();
            Assert.True(vm.ShowLibraryGenres);
            Assert.Null(vm.LibraryGenresMissing); // 7 of 8 have genres.
            Assert.Equal([null, "Indie", "Role-playing (RPG)", "Adventure"], vm.LibraryGenreChips.Take(4).Select(c => c.Name));
            Assert.Equal([null, 4, 3, 2], vm.LibraryGenreChips.Take(4).Select(c => c.Count));
            Assert.Equal("Indie, 4 games", vm.LibraryGenreChips[1].AccessibleName);
            var genreRow = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("library-genres"));
            Assert.True(genreRow.IsEffectivelyVisible);
            Capture(window, $"library-genres-{theme}");

            vm.SelectLibraryGenreCommand.Execute(vm.LibraryGenreChips.Single(c => c.Name == "Role-playing (RPG)"));
            Settle();
            Assert.Equal(["Diablo IV", "Hades", "Stardew Valley"], vm.AllGames.Select(t => t.Title).Order());
            Assert.Equal("Role-playing (RPG) · 3", vm.WallHeading);
            Assert.False(vm.ShowShelf);
            Assert.True(vm.LibraryGenreChips.Single(c => c.Name == "Role-playing (RPG)").IsSelected);
            Capture(window, $"library-genre-picked-{theme}");

            // With a launcher chip too: both apply, the counts follow the launcher, and genres it doesn't have drop out.
            vm.SelectFilterCommand.Execute(vm.Filters.Single(f => f.Label == "Steam"));
            Settle();
            Assert.Equal("Role-playing (RPG) · Steam · 0", vm.WallHeading);
            Assert.Equal("No Role-playing (RPG) games from Steam.", vm.LibraryGenreEmpty);
            Assert.Equal(0, vm.LibraryGenreChips.Single(c => c.Name == "Role-playing (RPG)").Count); // Kept, at 0, so it's clear why.
            Assert.DoesNotContain(vm.LibraryGenreChips, c => c.Name == "Shooter");
            Capture(window, $"library-genre-empty-{theme}");
            vm.ClearLibraryFiltersCommand.Execute(null);
            Settle();
            Assert.Null(vm.SelectedLibraryGenre);
            Assert.True(vm.Filters[0].IsSelected);
            Assert.Equal("All games · 8", vm.WallHeading);
            Assert.True(vm.ShowShelf);

            // 360 px: the chips leave the page for a Filters button; its sheet has both groups, Clear all and Done.
            window.Width = 360;
            Settle();
            Assert.False(genreRow.IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<ListBox>(), l => l.Classes.Contains("inline-filters") && l.IsEffectivelyVisible);
            var filtersButton = window.FindControl<Button>("FiltersButton")!;
            Assert.True(filtersButton.IsEffectivelyVisible);
            Assert.Equal("Filters", vm.FiltersButtonText);
            Capture(window, $"w360-library-filters-{theme}");
            vm.OpenFilterSheetCommand.Execute(null);
            Settle();
            Assert.True(window.FindControl<Border>("FilterSheet")!.IsEffectivelyVisible);
            Assert.True(vm.LibraryGenreChips[^1].IsMore);
            Capture(window, $"w360-library-genres-{theme}");
            vm.SelectLibraryGenreCommand.Execute(vm.LibraryGenreChips[^1]);
            Settle();
            Assert.Equal("Fewer genres ▴", vm.LibraryGenreChips[^1].Label);
            Assert.Contains(vm.LibraryGenreChips, c => c.Name == "Shooter");
            vm.SelectLibraryGenreCommand.Execute(vm.LibraryGenreChips.Single(c => c.Name == "Indie"));
            vm.SelectFilterCommand.Execute(vm.Filters.Single(f => f.Label == "Steam"));
            Settle();
            Assert.Equal("Filters · 2", vm.FiltersButtonText);
            Assert.Equal("Filters, 2 on", vm.FiltersButtonName);
            Capture(window, $"w360-library-genres-more-{theme}");
            vm.BackCommand.Execute(null);
            Assert.False(vm.IsFilterSheetOpen);
            Settle();
            Capture(window, $"w360-library-filters-on-{theme}");
            vm.OpenFilterSheetCommand.Execute(null);
            vm.ClearLibraryFiltersCommand.Execute(null);
            Assert.Equal("Filters", vm.FiltersButtonText);
            vm.CloseFilterSheetCommand.Execute(null);
            vm.SelectLibraryGenreCommand.Execute(vm.LibraryGenreChips[^1]);
            window.Width = wideWidth;
            Settle();
            Assert.False(filtersButton.IsEffectivelyVisible);
            Assert.True(genreRow.IsEffectivelyVisible);

            // TV: the same row at the top of the Library tab, 56 px chips; A on a chip filters, the hint bar says A FILTER.
            vm.IsTvMode = true;
            window.Width = 1920;
            window.Height = 1080;
            vm.TvTab = TvTab.Library;
            Settle();
            var tvChip = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("library-genre") && b.DataContext is LibraryGenreChipViewModel { Name: "Indie" });
            Assert.True(tvChip.IsEffectivelyVisible);
            Assert.Equal(56, tvChip.Bounds.Height, 1);
            Assert.True(tvChip.Focus(NavigationMethod.Directional));
            Settle();
            Assert.True(vm.IsLibraryGenreFocused);
            Assert.False(vm.ShowPlayHints);
            Capture(window, $"tv-library-genres-{theme}");
            vm.IsTvMode = false;
            window.Width = wideWidth;
            window.Height = 800;
            Settle();

            // Downloads off: no genres, a line pointing at Settings > Privacy instead.
            vm.DownloadCovers = false;
            Settle();
            Assert.False(vm.ShowLibraryGenres);
            Assert.True(vm.ShowLibraryGenresOff);
            Capture(window, $"library-genres-off-{theme}");
            vm.DownloadCovers = true;
            vm.ClearGenresForTest();
            Settle();
            Assert.False(vm.ShowLibraryGenres);

            // Rescan with the library on screen: the tiles stay, the busy line runs along the top.
            vm.PreviewScan(firstScan: false, ScanPreview(), answered: 2);
            Settle();
            Assert.True(vm.ShowWall);
            Assert.False(vm.ShowSkeleton);
            Assert.True(vm.IsBusy);
            Capture(window, $"rescan-{theme}");
            vm.EndPreviewScan();
            Settle();

            // The shelf: focusing a cover makes it the big one, with its title under the ledge, and its art the band's background.
            var shelf = window.GetVisualDescendants().OfType<ShelfPanel>().Single();
            var shelfCover = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("shelf-cover") && b.DataContext == vm.ShelfCovers[1]);
            Assert.True(shelfCover.Focus(NavigationMethod.Tab));
            Settle();
            Assert.Same(vm.ShelfCovers[1], vm.ShelfFocus);
            Assert.Equal(1, shelf.Children.IndexOf(shelf.Current!));
            Assert.Equal(shelf.FocusHeight, shelfCover.Bounds.Height, 1);
            Capture(window, $"shelf-focus-{theme}");

            // Toolbar: search, sort, random and rescan line up at 36 px.
            var toolbarSort = window.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Sort: Name");
            Assert.Equal(36, toolbarSort.Bounds.Height, 1);
            Assert.Equal(36, window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Classes.Contains("search")).Bounds.Height, 1);

            // A 1280 px window leaves room for 7 cover columns beside the sidebar.
            var grid = window.GetVisualDescendants().OfType<CoverGrid>().Single(g => g.Classes.Contains("wall") && g.IsEffectivelyVisible);
            Assert.Equal(7, grid.Layout(grid.Bounds.Width).Columns);

            // Updating the rows (a rescan, a finished session, a hide) keeps the tile that has focus.
            var focusedTile = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("cover") && b.DataContext == wall[5].Item1);
            Assert.True(focusedTile.Focus(NavigationMethod.Tab));
            vm.ShowTiles(wall.Select(w => w.Item1).Reverse(), recent);
            Settle();
            Assert.Same(wall[5].Item1, (window.FocusManager!.GetFocusedElement() as Button)?.DataContext);
            vm.ShowTiles(wall.Select(w => w.Item1), recent);
            Settle();
            focusedTile = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("cover") && b.DataContext == wall[5].Item1);

            // The tile's right-click menu (a popup, so captured from its own surface).
            // Opened from the keyboard (Shift+F10) on the focused tile, placed at the tile.
            Assert.True(focusedTile.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Settle();
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, focusedTile.ContextMenu!.Placement);
            Assert.True(focusedTile.ContextMenu.IsOpen);
            CaptureTopLevel(focusedTile.ContextMenu, $"context-menu-{theme}");
            focusedTile.ContextMenu.Close();

            // Launcher chips: All, then each launcher by count. Steam shows only Steam games, and no Continue row.
            Assert.Equal("All", vm.Filters[0].Label);
            Assert.Equal("Steam", vm.Filters[1].Label);
            vm.SelectedFilter = vm.Filters[1];
            Assert.Equal(2, vm.AllGames.Count);
            Assert.False(vm.ShowShelf);
            Assert.Equal("Steam · 2", vm.WallHeading);
            Settle();
            Capture(window, $"chip-steam-{theme}");
            vm.SelectedFilter = vm.Filters[0];
            Assert.Equal(8, vm.AllGames.Count);

            // Recent: played games, newest first.
            vm.ShowSectionCommand.Execute(LibrarySection.Recent);
            Assert.Equal(["Dota 2", "Hades", "Celeste", "Outer Wilds"], vm.AllGames.Select(t => t.Title));
            Settle();
            Capture(window, $"recent-{theme}");

            // Sort menu: four orders, the chosen one checked. Last played leaves never-played games in name order.
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            Settle();
            var sortButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Sort: Name");
            var sortMenu = Assert.IsType<MenuFlyout>(sortButton.Flyout);
            sortMenu.ShowAt(sortButton);
            Settle();
            Capture(window, $"sort-menu-{theme}");
            sortMenu.Hide();
            vm.SetSortCommand.Execute(LibrarySort.LastPlayed);
            Assert.Equal("Sort: Last played", vm.SortLabel);
            Assert.Equal(["Dota 2", "Hades", "Celeste", "Outer Wilds"], vm.AllGames.Take(4).Select(t => t.Title));
            vm.NextSortCommand.Execute(null);
            Assert.Equal(LibrarySort.MostPlayed, vm.Sort);
            vm.SetSortCommand.Execute(LibrarySort.Name);

            // Random game: opens a game's page, and never the same one twice in a row.
            Assert.True(vm.CanPickRandom);
            LibraryViewModel.PickIndex = _ => 0;
            vm.PickRandomCommand.Execute(null);
            var firstPick = vm.Selected;
            Assert.NotNull(firstPick);
            vm.PickRandomCommand.Execute(null);
            Assert.NotSame(firstPick, vm.Selected);
            vm.BackCommand.Execute(null);
            LibraryViewModel.PickIndex = Random.Shared.Next;

            // Keep running in the notification area: the icon appears with the setting, lists recent games,
            // and the close button hides the window instead of closing it; Quit still closes.
            var shown = 0;
            vm.KeepInTray = false;
            using (var tray = new TrayMenu(vm, () => shown++, () => { }))
            {
                Assert.False(tray.IsVisible);
                vm.KeepInTray = true;
                Assert.True(tray.IsVisible);
                Assert.Equal(["Play Dota 2", "Play Hades", "Play Celeste", "Play Outer Wilds", "-", "Open Omnishelf", "Quit Omnishelf"], tray.Labels);
                window.Close();
                Assert.True(vm.KeepInTray);
                Assert.False(window.IsVisible);
                window.ShowFromTray();
                Assert.True(window.IsVisible);
                vm.KeepInTray = false;
                Assert.False(tray.IsVisible);
            }

            Assert.Equal("Day__One", TrayMenu.Escape("Day_One"));
            Assert.Equal("Celeste", TrayMenu.Shorten("Celeste"));
            var shortened = TrayMenu.Shorten("Warhammer 40,000: Dawn of War – Definitive Edition");
            Assert.Equal(TrayMenu.MaxTitle, shortened.Length);
            Assert.EndsWith("…", shortened, StringComparison.Ordinal);
            Assert.False(char.IsHighSurrogate(TrayMenu.Shorten(new string('a', 38) + "\U0001F3AE\U0001F3AE")[^2]));
            Assert.Equal(new string('a', 38) + "…", TrayMenu.Shorten(new string('a', 38) + "\U0001F3AE\U0001F3AE"));

            // Owned but not installed: its own sidebar section, grey covers, and a second group in search.
            var owned = new[]
            {
                Tile(SourceId.Steam, "400", "Portal", "", SourceProbe.NotInstalled, installed: false),
                Tile(SourceId.Epic, "Close2Sun", "Close to the Sun", "", SourceProbe.NotInstalled, installed: false),
                Tile(SourceId.Gog, "1423049311", "Cyberpunk 2077", "", SourceProbe.NotInstalled, installed: false),
                Tile(SourceId.Steam, "1234", "Celeste Classic", "", SourceProbe.NotInstalled, installed: false),
            };
            owned[0].Cover = Art(320, 480, 0xFFE07A1F);
            owned[2].Cover = Art(320, 480, 0xFFF0E020);
            owned[3].Cover = Art(920, 430, 0xFF7A3FB0);
            Assert.NotNull(owned[0].GreyCover);

            // One byte a pixel: a quarter of a colour copy, drawn at 85% over the colour cover.
            Assert.Equal(owned[0].Cover!.PixelSize, owned[0].GreyCover!.PixelSize);
            Assert.Equal(Avalonia.Platform.PixelFormats.Gray8, ((WriteableBitmap)owned[0].GreyCover!).Format);

            // A cover with transparent parts keeps its alpha, so the tile still shows through.
            var seeThrough = (WriteableBitmap)GameTileViewModel.Greyscale(Art(8, 12, 0x80E07A1F))!;
            Assert.Equal(PixelFormat.Bgra8888, seeThrough.Format);
            var px = new byte[8 * 12 * 4];
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                seeThrough.CopyPixels(new PixelRect(0, 0, 8, 12), pin.AddrOfPinnedObject(), px.Length, 8 * 4);
            }
            finally
            {
                pin.Free();
            }

            Assert.InRange(px[3], (byte)0x7F, (byte)0x81);
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            vm.ShowTiles(wall.Select(w => w.Item1).Concat(owned), recent);
            Assert.Equal(8, vm.LibraryCount);
            Assert.Equal(4, vm.NotInstalledCount);
            Assert.True(vm.HasNotInstalled);
            Assert.Equal(8, vm.AllGames.Count);
            vm.ShowSectionCommand.Execute(LibrarySection.NotInstalled);
            Assert.Equal(4, vm.AllGames.Count);
            Assert.All(vm.AllGames, t => Assert.False(t.IsInstalled));
            Assert.Equal(["All", "Steam", "Epic Games", "GOG"], vm.Filters.Select(f => f.Label));
            Assert.Equal("Not installed · 4", vm.WallHeading);
            Settle();
            Capture(window, $"not-installed-{theme}");

            // One store's chip on, and that store isn't imported: one text2 line with its sign-in.
            Assert.False(vm.ShowNotInstalledSignIn);
            vm.SelectedFilter = vm.Filters.Single(f => f.Label == "GOG");
            Assert.True(vm.ShowNotInstalledSignIn);
            Assert.Equal("Only GOG games this PC has seen are listed. Sign in to GOG to add every game you own, with playtime.", vm.NotInstalledSignInText);
            Assert.Equal("Sign in to GOG…", vm.NotInstalledSignInLink);
            vm.SelectedFilter = vm.Filters.Single(f => f.Label == "Steam");
            Assert.False(vm.ShowNotInstalledSignIn); // Steam has no sign-in.
            vm.SelectedFilter = vm.Filters.Single(f => f.Label == "GOG");
            Settle();
            Capture(window, $"not-installed-gog-signin-{theme}");
            vm.SelectedFilter = vm.Filters[0];

            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            vm.SearchText = "celes";
            Assert.Equal(["Celeste"], vm.AllGames.Select(t => t.Title));
            Assert.Equal(["Celeste Classic"], vm.MoreGames.Select(t => t.Title));
            Assert.Equal("Not installed · 1", vm.MoreHeading);
            // The heading counts both groups; each group has its own count.
            Assert.Equal("Results for “celes” · 2", vm.WallHeading);
            Assert.True(vm.ShowInstalledHeading);
            Assert.Equal("Installed · 1", vm.InstalledHeading);
            // The chips count both groups too.
            Assert.Equal([("All", 2), ("Steam", 2)], vm.Filters.Select(f => (f.Label, f.Count ?? -1)));
            Settle();
            Capture(window, $"search-both-{theme}");

            // With a launcher chip on, both groups and the heading still agree.
            vm.SelectedFilter = vm.Filters.Single(f => f.Label == "Steam");
            Assert.Equal("Results for “celes” · 2", vm.WallHeading);
            Assert.Equal("Installed · 1", vm.InstalledHeading);
            Assert.Equal("Not installed · 1", vm.MoreHeading);
            vm.SelectedFilter = vm.Filters[0];

            // Only not-installed matches: no empty Installed group.
            vm.SearchText = "portal";
            Assert.Empty(vm.AllGames);
            Assert.Equal("Results for “portal” · 1", vm.WallHeading);
            Assert.False(vm.ShowInstalledHeading);
            Assert.Equal("Not installed · 1", vm.MoreHeading);
            Assert.False(vm.NoMatches);

            // Only installed matches.
            vm.SearchText = "dota";
            Assert.Equal("Results for “dota” · 1", vm.WallHeading);
            Assert.Equal("Installed · 1", vm.InstalledHeading);
            Assert.False(vm.HasMoreGames);

            // No matches at all.
            vm.SearchText = "zzz";
            Assert.Equal("Results for “zzz” · 0", vm.WallHeading);
            Assert.False(vm.ShowInstalledHeading);
            Assert.True(vm.NoMatches);
            Assert.Equal("No games match “zzz”.", vm.NoMatchesText);
            Assert.False(vm.HasActiveFilters);
            Settle();
            Assert.True(window.FindControl<Button>("ClearSearchButton")!.IsEffectivelyVisible);
            Capture(window, $"search-none-recovery-{theme}");
            vm.SearchText = "";
            vm.SelectedFilter = vm.Filters.Single(f => f.Label == "Steam");
            vm.SearchText = "zzzz";
            Assert.True(vm.HasActiveFilters);
            Assert.Equal("No games match “zzzz” with these filters.", vm.NoMatchesText);
            Settle();
            Capture(window, $"search-none-filters-{theme}");
            vm.ClearLibraryFiltersCommand.Execute(null);
            Assert.False(vm.HasActiveFilters);
            vm.ClearSearchCommand.Execute(null);
            Assert.Equal("", vm.SearchText);
            Assert.False(vm.ShowInstalledHeading);

            vm.ShowSectionCommand.Execute(LibrarySection.NotInstalled);
            vm.OpenGameCommand.Execute(owned[2]);
            Settle();
            Assert.Equal("Install in GOG", owned[2].PlayLabel);
            Assert.Equal("Owned · not installed", owned[2].PlayText);
            Assert.True(vm.IsNotInstalledSection);
            Capture(window, $"game-page-not-installed-{theme}");
            Assert.True(vm.Page!.ShowPlaytimeSignIn);
            Assert.Equal("No playtime yet. Sign in to GOG to bring yours in.", vm.Page.PlaytimeSignInText);
            vm.BackCommand.Execute(null);

            // Ubisoft, owned only because a cloud-save folder is on this PC: the page says so (shared PCs).
            var ubiGame = new DetectedGame(SourceId.Ubisoft, "4553", "Anno 1800", null,
                new Dictionary<string, string> { [UbisoftSource.FoundByKey] = UbisoftSource.FoundByCloudSaves }) { IsInstalled = false };
            var ubiSource = AllSources.Create().First(x => x.Id == SourceId.Ubisoft);
            var ubi = new GameTileViewModel(ubiGame, new SourceResult(ubiSource, SourceStatus.Ok, SourceProbe.NotInstalled, [ubiGame], null, TimeSpan.Zero, []));
            Assert.True(ubi.IsFromCloudSaves);
            Assert.False(owned[2].IsFromCloudSaves);
            vm.OpenGameCommand.Execute(ubi);
            Settle();
            Assert.NotNull(vm.Page);
            Assert.True(vm.Page!.HasNotInstalledNote);
            Assert.StartsWith("It may belong to another account on this PC", vm.Page.NotInstalledNote, StringComparison.Ordinal);
            Assert.Equal("Found from cloud saves", ubi.PlayText);
            Capture(window, $"game-page-cloud-saves-{theme}");
            vm.BackCommand.Execute(null);
            Assert.True(vm.IsNotInstalledSection);
            Assert.Null(vm.Selected);
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            vm.BackCommand.Execute(null);

            window.Width = 600;
            vm.ShowSectionCommand.Execute(LibrarySection.NotInstalled);
            Settle();
            Capture(window, $"narrow-not-installed-{theme}");
            window.Width = 1280;

            // A big Steam library from the package cache (a real PC: 524 owned, 28 installed): the
            // wall stays installed-only and Not installed holds the rest, with one count each.
            var bigOwned = Enumerable.Range(0, 550).Select(i =>
            {
                var t = Tile(SourceId.Steam, (100_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"Owned game {i:000}", "", SourceProbe.NotInstalled, installed: false);
                if (i % 3 != 0)
                {
                    t.Cover = Art(320, 480, 0xFF203040u + (uint)(i * 0x0A0703 % 0x00C0C0C0));
                }

                return t;
            }).ToList();
            var bigTimer = System.Diagnostics.Stopwatch.StartNew();
            vm.ShowTiles(wall.Select(w => w.Item1).Concat(bigOwned), recent);
            vm.ShowSectionCommand.Execute(LibrarySection.NotInstalled);

            // The section switch returns after the first screen of tiles; the rest follow between frames
            // (it used to build all 550 tiles before the window could draw again). The heading has the full count at once.
            Assert.Equal(LibraryViewModel.WallBatch, vm.AllGames.Count);
            Assert.True(vm.IsWallFilling);
            Assert.True(vm.IsBusy);
            Assert.Equal("Not installed · 550", vm.WallHeading);
            Settle();
            bigTimer.Stop();
            Assert.False(vm.IsWallFilling);
            Assert.Equal(8, vm.LibraryCount);
            Assert.Equal(550, vm.NotInstalledCount);
            Assert.Equal(550, vm.AllGames.Count);
            Assert.Equal(["All", "Steam"], vm.Filters.Select(f => f.Label));
            Assert.Equal("Not installed · 550", vm.WallHeading);
            Assert.True(bigTimer.Elapsed < TimeSpan.FromSeconds(10), $"550 not-installed games took {bigTimer.Elapsed}");
            Capture(window, $"big-not-installed-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"w360-big-not-installed-{theme}");
            window.Width = 1280;
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            Assert.Equal(8, vm.AllGames.Count);

            // Typing a search that matches hundreds of games that aren't installed: a key only changes the headings
            // (it used to build every matching tile at once, which froze the box), and quick typing never builds
            // the first letters' tiles. After a short rest the tiles come a few at a time.
            var beforeTyping = vm.AllGames.ToList();
            foreach (var typed in new[] { "o", "ow", "owned" })
            {
                vm.SearchText = typed;
                Assert.Equal(beforeTyping, vm.AllGames);
                Assert.Empty(vm.MoreGames);
                Assert.Equal("Not installed · 550", vm.MoreHeading);
                Assert.False(vm.NoMatches);
                Assert.False(vm.IsBusy); // the busy line never runs while typing
            }

            Assert.Equal("Results for “owned” · 550", vm.WallHeading);
            Assert.True(vm.IsWallFilling);
            var mostAtOnce = 0;
            var inBatch = false;
            var onlyAdded = true;
            vm.MoreGames.CollectionChanged += CountTiles;
            WaitForWall(vm);
            vm.MoreGames.CollectionChanged -= CountTiles;
            Assert.Empty(vm.AllGames);
            Assert.Equal(550, vm.MoreGames.Count);
            Assert.Equal(bigOwned.Select(t => t.SortKey).Order(StringComparer.CurrentCultureIgnoreCase), vm.MoreGames.Select(t => t.SortKey));
            Assert.InRange(mostAtOnce, 1, LibraryViewModel.TypingBatch);
            Assert.True(onlyAdded, "A batch moved or removed a tile that was already shown.");
            Assert.False(vm.IsBusy);

            // No matches: the old tiles go at once, not after the rest.
            vm.SearchText = "ownedzzz";
            Assert.True(vm.NoMatches);
            Assert.Empty(vm.MoreGames);
            Assert.False(vm.IsWallFilling);
            vm.SearchText = "owned";
            WaitForWall(vm);

            // The next letters keep the tiles that still match; a cleared search in the pause shows the library again.
            var kept = vm.MoreGames.Single(t => t.Title == "Owned game 123");
            vm.SearchText = "owned game 12";
            WaitForWall(vm);
            Assert.Equal(10, vm.MoreGames.Count);
            Assert.Contains(kept, vm.MoreGames);
            vm.SearchText = "owned";
            vm.SearchText = "";
            WaitForWall(vm);

            // Tab right after typing brings the first results at once, so focus lands on one of them, not on an old tile.
            window.FindControl<TextBox>("SearchBox")!.Focus();
            vm.SearchText = "owned";
            Assert.Empty(vm.MoreGames);
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Empty(vm.AllGames);
            Assert.NotEmpty(vm.MoreGames);
            WaitForWall(vm);
            Assert.Equal(550, vm.MoreGames.Count);
            vm.SearchText = "";
            WaitForWall(vm);
            Assert.Empty(vm.MoreGames);
            Assert.Equal(beforeTyping, vm.AllGames);

            void CountTiles(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
            {
                onlyAdded &= e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewStartingIndex == vm.MoreGames.Count - 1;
                if (!inBatch)
                {
                    // The batch ends when the dispatcher takes its next job.
                    var start = vm.MoreGames.Count - 1;
                    inBatch = true;
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () =>
                        {
                            mostAtOnce = Math.Max(mostAtOnce, vm.MoreGames.Count - start);
                            inBatch = false;
                        },
                        Avalonia.Threading.DispatcherPriority.Send);
                }
            }

            vm.ShowTiles(wall.Select(w => w.Item1).Concat(owned), recent);
            Settle();

            // An update is downloaded: one quiet line in the sidebar and on the Sources page.
            vm.UpdateReadyVersion = "0.1.1700";
            Assert.Equal("Update 0.1.1700 ready. Installs when you quit Omnishelf.", vm.UpdateNotice);
            Assert.StartsWith("Version ", LibraryViewModel.AppVersionText, StringComparison.Ordinal);

            // Settings, from the sidebar: the group list on the left, the open group on the right.
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            Assert.Equal("8 games from 7 launchers", vm.SourcesSummary);
            vm.BackupNote = "Settings imported, with choices for 12 games. 3 games in the file aren't on this PC yet, so their choices weren't used.";
            Assert.False(vm.IsNarrowLayout);
            // Opt-in settings stay off on a fresh library, wherever their controls move.
            Assert.False(vm.ShareUsageStats || vm.BetaUpdates || vm.StartAtSignIn || vm.UseStagingArtServer || vm.KeepInTray || vm.StartInTvAtSignIn);
            Assert.True(vm.ShowOwnedGames); // on by default, by design
            Assert.True(vm.ShowSettingsList);
            Assert.True(vm.ShowSettingsPane);
            ScrollViewer SettingsPane() => window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "SettingsPane");
            void ShowGroup(SettingsGroup g)
            {
                vm.OpenSettingsGroupCommand.Execute(g);
                SettingsPane().Offset = default;
                Settle();
            }

            var rows = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("settings-row")).ToList();
            Assert.Equal(5, rows.Count);
            Assert.All(rows, r => Assert.False(string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(r))));
            foreach (var (g, shot) in new[] { (SettingsGroup.Library, "library"), (SettingsGroup.Launchers, "launchers"), (SettingsGroup.Display, "display"), (SettingsGroup.Privacy, "privacy"), (SettingsGroup.About, "about") })
            {
                ShowGroup(g);
                Assert.Single(rows, r => r.Classes.Contains("selected"));
                Capture(window, $"settings-{shot}-{theme}");
            }

            // A launcher whose games that aren't installed couldn't be read: a plain note on its row.
            var steamRow = vm.Sources.IndexOf(vm.Sources.First(s => s.Id == "steam"));
            var steamBefore = vm.Sources[steamRow];
            vm.Sources[steamRow] = new SourceStatusViewModel(new SourceResult(AllSources.Create().First(s => s.Id == SourceId.Steam), SourceStatus.Ok, SourceProbe.NotInstalled,
                [.. Enumerable.Range(1, 545).Select(i => new DetectedGame(SourceId.Steam, $"{i}", $"Game {i}", null) { IsInstalled = false })], null, TimeSpan.Zero, [])
            {
                OwnedLoss = Omnishelf.Core.Accounts.OwnedLoss.Failed,
                OwnedListFrom = new DateTimeOffset(new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Local)),
            });
            var epicRow = vm.Sources.IndexOf(vm.Sources.First(s => s.Id == "epic"));
            var epicBefore = vm.Sources[epicRow];
            vm.Sources[epicRow] = new SourceStatusViewModel(new SourceResult(AllSources.Create().First(s => s.Id == SourceId.Epic), SourceStatus.Ok,
                new SourceProbe(true) { IsPreview = true }, [], null, TimeSpan.Zero, []));
            ShowGroup(SettingsGroup.Launchers);
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == Omnishelf.App.Resources.Strings.PreviewLauncherExplain);
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == vm.Sources[steamRow].OwnedNotice);
            Capture(window, $"settings-launchers-lost-list-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"w360-settings-launchers-lost-list-{theme}");
            window.Width = 1280;
            vm.Sources[steamRow] = steamBefore;
            vm.Sources[epicRow] = epicBefore;
            Settle();

            // Up and Down move through the list; on desktop the group opens with the focus.
            ShowGroup(SettingsGroup.Library);
            rows[0].Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Settle();
            Assert.True(rows[1].IsFocused);
            Assert.True(vm.IsLaunchersGroup);
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Settle();
            Assert.True(vm.IsLibraryGroup);

            // Explanations sit one indent under their checkbox, the same in every group.
            var indents = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("under-check") && t.IsEffectivelyVisible)
                .Select(t => Math.Round(t.TranslatePoint(default, t.FindAncestorOfType<StackPanel>()!)!.Value.X)).Distinct().ToList();
            Assert.Equal([32.0], indents);

            // The theme: Match Windows by default; Light or Dark override Windows, TV mode is dark either way.
            ShowGroup(SettingsGroup.Display);
            Assert.True(vm.IsSystemTheme);
            vm.SetThemeCommand.Execute(theme == ThemeVariant.Light ? ThemeChoice.Dark : ThemeChoice.Light);
            Settle();
            Assert.NotEqual(theme, window.ActualThemeVariant);
            vm.SetThemeCommand.Execute(ThemeChoice.System);
            Settle();
            Assert.Equal(theme, window.ActualThemeVariant);

            // Below 720 px: Settings opens on the list; a row opens its group with a back button; More stays selected.
            window.Width = 360;
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            Settle();
            Assert.True(vm.IsNarrowLayout);
            Assert.True(vm.ShowSettingsList);
            Assert.False(vm.ShowSettingsPane);
            Assert.True(vm.IsMoreSection);
            Capture(window, $"settings-narrow-list-{theme}");
            rows[1].Command!.Execute(rows[1].CommandParameter);
            Settle();
            Assert.False(vm.ShowSettingsList);
            Assert.True(vm.ShowSettingsBack);
            Assert.True(vm.IsLaunchersGroup);
            Assert.True(vm.IsMoreSection);
            Capture(window, $"settings-narrow-launchers-{theme}");
            ShowGroup(SettingsGroup.Display);
            Capture(window, $"settings-narrow-display-{theme}");

            // An export over the settings file's size: the note wraps under the buttons with the warning mark.
            var importNote = vm.BackupNote;
            ShowGroup(SettingsGroup.Library);
            vm.BackupNote = Omnishelf.App.Resources.Strings.Format(Omnishelf.App.Resources.Strings.SettingsExportTooBig, 2);
            vm.BackupNoteIsWarning = true;
            Settle();
            var backupNote = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BackupNoteText");
            backupNote.BringIntoView();
            Settle();
            Assert.True(backupNote.IsEffectivelyVisible);
            Assert.True(backupNote.Bounds.Height > backupNote.FontSize * 2, "the note wraps instead of running off the edge");
            Capture(window, $"w360-settings-export-too-big-{theme}");
            vm.BackupNote = importNote;
            Assert.False(vm.BackupNoteIsWarning);
            ShowGroup(SettingsGroup.Display);
            // The pinned header gets a 1 px rule once the group scrolls under it, and loses it back at the top.
            var head = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SettingsHead");
            Assert.Equal(0, head.BorderThickness.Bottom);
            SettingsPane().Offset = new Vector(0, 40);
            Settle();
            Assert.Equal(1, head.BorderThickness.Bottom);
            Capture(window, $"settings-narrow-scrolled-{theme}");
            SettingsPane().Offset = default;
            Settle();
            Assert.Equal(0, head.BorderThickness.Bottom);
            vm.BackToSettingsListCommand.Execute(null);
            Settle();
            Assert.True(vm.ShowSettingsList);
            window.Width = 1280;
            Settle();
            Assert.True(vm.ShowSettingsList && vm.ShowSettingsPane);

            ShowGroup(SettingsGroup.Launchers);
            Capture(window, $"sources-{theme}");
            ShowGroup(SettingsGroup.Privacy);
            vm.ShareUsageStats = true;
            vm.CountFailure("scan:timeout", SourceId.Ea);
            vm.CountFailure("scan:timeout", SourceId.Ea);
            // Each option shows Sends / To / Why beside it; the full wording is under Technical details.
            Assert.Equal(4, window.GetVisualDescendants().OfType<Grid>().Count(g => g.Classes.Contains("data-facts") && g.IsEffectivelyVisible));
            var statsExpander = window.GetVisualDescendants().OfType<Expander>().Single(x => x.IsEffectivelyVisible && x.Header is string h && h == "Show exactly what's sent");
            statsExpander.IsExpanded = true;
            Assert.Contains("\"scan:ea:timeout\": 2", vm.StatsPreview, StringComparison.Ordinal);
            Assert.Contains("\"steam\": \"1-9\"", vm.StatsPreview, StringComparison.Ordinal);
            Assert.DoesNotContain("Celeste", vm.StatsPreview, StringComparison.Ordinal);
            Settle();
            SettingsPane().Offset = new Vector(0, SettingsPane().Extent.Height);
            Settle();
            Capture(window, $"settings-privacy-bottom-{theme}");

            // Troubleshooting: the report button, and the note it leaves.
            ShowGroup(SettingsGroup.Launchers);
            var reportButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CreateReportButton");
            Assert.True(reportButton.IsEffectivelyEnabled);
            vm.ReportNote = Omnishelf.App.Resources.Strings.ReportSaved;
            vm.ReportFolder = @"C:\Users\Player\Documents";
            Settle();
            SettingsPane().Offset = new Vector(0, SettingsPane().Extent.Height);
            Settle();
            Capture(window, $"settings-troubleshooting-{theme}");
            vm.IsWritingReport = true;
            Assert.False(vm.CreateReportCommand.CanExecute(null));
            Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ShowReportFolderButton").IsEffectivelyVisible);
            vm.IsWritingReport = false;
            vm.ReportNote = null;
            vm.ReportFolder = null;

            // Updates: a copy not installed with Setup shows only why they're off; an installed one, each state.
            ShowGroup(SettingsGroup.About);
            Assert.False(vm.UpdatesAvailable);
            Assert.Equal("Updates are off in this copy because it wasn't installed with Setup.", vm.UpdateStatusText);
            var updater = new AppUpdater();
            vm.UseUpdater(updater, a => a());
            var checkButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("check-updates"));
            Assert.False(checkButton.IsEffectivelyVisible);
            (UpdateState State, string? Found, DateTimeOffset? At, string Text, string Shot)[] updateStates =
            [
                (UpdateState.Checking, null, null, "Checking for updates…", "checking"),
                (UpdateState.UpToDate, null, DateTimeOffset.Now, "You're up to date. Checked just now.", "up-to-date"),
                (UpdateState.Ready, "0.1.2200", DateTimeOffset.Now, "Version 0.1.2200 is ready. Installs when you quit Omnishelf.", "ready"),
                (UpdateState.Failed, null, DateTimeOffset.Now, "Couldn't check for updates. Tried just now.", "failed"),
            ];
            var updateCard = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("update-row"));
            var cardWidths = new HashSet<double>();
            foreach (var u in updateStates)
            {
                updater.ShowForTest(u.State, u.Found, u.At);
                Assert.True(vm.UpdatesAvailable);
                Assert.Equal(u.Text, vm.UpdateStatusText);
                Settle();
                Assert.True(checkButton.IsEffectivelyVisible);
                Assert.Equal(u.State is UpdateState.UpToDate or UpdateState.Failed, checkButton.IsEffectivelyEnabled);
                Capture(window, $"settings-update-{u.Shot}-{theme}");
                cardWidths.Add(Math.Round(updateCard.Bounds.Width));
            }

            Assert.Single(cardWidths); // the card doesn't change width with its status

            Assert.Equal("Try again", vm.CheckButtonText);
            var links = window.GetVisualDescendants().OfType<HyperlinkButton>().Where(l => l.Classes.Contains("about-link") && l.Name != "PrivacyPolicyLink").ToList();
            Assert.Equal([Omnishelf.Core.PublicRepo.Url, Omnishelf.Core.PublicRepo.NoticesUrl],
                links.Select(l => l.NavigateUri?.AbsoluteUri));
            Assert.Equal(Omnishelf.Core.PublicRepo.Display, links[0].Content);
            var privacyLink = window.GetVisualDescendants().OfType<HyperlinkButton>().Single(l => l.Name == "PrivacyPolicyLink");
            Assert.Equal(Omnishelf.Core.PublicRepo.PrivacyUrl, privacyLink.NavigateUri?.AbsoluteUri);
            ShowGroup(SettingsGroup.Privacy);
            Assert.False(vm.UseStagingArtServer);
            Assert.Contains(window.GetVisualDescendants().OfType<CheckBox>(), c => Equals(c.Content, "Use the test art server") && c.IsEffectivelyVisible);
            vm.UseStagingArtServer = true;
            Settle();
            Capture(window, $"settings-privacy-staging-{theme}");
            ShowGroup(SettingsGroup.About);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Art: test server" && t.IsEffectivelyVisible);
            vm.UseStagingArtServer = false;

            // A preview build: the test server is fixed on, its switch greyed with the reason.
            Omnishelf.App.Services.BuildChannel.ForcesTestArtServer = true;
            try
            {
                vm.UseStagingArtServer = true;
                vm.UseStagingArtServer = false;
                Assert.True(vm.UseStagingArtServer);
                Assert.False(vm.CanChooseArtServer);
            }
            finally
            {
                Omnishelf.App.Services.BuildChannel.ForcesTestArtServer = false;
                vm.UseStagingArtServer = false;
            }

            vm.ShareUsageStats = false;
            Assert.DoesNotContain("scan:ea", vm.StatsPreview, StringComparison.Ordinal);

            // Start at sign-in: written to the Run key only, and the first close says where Omnishelf went, once.
            ShowGroup(SettingsGroup.Display);
            Assert.True(vm.CanStartAtSignIn);
            Assert.False(vm.StartAtSignIn);
            vm.StartAtSignIn = true;
            Assert.EndsWith("Omnishelf.exe\" --at-sign-in", runKey.Value, StringComparison.Ordinal);
            Assert.StartsWith("Its window opens", vm.StartAtSignInCaption, StringComparison.Ordinal);
            vm.KeepInTray = true;
            Assert.StartsWith("It starts quietly", vm.StartAtSignInCaption, StringComparison.Ordinal);
            _ = vm.TakeFirstCloseNotice();
            Assert.False(vm.TakeFirstCloseNotice());
            vm.KeepInTray = false;
            vm.StartAtSignIn = false;
            Assert.Null(runKey.Value);

            // Start in TV mode: indented under start at sign-in and usable only when that's on.
            // It changes nothing in the Run key: the same value and flag, and this setting decides at start.
            // Always shown (so people find it), greyed out until start at sign-in is on.
            Settle();
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), c => c.Content is string s && s.Contains("preview", StringComparison.OrdinalIgnoreCase));
            var startInTv = window.GetVisualDescendants().OfType<CheckBox>().Single(c => "Start in TV mode, like a console".Equals(c.Content));
            Assert.True(startInTv.IsEffectivelyVisible);
            Assert.False(vm.CanStartInTv);
            bool ReasonShown() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Omnishelf.App.Resources.Strings.StartInTvNeedsBoth && t.IsEffectivelyVisible);
            Assert.True(ReasonShown());
            Assert.False(startInTv.IsEffectivelyEnabled);
            startInTv.BringIntoView();
            Settle();
            Capture(window, $"settings-start-in-tv-off-{theme}");
            vm.StartAtSignIn = true;
            Settle();
            Assert.True(startInTv.IsEffectivelyEnabled);
            Assert.False(ReasonShown());
            var runValue = runKey.Value;
            vm.StartInTvAtSignIn = true;
            Assert.Equal(runValue, runKey.Value);
            Assert.True(vm.StartsAsConsole(startedAtSignIn: true));
            Assert.False(vm.StartsAsConsole(startedAtSignIn: false));
            startInTv.BringIntoView();
            Settle();
            Capture(window, $"settings-start-in-tv-{theme}");
            vm.StartInTvAtSignIn = false;
            Assert.False(vm.StartsAsConsole(startedAtSignIn: true));
            vm.StartAtSignIn = false;

            // Accessibility display mode: off by default; on, it picks 125 %, high contrast, bold focus and less motion,
            // and the parts can be changed only while it's on.
            Assert.False(vm.AccessibleMode);
            Assert.Equal(1.0, vm.EffectiveUiScale);
            Assert.False(vm.UseHighContrast);
            vm.AccessibleMode = true;
            Settle();
            Assert.Equal(1.25, vm.EffectiveUiScale);
            Assert.True(vm.UseHighContrast && vm.UseStrongFocus && vm.UseReducedMotion);
            Assert.Contains("high-contrast", window.Classes);
            Assert.Contains("strong-focus", window.Classes);
            Assert.Contains("reduce-motion", window.Classes);
            Assert.Equal(theme == ThemeVariant.Light ? ContrastThemes.Light : ContrastThemes.Dark, window.ActualThemeVariant);
            // 1280 px at 125 % is 1024 px of content: still the desktop layout.
            Assert.DoesNotContain("narrow", window.Classes);
            var a11yCheck = window.GetVisualDescendants().OfType<CheckBox>().Single(c => Omnishelf.App.Resources.Strings.AccessibleModeCheck.Equals(c.Content));
            a11yCheck.BringIntoView();
            Settle();
            window.GetVisualDescendants().OfType<CheckBox>().Single(c => Omnishelf.App.Resources.Strings.HighContrastCheck.Equals(c.Content)).Focus(NavigationMethod.Tab);
            Settle();
            Capture(window, $"a11y-settings-{theme}");
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            Settle();
            Capture(window, $"a11y-library-{theme}");
            vm.SetUiScaleCommand.Execute(175);
            Settle();
            // 1280 px at 175 % is 731 px of content: still desktop, but close to the narrow layout.
            Capture(window, $"a11y-library-175-{theme}");
            window.Width = 900;
            Settle();
            Assert.Contains("narrow", window.Classes);
            Assert.True(vm.IsNarrowLayout);
            window.Width = 1280;
            vm.SetUiScaleCommand.Execute(125);
            vm.HighContrast = false;
            Settle();
            Assert.DoesNotContain("high-contrast", window.Classes);
            Assert.Equal(theme, window.ActualThemeVariant);
            vm.HighContrast = true;
            vm.AccessibleMode = false;
            Settle();
            Assert.Equal(1.0, vm.EffectiveUiScale);
            Assert.DoesNotContain("high-contrast", window.Classes);
            Assert.DoesNotContain("strong-focus", window.Classes);
            Assert.Equal(theme, window.ActualThemeVariant);
            // A Windows contrast theme turns high contrast on with the mode off.
            vm.WindowsHighContrast = true;
            Settle();
            Assert.Contains("high-contrast", window.Classes);
            vm.WindowsHighContrast = false;
            Settle();
            ShowGroup(SettingsGroup.Display);

            // A launcher turned off: no red dot, "Turned off", and its games no longer counted.
            var battle = vm.Sources.Single(r => r.Id == SourceId.BattleNet.Value);
            battle.IsEnabled = false;
            Assert.Equal("Turned off", battle.Summary);
            Assert.Equal("7 games from 6 launchers · 1 turned off", vm.SourcesSummary);
            Settle();
            Capture(window, $"sources-off-{theme}");
            battle.IsEnabled = true;

            // Explore, from the sidebar: suggestions with their reasons, then games already owned. Without the
            // proxy it says so; a result is then shown as the recommender would give it.
            vm.ShowSectionCommand.Execute(LibrarySection.Explore);
            // The view is remembered in the library file; start from For you whatever an earlier run left.
            vm.SetExploreViewCommand.Execute(ExploreView.ForYou);
            Settle();
            Assert.True(vm.ShowExplorePage);
            Assert.Equal("Explore needs Omnishelf's art server, which is turned off on this PC.", vm.ExploreEmpty);
            ShowExploreResult(vm);
            Settle();
            Assert.Null(vm.ExploreEmpty);
            // Every pick comes from Hades: that's said once, and each card shows its own reasons instead.
            Assert.Equal("Mostly picked from Hades, which you've played for 120\u00A0h.", vm.SeedNote);
            Assert.All(vm.Suggestions, s => Assert.DoesNotContain("Like Hades", s.FirstReason, StringComparison.Ordinal));
            Assert.Equal("From Supergiant Games, who made Hades", vm.Suggestions.Single(s => s.Title == "Pyre").FirstReason);
            Capture(window, $"explore-{theme}");
            var pick = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("explore-pick"));
            pick.BringIntoView();
            Settle();
            Capture(window, $"explore-shelf-{theme}");

            // Genre chips (For you): All first and chosen, then genres with cards; one filters cards and shelf.
            Assert.Equal("All", vm.GenreChips[0].Label);
            Assert.True(vm.GenreChips[0].IsSelected);
            Assert.Equal("Role-playing (RPG)", vm.GenreChips[1].Name);
            vm.SelectGenreCommand.Execute(vm.GenreChips.First(c => c.Name == "Platform"));
            Settle();
            Assert.Equal(["Dead Cells"], vm.ExploreCards.Select(c => c.Title));
            Assert.False(vm.ShowSeedNote);
            Assert.False(vm.ShowBacklog);
            window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "ExplorePage").Offset = default;
            Settle();
            Capture(window, $"explore-genre-{theme}");

            // New and Upcoming: the shared lists, owned games left out; each card says when, how it fits and who follows it.
            ShowDiscoverLists(vm);
            vm.SetExploreViewCommand.Execute(ExploreView.Upcoming);
            Settle();
            Assert.True(vm.IsUpcomingView);
            Assert.Null(vm.SelectedGenre);
            Assert.False(vm.ShowBacklog);
            Assert.False(vm.ShowTaste);
            Assert.DoesNotContain(vm.ExploreCards, c => c.Title == "Hades");
            var star = vm.ExploreCards.Single(c => c.Title == "Starfall Tactics");
            Assert.Equal("Coming 14 Feb 2028", star.Caption);
            // Matched against what you play (worked out on this PC): a worded level with its meter, and what it matched on.
            Assert.Equal("Action and Role-playing (RPG), like some of what you play", star.FirstReason);
            Assert.Equal("1,240 following on IGDB", star.SecondReason);
            Assert.True(star.HasMatch);
            Assert.Contains("Genre", star.Match!.Criteria);
            Assert.StartsWith(star.Match.Label + ", ", star.Match.AccessibleName, StringComparison.Ordinal);
            Assert.Contains(star.Match.AccessibleName, star.AccessibleName, StringComparison.Ordinal);
            Assert.All(vm.ExploreCards, c => Assert.True(c.HasMatch));
            // Best match first by default; the Order switch shows and can go back to most followed.
            Assert.True(vm.ShowOrder);
            Assert.True(vm.IsBestMatchOrderShown);
            Assert.Contains("best match", vm.CardsLead, StringComparison.Ordinal);
            Assert.Equal("Ember Depths", vm.ExploreCards[0].Title);
            Assert.StartsWith("Like ", vm.ExploreCards[0].FirstReason, StringComparison.Ordinal);
            Assert.Contains("like most of what you play", vm.ExploreCards[0].FirstReason, StringComparison.Ordinal);
            Assert.True(vm.ExploreCards.Zip(vm.ExploreCards.Skip(1)).All(p => p.First.Match!.Value.Value >= p.Second.Match!.Value.Value));
            vm.SetExploreOrderCommand.Execute(false);
            Assert.True(vm.IsMostFollowedOrder);
            Assert.Contains("most followed", vm.CardsLead, StringComparison.Ordinal);
            Assert.Equal(["Starfall Tactics", "Ember Depths", "Quiet Harbour", "Untitled Sequel"], vm.ExploreCards.Select(c => c.Title));
            vm.SetExploreOrderCommand.Execute(true);
            Settle();
            // No taste genre: the genre joins the date line, and the card says it's outside the usual; under 25
            // followers isn't mentioned.
            var harbour = vm.ExploreCards.Single(c => c.Title == "Quiet Harbour");
            Assert.Equal("Coming 2028 · Adventure", harbour.Caption);
            Assert.Equal("Adventure, which you rarely play", harbour.FirstReason);
            Assert.True(harbour.Match!.IsOutside);
            Assert.Null(harbour.SecondReason);
            Assert.Equal("Date not announced · Shooter", vm.ExploreCards.Single(c => c.Title == "Untitled Sequel").Caption);
            Assert.Contains(window.GetVisualDescendants().OfType<HyperlinkButton>(), b => b.Classes.Contains("igdb-link") && b.IsEffectivelyVisible);
            Capture(window, $"explore-upcoming-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"explore-upcoming-360-{theme}");
            window.Width = 1280;
            vm.SetExploreViewCommand.Execute(ExploreView.New);
            Settle();
            Assert.All(vm.ExploreCards, c => Assert.StartsWith("Out 2 Nov 2025", c.Caption, StringComparison.Ordinal));
            Capture(window, $"explore-new-{theme}");
            // A genre with nothing left once owned games are gone: says so, with a way back.
            vm.SelectGenreCommand.Execute(new GenreChipViewModel("Puzzle"));
            Settle();
            Assert.Equal("No new Puzzle games right now.", vm.GenreEmpty);
            Assert.Equal("Puzzle (0)", vm.GenreChips.Single(c => c.IsSelected).Label);
            Capture(window, $"explore-empty-genre-{theme}");
            vm.ShowAllGenreCardsCommand.Execute(null);
            Assert.Null(vm.SelectedGenre);
            Assert.Null(vm.GenreEmpty);

            // On sale: only For you's suggestions with a current deal, best match first, each with its cut, price,
            // shop, struck-through regular price and a link to the deal. A game not on sale stays out.
            vm.SetSales(new Dictionary<long, SaleDeal?>
            {
                [11] = new("GOG", 4.99m, 19.99m, "USD", 75, DateTimeOffset.Now.AddDays(3), new Uri("https://itad.link/pyre/"), Low: true),
                [10] = new("Steam", 12.49m, 24.99m, "USD", 50, null, new Uri("https://itad.link/dead-cells/"), Low: false),
                [12] = null,
            });
            vm.SetExploreViewCommand.Execute(ExploreView.Sale);
            Settle();
            Assert.True(vm.IsSaleView);
            Assert.False(vm.ShowOrder);
            Assert.False(vm.ShowBacklog);
            Assert.Equal("ON SALE NOW", vm.CardsKicker);
            Assert.Equal(["Dead Cells", "Pyre"], vm.ExploreCards.Select(c => c.Title).Order());
            Assert.True(vm.ExploreCards.Zip(vm.ExploreCards.Skip(1)).All(p => p.First.Match!.Value.Value >= p.Second.Match!.Value.Value));
            var pyre = vm.ExploreCards.Single(c => c.Title == "Pyre");
            Assert.Equal("\u221275%", pyre.DealCut);
            Assert.Contains("4.99", pyre.DealPrice, StringComparison.Ordinal);
            Assert.EndsWith(" at GOG", pyre.DealPrice, StringComparison.Ordinal);
            Assert.StartsWith("Lowest price ever · Ends ", pyre.DealNote, StringComparison.Ordinal);
            Assert.StartsWith("Pyre, 75% off, $4.99 at GOG, was $19.99, lowest price ever, ends ", pyre.SaleAccessibleName, StringComparison.Ordinal);
            Assert.EndsWith(", Strong match.", pyre.SaleAccessibleName, StringComparison.Ordinal);
            Assert.False(vm.ExploreCards.Single(c => c.Title == "Dead Cells").HasDealNote);
            Assert.Contains(window.GetVisualDescendants().OfType<HyperlinkButton>(), b => b.Classes.Contains("deal-link") && b.IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<HyperlinkButton>(), b => b.Classes.Contains("igdb-link") && b.IsEffectivelyVisible);
            window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "ExplorePage").Offset = default;
            Settle();
            Capture(window, $"explore-sale-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"explore-sale-360-{theme}");
            window.Width = 1280;
            vm.SelectGenreCommand.Execute(new GenreChipViewModel("Puzzle"));
            Settle();
            Assert.Equal("No Puzzle games on sale right now.", vm.GenreEmpty);
            vm.ShowAllGenreCardsCommand.Execute(null);

            vm.SetExploreViewCommand.Execute(ExploreView.ForYou);
            Settle();
            Assert.Contains(vm.ExploreCards, c => c.Title == "Pyre");
            Assert.All(vm.ExploreCards, c => Assert.False(c.HasDeal));
            // Not interested: the card says so with Undo for a few seconds; Undo brings it back. Settings can
            // bring back everything hidden.
            var first = vm.Suggestions[0];
            vm.DismissSuggestionCommand.Execute(first);
            Settle();
            Assert.True(first.IsDismissed);
            Assert.Contains(first, vm.Suggestions);
            Assert.True(vm.HasDismissed);
            window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "ExplorePage").Offset = default;
            Settle();
            Capture(window, $"explore-undo-{theme}");
            vm.UndoDismissCommand.Execute(first);
            Assert.False(first.IsDismissed);
            Assert.False(vm.HasDismissed);
            vm.DismissSuggestionCommand.Execute(first);
            Assert.Equal("1 game hidden from Explore", vm.DismissedText);
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            Settle();
            Capture(window, $"settings-explore-hidden-{theme}");
            vm.BringBackDismissedCommand.Execute(null);
            Assert.False(vm.HasDismissed);

            // I own this: the card says "Marked as owned" with Undo; Settings can unmark everything.
            vm.ShowSectionCommand.Execute(LibrarySection.Explore);
            ShowExploreResult(vm);
            Settle();
            var mine = vm.Suggestions.First(s => !s.IsDismissed);
            vm.MarkSuggestionOwnedCommand.Execute(mine);
            Settle();
            Assert.True(mine.IsDismissed);
            Assert.True(mine.IsMarkedOwned);
            Assert.StartsWith("Marked as owned", mine.HiddenNote, StringComparison.Ordinal);
            Assert.Equal($"Undo marking {mine.Title} as owned", mine.UndoName);
            Assert.False(vm.HasDismissed);
            Capture(window, $"explore-owned-{theme}");
            vm.UndoDismissCommand.Execute(mine);
            Assert.False(mine.IsMarkedOwned);
            Assert.False(vm.HasMarkedOwned);
            vm.MarkSuggestionOwnedCommand.Execute(mine);
            Assert.Equal("1 game you marked as owned in Explore", vm.MarkedOwnedText);
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            Settle();
            Capture(window, $"settings-explore-owned-{theme}");
            vm.UnmarkOwnedCommand.Execute(null);
            Assert.False(vm.HasMarkedOwned);

            // Settings > Accounts: nothing imported says so; an import shows its date, what it gives, and the
            // "new games since your last scan" note when this PC found games the import didn't list.
            var gogRow = vm.Accounts.Single(a => a.Source == SourceId.Gog);
            var bnetRow = vm.Accounts.Single(a => a.Source == SourceId.BattleNet);
            Assert.Equal("Not signed in", gogRow.Status);
            Assert.Equal("Sign in…", gogRow.SignInLabel);
            // Preview until a store's sign-in has imported on a real PC: Epic, itch.io and Ubisoft for now.
            Assert.Equal(["epic", "itch", "ubisoft"], vm.Accounts.Where(a => a.IsPreview).Select(a => a.Source.Value).Order(StringComparer.Ordinal));
            Assert.Equal("Epic Games, preview", vm.Accounts.Single(a => a.Source == SourceId.Epic).RowName);
            Assert.Equal("GOG", gogRow.RowName);
            gogRow.Import = new Omnishelf.Core.Accounts.AccountImport(SourceId.Gog, new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero),
                [new("1207658924", "The Witcher"), new("1495134320", "The Witcher 3: Wild Hunt")]);
            gogRow.NewTitles = ["Cyberpunk 2077", "The Witcher 3: Wild Hunt", "Disco Elysium"];
            gogRow.NewSinceImport = 3;
            bnetRow.Error = Omnishelf.App.Resources.Strings.Format(Omnishelf.App.Resources.Strings.CouldntReadYourXGames, "Battle.net");
            Assert.Equal("Imported 2 games on 7 Dec 2026", gogRow.Status);
            Assert.Equal("Sign in again…", gogRow.SignInLabel);
            Assert.Equal("3 games on this PC weren't in your last scan: Cyberpunk 2077, The Witcher 3: Wild Hunt, Disco Elysium. Sign in again for a new scan.", gogRow.NewGamesText);
            gogRow.NewTitles = ["A", "B", "C", "D", "E"];
            gogRow.NewSinceImport = 5;
            Assert.Contains(": A, B, C and 2 more.", gogRow.NewGamesText, StringComparison.Ordinal);
            Assert.EndsWith("· 1 imported", vm.LaunchersGroupSummary, StringComparison.Ordinal);
            gogRow.NewTitles = ["Cyberpunk 2077", "The Witcher 3: Wild Hunt", "Disco Elysium"];
            gogRow.NewSinceImport = 3;
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            vm.OpenSettingsGroupCommand.Execute(SettingsGroup.Launchers);
            Settle();
            var accountsList = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => AutomationProperties.GetName(c) == "Accounts");
            accountsList.BringIntoView();
            Settle();
            Capture(window, $"settings-accounts-{theme}");
            // Signed in with nothing new: status and what it gives, no note.
            gogRow.NewSinceImport = 0;
            bnetRow.Error = null;
            Settle();
            Capture(window, $"settings-accounts-current-{theme}");
            gogRow.NewTitles = ["Cyberpunk 2077", "The Witcher 3: Wild Hunt", "Disco Elysium"];
            gogRow.NewSinceImport = 3;

            // The sign-in window: the store's host in the native header above the page, which page content can't draw over.
            // Headless has no WebView2, so only the header renders; the window fails closed when it can't lock the view down.
            var signIn = new SignInWindow(new Omnishelf.Sources.Accounts.GogAccountProvider(), "GOG") { Width = 960, Height = 520 };
            signIn.Show();
            Settle();
            Capture(signIn, $"sign-in-window-{theme}");
            signIn.Close();
            var xboxSignIn = new SignInWindow(new Omnishelf.Sources.Accounts.XboxAccountProvider("000000004C12AE6F"), "Xbox") { Width = 960, Height = 520 };
            xboxSignIn.Show();
            Settle();
            Capture(xboxSignIn, $"sign-in-window-xbox-{theme}");
            xboxSignIn.Close();
            var itch = new Omnishelf.Sources.Accounts.ItchAccountProvider();
            var keySignIn = new KeySignInWindow(itch, itch, "itch.io");
            keySignIn.Show();
            Settle();
            Capture(keySignIn, $"key-sign-in-window-{theme}");
            var keyBox = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(keySignIn).OfType<TextBox>().Single();
            keyBox.Text = "not a key";
            Settle();
            Capture(keySignIn, $"key-sign-in-window-bad-{theme}");
            Assert.Contains(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(keySignIn).OfType<Button>(), b => b.Content as string == Omnishelf.App.Resources.Strings.ImportGames && !b.IsEnabled);
            keyBox.Text = "abcDEF0123456789abcDEF0123456789";
            Settle();
            Assert.Contains(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(keySignIn).OfType<Button>(), b => b.Content as string == Omnishelf.App.Resources.Strings.ImportGames && b.IsEnabled);
            keySignIn.Close();

            // The Hidden page, from the sidebar.
            vm.HiddenGames.Add(Tile(SourceId.Steam, "1145360", "Hades II", @"C:\Steam\steamapps\common\Hades II", SourceProbe.NotInstalled));
            vm.HiddenGames.Add(Tile(SourceId.Ea, "Origin.OFR.50.0001", "A Very Long Game Title That Needs Trimming In The Hidden List", @"C:\EA Games\Long", SourceProbe.NotInstalled));
            vm.HasHidden = true;
            vm.ShowSectionCommand.Execute(LibrarySection.Hidden);
            Assert.True(vm.ShowHiddenPage);
            Settle();
            Capture(window, $"hidden-{theme}");

            // Settings › Library lists the hidden games and the Explore marks whenever there are any.
            vm.MarkSuggestionOwnedCommand.Execute(mine);
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            vm.OpenSettingsGroupCommand.Execute(SettingsGroup.Library);
            Settle();
            Assert.Equal("2 games hidden from the library", vm.HiddenGamesText);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == vm.HiddenGamesText && t.IsEffectivelyVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == vm.MarkedOwnedText && t.IsEffectivelyVisible);
            Capture(window, $"settings-library-counts-{theme}");
            vm.UnmarkOwnedCommand.Execute(null);

            // Narrow window (below 720 px): no sidebar; a bottom tab bar (Library, Recent, Favourites, Search,
            // More) takes its place, with Hidden under More. Padding shrinks.
            window.Width = 600;
            Settle();
            Assert.Contains("narrow", window.Classes);
            var sidebar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("sidebar"));
            var menu = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tabbar"));
            Assert.False(sidebar.IsVisible);
            Assert.True(menu.IsVisible);
            var tabs = menu.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("tab")).ToList();
            Assert.Equal(["Library", "Recent", "Favourites", "Search", "More"], tabs.Select(AutomationProperties.GetName));
            Assert.Contains("selected", tabs[4].Classes); // Hidden lives under More.
            Capture(window, $"narrow-hidden-{theme}");
            vm.ShowSectionCommand.Execute(LibrarySection.Explore);
            Settle();
            ShowExploreResult(vm);
            Settle();
            Assert.Contains("selected", tabs[4].Classes); // Explore lives under More.
            Capture(window, $"narrow-explore-{theme}");
            // 360 px: a card's three actions wrap inside the card rather than being cut off.
            var exploreWidth = window.Width;
            window.Width = 360;
            Settle();
            foreach (var actions in window.GetVisualDescendants().OfType<WrapPanel>().Where(w => w.Classes.Contains("explore-actions") && w.IsEffectivelyVisible))
            {
                var card = actions.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("explore-card"));
                foreach (var b in actions.Children.Where(c => c.IsVisible))
                {
                    var right = b.TranslatePoint(new Point(b.Bounds.Width, 0), card)!.Value.X;
                    Assert.True(right <= card.Bounds.Width + 0.5, $"{b} ends at {right}, card is {card.Bounds.Width}");
                }
            }

            Capture(window, $"w360-explore-{theme}");
            window.Width = exploreWidth;
            vm.ShowSectionCommand.Execute(LibrarySection.Hidden);
            Settle();
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            Settle();
            Capture(window, $"narrow-wall-{theme}");
            // Narrow: the launcher chips leave the page for the Filters button beside "All games · 8".
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<ListBox>(), l => l.Classes.Contains("inline-filters") && l.IsEffectivelyVisible);
            var narrowFilters = window.FindControl<Button>("FiltersButton")!;
            Assert.True(narrowFilters.IsEffectivelyVisible);
            Assert.True(narrowFilters.TranslatePoint(new Point(narrowFilters.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width + 0.5);
            window.Width = 1280;
            Settle();
            Assert.DoesNotContain("narrow", window.Classes);
            Assert.True(sidebar.IsVisible);
            Assert.False(menu.IsVisible);

            // The narrowest window, 360 px: every tab fits, search has a row of its own from the Search tab,
            // and nothing runs off the right edge.
            window.Width = 360;
            Settle();
            Assert.Contains("compact", window.Classes);
            // One status line, and a shorter shelf so the grid starts on the first screen.
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && (t.Classes.Contains("status-narrow") || t.Classes.Contains("status-compact")));
            Assert.Equal(vm.UpdateNotice, vm.IsScanning ? vm.UpdateNotice : vm.CompactStatusText);
            var band = window.GetVisualDescendants().OfType<Panel>().Single(b => b.Classes.Contains("shelf-band"));
            Assert.Equal(200, band.Bounds.Height);
            // The featured tile and two covers fit in one row.
            var shelfPanel = band.GetVisualDescendants().OfType<ShelfPanel>().Single();
            var featuredTile = band.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("shelf-featured"));
            var thirdCover = shelfPanel.Children.Count > 1 ? shelfPanel.Children[1] : null;
            if (thirdCover is not null)
            {
                Assert.True(thirdCover.TranslatePoint(new Point(thirdCover.Bounds.Width, 0), window)!.Value.X <= 360 + 0.5, $"two covers beside the featured tile: featured {featuredTile.TranslatePoint(default, window)} {featuredTile.Bounds} panel {shelfPanel.TranslatePoint(default, window)} c0 {shelfPanel.Children[0].Bounds} c1 {thirdCover.Bounds}");
            }

            Assert.True(featuredTile.Bounds.Height <= 100);
            Assert.Equal(360, window.Bounds.Width);
            Assert.All(tabs, t => Assert.True(t.Bounds.Width >= 64 && t.Bounds.Height >= 48, "tab target too small"));
            var search = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Classes.Contains("search"));
            Assert.False(search.IsVisible);
            Capture(window, $"w360-library-{theme}");
            vm.OpenSearchCommand.Execute(null);
            Settle();
            Assert.True(search.IsVisible);
            Assert.True(search.IsFocused);
            Assert.Contains("selected", tabs[3].Classes);
            Assert.DoesNotContain("selected", tabs[0].Classes);
            Assert.True(search.Bounds.Width > 280, $"search {search.Bounds}");
            vm.SearchText = "dota";
            Settle();
            // While searching, the chips count the matches and launchers with none drop out.
            Assert.Equal(["All 1", "Steam 1"], vm.Filters.Select(f => $"{f.Label} {f.Count}"));
            Capture(window, $"w360-search-{theme}");
            // The chip the user picked survives a search with no matches in it, and clearing the search.
            vm.SearchText = "";
            vm.SelectedFilter = vm.Filters.Single(f => f.Label == "GOG");
            vm.SearchText = "dota";
            Settle();
            Assert.Equal(["All 1", "Steam 1", "GOG 0"], vm.Filters.Select(f => $"{f.Label} {f.Count}"));
            Assert.Equal("GOG", vm.SelectedFilter?.Label);
            Assert.Empty(vm.AllGames);
            vm.SearchText = "";
            Settle();
            Assert.Equal("GOG", vm.SelectedFilter?.Label);
            vm.SelectedFilter = vm.Filters[0];
            vm.SearchText = "dota";
            Settle();
            vm.ShowSectionCommand.Execute(LibrarySection.Recent);
            Settle();
            Assert.False(vm.IsSearchOpen);
            Assert.True(search.IsVisible); // Still filtering: the box stays so the text can be cleared.
            vm.SearchText = "";
            Settle();
            Assert.False(search.IsVisible);
            vm.ShowSectionCommand.Execute(LibrarySection.Sources);
            Settle();
            Assert.Contains("selected", tabs[4].Classes);
            Capture(window, $"w360-settings-{theme}");
            // Accounts at 360 px: the buttons wrap under the text instead of squeezing it.
            vm.OpenSettingsGroupCommand.Execute(SettingsGroup.Launchers);
            Settle();
            window.GetVisualDescendants().OfType<ItemsControl>().Single(c => AutomationProperties.GetName(c) == "Accounts").BringIntoView();
            Settle();
            var accountButtons = window.GetVisualDescendants().OfType<StackPanel>().First(p => p.Classes.Contains("account-buttons"));
            Assert.Equal(1, Grid.GetRow(accountButtons));
            Capture(window, $"w360-settings-accounts-{theme}");
            vm.BackToSettingsListCommand.Execute(null);
            gogRow.Import = null;
            gogRow.NewSinceImport = 0;
            vm.ShowSectionCommand.Execute(LibrarySection.Library);
            window.Width = 1280;
            Settle();
            vm.HiddenGames.Clear();
            vm.HasHidden = false;

            // TV mode is always there: its sidebar button shows and F11 works on a fresh library.
            var tvButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("tv"));
            Assert.True(tvButton.IsVisible);
            Assert.False(vm.IsTvMode);

            // TV mode (F11): full screen, no sidebar, bigger tiles; Esc or F11 leaves it.
            window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            Settle();
            Assert.True(vm.IsTvMode);
            Assert.Contains("tv", window.Classes);
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.False(sidebar.IsVisible);
            Assert.Equal(220, grid.MinItemWidth);
            Assert.Equal(22, window.FontSize);
            Assert.True(vm.IsTvHome);
            Assert.False(vm.ShowHeader);
            Assert.False(vm.ShowWallNow);
            Assert.True(vm.HasRecentlyAdded);
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            window.Width = 1920;
            window.Height = 1080;
            Settle();

            // TV Home starts on the shelf's featured game (the most recent), with the focus ring.
            var featured = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
            Assert.Contains("shelf-featured", featured.Classes);
            Assert.Same(vm.Continue[0], featured.DataContext);
            Assert.Same(vm.Continue[0], vm.ShelfFocus);
            Assert.Contains(":focus-visible", featured.Classes);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("search-kbd") && b.IsEffectivelyVisible);
            Capture(window, $"tv-{theme}");

            // TV Home: the sign-in tip under the shelf takes focus; the hints offer X HIDE TIP.
            Assert.True(vm.ShowTvSignInTip);
            var tvTip = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tv-signin-tip"));
            Assert.True(tvTip.Focus(NavigationMethod.Directional));
            Settle();
            Assert.True(vm.IsSignInTipFocused);
            Assert.False(vm.ShowPlayHints);
            Capture(window, $"tv-signin-tip-{theme}");
            // X on the tip hides it for good (desktop too), and focus goes back to the page.
            Assert.True(tvTip.Focus(NavigationMethod.Directional));
            window.OnPad(PadButton.X);
            Settle();
            Assert.False(vm.ShowTvSignInTip);
            Assert.False(vm.ShowSignInTip);
            Assert.False(vm.IsSignInTipFocused);

            // Controller: right from the featured game lands on the first cover, which grows; the background follows focus.
            window.OnPad(PadButton.Right);
            Settle();
            var padFocus = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
            Assert.Contains("shelf-cover", padFocus.Classes);
            var heroTile = Assert.IsType<GameTileViewModel>(padFocus.DataContext);
            Assert.Same(vm.ShelfCovers[0], heroTile);
            Assert.Same(heroTile, vm.ShelfFocus);
            Assert.Equal(384, padFocus.Bounds.Height, 1);
            Assert.Equal(256, padFocus.Bounds.Width, 1);
            Capture(window, $"tv-focus-{theme}");

            // A game running: TV Home features it as "Now playing" with its session time, and A or B goes back to it.
            // The View + Menu watch isn't running: Omnishelf is in front and no game Omnishelf started is active.
            Assert.False(window.ComeBackWatchRunning);
            Assert.True(vm.ComeBackShortcutOn);
            // Dota 2 is the running game in this library (its tile says Playing on the wall).
            var playing = vm.Continue[0];
            Assert.Equal(TileState.Running, playing.State);
            playing.PlayingSince = DateTimeOffset.Now - TimeSpan.FromMinutes(72);
            vm.CameBackOverGame();
            Settle();
            Assert.Same(playing, vm.ShelfFeatured);
            Assert.Same(playing, vm.ShelfFocus);
            Assert.Equal("NOW PLAYING", playing.ShelfKicker);
            Assert.StartsWith("THIS SESSION 1\u00A0H\u00A012", playing.ShelfMeta, StringComparison.Ordinal);
            var nowPlaying = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("shelf-featured"));
            Assert.Same(playing, nowPlaying.DataContext);
            Assert.True(nowPlaying.Focus(NavigationMethod.Directional));
            Settle();
            Assert.Equal(TvFocusKind.NowPlaying, vm.TvFocus);
            Assert.Equal("BACK TO GAME", vm.PlayHintLabel);
            Assert.Equal("BACK TO GAME", vm.BackHintLabel);
            Assert.DoesNotContain(nowPlaying.GetVisualDescendants().OfType<Border>(), m => m.Classes.Contains("marker") && m.IsEffectivelyVisible);
            Capture(window, $"tv-now-playing-{theme}");
            var backToGame = 0;
            void CountBack(object? s, EventArgs e) => backToGame++;
            vm.BackToGameRequested += CountBack;
            window.OnPad(PadButton.B);
            window.OnPad(PadButton.A);
            Settle();
            Assert.Equal(2, backToGame);
            Assert.True(vm.IsTvMode);
            vm.BackToGameRequested -= CountBack;

            // The first TV launches mention the shortcut under Starting.
            vm.Overlay.ShowStarting(playing, $"Starting {playing.Title}…");
            vm.Overlay.ShowComeBackHint = true;
            Settle();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Hold View + Menu to come back here." && t.IsEffectivelyVisible);
            Capture(window, $"tv-starting-hint-{theme}");
            vm.Overlay.Hide();
            Assert.False(vm.Overlay.ShowComeBackHint);

            // The TV Settings switch turns the shortcut off and on.
            vm.ToggleComeBackShortcutCommand.Execute(null);
            Assert.False(vm.ComeBackShortcutOn);
            vm.ToggleComeBackShortcutCommand.Execute(null);
            Assert.True(vm.ComeBackShortcutOn);

            playing.PlayingSince = null;
            Assert.True(window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("shelf-cover") && ReferenceEquals(b.DataContext, heroTile)).Focus(NavigationMethod.Directional));
            Settle();
            // TV mode with the accessibility display mode on: high-contrast dark, bigger, the bold ring.
            vm.AccessibleMode = true;
            Settle();
            Assert.Equal(ContrastThemes.Dark, window.ActualThemeVariant);
            // The ring is built when focus arrives, so move off and back to see the bold one.
            window.OnPad(PadButton.Right);
            window.OnPad(PadButton.Left);
            Settle();
            Capture(window, $"tv-a11y-{theme}");
            vm.AccessibleMode = false;
            Settle();
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);

            // View opens the focused game's page, as Y does; B comes back.
            window.OnPad(PadButton.View);
            Assert.Same(heroTile, vm.Selected);
            window.OnPad(PadButton.B);
            Assert.Null(vm.Selected);
            Settle();

            // A on a game that is already starting or running never launches it again: its page opens.
            Assert.False(heroTile.CanPlay);
            window.OnPad(PadButton.A);
            Assert.False(vm.Overlay.IsVisible);
            Assert.Same(heroTile, vm.Selected);
            window.OnPad(PadButton.B);
            Assert.Null(vm.Selected);
            Settle();

            // RB and LB switch tabs; B goes back to Home first, then leaves TV mode.
            window.OnPad(PadButton.RB);
            Settle();
            Assert.Equal(TvTab.Library, vm.TvTab);
            Assert.True(vm.ShowHeader);
            Assert.False(vm.ShowShelf);
            Assert.True(vm.ShowWallNow);
            Assert.True(vm.ShowTvFocusLine);
            var tvCover = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("cover") && b.DataContext is GameTileViewModel && b.IsEffectivelyVisible
                && b.GetVisualAncestors().OfType<CoverGrid>().Any());
            Assert.True(tvCover.Focus(NavigationMethod.Directional));
            Settle();
            // The focused game's title and launcher show above the hints.
            var tvFocused = Assert.IsType<GameTileViewModel>(tvCover.DataContext);
            Assert.Equal(tvFocused.Title, vm.TvFocusTitle);
            Assert.StartsWith(tvFocused.SourceLabel, vm.TvFocusMeta, StringComparison.OrdinalIgnoreCase);
            Capture(window, $"tv-library-{theme}");

            // A rescan with games known keeps the real tiles: only the busy line says it's running.
            vm.PreviewScan(firstScan: false, ScanPreview(), answered: 4);
            Settle();
            Assert.True(vm.ShowWall);
            Assert.False(vm.ShowSkeleton);
            Assert.True(vm.IsBusy);
            Capture(window, $"tv-rescan-{theme}");
            vm.EndPreviewScan();
            Settle();

            // A console start in TV mode shows the same start screen, sized for the TV.
            vm.IsFirstRun = true;
            vm.PreviewScan(firstScan: true, ScanPreview(), answered: 4);
            Settle();
            Capture(window, $"tv-start-screen-{theme}");
            vm.EndPreviewScan();
            Settle();
            var sortWas = vm.Sort;
            window.OnPad(PadButton.Y);
            Assert.NotEqual(sortWas, vm.Sort);
            vm.Sort = sortWas;
            window.OnPad(PadButton.RB);
            Assert.Equal(TvTab.Favourites, vm.TvTab);
            Assert.Equal(LibrarySection.Favourites, vm.Section);
            window.OnPad(PadButton.RB);
            Assert.Equal(TvTab.Explore, vm.TvTab);
            Assert.True(vm.ShowExplorePage);
            ShowExploreResult(vm);
            Settle();

            // Focus starts on the first card (the shelf's ring); X hides it and X again brings it back.
            var tvCard = Assert.IsType<Border>(window.FocusManager!.GetFocusedElement());
            var tvFirst = Assert.IsType<SuggestionViewModel>(tvCard.DataContext);
            Assert.Same(vm.Suggestions[0], tvFirst);
            Assert.True(vm.IsSuggestionFocused);
            Assert.False(vm.ShowPlayHints);
            Capture(window, $"tv-explore-{theme}");
            window.OnPad(PadButton.X);
            Settle();
            Assert.True(tvFirst.IsDismissed);
            window.OnPad(PadButton.X);
            Settle();
            Assert.False(tvFirst.IsDismissed);
            // Y: I own this on the focused card (with its hint); X on the confirm card is Undo.
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "I OWN THIS" && t.IsEffectivelyVisible);
            window.OnPad(PadButton.Y);
            Settle();
            Assert.True(tvFirst.IsDismissed);
            Assert.True(tvFirst.IsMarkedOwned);
            Assert.Equal("Press Y to undo", tvFirst.PadUndoHint);
            Capture(window, $"tv-explore-owned-{theme}");
            window.OnPad(PadButton.Y);
            Settle();
            Assert.False(tvFirst.IsDismissed);
            Assert.False(vm.HasMarkedOwned);
            window.OnPad(PadButton.Right);
            Settle();
            Assert.NotSame(tvFirst, Assert.IsType<Border>(window.FocusManager!.GetFocusedElement()).DataContext);

            // Up from the cards: the genre chips, then the view switch; A picks, and the hints say A SELECT.
            window.OnPad(PadButton.Up);
            Settle();
            Assert.Contains("genre-chip", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Classes);
            Assert.True(vm.IsExploreControlFocused);
            Assert.False(vm.ShowPlayHints);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "SELECT" && t.IsEffectivelyVisible);
            Capture(window, $"tv-explore-chips-{theme}");
            window.OnPad(PadButton.Up);
            Settle();
            Assert.Contains("segment", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Classes);
            ShowDiscoverLists(vm);
            for (var i = 0; i < 2; i++)
            {
                window.OnPad(PadButton.Right);
            }

            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.IsUpcomingView);
            Capture(window, $"tv-explore-upcoming-{theme}");
            // On sale in TV: the price shows, but no View deal (a controller can't use the browser it opens).
            window.OnPad(PadButton.Right);
            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.IsSaleView);
            Assert.Contains(vm.ExploreCards, c => c.HasDeal);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<HyperlinkButton>(), b => b.Classes.Contains("deal-link") && b.IsEffectivelyVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Open Omnishelf on the desktop to buy" && t.IsEffectivelyVisible);
            Capture(window, $"tv-explore-sale-{theme}");
            vm.SetExploreViewCommand.Execute(ExploreView.ForYou);
            Settle();
            window.OnPad(PadButton.LB);
            Assert.Equal(TvTab.Favourites, vm.TvTab);
            window.OnPad(PadButton.LB);
            Assert.Equal(TvTab.Library, vm.TvTab);
            window.OnPad(PadButton.B);
            Assert.Equal(TvTab.Home, vm.TvTab);
            Assert.True(vm.IsTvMode);

            // Menu opens quick settings with focus on Volume (left and right change it), then the screen, HDR,
            // the controller's battery, All settings and power; up and down stay inside it; B closes it and focus comes back.
            var power = new FakePower();
            LibraryViewModel.CreatePower = () => power;
            var tv = new FakeTvSystem();
            vm.UseTvSystem(tv);
            vm.TvScreenDevice = FakeTvSystem.Device;
            void Down(int times)
            {
                for (var i = 0; i < times; i++)
                {
                    window.OnPad(PadButton.Down);
                }
            }

            window.OnPad(PadButton.Right);
            Settle();
            var focusBefore = window.FocusManager!.GetFocusedElement();
            window.OnPad(PadButton.Menu);
            Settle();
            Assert.True(vm.IsPowerMenuOpen);
            Assert.Equal("Volume", AutomationProperties.GetName(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement())));
            window.OnPad(PadButton.Right);
            Assert.Equal(64, vm.VolumePercent);
            window.OnPad(PadButton.Left);
            window.OnPad(PadButton.Left);
            Assert.Equal(60, vm.VolumePercent);
            Assert.Equal("1920 × 1080 · 60 Hz", vm.ScreenSummary);
            Assert.Equal("Battery about half", vm.BatteryText);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "LG TV SSCR2 (HDMI)" && t.IsEffectivelyVisible);
            Settle();
            Capture(window, $"tv-quick-{theme}");
            Down(5);
            Assert.Equal("Sleep", AutomationProperties.GetName(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement())));
            for (var i = 0; i < 8; i++)
            {
                window.OnPad(PadButton.Down);
            }

            Assert.Equal("Set up a console start", AutomationProperties.GetName(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement())));
            window.OnPad(PadButton.Up);
            Assert.Equal("Exit TV mode", AutomationProperties.GetName(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement())));
            window.OnPad(PadButton.LB);
            Assert.Equal(TvTab.Home, vm.TvTab);
            window.OnPad(PadButton.B);
            Settle();
            Assert.False(vm.IsPowerMenuOpen);
            Assert.True(vm.IsTvMode);
            Assert.Same(focusBefore, window.FocusManager!.GetFocusedElement());

            // A on Sleep sleeps and the menu closes; when Windows refuses, the menu says so and stays open.
            window.OnPad(PadButton.Menu);
            Settle();
            Down(5);
            window.OnPad(PadButton.A);
            Assert.Equal(1, power.Sleeps);
            Assert.False(vm.IsPowerMenuOpen);
            power.Works = false;
            window.OnPad(PadButton.Menu);
            Settle();
            Down(6);

            // Restart asks first, naming the running game, with focus on Cancel; B (or Cancel) goes back to the menu.
            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.IsPowerConfirm);
            Assert.Equal(0, power.Restarts);
            Assert.EndsWith(" is still running. Restart anyway?", vm.PowerConfirmText, StringComparison.Ordinal);
            Assert.Equal("Cancel", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            Capture(window, $"tv-power-confirm-{theme}");
            window.OnPad(PadButton.B);
            Settle();
            Assert.False(vm.IsPowerConfirm);
            Assert.True(vm.IsPowerMenuOpen);
            Down(6);
            window.OnPad(PadButton.A);
            Settle();
            window.OnPad(PadButton.Left);
            Assert.Equal("Restart", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.A);
            Settle();
            Assert.Equal(1, power.Restarts);
            Assert.False(vm.IsPowerConfirm);
            Assert.True(vm.IsPowerMenuOpen);
            Assert.Equal("Windows didn't let Omnishelf restart the PC.", vm.PowerMessage);
            Settle();
            Capture(window, $"tv-power-failed-{theme}");
            vm.ShutDownPcCommand.Execute(null);
            Assert.True(vm.IsPowerConfirm);
            Assert.EndsWith(" is still running. Shut down anyway?", vm.PowerConfirmText, StringComparison.Ordinal);
            Assert.Equal(0, power.ShutDowns);
            vm.CancelPowerConfirmCommand.Execute(null);
            Assert.False(vm.IsPowerConfirm);
            Settle();
            power.Works = true;

            // The setup checklist, from quick settings: three steps, each a link to Windows Settings, lined up.
            Down(12);

            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.IsTvSetupOpen);
            Assert.False(vm.IsPowerMenuOpen);
            Assert.Equal("Sign-in options", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            Capture(window, $"tv-setup-{theme}");
            // One step at a time: "Step 1 of 4", its link focused, Next below; right moves on, left goes back.
            bool StepShown(string title) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title && t.IsEffectivelyVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Step 1 of 4" && t.IsEffectivelyVisible);
            Assert.True(StepShown("1. Sign in automatically"));
            Assert.False(StepShown("2. No sign-in after sleep"));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("tv-setup-done") && b.IsEffectivelyVisible);
            window.OnPad(PadButton.A);
            window.OnPad(PadButton.Down);
            Assert.Equal("Next", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.Left);
            Assert.Equal(1, vm.TvSetupStep);
            window.OnPad(PadButton.Right);
            Settle();
            Assert.Equal(2, vm.TvSetupStep);
            Assert.False(StepShown("1. Sign in automatically"));
            Assert.True(StepShown("2. No sign-in after sleep"));
            Assert.Equal("Sign-in options", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.Right);
            Settle();
            Assert.Equal("Power settings", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.A);
            Assert.Equal([SettingsPage.SignInOptions, SettingsPage.PowerAndSleep], power.Opened);
            window.OnPad(PadButton.Right);
            Settle();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Step 4 of 4" && t.IsEffectivelyVisible);
            Assert.True(StepShown("4. Come back from a game"));
            Assert.Equal("Previous", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.Down);
            Assert.Equal("Done", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.Right);
            Assert.Equal(4, vm.TvSetupStep);
            Assert.Equal("Done", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            Settle();
            Capture(window, $"tv-setup-come-back-{theme}");
            window.OnPad(PadButton.B);
            Settle();
            Assert.False(vm.IsTvSetupOpen);
            Assert.Same(focusBefore, window.FocusManager!.GetFocusedElement());
            // TV Settings, from quick settings' All settings: the Settings tab, focus on the Display category.
            window.OnPad(PadButton.Menu);
            Settle();
            Down(4);
            Assert.Equal("All settings", AutomationProperties.GetName(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement())));
            window.OnPad(PadButton.A);
            Settle();
            Assert.False(vm.IsPowerMenuOpen);
            Assert.True(vm.IsTvSettingsTab);
            Assert.True(vm.IsTvDisplayCategory);
            Assert.Contains("tv-cat", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Classes);

            // Right goes into the rows; left and right on Resolution change it at once and ask Keep or Go back,
            // with focus on Go back. The countdown running out goes back.
            window.OnPad(PadButton.Right);
            Settle();
            Assert.Contains("step-resolution", Assert.IsType<Border>(window.FocusManager!.GetFocusedElement()).Classes);
            Capture(window, $"tv-settings-display-{theme}");
            window.OnPad(PadButton.Right);
            Settle();
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(1280, 720, 60), tv.Current);
            Assert.True(vm.IsDisplayConfirmOpen);
            Assert.Equal("Go back", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            Capture(window, $"tv-settings-confirm-{theme}");
            for (var i = 0; i < LibraryViewModel.RevertSeconds; i++)
            {
                vm.TickDisplayRevert();
            }

            Settle();
            Assert.False(vm.IsDisplayConfirmOpen);
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(1920, 1080, 60), tv.Current);
            Assert.Contains("step-resolution", Assert.IsType<Border>(window.FocusManager!.GetFocusedElement()).Classes);

            // Keep: it stays, only while in TV mode, and the original is remembered to put back.
            window.OnPad(PadButton.Left);
            Settle();
            window.OnPad(PadButton.Right);
            Assert.Equal("Keep", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Content);
            window.OnPad(PadButton.A);
            Settle();
            Assert.False(vm.IsDisplayConfirmOpen);
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(2560, 1440, 60), tv.Current);
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(1920, 1080, 60), tv.Saved);
            Assert.Equal("Leaving TV mode puts the desktop back to 1920 × 1080 at 60 Hz.", vm.TvOnlyCaption);

            // Refresh rate: B on the question goes back.
            window.OnPad(PadButton.Down);
            window.OnPad(PadButton.Left);
            Settle();
            Assert.Equal(120, tv.Current.RefreshHz);
            window.OnPad(PadButton.B);
            Settle();
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(2560, 1440, 60), tv.Current);

            // HDR: A switches it, under the same question.
            window.OnPad(PadButton.Down);
            window.OnPad(PadButton.A);
            Settle();
            Assert.True(tv.Hdr);
            Assert.True(vm.IsDisplayConfirmOpen);
            vm.KeepDisplayCommand.Execute(null);
            Settle();

            // Which screens: the question also says Windows + P works.
            window.OnPad(PadButton.Down);
            window.OnPad(PadButton.Right);
            Settle();
            Assert.Equal(Omnishelf.Platform.Windows.ScreenTopology.External, tv.Topology);
            Assert.True(vm.IsScreensChangePending);
            window.OnPad(PadButton.B);
            Settle();
            Assert.Equal(Omnishelf.Platform.Windows.ScreenTopology.Extend, tv.Topology);

            // B in the rows goes back to the list; moving down the list shows each category.
            window.OnPad(PadButton.B);
            Settle();
            Assert.Contains("tv-cat", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Classes);
            window.OnPad(PadButton.Down);
            Settle();
            Assert.True(vm.IsTvSoundCategory);
            window.OnPad(PadButton.Right);
            Assert.Contains("step-volume", Assert.IsType<Border>(window.FocusManager!.GetFocusedElement()).Classes);
            window.OnPad(PadButton.Right);
            Assert.Equal(62, vm.VolumePercent);
            window.OnPad(PadButton.A);
            Assert.True(vm.IsMuted);
            Assert.Equal("Muted", vm.VolumeText);
            window.OnPad(PadButton.A);
            Assert.False(vm.IsMuted);
            Settle();
            Capture(window, $"tv-settings-sound-{theme}");
            window.OnPad(PadButton.B);

            // Controllers: the battery, the come-back shortcut's switch (on), and pairing.
            Down(1);
            Settle();
            Assert.True(vm.IsTvControllersCategory);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Controller shortcut to return to Omnishelf" && t.IsEffectivelyVisible);
            Capture(window, $"tv-settings-controllers-{theme}");
            Down(3);
            Settle();
            // Accessibility: the desktop settings from a controller. A flips the mode, Left and Right step the size.
            Assert.True(vm.IsTvAccessibilityCategory);
            window.OnPad(PadButton.Right);
            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.AccessibleMode);
            Assert.Equal(ContrastThemes.Dark, window.ActualThemeVariant);
            Down(1);
            Settle();
            window.OnPad(PadButton.Right);
            Assert.Equal(150, vm.UiScalePercent);
            window.OnPad(PadButton.Left);
            Assert.Equal("125%", vm.UiScaleText);
            Settle();
            Capture(window, $"tv-settings-accessibility-{theme}");
            window.OnPad(PadButton.Up);
            window.OnPad(PadButton.A);
            Settle();
            Assert.False(vm.AccessibleMode);
            window.OnPad(PadButton.B);
            Down(1);
            Settle();
            Assert.True(vm.IsTvMoreCategory);
            window.OnPad(PadButton.Right);
            window.OnPad(PadButton.A);
            Assert.Equal(SettingsPage.NightLight, power.Opened[^1]);
            window.OnPad(PadButton.B);
            window.OnPad(PadButton.B);
            Settle();
            Assert.Equal(TvTab.Home, vm.TvTab);

            window.Width = 1280;
            window.Height = 800;
            Settle();
            // With a game running (Dota 2), B at Home goes back to the game rather than leaving TV mode.
            var backAtHome = 0;
            void CountHomeBack(object? s, EventArgs e) => backAtHome++;
            vm.BackToGameRequested += CountHomeBack;
            vm.BackCommand.Execute(null);
            Assert.Equal(1, backAtHome);
            Assert.True(vm.IsTvMode);
            vm.BackToGameRequested -= CountHomeBack;
            vm.ExitTvCommand.Execute(null);
            Settle();
            Assert.False(vm.IsTvMode);

            // Leaving TV mode puts the desktop's own screen back: its saved mode, and HDR as it was.
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(1920, 1080, 60), tv.Current);
            Assert.False(tv.Hdr);
            Assert.Null(LibraryViewModel.RevertFile.Load());

            // After a crash, a screen that's gone (renumbered) or a mode it no longer lists is left alone,
            // and the file is dropped either way.
            var callsBefore = tv.Calls.Count;
            Assert.True(LibraryViewModel.RevertFile.Save(new DisplayRevert(@"\\.\DISPLAY9", new Omnishelf.Platform.Windows.DisplayMode(1280, 720, 60), false, true, null)));
            vm.RestoreDisplayAfterCrash();
            Assert.Null(LibraryViewModel.RevertFile.Load());
            Assert.True(LibraryViewModel.RevertFile.Save(new DisplayRevert(FakeTvSystem.Device, new Omnishelf.Platform.Windows.DisplayMode(1024, 768, 75), false, null, null)));
            vm.RestoreDisplayAfterCrash();
            Assert.Null(LibraryViewModel.RevertFile.Load());
            Assert.Equal(callsBefore, tv.Calls.Count);
            Assert.Equal(new Omnishelf.Platform.Windows.DisplayMode(1920, 1080, 60), tv.Current);

            Assert.DoesNotContain("tv", window.Classes);
            Assert.NotEqual(WindowState.FullScreen, window.WindowState);
            Assert.True(sidebar.IsVisible);

            // TV Search: the on-screen keyboard comes up with the tab, on the home row, with focus left in the box.
            // The D-pad walks the keys and A types, so the results filter as you go. X deletes, Y adds a space
            // (never two), LT is Shift for one letter, &123 swaps in symbols, Menu is Done, B closes it.
            vm.IsTvMode = true;
            window.Width = 1920;
            window.Height = 1080;
            Settle();
            vm.TvTab = TvTab.Search;
            Settle();
            var tvSearchBox = window.FindControl<TextBox>("SearchBox")!;
            Assert.True(vm.Keyboard.IsOpen);
            Assert.True(tvSearchBox.IsFocused);
            var tvKeys = window.GetVisualDescendants().OfType<TvKeyboard>().Single();
            Assert.True(tvKeys.IsEffectivelyVisible);
            Assert.Equal("a", vm.Keyboard.Focused!.Label);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "CLOSE KEYBOARD" && t.IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "SORT" && t.IsEffectivelyVisible);
            window.OnPad(PadButton.Down);
            window.OnPad(PadButton.Right);
            window.OnPad(PadButton.Right);
            window.OnPad(PadButton.A);
            window.OnPad(PadButton.Up);
            window.OnPad(PadButton.Up);
            window.OnPad(PadButton.A);
            Settle();
            Assert.Equal("ce", vm.SearchText);
            Assert.Equal("ce", tvSearchBox.Text);
            Assert.Equal(2, tvSearchBox.CaretIndex);
            Assert.Contains("focused", tvKeys.KeyButtons.Single(b => b.DataContext == vm.Keyboard.Focused).Classes);
            Capture(window, $"tv-keyboard-{theme}");
            Assert.Contains("kb-target", tvSearchBox.Classes);
            window.OnPad(PadButton.LT);
            Settle();
            Assert.Equal("E", vm.Keyboard.Focused!.Label);
            Capture(window, $"tv-keyboard-shift-{theme}");
            window.OnPad(PadButton.A);
            Assert.Equal("ceE", vm.SearchText);
            Assert.False(vm.Keyboard.IsShift);
            window.OnPad(PadButton.X);
            window.OnPad(PadButton.Y);
            window.OnPad(PadButton.Y);
            Assert.Equal("ce ", vm.SearchText);
            window.OnPad(PadButton.X);
            // A physical keyboard types into the same box; the pad carries on from there.
            tvSearchBox.Text = "cel";
            window.OnPad(PadButton.X);
            Assert.Equal("ce", vm.SearchText);
            for (var i = 0; i < 3; i++)
            {
                window.OnPad(PadButton.Down);
            }

            Assert.Equal(TvKeyKind.Done, vm.Keyboard.KeyAt(4, 9).Kind);
            Assert.Equal(TvKeyKind.Symbols, vm.Keyboard.Focused!.Kind);
            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.Keyboard.IsSymbols);
            Assert.Equal("!", vm.Keyboard.KeyAt(1, 0).Label);
            Capture(window, $"tv-keyboard-symbols-{theme}");
            // Shift does nothing on the symbols page: dimmed, and the D-pad steps over it.
            Assert.Contains("unavailable", tvKeys.KeyButtons.Single(b => b.DataContext is TvKeyViewModel { Kind: TvKeyKind.Shift }).Classes);
            window.OnPad(PadButton.Left);
            Assert.Equal(TvKeyKind.Done, vm.Keyboard.Focused!.Kind);
            Settle();
            Capture(window, $"tv-keyboard-done-focused-{theme}");
            window.OnPad(PadButton.Right);
            Assert.Equal(TvKeyKind.Symbols, vm.Keyboard.Focused!.Kind);
            window.OnPad(PadButton.A);
            Assert.False(vm.Keyboard.IsSymbols);
            Assert.DoesNotContain("unavailable", tvKeys.KeyButtons.Single(b => b.DataContext is TvKeyViewModel { Kind: TvKeyKind.Shift }).Classes);
            // Menu (Done): the keyboard goes and focus moves on to the first result.
            window.OnPad(PadButton.Menu);
            Settle();
            Assert.False(vm.Keyboard.IsOpen);
            Assert.False(vm.IsPowerMenuOpen);
            Assert.False(tvKeys.IsEffectivelyVisible);
            Assert.DoesNotContain("kb-target", tvSearchBox.Classes);
            Assert.Equal("ce", vm.SearchText);
            var firstResult = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
            Assert.Contains("cover", firstResult.Classes);
            Capture(window, $"tv-keyboard-done-{theme}");
            // A on the box brings it back; B closes it and keeps the text; B again clears the search.
            Assert.True(tvSearchBox.Focus(NavigationMethod.Directional));
            window.OnPad(PadButton.A);
            Settle();
            Assert.True(vm.Keyboard.IsOpen);
            window.OnPad(PadButton.B);
            Assert.False(vm.Keyboard.IsOpen);
            Assert.Equal("ce", vm.SearchText);
            window.OnPad(PadButton.B);
            Assert.Equal("", vm.SearchText);
            // Leaving the tab closes the keyboard.
            vm.TvTab = TvTab.Home;
            vm.TvTab = TvTab.Search;
            Settle();
            Assert.True(vm.Keyboard.IsOpen);
            vm.TvTab = TvTab.Home;
            Settle();
            Assert.False(vm.Keyboard.IsOpen);
            // Leaving TV mode closes it too.
            vm.TvTab = TvTab.Search;
            Settle();
            Assert.True(vm.Keyboard.IsOpen);
            vm.IsTvMode = false;
            Assert.False(vm.Keyboard.IsOpen);
            window.Width = 1280;
            window.Height = 800;
            Settle();

            // Console start: TV mode behind a black splash that lifts once games show; B on Home stays in TV
            // mode; the power menu's "Exit to desktop" leaves TV mode and minimises the window.
            var splash = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("console-splash"));
            vm.StartConsoleSession();
            Assert.True(vm.IsTvMode);
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.True(vm.IsSplashShowing);
            Assert.True(splash.IsVisible);
            window.CheckSplash();
            Settle();
            Assert.False(vm.IsSplashShowing);
            Assert.False(splash.IsVisible);
            Assert.Equal("Exit to desktop", vm.ExitTvLabel);
            window.OnPad(PadButton.B);
            Assert.True(vm.IsTvMode);
            window.OnPad(PadButton.Menu);
            Settle();
            var toDesktop = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("tv-menu-item") && AutomationProperties.GetName(b) == "Exit to desktop");
            Assert.True(toDesktop.IsEffectivelyVisible);
            toDesktop.Command!.Execute(null);
            Settle();
            Assert.False(vm.IsTvMode);
            Assert.False(vm.IsConsoleSession);
            Assert.Equal("Exit TV mode", vm.ExitTvLabel);
            Assert.Equal(WindowState.Minimized, window.WindowState);
            window.WindowState = WindowState.Normal;
            Settle();

            // While a game runs the sleep watch stops; it starts again when the game ends.
            Assert.True(window.ResumeWatchRunning);
            window.OnGameActive(true);
            Assert.False(window.ResumeWatchRunning);
            window.OnGameActive(false);
            Assert.True(window.ResumeWatchRunning);

            // The sidebar button's command enters it, and leaves it again.
            vm.ToggleTvModeCommand.Execute(null);
            Assert.True(vm.IsTvMode);
            vm.ToggleTvModeCommand.Execute(null);
            Settle();
            Assert.False(vm.IsTvMode);
            Assert.DoesNotContain("tv", window.Classes);

            vm.SearchText = "dia";
            Assert.Single(vm.AllGames);
            Settle();
            Capture(window, $"search-{theme}");
            Assert.Equal("Results for “dia” · 1", vm.WallHeading);
            vm.SearchText = "zzz";
            Assert.True(vm.NoMatches);
            Capture(window, $"search-none-{theme}");
            vm.BackCommand.Execute(null);
            Assert.Equal("", vm.SearchText);

            var running = wall[1].Item1;
            vm.OpenGameCommand.Execute(running);
            Assert.False(running.CanPlay);
            Assert.Equal("Playing now", running.PlayText);
            Settle();
            // Play is disabled while the game runs, so its page starts on the next action instead of nowhere.
            var pageFocus = window.FocusManager!.GetFocusedElement() as Button;
            Assert.NotNull(pageFocus);
            Assert.Equal("PageMore", pageFocus!.Name);

            // A launch overlay over the running game's page gives focus back to the page when it closes.
            vm.Overlay.ShowError(running, "Ubisoft Connect couldn't start the game.", canOpenLauncher: false);
            Settle();
            Assert.True(window.FindControl<Border>("LaunchDialog")!.IsVisualAncestorOf((Visual)window.FocusManager!.GetFocusedElement()!));
            vm.Overlay.Hide();
            Settle();
            Assert.Equal("PageMore", (window.FocusManager!.GetFocusedElement() as Button)?.Name);
            Capture(window, $"game-page-running-{theme}");
            vm.BackCommand.Execute(null);

            var dota = Tile(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta", new SourceProbe(true, @"C:\Steam", @"C:\Steam\steam.exe"));
            vm.OpenGameCommand.Execute(dota);
            Assert.True(vm.IsDetailOpen);
            Assert.False(vm.ShowFilters);
            Capture(window, $"game-page-{theme}");

            // Edit: the title box opens with the current title; a picked image is copied as our own PNG,
            // and Cancel (or Esc) throws the copy away.
            var customFolder = Path.Combine(Path.GetTempPath(), "omnishelf-covers-" + Guid.NewGuid().ToString("N"));
            var picked = Path.Combine(customFolder, "picked.png");
            Directory.CreateDirectory(customFolder);
            Art(320, 480, 0xFF6B2E4A).Save(picked, PngBitmapEncoderOptions.Default);
            var folder = Services.CustomCovers.Folder;
            Services.CustomCovers.Folder = Path.Combine(customFolder, "art");
            try
            {
                vm.EditGameCommand.Execute(dota);
                Assert.True(vm.IsEditing);
                Assert.Equal("Dota 2", vm.EditTitle);
                Assert.False(vm.CanResetCover);
                Finish(vm.SetEditImageAsync(Path.Combine(customFolder, "missing.png")));
                Assert.StartsWith("That file isn't an image", vm.EditCoverNote, StringComparison.Ordinal);
                Finish(vm.SetEditImageAsync(picked));
                Assert.True(vm.CanResetCover);
                Assert.True(vm.HasEditPreview);
                Assert.Single(Directory.GetFiles(Services.CustomCovers.Folder));
                Settle();
                Capture(window, $"game-page-edit-{theme}");
                vm.BackCommand.Execute(null);
                Assert.False(vm.IsEditing);
                Assert.False(vm.HasEditPreview);
                Assert.True(vm.IsDetailOpen);
                Assert.Empty(Directory.GetFiles(Services.CustomCovers.Folder));
            }
            finally
            {
                Services.CustomCovers.Folder = folder;
                Directory.Delete(customFolder, recursive: true);
            }

            // The same game in three launchers: one page, with each other copy's button.
            var hadesEpic = Tile(SourceId.Epic, "Min", "Hades", @"C:\Epic Games\Hades", new SourceProbe(true));
            var hadesSteam = Tile(SourceId.Steam, "1145360", "Hades", "", SourceProbe.NotInstalled, installed: false);
            var hadesGog = Tile(SourceId.Gog, "1308320804", "Hades", @"C:\GOG Games\Hades", new SourceProbe(true));
            var merged = Assert.Single(DuplicateMerge.Combine([hadesSteam, hadesEpic, hadesGog]));
            vm.OpenGameCommand.Execute(merged);
            Assert.Equal("Also in GOG and Steam", merged.AlsoInText);
            Settle();
            Capture(window, $"game-page-merged-{theme}");

            // The new badges (R★ for Rockstar, AMZN) fit the square badge and keep each Your copies row on one line, also at 360 px.
            var gtaRockstar = Tile(SourceId.Rockstar, "gta5", "Grand Theft Auto V", @"D:\Games\GTAV", new SourceProbe(true));
            // Steam brings two editions (Legacy and Enhanced): both merge, and their rows say which is which.
            var gtaSteam = Tile(SourceId.Steam, "3240220", "Grand Theft Auto V Enhanced", @"C:\Steam\steamapps\common\Grand Theft Auto V Enhanced", new SourceProbe(true));
            var gtaLegacy = Tile(SourceId.Steam, "271590", "Grand Theft Auto V Legacy", "", SourceProbe.NotInstalled, installed: false);
            var gtaAmazon = Tile(SourceId.Amazon, "amzn1.adg.product.1a2b3c4d-0000-4000-8000-0a0b0c0d0e0f", "Grand Theft Auto V", "", SourceProbe.NotInstalled, installed: false);
            var gta = Assert.Single(DuplicateMerge.Combine([gtaRockstar, gtaSteam, gtaLegacy, gtaAmazon]));
            Assert.Equal(3, gta.Alternates.Count);
            vm.OpenGameCommand.Execute(gta);
            Settle();
            Capture(window, $"game-page-badges-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"narrow-game-page-badges-{theme}");
            // The hero title reads in full: it steps its font down rather than cutting "Enhanced" off.
            var heroTitle = window.GetVisualDescendants().OfType<Omnishelf.App.Views.FitTitle>().Single(t => t.IsEffectivelyVisible);
            Assert.True(heroTitle.FontSize < 64);
            Assert.DoesNotContain(heroTitle.TextLayout.TextLines, l => l.HasCollapsed);
            var gtaPage = window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible).OrderByDescending(v => v.Extent.Height).First();
            gtaPage.ScrollToEnd();
            Settle();
            Capture(window, $"narrow-game-page-badges-copies-{theme}");
            window.Width = 1280;
            vm.OpenGameCommand.Execute(merged);
            Settle();

            // With IGDB details: the kicker, Details rows, the screenshot strip and About appear; the art
            // replaces the tint in the same box. Copies list every launcher, Play's own first.
            var page = Assert.IsType<GamePageViewModel>(vm.Page);
            Assert.False(page.HasKicker);
            Assert.False(page.HasAbout);
            Assert.Equal(3, page.Copies.Count);
            Assert.Equal("Installed · used by Play", page.Copies[0].Status);
            Assert.Contains(page.Menu, m => m.Header == "Install in Steam");
            Assert.Contains(page.Menu, m => m.Header == "Hide from library");

            // While details load, About shows placeholder lines; they go once details arrive (or turn out missing).
            Assert.False(page.ShowAboutSkeleton);
            page.IsLoadingDetails = true;
            Settle();
            Assert.True(page.ShowAboutSkeleton);
            Capture(window, $"game-page-loading-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"narrow-game-page-loading-{theme}");
            window.Width = 1280;
            page.Apply(new GameDetails(
                "Defy the god of the dead as you hack and slash out of the Underworld in this rogue-like dungeon crawler. " + string.Concat(Enumerable.Repeat("Each escape attempt is different. ", 40)),
                ["Role-playing (RPG)", "Hack and slash/Beat 'em up", "Indie"], ["Supergiant Games"], ["Supergiant Games"],
                new DateOnly(2020, 9, 17), ["ar1"], ["s1", "s2", "s3", "s4", "s5"]));
            page.Backdrop = Art(1920, 1080, 0xFF5A1D14);
            page.Shots[0].Image = Art(640, 360, 0xFF3A1410);
            page.InstallSize = GamePageViewModel.FormatSize(16_320_000_000);
            Assert.Equal("ROLE-PLAYING (RPG) · SUPERGIANT GAMES · 2020", page.Kicker);
            Assert.True(page.IsSummaryCut);
            Assert.Equal("+3", page.Shots[2].More);
            Assert.Equal("15.2\u00A0GB", page.InstallSize);
            Settle();
            Assert.False(page.ShowAboutSkeleton);
            page.IsLoadingDetails = false;
            Capture(window, $"game-page-details-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"narrow-game-page-details-{theme}");
            window.Width = 1280;
            Settle();

            // The longest stat label, "Time played, from Ubisoft Connect", wraps to a second line rather than
            // being cut, at full width and at 360 px.
            var anno = Tile(SourceId.Ubisoft, "5269", "Anno 1800", @"C:\Games\Anno 1800", new SourceProbe(true));
            anno = new GameTileViewModel(anno.Game with { PlaytimeMinutes = 7_380 }, anno.Result);
            vm.OpenGameCommand.Execute(anno);
            Settle();
            var label = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("stat-label") && t.Text == "Time played, from Ubisoft\u00A0Connect" && t.IsEffectivelyVisible);
            Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
            Assert.True(label.Bounds.Height < 20, $"one line on the desktop, got {label.Bounds.Height}");
            Capture(window, $"game-page-long-stat-label-{theme}");
            window.Width = 360;
            Settle();
            Assert.True(label.DesiredSize.Width <= label.Bounds.Width + 0.5);
            Capture(window, $"w360-game-page-long-stat-label-{theme}");
            window.Width = 1280;
            Settle();
            vm.BackCommand.Execute(null);
            Settle();
            vm.BackCommand.Execute(null);
            vm.OpenGameCommand.Execute(dota);

            vm.Overlay.ShowStarting(dota, "Starting Dota 2…");
            Capture(window, $"overlay-starting-{theme}");
            vm.Overlay.ShowError(dota, "Steam couldn't start Dota 2.", canOpenLauncher: true);
            Capture(window, $"overlay-error-{theme}");

            var witcher = Tile(SourceId.Gog, "1207658924", "The Witcher", @"C:\GOG Games\Witcher", SourceProbe.NotInstalled);
            vm.OpenGameCommand.Execute(witcher);
            vm.Overlay.ShowConfirm(witcher, @"C:\GOG Games\Witcher\System\witcher.exe");
            Capture(window, $"overlay-confirm-{theme}");

            // A small window with large text and a long path: the body scrolls, and Run it and Close stay
            // on screen and reachable by keyboard.
            vm.AccessibleMode = true;
            vm.SetUiScaleCommand.Execute(175);
            vm.Overlay.ShowConfirm(witcher, @"C:\GOG Games\The Witcher Enhanced Edition Director's Cut\System\Binaries\Release\x64\Launchers\Shipping\witcher.exe");
            window.Width = 360;
            window.Height = 400;
            Settle();
            AssertOverlayActionsOnScreen(window, expectStacked: true);
            window.FindControl<ScrollViewer>("OverlayBody")!.Offset = default;
            Settle();
            Capture(window, $"w360-h400-overlay-confirm-{theme}");
            // A little taller: room for the heading and three lines, so the actions stay pinned.
            window.Height = 560;
            Settle();
            AssertOverlayActionsOnScreen(window, expectStacked: false);
            Capture(window, $"w360-h560-overlay-confirm-{theme}");
            window.Height = 400;
            vm.Overlay.ShowError(witcher, string.Join(" ", Enumerable.Repeat("GOG Galaxy couldn't start the game because something went wrong.", 6)), canOpenLauncher: true);
            Settle();
            AssertOverlayActionsOnScreen(window, expectStacked: true);
            window.FindControl<ScrollViewer>("OverlayBody")!.Offset = default;
            Settle();
            Capture(window, $"w360-h400-overlay-error-{theme}");
            // Room again: the actions go back to the pinned row.
            window.Width = 1280;
            window.Height = 800;
            Settle();
            AssertOverlayActionsOnScreen(window, expectStacked: false);
            vm.Overlay.Hide();
            vm.SetUiScaleCommand.Execute(125);
            vm.AccessibleMode = false;
            window.Width = 1280;
            window.Height = 800;
            Settle();
            vm.Overlay.ShowConfirm(witcher, @"C:\GOG Games\Witcher\System\witcher.exe");

            var diablo = Tile(SourceId.BattleNet, "fen", "Diablo IV", @"C:\Program Files (x86)\Diablo IV", new SourceProbe(true, null, @"C:\Program Files (x86)\Battle.net\Battle.net.exe"));
            vm.OpenGameCommand.Execute(diablo);
            vm.Overlay.ShowWaiting(diablo, "Opening Diablo IV in Battle.net",
                "Battle.net needs one more click. Press Play in Battle.net to start the game (it may update first). Omnishelf starts counting playtime when the game opens.");
            Settle();
            Assert.Equal("Close", (window.FocusManager!.GetFocusedElement() as Button)?.Content);
            Capture(window, $"overlay-waiting-{theme}");
            window.Width = 360;
            Settle();
            Capture(window, $"narrow-overlay-waiting-{theme}");
            vm.Overlay.Hide();
            Settle();
            Capture(window, $"narrow-game-page-{theme}");
            window.Width = 1280;
            Settle();

            vm.BackCommand.Execute(null);
            Assert.False(vm.Overlay.IsVisible);
            vm.BackCommand.Execute(null);
            Assert.False(vm.IsDetailOpen);
            ShowVr(vm, window, theme);
            window.Close();
            // Every control a keyboard or screen reader reaches has a name it can say, in every state above.
            Assert.Empty(Unnamed);
        }
    }

    /// <summary>
    /// VR: Steam's flags give a VR or VR ONLY badge; the VR section lists them with Start
    /// SteamVR; a VR-only game's Play says Play in VR; one that plays either way gets a Play in VR button; TV Home
    /// has an Apps row with Steam Big Picture and SteamVR, and a VR tab.
    /// </summary>
    private static void ShowVr(LibraryViewModel vm, MainWindow window, ThemeVariant theme)
    {
        var steamProbe = new SourceProbe(true, @"C:\Steam", @"C:\Steam\steam.exe");
        GameTileViewModel Vr(string id, string title, string? vr, uint tint, bool installed = true)
        {
            var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
            var extra = vr is null ? null : new Dictionary<string, string> { [VrExtra.Key] = vr };
            var game = new DetectedGame(SourceId.Steam, id, title, installed ? @"C:\Steam\steamapps\common\" + title : null, extra) { IsInstalled = installed, LastPlayed = installed ? DateTimeOffset.Now.AddDays(-int.Parse(id[^1..], System.Globalization.CultureInfo.InvariantCulture)) : null };
            return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, steamProbe, [game], null, TimeSpan.Zero, [])) { Cover = Art(320, 480, tint) };
        }

        var alyx = Vr("546560", "Half-Life: Alyx", VrExtra.Only, 0xFF5A3B22);
        var nms = Vr("275850", "No Man's Sky", VrExtra.Optional, 0xFF22405E);
        var beat = Vr("620981", "Beat Saber", VrExtra.Only, 0xFF7A2B55);
        var acc = Vr("805552", "Assetto Corsa Competizione", VrExtra.Optional, 0xFF2F5A2A);
        var owned = Vr("617833", "Elite Dangerous", VrExtra.Optional, 0xFF444444, installed: false);
        var flat = Vr("413150", "Stardew Valley", null, 0xFF3F7F3F);
        var dota = Vr("570", "Dota 2", null, 0xFF8E2C2C);
        var all = new[] { dota, alyx, nms, flat, beat, acc, owned };
        vm.ShowTiles(all, [dota, alyx, nms]);
        vm.PreviewSteamVr = true;
        vm.PreviewResults([alyx.Result with { Games = [.. all.Select(t => t.Game)] }]);
        Assert.True(vm.HasVr);
        Assert.Equal(5, vm.VrCount);
        Assert.True(vm.HasSteam);
        Assert.True(vm.HasSteamVr);
        Assert.Equal("Play in VR", alyx.PlayLabel);
        Assert.True(nms.CanPlayInVr);
        Assert.False(alyx.CanPlayInVr);
        Assert.Contains("VR only", alyx.AccessibleName, StringComparison.Ordinal);

        vm.ShowSectionCommand.Execute(LibrarySection.Vr);
        Settle();
        Assert.True(vm.ShowVrHeader);
        Assert.Equal("VR · 5", vm.WallHeading);
        Assert.Equal("Elite Dangerous", vm.AllGames[^1].Title); // not installed: after the installed ones
        Assert.Equal(5, vm.AllGames.Count);
        Capture(window, $"vr-section-{theme}");
        window.Width = 360;
        Settle();
        Capture(window, $"w360-vr-section-{theme}");
        window.Width = 1280;

        vm.OpenGameCommand.Execute(alyx);
        Settle();
        Capture(window, $"vr-only-page-{theme}");
        window.Width = 360;
        Settle();
        Capture(window, $"w360-vr-only-page-{theme}");
        window.Width = 1280;
        vm.BackCommand.Execute(null);

        vm.OpenGameCommand.Execute(nms);
        Settle();
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("page-vr") && b.IsEffectivelyVisible);
        Assert.Equal("Play in VR", Assert.IsType<GamePageViewModel>(vm.Page).Menu[0].Header);
        Assert.False(window.FindControl<Button>("PageVrRow")!.IsEffectivelyVisible);
        Capture(window, $"vr-optional-page-{theme}");
        window.Width = 360;
        Settle();
        // Narrow: Play in VR moves to its own row under Play, favourite and More.
        Assert.True(window.FindControl<Button>("PageVrRow")!.IsEffectivelyVisible);
        Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("page-vr") && b.IsEffectivelyVisible);
        Capture(window, $"w360-vr-optional-page-{theme}");
        window.Width = 1280;

        // Play in VR: SteamVR opens first; the overlay says so (and that SteamVR, not Omnishelf, reports a missing headset).
        vm.Overlay.ShowStartingVr(nms);
        Settle();
        Capture(window, $"vr-overlay-{theme}");
        vm.Overlay.Hide();
        vm.BackCommand.Execute(null);
        vm.ShowSectionCommand.Execute(LibrarySection.Library);
        Settle();
        Capture(window, $"vr-wall-{theme}");

        // TV: the VR tab after Favourites, and Home's Apps row.
        vm.IsTvMode = true;
        window.Width = 1920;
        window.Height = 1080;
        Settle();
        Assert.True(vm.IsTvMode);
        Assert.Equal([TvTab.Home, TvTab.Library, TvTab.Favourites, TvTab.Vr, TvTab.Explore, TvTab.NotInstalled, TvTab.Search, TvTab.Settings], vm.TvTabs);
        Assert.True(vm.ShowAppsRow);
        var apps = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("app-card") && b.IsEffectivelyVisible).ToList();
        Assert.Equal(2, apps.Count);
        Assert.True(apps[0].Focus(NavigationMethod.Directional));
        Settle();
        Assert.Equal("OPEN", vm.PlayHintLabel);
        Capture(window, $"tv-apps-{theme}");
        vm.TvTab = TvTab.Vr;
        Settle();
        // The first cover is VR only: A says PLAY IN VR, as its page does. Up reaches Start SteamVR.
        var firstCover = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("cover") && b.IsEffectivelyVisible && b.DataContext is GameTileViewModel);
        Assert.True(firstCover.Focus(NavigationMethod.Directional));
        Settle();
        Assert.Equal(VrSupport.Only, ((GameTileViewModel)firstCover.DataContext!).Vr);
        Assert.Equal("PLAY IN VR", vm.PlayHintLabel);
        Capture(window, $"tv-vr-{theme}");
        window.OnPad(PadButton.Up);
        Settle();
        var up = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
        Assert.Contains("start-steamvr", up.Classes);
        Assert.True(up.Bounds.Height >= 56);
        Assert.Equal("OPEN", vm.PlayHintLabel);
        Capture(window, $"tv-vr-start-{theme}");
        vm.TvTab = TvTab.Home;
        vm.IsTvMode = false;
        window.Width = 1280;
        window.Height = 800;
        Settle();
        Assert.False(vm.IsTvMode);
    }

    /// <summary>Test art: a solid colour with a white centre stripe, so a stretched or off-centre crop is visible.</summary>
    private static WriteableBitmap Art(int width, int height, uint argb)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = bitmap.Lock();
        var pixels = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = Math.Abs(x - (width / 2)) < width / 40 ? unchecked((int)0xFFFFFFFF) : unchecked((int)argb);
            }
        }

        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        return bitmap;
    }

    /// <summary>Let layout, bindings and the 150 ms cover fade finish before a capture.</summary>
    /// <summary>Runs the UI queue until the task is done (its continuations come back to the UI thread).</summary>
    private static void Finish(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Assert.True(task.IsCompletedSuccessfully);
    }

    private static bool TvSetupHas(Window window, Visual v) =>
        window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TvSetup").IsVisualAncestorOf(v);

    private sealed class FakePower : IConsolePower
    {
        public bool Works { get; set; } = true;

        public int Sleeps { get; private set; }

        public int Restarts { get; private set; }

        public int ShutDowns { get; private set; }

        public List<SettingsPage> Opened { get; } = [];

        public bool Sleep()
        {
            Sleeps++;
            return Works;
        }

        public bool Restart()
        {
            Restarts++;
            return Works;
        }

        public bool ShutDown()
        {
            ShutDowns++;
            return Works;
        }

        public bool OpenSettings(SettingsPage page)
        {
            Opened.Add(page);
            return Works;
        }
    }

    /// <summary>
    /// The launch overlay's heading shows, and every visible action can take focus and is then inside the
    /// window (pinned below the text, or scrolled into view after it when there's too little room).
    /// </summary>
    private static void AssertOverlayActionsOnScreen(MainWindow window, bool expectStacked)
    {
        Assert.Equal(expectStacked, window.FindControl<StackPanel>("OverlayStackedActions")!.IsVisible);
        var heading = window.FindControl<StackPanel>("OverlayText")!.Children[0];
        var top = heading.TranslatePoint(new Point(0, 0), window)!.Value;
        var sv = window.FindControl<ScrollViewer>("OverlayBody")!;
        Assert.True(top.Y >= 0 && top.Y + heading.Bounds.Height <= window.Bounds.Height, $"heading off screen at {top}; body {sv.Bounds} offset {sv.Offset} extent {sv.Extent} dialog {window.FindControl<Border>("LaunchDialog")!.Bounds} win {window.Bounds}");
        if (expectStacked)
        {
            // Focus starts on the text, so the reason is read first.
            Assert.Same(window.FindControl<ScrollViewer>("OverlayBody"), window.FocusManager!.GetFocusedElement());
        }

        var holder = expectStacked ? (Panel)window.FindControl<StackPanel>("OverlayStackedActions")! : window.FindControl<WrapPanel>("OverlayActions")!;
        var actions = holder.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
        Assert.NotEmpty(actions);
        foreach (var button in actions)
        {
            var name = button.Name ?? button.Content?.ToString() ?? "button";
            Assert.True(button.Focus(NavigationMethod.Tab), $"{name} can't take focus");
            Settle();
            var at = button.TranslatePoint(new Point(0, 0), window)!.Value;
            Assert.True(at.X >= 0 && at.Y >= 0, $"{name} starts off screen at {at}");
            Assert.True(at.X + button.Bounds.Width <= window.Bounds.Width + 0.5, $"{name} runs off the right edge");
            Assert.True(at.Y + button.Bounds.Height <= window.Bounds.Height + 0.5, $"{name} runs off the bottom edge");
        }
    }

    /// <summary>
    /// The average number of styles each control in the window is matched against (Avalonia keeps one entry
    /// per style per control). Reads Avalonia's internals: if an Avalonia update renames them, update this.
    /// </summary>
    private static double StylesTriedPerControl(Avalonia.Controls.Window window)
    {
        var values = typeof(AvaloniaObject).GetField("_values", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var controls = 0;
        var tried = 0;
        foreach (var c in window.GetVisualDescendants().OfType<StyledElement>().Prepend(window))
        {
            var store = values.GetValue(c)!;
            var frames = (System.Collections.ICollection)store.GetType().GetField("_frames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(store)!;
            controls++;
            tried += frames.Count;
        }

        return (double)tried / controls;
    }

    /// <summary>Runs the window until the wall has every tile: a search rests for a moment before it changes many.</summary>
    private static void WaitForWall(LibraryViewModel vm)
    {
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (vm.IsWallFilling)
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(30), "The wall never finished filling.");
            Thread.Sleep(10);

            // A real turn of the message loop: RunJobs alone doesn't fire timers.
            var turn = new Avalonia.Threading.DispatcherFrame();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => turn.Continue = false, Avalonia.Threading.DispatcherPriority.Background);
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(turn);
        }

        Settle();
    }

    private static void Settle()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>What each launcher reports on a start screen preview: Steam 27, Epic 21, GOG 1, the rest still reading.</summary>
    private static List<SourceResult> ScanPreview()
    {
        var counts = new Dictionary<SourceId, int> { [SourceId.Steam] = 27, [SourceId.Epic] = 21, [SourceId.Gog] = 1, [SourceId.Ubisoft] = 2 };
        var sources = AllSources.Create().OrderBy(s => counts.ContainsKey(s.Id) ? 0 : 1).ThenBy(s => s.Id == SourceId.Steam ? 0 : s.Id == SourceId.Epic ? 1 : s.Id == SourceId.Gog ? 2 : 3).ToList();
        return [.. sources.Select(s =>
        {
            var n = counts.GetValueOrDefault(s.Id);
            var games = Enumerable.Range(0, n).Select(i => new DetectedGame(s.Id, $"g{i}", $"Game {i}", null)).ToList();
            return new SourceResult(s, n > 0 ? SourceStatus.Ok : SourceStatus.NotInstalled, SourceProbe.NotInstalled, games, null, TimeSpan.Zero, []);
        })];
    }

    private static GameTileViewModel Tile(SourceId id, string externalId, string title, string path, SourceProbe probe, DateTimeOffset? lastPlayed = null, bool installed = true)
    {
        var source = AllSources.Create().First(s => s.Id == id);
        var game = new DetectedGame(id, externalId, title, installed ? path : null) { LastPlayed = lastPlayed, IsInstalled = installed };
        return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, probe, [game], null, TimeSpan.Zero, []));
    }

    [Fact]
    public void Explore_says_never_played_only_when_the_launcher_shares_playtime()
    {
        static GameTileViewModel WithTime(GameTileViewModel t, int? minutes)
        {
            t.Update(t.Game with { PlaytimeMinutes = minutes }, t.Result, null);
            return t;
        }

        var played = WithTime(Tile(SourceId.Steam, "1", "Played", @"C:\Games\1", SourceProbe.NotInstalled), 600);
        var unplayed = Tile(SourceId.Steam, "2", "Unplayed", @"C:\Games\2", SourceProbe.NotInstalled);
        var opened = Tile(SourceId.Steam, "3", "Opened", @"C:\Games\3", SourceProbe.NotInstalled, DateTimeOffset.Now.AddDays(-90));
        var shortTry = WithTime(Tile(SourceId.Steam, "4", "Short", @"C:\Games\4", SourceProbe.NotInstalled), 20);
        var ubisoft = Tile(SourceId.Ubisoft, "5", "Unknown", @"C:\Games\5", SourceProbe.NotInstalled);
        var shares = LibraryViewModel.SharesPlaytime([played, unplayed, opened, shortTry, ubisoft]);
        string Status(GameTileViewModel t) => new BacklogPickViewModel(t, new BacklogPick(LibraryViewModel.Owned(t, null, shares), 1, [])).Status;

        Assert.Equal([SourceId.Steam], shares);
        Assert.Equal("Installed, never played", Status(unplayed));
        Assert.Equal("Installed, no playtime yet", Status(opened));
        Assert.Equal("Played only 20\u00A0min", Status(shortTry).Replace("20 min", "20\u00A0min", StringComparison.Ordinal));
        Assert.Equal("Installed, playtime unknown", Status(ubisoft));
        var dated = Tile(SourceId.Ubisoft, "6", "Dated", @"C:\Games\6", SourceProbe.NotInstalled, new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal("Last played 1 May 2026", Status(dated));

        // Merged copies count together: the other store's time is the game's, and one unknown copy makes it unknown.
        unplayed.SetAlternates([shortTry]);
        Assert.Equal(TimeSpan.FromMinutes(20), LibraryViewModel.Owned(unplayed, null, shares).Played);
        unplayed.SetAlternates([ubisoft]);
        Assert.Equal("Installed, playtime unknown", Status(unplayed));
    }

    /// <summary>A recommender result like a real library's, on the Explore page (no covers: placeholders show).</summary>
    private static void ShowExploreResult(LibraryViewModel vm)
    {
        static ExploreGame G(long id, string name, string[] genres, string[] themes, string[] devs, double rating, int ratings, int year) =>
            new(id, name, name.ToLowerInvariant().Replace(' ', '-'), null, genres, themes, ["Single player"], devs, rating, ratings, new DateOnly(year, 3, 1));

        var hades = G(1, "Hades", ["Role-playing (RPG)", "Indie"], ["Action", "Fantasy"], ["Supergiant Games"], 93, 800, 2020);
        var similar = new[]
        {
            G(10, "Dead Cells", ["Platform", "Indie"], ["Action"], ["Motion Twin"], 88, 300, 2018),
            G(11, "Pyre", ["Role-playing (RPG)", "Indie"], ["Fantasy"], ["Supergiant Games"], 82, 120, 2017),
            G(12, "Children of Morta", ["Role-playing (RPG)", "Indie"], ["Action", "Fantasy"], ["Dead Mage"], 79, 90, 2019),
            G(13, "A Very Long Suggested Game Title That Has To Be Trimmed Somewhere", ["Adventure"], ["Fantasy"], ["Studio"], 70, 10, 2024),
        };
        var tiles = vm.AllGames.Take(2).ToList();
        var owned = new List<OwnedGame>
        {
            new("hades", "Hades", TimeSpan.FromHours(120), DateTimeOffset.Now.AddDays(-2), false, new ExploreInfo(hades, similar)),
            // A third played game, so there's a taste profile and the cards show their match.
            new("bastion", "Bastion", TimeSpan.FromHours(15), DateTimeOffset.Now.AddDays(-40), false,
                new ExploreInfo(G(2, "Bastion", ["Role-playing (RPG)", "Indie"], ["Action", "Fantasy"], ["Supergiant Games"], 87, 400, 2011), [])),
        };
        owned.AddRange(tiles.Select((t, i) => new OwnedGame(LibraryViewModel.OwnedKey(t), t.Title, TimeSpan.FromMinutes(i * 20), null, false,
            new ExploreInfo(G(100 + i, t.Title, ["Role-playing (RPG)"], ["Fantasy"], ["Other"], 85, 200, 2015), []))
        {
            // One game from a launcher that doesn't share its playtime.
            PlaytimeKnown = i > 0,
        }));
        var result = Recommender.Recommend(owned, new HashSet<long>(), DateTimeOffset.Now);
        Assert.NotEmpty(result.Backlog);
        vm.ShowRecommendations(result, key => tiles.FirstOrDefault(t => LibraryViewModel.OwnedKey(t) == key), owned, DateTimeOffset.Now);
    }

    /// <summary>New and Upcoming lists as the proxy would send them (Hades is owned, so it never shows).</summary>
    private static void ShowDiscoverLists(LibraryViewModel vm)
    {
        static DiscoverGame D(long id, string name, string[] genres, DateOnly? released, int hypes, DatePrecision precision, string[]? themes = null) =>
            new(new ExploreGame(id, name, name.ToLowerInvariant().Replace(' ', '-'), null, genres, themes ?? [], [], [], null, 0, released), hypes, precision);

        vm.SetDiscoverList(DiscoverKind.Upcoming, null,
        [
            D(1, "Hades", ["Role-playing (RPG)"], new DateOnly(2028, 1, 1), 9000, DatePrecision.Day),
            D(500, "Starfall Tactics", ["Strategy", "Role-playing (RPG)"], new DateOnly(2028, 2, 14), 1240, DatePrecision.Day, ["Action"]),
            D(503, "Ember Depths", ["Role-playing (RPG)", "Indie"], new DateOnly(2028, 3, 9), 420, DatePrecision.Day, ["Action", "Fantasy"]),
            D(501, "Quiet Harbour", ["Adventure"], new DateOnly(2028, 1, 1), 1, DatePrecision.Year),
            D(502, "Untitled Sequel", ["Shooter"], null, 0, DatePrecision.Year),
        ]);
        vm.SetDiscoverList(DiscoverKind.New, null,
        [
            D(510, "Brightwater", ["Simulator", "Indie"], new DateOnly(2025, 11, 2), 310, DatePrecision.Day),
            D(511, "Grid Tactics", ["Strategy"], new DateOnly(2025, 11, 2), 95, DatePrecision.Day),
        ]);
    }

    private static void CaptureTopLevel(Avalonia.Visual inside, string name)
    {
        var top = Avalonia.Controls.TopLevel.GetTopLevel(inside);
        Assert.NotNull(top);
        Save(top!.CaptureRenderedFrame(), name);
    }

    private static void Capture(Avalonia.Controls.Window window, string name)
    {
        Save(window.CaptureRenderedFrame(), name);
        Unnamed.UnionWith(UnnamedControls(window).Select(c => $"{name}: {c}"));
    }

    /// <summary>Every control a keyboard or screen reader can reach, without a name a screen reader can say.</summary>
    internal static readonly HashSet<string> Unnamed = [];

    internal static IEnumerable<string> UnnamedControls(Avalonia.Visual root)
    {
        foreach (var c in root.GetVisualDescendants().OfType<Control>())
        {
            if (c.TemplatedParent is not null || !c.IsEffectivelyVisible || !c.Focusable
                || c is not (Button or ToggleButton or TextBox or ComboBox or ListBoxItem or Slider or ToggleSwitch or MenuItem or HyperlinkButton or ListBox))
            {
                continue;
            }

            var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(c);
            // A name to say: words, not a shortcut key or a symbol ("F11", "+  Add a game…").
            if (peer.GetName()?.Trim() is not { Length: > 0 } spoken || !char.IsLetter(spoken[0]) || System.Text.RegularExpressions.Regex.IsMatch(spoken, @"^F\d+$"))
            {
                yield return $"{c.GetType().Name} {string.Join('.', c.Classes)} in {c.GetVisualParent()?.GetType().Name}.{string.Join('.', (c.GetVisualParent() as Control)?.Classes ?? [])}";
            }
        }
    }

    private static void Save(Bitmap? frame, string name)
    {
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("OMNISHELF_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
#pragma warning disable CS0618 // The replacement overload's options type isn't needed for a review PNG.
            frame!.Save(Path.Combine(folder, name + ".png"));
#pragma warning restore CS0618
        }

        // Freed here, not by the finalizer: a frame finalized while Skia draws the next one can crash the run.
        frame!.Dispose();
    }
}
