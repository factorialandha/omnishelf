using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Omnishelf.App.Input;
using Omnishelf.App.Services;
using Omnishelf.App.ViewModels;

using Omnishelf.App.Resources;

namespace Omnishelf.App.Views;

public sealed partial class MainWindow : Window
{
    /// <summary>Below this width the header stacks and padding shrinks (styles on Window.narrow).</summary>
    internal const double NarrowWidth = 720;

    /// <summary>Below this width (down to the 360 px minimum) search gets its own row and Sort shows just its icon.</summary>
    internal const double CompactWidth = 520;

    // Settings list: Up and Down move through the groups (one tab stop). On desktop the group opens as it
    // gets focus, like tabs; below 720 px Enter opens it.
    private void OnSettingsRowsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down) || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var rows = SettingsRows.Children.OfType<Button>().ToList();
        var at = rows.FindIndex(b => b.IsFocused);
        if (at < 0)
        {
            return;
        }

        var next = rows[Math.Clamp(at + (e.Key == Key.Down ? 1 : -1), 0, rows.Count - 1)];
        next.Focus(NavigationMethod.Directional);
        if (DataContext is LibraryViewModel { IsNarrowLayout: false } && next.Command?.CanExecute(next.CommandParameter) == true)
        {
            next.Command.Execute(next.CommandParameter);
        }

        e.Handled = true;
    }

    // The Settings theme, except in TV mode, which is dark in either theme; high contrast picks its twin.
    private void ApplyTheme(LibraryViewModel vm)
    {
        var variant = Classes.Contains("tv") ? ThemeVariant.Dark : vm.ThemeVariant;
        if (vm.UseHighContrast && variant == ThemeVariant.Default)
        {
            // "Match Windows": the app's own theme, which follows Windows.
            variant = Omnishelf.App.Theme.ContrastThemes.IsDark(Application.Current?.ActualThemeVariant) ? ThemeVariant.Dark : ThemeVariant.Light;
        }

        RequestedThemeVariant = Omnishelf.App.Theme.ContrastThemes.For(variant, vm.UseHighContrast);
        Classes.Set("high-contrast", vm.UseHighContrast);
    }

    // Accessibility display mode: size, bold focus and less motion. Theme and contrast go through ApplyTheme.
    private void ApplyAccessibility(LibraryViewModel vm)
    {
        var scale = vm.EffectiveUiScale;
        ScaleRoot.LayoutTransform = scale == 1.0 ? null : new Avalonia.Media.ScaleTransform(scale, scale);
        Classes.Set("scaled", scale > 1.0);
        Classes.Set("strong-focus", vm.UseStrongFocus);
        Classes.Set("reduce-motion", vm.UseReducedMotion);
        UpdateWidthClasses(ClientSize.Width);
    }

    // Narrow and compact go by the width the content gets, so a bigger size reaches the narrow layout sooner.
    private void UpdateWidthClasses(double windowWidth)
    {
        if (windowWidth <= 0)
        {
            return;
        }

        var width = windowWidth / ((DataContext as LibraryViewModel)?.EffectiveUiScale ?? 1.0);
        Classes.Set("narrow", width < NarrowWidth);
        if (DataContext is LibraryViewModel sized)
        {
            sized.IsNarrowLayout = width < NarrowWidth;
        }

        Classes.Set("compact", width < CompactWidth);
    }

    // Windows contrast theme and "Animation effects": read at start and whenever Windows says they changed.
    private static void ReadWindowsAccessibility(LibraryViewModel vm)
    {
        vm.WindowsHighContrast = Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == Avalonia.Platform.ColorContrastPreference.High;
        vm.WindowsReducedMotion = Motion.Reduced;
    }

    private IInputElement? returnFocus;

    /// <summary>What had focus before the launch overlay opened, given back when it closes.</summary>
    private IInputElement? overlayReturnFocus;

    // The window state before TV mode, restored when it ends.
    private WindowState stateBeforeTv = WindowState.Normal;

    // The last place and size while the window was neither maximised nor full screen: what is saved.
    private PixelPoint normalPosition;
    private Size normalSize;

    // The last game tile that had focus. When the rows change, a tile that moved (its container is
    // re-parented) loses focus; it gets it back so keyboard users keep their place.
    private GameTileViewModel? focusedTile;

    // A controller, read only while TV mode is on and the window is active.
    private readonly XInputGamepad gamepad = new();

    // TV mode, a game in front: holding View + Menu brings Omnishelf back over it.
    private readonly ComeBackWatch comeBackWatch = new();
    private readonly Services.ComeBackShortcut? comeBack;

    // TV mode: hands a game Omnishelf started the foreground, and brings Omnishelf back when it closes.
    private readonly Services.GameToFront? toFront;
    private readonly DispatcherTimer toFrontTimer = new() { Interval = Services.GameToFront.Interval };

    public MainWindow()
    {
        InitializeComponent();
        LaunchDialog.LayoutUpdated += (_, _) => UpdateOverlayLayout();
        Classes.Set("reduce-motion", Motion.Reduced);
        if (Application.Current?.PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += (_, _) =>
            {
                if (DataContext is LibraryViewModel changed)
                {
                    ReadWindowsAccessibility(changed);
                    // Windows went light or dark: a high-contrast "Match Windows" theme follows once the app has.
                    Dispatcher.UIThread.Post(() => ApplyTheme(changed));
                }
            };
        }
        if (OperatingSystem.IsWindows())
        {
            toFront = new Services.GameToFront(new Services.WindowsForegroundAccess(), TimeProvider.System, () => TryGetPlatformHandle()?.Handle ?? 0);
            toFront.ComeBack += (_, _) => ComeBackFromGame();
            toFrontTimer.Tick += (_, _) =>
            {
                toFront.Tick();
                toFrontTimer.IsEnabled = toFront.IsBusy;
            };
            comeBack = new Services.ComeBackShortcut(
                new Services.WindowsComeBackAccess(),
                () => DataContext is LibraryViewModel { ComeBackShortcutOn: true },
                () => DataContext is LibraryViewModel { IsTvMode: true },
                outcome => Services.Timings.Record("come-back-" + outcome.ToString().ToLowerInvariant(), TimeSpan.Zero, 0));
        }

        comeBackWatch.Held += (_, _) => OnComeBackHeld();
        outOfSightTimer.Tick += (_, _) =>
        {
            outOfSightTimer.Stop();
            if (!IsOutOfSight || DataContext is not LibraryViewModel vm)
            {
                return;
            }

            // Not during a scan (covers for new games are on their way): look again after another wait.
            if (vm.IsScanning)
            {
                outOfSightTimer.Start();
                return;
            }

            vm.ReleaseImages();
        };

        gamepad.Pressed += (_, b) => OnPad(b);
        Activated += (_, _) =>
        {
            UpdateGamepad();
            UpdateComeBackWatch();
            if (Classes.Contains("tv"))
            {
                UpdateClock();
                clock.Start();
            }

            (DataContext as LibraryViewModel)?.OnWindowActivated();
        };
        Deactivated += (_, _) =>
        {
            // In the background (a game in front) the window does nothing: no controller polling, no clock.
            gamepad.Stop();
            clock.Stop();
            UpdateComeBackWatch();

            // A screen change waiting for Keep goes back: the user may not be able to see it.
            (DataContext as LibraryViewModel)?.OnWindowDeactivated();
        };
        Closed += (_, _) =>
        {
            // Quitting: a change waiting for Keep goes back, and "only while in TV mode" choices end with TV mode.
            (DataContext as LibraryViewModel)?.RestoreDesktopDisplay();
            resumeWatch.Stop();
            splashTimer.Stop();
            gamepad.Stop();
            comeBackWatch.Update(false);
            toFrontTimer.Stop();
            outOfSightTimer.Stop();
        };
        Opened += (_, _) => { normalPosition = Position; normalSize = ClientSize; };
        // Sign-in data a crashed or slow-to-close sign-in window left behind.
        Opened += (_, _) => _ = Task.Run(SignInWindow.DeleteLeftovers);
        PositionChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal)
            {
                normalPosition = e.Point;
            }
        };
        Closing += (_, e) =>
        {
            SavePlacement();

            // With "keep running" on, the close button hides the window; signing out or Quit still exits.
            if (!quitting && e.CloseReason == WindowCloseReason.WindowClosing && DataContext is LibraryViewModel { KeepInTray: true } vm)
            {
                e.Cancel = true;
                Hide();

                // The first time only: a Windows notification says where Omnishelf went.
                if (vm.TakeFirstCloseNotice())
                {
                    Services.TrayNotice.Show(AppUserModelId());
                }
            }
        };
        SizeChanged += (_, e) =>
        {
            UpdateWidthClasses(e.NewSize.Width);
            if (WindowState == WindowState.Normal)
            {
                normalSize = e.NewSize;
            }
        };
        SettingsRows.AddHandler(KeyDownEvent, OnSettingsRowsKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SettingsPane.ScrollChanged += (_, _) => SettingsHead.Classes.Set("scrolled", SettingsPane.Offset.Y > 0.5);
        // Preview builds: the test-server switch is fixed on. Swallow Space/Enter so the tick never flickers off.
        ArtServerCheck.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (LibraryViewModel.ArtServerFixed && e.Key is Key.Space or Key.Enter)
            {
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ArtServerCheck.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (LibraryViewModel.ArtServerFixed && e.Key is Key.Space or Key.Enter)
            {
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        LibraryScroll.ScrollChanged += (_, _) => QueueVisibleCovers();
        LibraryScroll.SizeChanged += (_, e) =>
        {
            QueueVisibleCovers();

            // Library genres: how many chips fit in two rows.
            if (DataContext is LibraryViewModel v)
            {
                v.LibraryWidth = Math.Max(0, e.NewSize.Width - LibraryScroll.Padding.Left - LibraryScroll.Padding.Right);
            }
        };
        // Explore: how many genre chips fit in two rows (less the page's side padding).
        ExplorePage.SizeChanged += (_, e) =>
        {
            if (DataContext is LibraryViewModel v)
            {
                v.ExploreWidth = Math.Max(0, e.NewSize.Width - ExplorePage.Padding.Left - ExplorePage.Padding.Right);
            }
        };
        AddHandler(KeyDownEvent, OnTileMenuKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Leaving the search box by key right after typing: the results come first, so focus lands on one of them.
        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Tab or Key.Down or Key.Enter && DataContext is LibraryViewModel searched)
            {
                searched.ShowTypedResults();
                UpdateLayout();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(ContextRequestedEvent, (_, e) =>
        {
            // A right-click opens the menu at the pointer; anything else (keyboard) at the tile.
            if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is { ContextMenu: { } menu })
            {
                menu.Placement = e.TryGetPosition(null, out Point _) ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        clock.Tick += (_, _) => UpdateClock();
        resumeWatch.Tick += (_, _) => OnResumeWatchTick();
        splashTimer.Tick += (_, _) => CheckSplash();
        resumeWatch.Start();

        // The shelf's background crossfades as focus moves; with Windows' animation effects off, it just swaps.
        var fade = Classes.Contains("reduce-motion") ? null : new Avalonia.Animation.CrossFade(TimeSpan.FromMilliseconds(200));
        ShelfBackdrop.PageTransition = fade;
        TvBackdrop.PageTransition = fade;
        ShelfContent.AddHandler(RequestBringIntoViewEvent, (_, e) => KeepShelfPadding(e.TargetObject as Visual));

        // A new width (narrow, TV, a resize) starts the shelf at its first game, unless focus is on the shelf.
        ShelfScroll.SizeChanged += (_, _) =>
        {
            if (FocusManager?.GetFocusedElement() is Visual f && ShelfContent.IsVisualAncestorOf(f))
            {
                KeepShelfPadding(f);
            }
            else
            {
                // Back to the featured game, so the caption under the ledge is for a game in view.
                ShelfScroll.Offset = default;
                if (DataContext is LibraryViewModel vm && vm.ShelfFeatured is { } featured)
                {
                    vm.ShelfFocus = featured;
                }
            }
        };

        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (DataContext is LibraryViewModel lvm)
            {
                // A suggestion isn't owned: the TV hints offer only X and B while one has focus.
                lvm.IsSuggestionFocused = e.Source is Border { DataContext: SuggestionViewModel };
                lvm.IsSignInTipFocused = e.Source is Border tip && tip.Classes.Contains("tv-signin-tip");
                lvm.IsExploreControlFocused = e.Source is Button b0 && b0.Classes.Contains("explore-control");
                lvm.IsLibraryGenreFocused = e.Source is Button gb && gb.Classes.Contains("library-genre");
                lvm.TvFocus = e.Source switch
                {
                    Button { DataContext: GameTileViewModel { IsNowPlaying: true } } np when np.Classes.Contains("shelf-featured") => TvFocusKind.NowPlaying,
                    Button { DataContext: GameTileViewModel { Vr: Core.Sources.VrSupport.Only, IsInstalled: true } } vb when vb.Classes.Contains("cover") => TvFocusKind.VrOnlyGame,
                    Button ab when ab.Classes.Contains("app-card") || ab.Classes.Contains("start-steamvr") => TvFocusKind.App,
                    _ => TvFocusKind.Other,
                };
            }

            if (e.Source is Button { DataContext: GameTileViewModel tile } b && b.Classes.Contains("cover"))
            {
                focusedTile = tile;
                (DataContext as LibraryViewModel)?.FocusTile(tile);
                if (DataContext is LibraryViewModel grid)
                {
                    // A grid cover (not the shelf's): TV names it above the hints.
                    grid.TvGridFocus = b.Classes.Contains("shelf-cover") || b.Classes.Contains("shelf-featured") ? null : tile;
                }
            }
            else if (e.Source is Control)
            {
                focusedTile = null;
                if (DataContext is LibraryViewModel other)
                {
                    other.TvGridFocus = null;
                }
            }
        });
        ActualThemeVariantChanged += (_, _) => (DataContext as LibraryViewModel)?.SetDarkTheme(Omnishelf.App.Theme.ContrastThemes.IsDark(ActualThemeVariant));
        DataContextChanged += (_, _) =>
        {
            if (DataContext is LibraryViewModel vm)
            {
                RestorePlacement(vm.SavedWindowPlacement);
                ReadWindowsAccessibility(vm);
                ApplyAccessibility(vm);
                UpdateWidthClasses(Bounds.Width);
                ApplyTheme(vm);
                vm.SetDarkTheme(Omnishelf.App.Theme.ContrastThemes.IsDark(ActualThemeVariant));
                // A screen change left in place by a crash or power cut is put back before anything shows.
                vm.WindowHandle = () => TryGetPlatformHandle()?.Handle ?? 0;
                vm.RestoreDisplayAfterCrash();
                ApplyTvMode(vm.IsTvMode);
                vm.PropertyChanged += OnViewModelChanged;
                vm.Overlay.PropertyChanged += OnOverlayChanged;
                vm.GameSessionChanged += (_, s) => OnGameSession(vm, s);
                vm.SteamPartOpened += (_, part) => OnSteamPartOpened(vm, part);
                vm.GameActiveChanged += (_, active) => OnGameActive(active);
                vm.ComeBackShortcutChanged += (_, _) => UpdateComeBackWatch();
                vm.BackToGameRequested += (_, _) => BackToGame(vm);
                // TV: picking a genre sends focus back to the first cover of the filtered grid.
                vm.LibraryGenrePicked += (_, _) =>
                {
                    if (vm.IsTvMode)
                    {
                        Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
                    }
                };
                // After layout: in the narrowest window the box only just became visible.
                vm.SearchRequested += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    SearchBox.Focus(NavigationMethod.Tab);

                    // TV Search: a controller can't type, so the on-screen keyboard comes up with the tab.
                    if (vm is { IsTvMode: true, IsTvSearchTab: true })
                    {
                        OpenKeyboard(vm, SearchBox);
                    }
                }, DispatcherPriority.Loaded);
                vm.Keyboard.Typed += (_, text) => OnKeyboardTyped(text);
                vm.Keyboard.Finished += (_, _) => OnKeyboardFinished(vm);
                vm.Keyboard.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TvKeyboardViewModel.IsOpen) && !vm.Keyboard.IsOpen)
                    {
                        keyboardTarget?.Classes.Remove("kb-target");
                        keyboardTarget = null;
                    }
                };
                vm.AddGameRequested += async (_, _) => await PickGameAsync(vm);
                vm.SignInRequested += async (_, row) => await SignInAsync(vm, row);
                // "Sign in to stores…": Settings is open on Launchers and accounts; scroll to Store accounts once laid out.
                vm.StoreAccountsRequested += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => StoreAccountsKicker.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
                vm.ChooseCoverRequested += async (_, _) => await PickCoverAsync(vm);
                vm.ExportSettingsRequested += async (_, _) => await ExportSettingsAsync(vm);
                vm.ImportSettingsRequested += async (_, _) => await ImportSettingsAsync(vm);
                vm.ReportRequested += async (_, _) => await CreateReportAsync(vm);
                // Report a problem: only https pages on the public repository, opened in the browser.
                vm.WebPageRequested += async (_, uri) =>
                {
                    if (uri.Scheme == Uri.UriSchemeHttps && uri.AbsoluteUri.StartsWith(Omnishelf.Core.PublicRepo.Url + "/", StringComparison.Ordinal))
                    {
                        await Launcher.LaunchUriAsync(uri);
                    }
                };
                vm.DesktopRequested += (_, _) => WindowState = WindowState.Minimized;
                if (vm.IsSplashShowing)
                {
                    StartSplash();
                }

                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(LibraryViewModel.IsEditing) && vm.IsEditing)
                    {
                        Dispatcher.UIThread.Post(() => EditTitleBox.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
                    }
                };
                vm.AllGames.CollectionChanged += (_, _) => { RestoreTileFocus(); QueueVisibleCovers(); };
                vm.MoreGames.CollectionChanged += (_, _) => QueueVisibleCovers();
                vm.Continue.CollectionChanged += (_, _) => RestoreTileFocus();

                // TV Explore: suggestions arrive after the tab opens, and a hidden card goes; keep focus on a card.
                vm.ExploreCards.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (vm is { IsTvMode: true, ShowExplorePage: true, IsTvPanelOpen: false }
                        && (FocusManager?.GetFocusedElement() is not Visual { IsEffectivelyVisible: true } focused || TopLevel.GetTopLevel(focused) is null))
                    {
                        FocusFirstOnPage();
                    }
                }, DispatcherPriority.Loaded);
            }
        };
    }

    /// <summary>Shift+F10 or the Menu key on a focused tile opens its menu at the tile, as on Windows.</summary>
    private void OnTileMenuKey(object? sender, KeyEventArgs e)
    {
        var menuKey = e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift);
        if (!menuKey || FocusManager?.GetFocusedElement() is not Button { ContextMenu: { } menu } tile || !tile.Classes.Contains("cover"))
        {
            return;
        }

        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Open(tile);
        e.Handled = true;
    }

    private bool restorePending;

    private void RestoreTileFocus()
    {
        if (restorePending || focusedTile is null)
        {
            return;
        }

        restorePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            restorePending = false;
            if (focusedTile is not { } tile || FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } current && TopLevel.GetTopLevel(current) is not null)
            {
                return;
            }

            LibraryScroll.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.DataContext == tile && b.Classes.Contains("cover") && b.IsEffectivelyVisible)
                ?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The page behind the overlay is disabled, so move focus into the overlay's first action.</summary>
    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is LaunchOverlayViewModel { IsVisible: false } && e.PropertyName == nameof(LaunchOverlayViewModel.IsVisible))
        {
            Dispatcher.UIThread.Post(RestoreFocusAfterOverlay, DispatcherPriority.Loaded);
            return;
        }

        if (sender is not LaunchOverlayViewModel { IsVisible: true } overlay || e.PropertyName is not (nameof(LaunchOverlayViewModel.IsVisible) or nameof(LaunchOverlayViewModel.Heading)))
        {
            return;
        }

        if (e.PropertyName == nameof(LaunchOverlayViewModel.IsVisible) && FocusManager?.GetFocusedElement() is Visual before && !LaunchDialog.IsVisualAncestorOf(before))
        {
            overlayReturnFocus = (IInputElement)before;
        }

        // A new state's text is read from its heading down.
        OverlayBody.Offset = default;

        // Decided once the overlay has its new state: Heading changes before IsWaiting is set.
        Dispatcher.UIThread.Post(() =>
        {
            if (!overlay.IsVisible)
            {
                return;
            }

            // While waiting, Enter must not cancel the wait: FocusOverlayStart starts on Close, which keeps it.
            FocusOverlayStart();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The actions row's height while pinned, to tell from the stacked layout whether pinning fits again.</summary>
    private double pinnedActionsHeight;

    /// <summary>
    /// The launch dialog keeps its actions pinned below the text while the text has room for at least three
    /// lines (or fits whole). With less room (a small window, large text) the actions move after the text,
    /// full width, into the one scroll area, so the heading and the reason always show first.
    /// </summary>
    internal void UpdateOverlayLayout()
    {
        if (!LaunchDialog.IsEffectivelyVisible || OverlayBody.Bounds.Height <= 0)
        {
            return;
        }

        var stacked = OverlayStackedActions.IsVisible;
        if (!stacked)
        {
            pinnedActionsHeight = OverlayActions.Bounds.Height + OverlayActions.Margin.Top;
        }

        var room = stacked ? OverlayBody.Bounds.Height - pinnedActionsHeight : OverlayBody.Bounds.Height;
        // The heading plus three full lines of the message below it.
        var heading = OverlayText.Children[0];
        var message = OverlayText.Children.OfType<TextBlock>().Skip(1).FirstOrDefault();
        var minimum = heading.Bounds.Height + OverlayText.Spacing + 3 * Math.Ceiling((message?.FontSize ?? 14) * 1.5);
        var stack = room < minimum && OverlayText.Bounds.Height > room + 0.5;
        if (stack == stacked)
        {
            return;
        }

        var focused = FocusManager?.GetFocusedElement() as Button;
        OverlayBody.Focusable = stack;
        var from = stack ? OverlayActions.Children : OverlayStackedActions.Children;
        var to = stack ? OverlayStackedActions.Children : OverlayActions.Children;
        var buttons = from.OfType<Button>().ToList();
        from.Clear();
        foreach (var b in buttons)
        {
            if (stack)
            {
                b.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                b.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            }
            else
            {
                b.ClearValue(Avalonia.Layout.Layoutable.HorizontalAlignmentProperty);
                b.ClearValue(ContentControl.HorizontalContentAlignmentProperty);
            }

            to.Add(b);
        }

        OverlayStackedActions.IsVisible = stack;
        OverlayActions.IsVisible = !stack;
        if (!stack)
        {
            // Back to the pinned row: the text starts from its top again.
            OverlayBody.Offset = default;
        }

        if (focused is not null && buttons.Contains(focused))
        {
            // Stacked, focus starts on the text (arrow keys scroll it; Tab reaches the actions after it),
            // so the heading and the reason show first.
            Dispatcher.UIThread.Post(() => FocusOverlayStart(), DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// The overlay's first stop: the text when the actions are stacked after it, else the first action that
    /// can be used (Close while waiting, so Enter never cancels the wait).
    /// </summary>
    private void FocusOverlayStart()
    {
        OverlayBody.Offset = default;
        if (OverlayStackedActions.IsVisible && OverlayBody.Focus(NavigationMethod.Tab))
        {
            return;
        }

        if (DataContext is LibraryViewModel { Overlay.IsWaiting: true })
        {
            OverlayClose.Focus(NavigationMethod.Tab);
            return;
        }

        LaunchDialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled)
            ?.Focus(NavigationMethod.Tab);
    }

    /// <summary>
    /// The overlay closed: focus goes back where it was before it opened. When that control is gone or now
    /// disabled (Play while the game runs), the game page's next action takes it, so focus is never lost.
    /// </summary>
    private void RestoreFocusAfterOverlay()
    {
        var back = overlayReturnFocus;
        overlayReturnFocus = null;
        if (DataContext is LibraryViewModel { Overlay.IsVisible: true })
        {
            return;
        }

        // Something outside the overlay already took focus (a click, the pad): leave it there.
        if (FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } now && now is IInputElement { IsEffectivelyEnabled: true }
            && !LaunchDialog.IsVisualAncestorOf(now) && TopLevel.GetTopLevel(now) is not null)
        {
            return;
        }

        if (back is Visual { IsEffectivelyVisible: true } v && back.IsEffectivelyEnabled && TopLevel.GetTopLevel(v) is not null && back.Focus(NavigationMethod.Tab))
        {
            return;
        }

        if (DataContext is LibraryViewModel { IsDetailOpen: true })
        {
            FocusPageAction();
        }
        else
        {
            FocusFirstOnPage();
        }
    }

    /// <summary>
    /// The game page's first action that can take focus: Play, or More and then Back when Play is disabled
    /// (the game is starting or running).
    /// </summary>
    internal bool FocusPageAction() =>
        PlayButton.Focus(NavigationMethod.Tab) || PageMore.Focus(NavigationMethod.Tab) || PageBack.Focus(NavigationMethod.Tab);

    /// <summary>Opening a game page focuses Play (or the next action when Play is disabled); going back returns focus to the tile it came from.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.IsSplashShowing) && sender is LibraryViewModel { IsSplashShowing: true })
        {
            StartSplash();
        }

        if (e.PropertyName == nameof(LibraryViewModel.IsPowerConfirm) && sender is LibraryViewModel { IsPowerMenuOpen: true } confirm)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (confirm.IsPowerConfirm)
                {
                    PowerCancel.Focus(NavigationMethod.Directional);
                }
                else
                {
                    PanelButtons(confirm).FirstOrDefault()?.Focus(NavigationMethod.Directional);
                }
            }, DispatcherPriority.Loaded);
        }

        if (e.PropertyName is nameof(LibraryViewModel.IsPowerMenuOpen) or nameof(LibraryViewModel.IsTvSetupOpen) && sender is LibraryViewModel panels)
        {
            OnTvPanelChanged(panels);
        }

        if (e.PropertyName == nameof(LibraryViewModel.IsDisplayConfirmOpen) && sender is LibraryViewModel screen)
        {
            OnDisplayConfirmChanged(screen);
        }

        if (e.PropertyName is nameof(LibraryViewModel.Theme) or nameof(LibraryViewModel.UseHighContrast) && sender is LibraryViewModel themed)
        {
            ApplyTheme(themed);
            return;
        }

        if (e.PropertyName is nameof(LibraryViewModel.EffectiveUiScale) or nameof(LibraryViewModel.UseStrongFocus) or nameof(LibraryViewModel.UseReducedMotion)
            && sender is LibraryViewModel a11y)
        {
            ApplyAccessibility(a11y);
            return;
        }

        if (e.PropertyName == nameof(LibraryViewModel.IsTvMode) && sender is LibraryViewModel tv)
        {
            UpdateComeBackWatch();
            ApplyTvMode(tv.IsTvMode);
            return;
        }

        if (e.PropertyName == nameof(LibraryViewModel.TvTab) && sender is LibraryViewModel { IsTvMode: true, IsTvSearchTab: false })
        {
            Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
            return;
        }

        if (e.PropertyName != nameof(LibraryViewModel.IsDetailOpen) || sender is not LibraryViewModel vm)
        {
            return;
        }

        if (vm.IsDetailOpen)
        {
            returnFocus = FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => FocusPageAction(), DispatcherPriority.Loaded);
        }
        else if (returnFocus is { } back)
        {
            returnFocus = null;

            // The tile can be gone (the game was hidden from its page): fall back to the search box.
            Dispatcher.UIThread.Post(() =>
            {
                if (back is not Visual { IsEffectivelyVisible: true } v || TopLevel.GetTopLevel(v) is null || !back.Focus(NavigationMethod.Tab))
                {
                    SearchBox.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// Opens where the window was last closed, on whichever monitor that was, unless that place is no
    /// longer on any screen. Runs before the window is shown, so it doesn't jump.
    /// </summary>
    private void RestorePlacement(string? saved)
    {
        if (IsVisible || WindowPlacement.Parse(saved) is not { } placement
            || placement.FitTo(Screens.All.Select(s => s.WorkingArea), DesktopScaling) is null)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(placement.X, placement.Y);
        Width = placement.Width;
        Height = placement.Height;
        normalPosition = Position;
        normalSize = new Size(placement.Width, placement.Height);
        if (placement.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>The normal place and size, and whether it was maximised (before TV mode, if it is on).</summary>
    internal WindowPlacement CurrentPlacement()
    {
        var state = WindowState == WindowState.FullScreen ? stateBeforeTv : WindowState;
        var size = normalSize.Width > 0 ? normalSize : ClientSize;
        return new WindowPlacement(normalPosition.X, normalPosition.Y, Math.Max(MinWidth, size.Width), Math.Max(MinHeight, size.Height), state == WindowState.Maximized);
    }

    private void SavePlacement()
    {
        if (DataContext is LibraryViewModel vm)
        {
            vm.SaveWindowPlacement(CurrentPlacement().Format());
        }
    }

    /// <summary>TV mode: full screen with the "tv" styles (no sidebar or title bar, bigger tiles).</summary>
    /// <summary>Settings > Accounts, "Sign in": the store's own page in a sign-in window, then the import.</summary>
    private async Task SignInAsync(LibraryViewModel vm, AccountRowViewModel row)
    {
        if (vm.ProviderFor(row) is not { } provider)
        {
            await vm.FinishSignInAsync(row, null, null);
            return;
        }

        (Omnishelf.Core.Accounts.AccountImport? Import, string? Error) outcome;
        try
        {
            outcome = provider is Omnishelf.Sources.Accounts.IKeySignIn keys
                ? await new KeySignInWindow(provider, keys, row.Name).RunAsync(this)
                : await new SignInWindow(provider, row.Name).RunAsync(this);
        }
#pragma warning disable CA1031 // WebView2 missing or failing to start: say so on the row, keep the app running.
        catch (Exception)
#pragma warning restore CA1031
        {
            outcome = (null, Strings.TheSignInWindowCouldntOpen);
        }

        await vm.FinishSignInAsync(row, outcome.Import, outcome.Error);
    }

    /// <summary>"Add a game…": the Windows file picker, programs only. The view model checks the file.</summary>
    private async Task PickGameAsync(LibraryViewModel vm)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.PickTheGamesProgram,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Programs") { Patterns = ["*.exe"] }],
        });
        if (files.Count == 1 && files[0].TryGetLocalPath() is { } path)
        {
            await vm.AddGameAsync(path);
        }
        else if (files.Count == 1)
        {
            vm.StatusText = Strings.PickAFileOnThisPCsOwn;
        }
    }

    /// <summary>"Choose an image…": the picker, images only. The view model copies it as our own PNG.</summary>
    private async Task PickCoverAsync(LibraryViewModel vm)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.ChooseAnImageTitle,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }],
        });
        if (files.Count == 1)
        {
            await vm.SetEditImageAsync(files[0].TryGetLocalPath());
        }
    }

    private static readonly FilePickerFileType SettingsFileType = new("Omnishelf settings") { Patterns = ["*.json"] };

    private async Task ExportSettingsAsync(LibraryViewModel vm)
    {
        // Checked before asking where: a file that couldn't be imported is never started, and an earlier one is never touched.
        if (vm.PrepareSettingsExport() is not { } data)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.ExportSettingsTitle,
            SuggestedFileName = "Omnishelf settings.json",
            DefaultExtension = "json",
            FileTypeChoices = [SettingsFileType],
        });
        if (file is null)
        {
            return;
        }

        if (file.TryGetLocalPath() is { } path)
        {
            await vm.ExportSettingsToFileAsync(path, data);
            return;
        }

        await vm.ExportSettingsAsync(file.OpenWriteAsync, data);
    }

    private static readonly FilePickerFileType ReportFileType = new("Text file") { Patterns = ["*.txt"] };

    private async Task CreateReportAsync(LibraryViewModel vm)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.CreateDetectionReportTitle,
            SuggestedFileName = "Omnishelf detection report.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [ReportFileType],
        });
        if (file is null)
        {
            return;
        }

        await vm.WriteReportAsync(file.OpenWriteAsync, file.TryGetLocalPath());
    }

    private async Task ImportSettingsAsync(LibraryViewModel vm)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.ImportSettingsTitle,
            AllowMultiple = false,
            FileTypeFilter = [SettingsFileType],
        });
        if (files.Count != 1)
        {
            return;
        }

        await vm.ImportSettingsAsync(files[0].OpenReadAsync);
    }

    private void ApplyTvMode(bool on)
    {
        if (on == Classes.Contains("tv"))
        {
            return;
        }

        Classes.Set("tv", on);

        // TV mode is dark in either theme, like a console's home screen; the clock shows while it's on.
        if (DataContext is LibraryViewModel themedVm)
        {
            ApplyTheme(themedVm);
        }
        else
        {
            RequestedThemeVariant = on ? ThemeVariant.Dark : ThemeVariant.Default;
        }
        UpdateClock();
        if (on)
        {
            clock.Start();
        }
        else
        {
            clock.Stop();
        }

        if (on)
        {
            HideCursor();
            stateBeforeTv = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState;
            WindowState = WindowState.FullScreen;
            Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
            Dispatcher.UIThread.Post(() => (DataContext as LibraryViewModel)?.OnTvWindowReady(), DispatcherPriority.Background);
        }
        else if (WindowState == WindowState.FullScreen)
        {
            WindowState = stateBeforeTv;
        }

        if (!on)
        {
            toFront?.Stop();
            toFrontTimer.Stop();
        }

        UpdateGamepad();
    }

    /// <summary>TV mode: a game Omnishelf started is running, so its window goes in front; when it closes, Omnishelf comes back.</summary>
    private void OnGameSession(LibraryViewModel vm, Core.Tracking.PlaySession s)
    {
        if (toFront is null)
        {
            return;
        }

        if (s.State == Core.Tracking.SessionState.Running && vm.IsTvMode)
        {
            var game = s.Game;
            toFront.Start(s, () => vm.LauncherProcessIds(game));
            toFrontTimer.IsEnabled = toFront.IsBusy;
        }
        else if (s.State is Core.Tracking.SessionState.Closed or Core.Tracking.SessionState.Failed)
        {
            toFront.SessionClosed(s);
            toFrontTimer.IsEnabled = toFront.IsBusy;
        }
    }

    /// <summary>
    /// TV mode: Big Picture or SteamVR was opened from the Apps row (or the VR tab). Watched like a game: its
    /// window is handed the foreground, and once it closes Omnishelf comes back, over the desktop or Steam only.
    /// Big Picture is Steam's full-screen window; SteamVR is its status window (vrmonitor).
    /// </summary>
    private void OnSteamPartOpened(LibraryViewModel vm, Core.Launch.SteamClientPart part)
    {
        if (toFront is null || !vm.IsTvMode)
        {
            return;
        }

        if (part == Core.Launch.SteamClientPart.BigPicture)
        {
            toFront.StartApp(vm.SteamProcessIds, Core.Tracking.GameWindow.PickFullScreen, vm.SteamProcessIds);
        }
        else
        {
            toFront.StartApp(LibraryViewModel.SteamVrProcessIds, Core.Tracking.GameWindow.Pick, vm.SteamProcessIds);
        }

        toFrontTimer.IsEnabled = toFront.IsBusy;
    }

    /// <summary>The game's windows have closed: Omnishelf comes back in front, if TV mode is still on.</summary>
    private void ComeBackFromGame()
    {
        if (DataContext is not LibraryViewModel { IsTvMode: true } || toFront is null)
        {
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.FullScreen;
        }

        toFront.TakeBack();
    }

    /// <summary>
    /// Scroll the shelf so the tile being brought into view keeps the page's padding on both sides, rather than
    /// touching the window's edge: scrolling right stops with it a padding from the right, back left a padding
    /// from the left, so the featured game always returns to where it started.
    /// </summary>
    private void KeepShelfPadding(Visual? target)
    {
        var tile = target?.FindAncestorOfType<Button>(includeSelf: true);
        if (tile?.TranslatePoint(default, ShelfContent) is not { } at)
        {
            return;
        }

        var pad = ShelfScroll.Padding;
        var viewport = ShelfScroll.Viewport.Width;
        var x = ShelfScroll.Offset.X;
        var left = at.X + pad.Left - x;
        var right = left + tile.Bounds.Width;
        if (left < pad.Left)
        {
            x += left - pad.Left;
        }
        else if (right > viewport - pad.Right)
        {
            x += right - (viewport - pad.Right);
        }

        ShelfScroll.Offset = new Vector(Math.Max(0, x), 0);
    }

    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(5) };

    private void UpdateClock() => TvClock.Text = DateTime.Now.ToString("t", System.Globalization.CultureInfo.CurrentCulture);

    // ---- Console start: splash, power menu, setup checklist, cursor and resume ----------------------

    /// <summary>Where focus was before a TV panel opened, to put it back when the panel closes.</summary>
    private IInputElement? focusBeforePanel;

    private Border? OpenPanel(LibraryViewModel vm) =>
        vm.IsDisplayConfirmOpen ? DisplayConfirm : vm.IsPowerMenuOpen ? PowerMenu : vm.IsTvSetupOpen ? TvSetup : null;

    private List<Button> PanelButtons(LibraryViewModel vm) =>
        OpenPanel(vm)?.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList() ?? [];

    private void OnTvPanelChanged(LibraryViewModel vm)
    {
        if (vm.IsTvPanelOpen)
        {
            focusBeforePanel ??= FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => PanelButtons(vm).FirstOrDefault()?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
        }
        else
        {
            var back = focusBeforePanel;
            focusBeforePanel = null;
            if (!vm.IsTvMode)
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (back is Visual { IsEffectivelyVisible: true } and IInputElement e)
                {
                    e.Focus(NavigationMethod.Directional);
                }
                else
                {
                    FocusFirstOnPage();
                }
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// A controller button while the power menu or the setup checklist is open: up and down move between
    /// its buttons (and never out of it), A presses, B (or Menu, for the power menu) closes.
    /// </summary>
    private void OnPadInPanel(LibraryViewModel vm, PadButton button, IInputElement? focused)
    {
        var buttons = PanelButtons(vm);
        var at = focused is Button f ? buttons.IndexOf(f) : -1;
        if (focused is Button { Classes: var c } && c.Contains("step-volume") && button is PadButton.Left or PadButton.Right)
        {
            (button == PadButton.Left ? vm.VolumeDownCommand : vm.VolumeUpCommand).Execute(null);
            return;
        }

        // TV setup: D-pad left and right move between steps; up and down move between the step's buttons.
        if (vm.IsTvSetupOpen && !vm.IsPowerMenuOpen && !vm.IsDisplayConfirmOpen && button is PadButton.Left or PadButton.Right)
        {
            var step = button == PadButton.Left ? vm.PreviousTvSetupStepCommand : vm.NextTvSetupStepCommand;
            var before = vm.TvSetupStep;
            step.Execute(null);
            if (vm.TvSetupStep != before)
            {
                Dispatcher.UIThread.Post(() => PanelButtons(vm).FirstOrDefault()?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
            }

            return;
        }

        switch (button)
        {
            case PadButton.Up or PadButton.Left when buttons.Count > 0:
                buttons[at <= 0 ? 0 : at - 1].Focus(NavigationMethod.Directional);
                break;
            case PadButton.Down or PadButton.Right when buttons.Count > 0:
                buttons[at < 0 ? 0 : Math.Min(buttons.Count - 1, at + 1)].Focus(NavigationMethod.Directional);
                break;
            case PadButton.A when at >= 0 && buttons[at] is { IsEffectivelyEnabled: true, Command: { } command } pressed && command.CanExecute(pressed.CommandParameter):
                command.Execute(pressed.CommandParameter);
                break;
            case PadButton.B:
                vm.BackCommand.Execute(null);
                break;
            case PadButton.Menu when vm.IsPowerMenuOpen && !vm.IsDisplayConfirmOpen:
                vm.ClosePowerMenuCommand.Execute(null);
                break;
        }

        if (focused is not null && FocusManager?.GetFocusedElement() is Control now && vm.IsTvSetupOpen)
        {
            now.BringIntoView();
        }
    }

    private static readonly Cursor NoCursor = new(StandardCursorType.None);

    private bool cursorHidden;

    /// <summary>TV mode hides the pointer when a controller is used; moving the mouse brings it back.</summary>
    private void HideCursor()
    {
        if (!cursorHidden)
        {
            cursorHidden = true;
            Cursor = NoCursor;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (cursorHidden)
        {
            cursorHidden = false;
            Cursor = null;
        }
    }

    /// <summary>Longest the console splash stays up, even if the library is slow to read.</summary>
    internal static readonly TimeSpan SplashLimit = TimeSpan.FromSeconds(4);

    private readonly DispatcherTimer splashTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DateTime splashStarted;

    private void StartSplash()
    {
        splashStarted = DateTime.UtcNow;
        splashTimer.Start();
    }

    /// <summary>The splash lifts once the library has games to show (or after <see cref="SplashLimit"/>), and focus lands on the page.</summary>
    internal void CheckSplash()
    {
        if (DataContext is not LibraryViewModel vm || !vm.IsSplashShowing)
        {
            splashTimer.Stop();
            return;
        }

        if (vm.AllGames.Count > 0 || vm.HasShelf || DateTime.UtcNow - splashStarted > SplashLimit)
        {
            splashTimer.Stop();
            vm.IsSplashShowing = false;
            Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
        }
    }

    // Sleep shows up as a gap in a timer that ticks every few seconds; the wall clock keeps going while
    // the PC sleeps. After a gap, controllers are looked for again and the library is read again.
    private readonly DispatcherTimer resumeWatch = new() { Interval = TimeSpan.FromSeconds(5) };
    private DateTime lastTick = DateTime.UtcNow;

    internal static readonly TimeSpan ResumeGap = TimeSpan.FromSeconds(60);

    private void OnResumeWatchTick()
    {
        var now = DateTime.UtcNow;
        var gap = now - lastTick;
        lastTick = now;
        if (gap > ResumeGap && DataContext is LibraryViewModel vm)
        {
            OnResumed(vm);
        }
    }

    /// <summary>
    /// While a game runs the sleep watch stops too (the one exception is the 30 s game check). When the
    /// game ends the library is read again anyway, so a sleep during play needs no catching up.
    /// </summary>
    internal void OnGameActive(bool active)
    {
        UpdateComeBackWatch();
        if (active)
        {
            resumeWatch.Stop();
            splashTimer.Stop();
            return;
        }

        lastTick = DateTime.UtcNow;
        resumeWatch.Start();
    }

    internal bool ResumeWatchRunning => resumeWatch.IsEnabled;

    internal bool ComeBackWatchRunning => comeBackWatch.IsRunning;

    /// <summary>The View + Menu watch runs only with the shortcut on, in TV mode, while a game runs and Omnishelf isn't in front.</summary>
    private void UpdateComeBackWatch() =>
        comeBackWatch.Update(DataContext is LibraryViewModel vm
            && ComeBackWatch.ShouldRun(vm.ComeBackShortcutOn, vm.IsTvMode, vm.IsGameActive, IsActive));

    /// <summary>View + Menu was held over the game: Omnishelf comes back in front (only over that game; see <see cref="Services.ComeBackShortcut"/>).</summary>
    private void OnComeBackHeld()
    {
        if (comeBack is null || DataContext is not LibraryViewModel vm)
        {
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.FullScreen;
        }

        if (comeBack.Return(TryGetPlatformHandle()?.Handle ?? 0, vm.ActiveGameProcessIds()) is Services.ComeBackOutcome.Returned or Services.ComeBackOutcome.AlreadyInFront)
        {
            vm.CameBackOverGame();
            Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
        }
    }

    /// <summary>A or B on "Now playing": the running game's window is handed the foreground (allowed, since Omnishelf is in front).</summary>
    private static void BackToGame(LibraryViewModel vm)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var ids = vm.ActiveGameProcessIds();
        if (Core.Tracking.GameWindow.Pick(Platform.Windows.WindowsForeground.TopLevelWindows(), ids) is { } game)
        {
            Platform.Windows.WindowsForeground.BringForward(game.Handle);
        }
    }

    /// <summary>Back from sleep: the controller is found again, the library refreshed, and focus put back on the page.</summary>
    internal void OnResumed(LibraryViewModel vm)
    {
        vm.OnResumed();
        if (vm.IsTvMode)
        {
            gamepad.Reset();
            UpdateGamepad();
            Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
        }
    }

    private void UpdateGamepad()
    {
        if (DataContext is LibraryViewModel { IsTvMode: true } && IsActive)
        {
            gamepad.Start();
        }
        else
        {
            gamepad.Stop();
        }
    }

    /// <summary>TV mode: the first tile (on Home, the shelf's featured game), so the controller always has a place to start.</summary>
    private void FocusFirstOnPage()
    {
        // Settings: the chosen category, so up and down walk the list and right goes into its rows.
        if (DataContext is LibraryViewModel { IsTvSettingsTab: true })
        {
            SelectedTvCategory()?.Focus(NavigationMethod.Directional);
            return;
        }

        // Explore: the first suggestion card (or, with none, the first game already on the shelf).
        if (DataContext is LibraryViewModel { ShowExplorePage: true })
        {
            var card = ExplorePage.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => b.Classes.Contains("explore-card") && b.Focusable && b.IsEffectivelyVisible);
            if (card is not null)
            {
                card.Focus(NavigationMethod.Directional);
                return;
            }

            ExplorePage.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Classes.Contains("cover") && b.IsEffectivelyVisible)
                ?.Focus(NavigationMethod.Directional);
            return;
        }

        LibraryScroll.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("cover") && b.IsEffectivelyVisible)
            ?.Focus(NavigationMethod.Directional);
    }

    /// <summary>
    /// A controller button in TV mode. The D-pad moves focus like the arrow keys; A plays the focused game
    /// (or presses the focused button), View opens its page, X toggles favourite, B goes back, LB and RB switch
    /// tabs, Y changes the sort, Menu opens the power menu.
    /// </summary>
    internal void OnPad(PadButton button)
    {
        if (DataContext is not LibraryViewModel vm || !vm.IsTvMode)
        {
            return;
        }

        HideCursor();
        var focused = FocusManager?.GetFocusedElement();
        if (vm.IsTvPanelOpen)
        {
            OnPadInPanel(vm, button, focused);
            return;
        }

        if (vm.Keyboard.IsOpen && OnPadInKeyboard(vm, button))
        {
            return;
        }

        if (vm.IsTvSettingsTab && OnPadInSettings(vm, button, focused))
        {
            return;
        }

        var tile = focused is Button { DataContext: GameTileViewModel t } b && b.Classes.Contains("cover") ? t : null;
        switch (button)
        {
            case PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right:
                if (focused is not Visual { IsEffectivelyVisible: true })
                {
                    FocusFirstOnPage();
                    return;
                }

                var direction = button switch
                {
                    PadButton.Up => NavigationDirection.Up,
                    PadButton.Down => NavigationDirection.Down,
                    PadButton.Left => NavigationDirection.Left,
                    _ => NavigationDirection.Right,
                };

                var next = FocusManager?.FindNextElement(direction);
                if (button == PadButton.Up && ExploreRowAbove(focused, next) is { } row)
                {
                    row.Focus(NavigationMethod.Directional);
                    row.BringIntoView();
                    break;
                }

                // Directional, so the focus ring shows as it does for the arrow keys.
                next?.Focus(NavigationMethod.Directional);
                break;
            // A text box (TV search, a game's title): A brings up the on-screen keyboard for it.
            case PadButton.A when focused is TextBox { IsEffectivelyEnabled: true, IsReadOnly: false } box:
                OpenKeyboard(vm, box);
                break;
            // A running game (the "Now playing" card, or its cover): A goes back to it.
            case PadButton.A when tile is { IsNowPlaying: true } && !vm.Overlay.IsVisible:
                vm.BackToGameCommand.Execute(null);
                break;
            case PadButton.A when tile is not null && !vm.Overlay.IsVisible:
                vm.PlayCommand.Execute(tile);
                break;
            case PadButton.A when focused is Button { IsEffectivelyEnabled: true, Command: { } command } pressed && command.CanExecute(pressed.CommandParameter):
                command.Execute(pressed.CommandParameter);
                break;
            case PadButton.View when tile is not null:
                vm.OpenGameCommand.Execute(tile);
                break;
            // Explore: X hides the focused suggestion, or brings it back while its Undo shows.
            // TV Home: X hides the sign-in tip for good, and focus goes back to the page.
            case PadButton.X when focused is Border tipCard && tipCard.Classes.Contains("tv-signin-tip"):
                vm.HideSignInTipCommand.Execute(null);
                FocusFirstOnPage();
                break;
            case PadButton.X when focused is Border { DataContext: SuggestionViewModel card }:
                if (card.IsDismissed)
                {
                    vm.UndoDismissCommand.Execute(card);
                }
                else
                {
                    vm.DismissSuggestionCommand.Execute(card);
                }

                break;
            // Explore: Y marks the focused suggestion "I own this" (Explore has no Sort, so Y is free there).
            // Y again on its confirm card undoes it, like X for Not interested.
            case PadButton.Y when focused is Border { DataContext: SuggestionViewModel owned }:
                if (owned.IsDismissed && owned.IsMarkedOwned)
                {
                    vm.UndoDismissCommand.Execute(owned);
                }
                else if (!owned.IsDismissed)
                {
                    vm.MarkSuggestionOwnedCommand.Execute(owned);
                }

                break;
            // On the view switch or a genre chip, Y flips New and Upcoming between best match and most followed.
            case PadButton.Y when focused is Button { Classes: var yc } && yc.Contains("explore-control") && vm.ShowOrder:
                vm.ToggleExploreOrderCommand.Execute(null);
                break;
            case PadButton.X when (tile ?? vm.Selected) is { } fav:
                vm.ToggleFavouriteCommand.Execute(fav);
                break;
            case PadButton.B:
                vm.BackCommand.Execute(null);
                break;
            case PadButton.LB when !vm.Overlay.IsVisible:
                vm.PreviousTvTabCommand.Execute(null);
                break;
            case PadButton.RB when !vm.Overlay.IsVisible:
                vm.NextTvTabCommand.Execute(null);
                break;
            case PadButton.Y when vm.ShowGames:
                vm.NextSortCommand.Execute(null);
                break;
            case PadButton.Menu:
                vm.OpenPowerMenuCommand.Execute(null);
                break;
        }
    }

    // ---- TV keyboard ----------------------------------------------------------------------------

    /// <summary>The text box the TV keyboard types into; focus stays in it, so a physical keyboard still works.</summary>
    private TextBox? keyboardTarget;

    internal void OpenKeyboard(LibraryViewModel vm, TextBox box)
    {
        keyboardTarget?.Classes.Remove("kb-target");
        keyboardTarget = box;
        box.Classes.Add("kb-target");
        vm.Keyboard.Open(box.Text ?? "", box.MaxLength);
        if (!box.IsFocused)
        {
            box.Focus(NavigationMethod.Directional);
        }

        box.CaretIndex = box.Text?.Length ?? 0;
    }

    private void OnKeyboardTyped(string text)
    {
        if (keyboardTarget is { } box)
        {
            // Through the box, so its binding (the search text) updates and the results filter as you type.
            box.Text = text;
            box.CaretIndex = text.Length;
        }
    }

    /// <summary>Done (the key, or Menu): from search, on to the first result; elsewhere focus stays in the box.</summary>
    private void OnKeyboardFinished(LibraryViewModel vm)
    {
        if (vm.IsTvSearchTab && vm.IsTvMode)
        {
            vm.ShowTypedResults();
            Dispatcher.UIThread.Post(FocusFirstOnPage, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// A controller button while the TV keyboard is up: the D-pad walks the keys, A presses one, X deletes, Y adds
    /// a space, LT is Shift, Menu is Done and B closes it. LB and RB still switch tabs (which closes it). False
    /// when the button isn't the keyboard's.
    /// </summary>
    private bool OnPadInKeyboard(LibraryViewModel vm, PadButton button)
    {
        var kb = vm.Keyboard;
        if (keyboardTarget is { } box)
        {
            kb.Sync(box.Text ?? "");
        }

        switch (button)
        {
            case PadButton.Up:
                kb.Move(0, -1);
                return true;
            case PadButton.Down:
                kb.Move(0, 1);
                return true;
            case PadButton.Left:
                kb.Move(-1, 0);
                return true;
            case PadButton.Right:
                kb.Move(1, 0);
                return true;
            case PadButton.A:
                kb.Press();
                return true;
            case PadButton.X:
                kb.Backspace();
                return true;
            case PadButton.Y:
                kb.Space();
                return true;
            case PadButton.LT:
                kb.ToggleShift();
                return true;
            case PadButton.Menu:
                kb.Finish();
                return true;
            case PadButton.B:
                kb.Close();
                return true;
            case PadButton.View:
                return true;
            default:
                return false;
        }
    }

    // ---- TV Settings: categories on the left, rows on the right --------------------------------------

    private Button? SelectedTvCategory() =>
        TvSettingsCategories.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("tv-cat") && b.Classes.Contains("selected"));

    private Control? FirstTvSettingsRow() =>
        TvSettingsPane.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Classes.Contains("tv-row") && c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);

    /// <summary>
    /// A controller button on the Settings tab. Left and right change a ‹ value › row (resolution, refresh rate,
    /// which screens, volume) or move between the category list and the rows; moving onto a category shows it;
    /// B in the rows goes back to the list. False when the usual handling should run (up and down, A, tabs).
    /// </summary>
    private bool OnPadInSettings(LibraryViewModel vm, PadButton button, IInputElement? focused)
    {
        var inPane = focused is Visual v && TvSettingsPane.IsVisualAncestorOf(v);
        var row = focused as Control;
        switch (button)
        {
            case PadButton.Left or PadButton.Right when inPane && row is Border { Classes: var c } && c.Contains("step"):
                var right = button == PadButton.Right;
                var command = c.Contains("step-resolution") ? (right ? vm.NextResolutionCommand : vm.PreviousResolutionCommand)
                    : c.Contains("step-rate") ? (right ? vm.NextRateCommand : vm.PreviousRateCommand)
                    : c.Contains("step-screens") ? (right ? vm.NextScreensCommand : vm.PreviousScreensCommand)
                    : c.Contains("step-volume") ? (right ? vm.VolumeUpCommand : vm.VolumeDownCommand)
                    : c.Contains("step-scale") ? (right ? vm.NextUiScaleCommand : vm.PreviousUiScaleCommand)
                    : null;
                command?.Execute(null);
                return true;
            case PadButton.Left when inPane:
            case PadButton.B when inPane:
                SelectedTvCategory()?.Focus(NavigationMethod.Directional);
                return true;
            case PadButton.Right or PadButton.A when focused is Button { Classes: var cat } && cat.Contains("tv-cat"):
                if (FirstTvSettingsRow() is { } first)
                {
                    first.Focus(NavigationMethod.Directional);
                    first.BringIntoView();
                }

                return true;
            case PadButton.A when row is Border { Classes: var rc }:
                // A ‹ value › row: left and right change it; A mutes on Volume and does nothing elsewhere.
                if (rc.Contains("step-volume"))
                {
                    vm.ToggleMuteCommand.Execute(null);
                }

                return true;
            case PadButton.Up or PadButton.Down:
                var next = FocusManager?.FindNextElement(button == PadButton.Up ? NavigationDirection.Up : NavigationDirection.Down);

                // Rows never hand focus to the category list or the tab bar with up and down; the list keeps to itself too.
                if (inPane && next is Visual to && !TvSettingsPane.IsVisualAncestorOf(to))
                {
                    return true;
                }

                if (next is Button { Classes: var nc } nb && nc.Contains("tv-cat"))
                {
                    nb.Focus(NavigationMethod.Directional);
                    nb.Command?.Execute(nb.CommandParameter);
                    return true;
                }

                if (next is Control nextRow)
                {
                    nextRow.Focus(NavigationMethod.Directional);
                    nextRow.BringIntoView();
                }

                return true;
            default:
                return false;
        }
    }

    private IInputElement? focusBeforeConfirm;

    /// <summary>The Keep or Go back question: focus starts on Go back, and returns to where it was after.</summary>
    private void OnDisplayConfirmChanged(LibraryViewModel vm)
    {
        if (vm.IsDisplayConfirmOpen)
        {
            focusBeforeConfirm = FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => DisplayGoBack.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
            return;
        }

        var back = focusBeforeConfirm;
        focusBeforeConfirm = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (back is Visual { IsEffectivelyVisible: true } and IInputElement e)
            {
                e.Focus(NavigationMethod.Directional);
            }
            else if (vm.IsTvMode)
            {
                FocusFirstOnPage();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// TV Explore: Up from the cards goes to the genre chips, and from the chips to the view switch, even when
    /// the page has scrolled them out of sight (where directional focus would jump to the tab bar instead).
    /// Null when Up stays inside the page anyway, or when it's already on the switch.
    /// </summary>
    private Button? ExploreRowAbove(IInputElement? focused, IInputElement? next)
    {
        if (DataContext is not LibraryViewModel { ShowExplorePage: true } || focused is not Control from || !ExplorePage.IsVisualAncestorOf(from)
            || (next is Visual to && ExplorePage.IsVisualAncestorOf(to)) || from.Classes.Contains("segment"))
        {
            return null;
        }

        var buttons = ExplorePage.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        var segment = buttons.FirstOrDefault(b => b.Classes.Contains("segment") && b.Classes.Contains("selected"));
        var chip = buttons.FirstOrDefault(b => b.Classes.Contains("genre-chip") && b.Classes.Contains("selected"));
        return from.Classes.Contains("explore-control") ? segment : chip ?? segment;
    }

    private static string? AppUserModelId()
    {
        try
        {
            return Velopack.Locators.VelopackLocator.IsCurrentSet ? Velopack.Locators.VelopackLocator.Current.AppUserModelId : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private bool quitting;

    /// <summary>Closes for real, even with "keep running" on.</summary>
    public void Quit()
    {
        quitting = true;
        Close();
    }

    /// <summary>Back from the notification area: shown, restored if minimised, and in front.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private bool coversQueued;

    /// <summary>How long the window stays minimised or in the notification area before its covers are let go.</summary>
    internal static TimeSpan ReleaseImagesAfter { get; set; } = TimeSpan.FromSeconds(30);

    private readonly DispatcherTimer outOfSightTimer = new() { Interval = ReleaseImagesAfter };

    private bool IsOutOfSight => !IsVisible || WindowState == WindowState.Minimized;

    /// <summary>
    /// Out of sight for a while (a game is likely in front): covers are let go. Back in sight: they load again,
    /// and those on screen come first.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != WindowStateProperty && change.Property != IsVisibleProperty)
        {
            return;
        }

        if (IsOutOfSight)
        {
            outOfSightTimer.Interval = ReleaseImagesAfter;
            outOfSightTimer.Start();
        }
        else
        {
            outOfSightTimer.Stop();
            if (DataContext is LibraryViewModel { ImagesReleased: true } vm)
            {
                vm.RestoreImages();
                QueueVisibleCovers();
            }
        }
    }

    /// <summary>
    /// Covers for games that aren't installed load only once their tiles are on screen (or within a
    /// screen below), so a big Steam history never sends hundreds of titles to the proxy at once.
    /// </summary>
    private void QueueVisibleCovers()
    {
        if (coversQueued)
        {
            return;
        }

        coversQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            coversQueued = false;
            if (DataContext is not LibraryViewModel vm || !LibraryScroll.IsEffectivelyVisible)
            {
                return;
            }

            var viewport = new Rect(LibraryScroll.Bounds.Size).Inflate(new Thickness(0, 0, 0, LibraryScroll.Bounds.Height));
            var onScreen = new List<GameTileViewModel>();
            foreach (var button in LibraryScroll.GetVisualDescendants().OfType<Button>())
            {
                if (button.DataContext is GameTileViewModel { IsInstalled: false, HasCover: false } tile && button.Classes.Contains("cover")
                    && button.IsEffectivelyVisible && button.TranslatePoint(default, LibraryScroll) is { } at
                    && viewport.Intersects(new Rect(at, button.Bounds.Size)))
                {
                    onScreen.Add(tile);
                }
            }

            if (onScreen.Count > 0)
            {
                vm.LoadVisibleCovers(onScreen);
            }
        }, DispatcherPriority.Background);
    }
}
