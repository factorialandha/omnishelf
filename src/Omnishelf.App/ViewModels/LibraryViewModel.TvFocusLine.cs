using CommunityToolkit.Mvvm.ComponentModel;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// TV grids (Library, Favourites, VR, Not installed, Search): the focused game's title, launcher and last
/// played in one line above the controller hints, as TV Home shows under its ledge, so a game whose art
/// carries no lettering (or shares a title) can still be told apart from the sofa. The line keeps its room
/// while nothing is focused, so the grid never jumps.
/// </summary>
public partial class LibraryViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TvFocusTitle), nameof(TvFocusMeta))]
    public partial GameTileViewModel? TvGridFocus { get; set; }

    public string TvFocusTitle => TvGridFocus?.Title ?? "";

    public string TvFocusMeta => TvGridFocus?.ShelfMeta ?? "";

    /// <summary>The TV tabs that show a grid of games.</summary>
    public bool ShowTvFocusLine => IsTvMode && TvTab is TvTab.Library or TvTab.Favourites or TvTab.Vr or TvTab.NotInstalled or TvTab.Search;
}
