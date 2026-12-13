using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Below 720 px (outside TV mode) the launcher and genre chips leave the page for a "Filters · 2" button
/// beside the heading; it opens a bottom sheet with both chip groups, Clear all and Done. Wider windows keep
/// the chips inline.
/// </summary>
public partial class LibraryViewModel
{
    private static readonly string[] FilterSheetInputs =
        [nameof(IsNarrowLayout), nameof(IsTvMode), nameof(ShowFilters), nameof(ShowLibraryGenres)];

    /// <summary>The narrow layout's way to the filters: a button and a sheet instead of chips on the page.</summary>
    public bool UseFilterSheet => IsNarrowLayout && !IsTvMode;

    public bool ShowInlineFilters => ShowFilters && !UseFilterSheet;

    public bool ShowInlineLibraryGenres => ShowLibraryGenres && !UseFilterSheet;

    public bool ShowFiltersButton => UseFilterSheet && (ShowFilters || ShowLibraryGenres);

    /// <summary>How many filters narrow the grid: the launcher chip and the genre chip, 0 to 2.</summary>
    public int ActiveFilterCount => (SelectedLibraryGenre is not null ? 1 : 0) + (filter is { IsAll: false } ? 1 : 0);

    /// <summary>"Filters", or "Filters · 2" while two are on.</summary>
    public string FiltersButtonText => ActiveFilterCount == 0 ? Strings.Filters : Strings.Format(Strings.FiltersX, ActiveFilterCount);

    public string FiltersButtonName => ActiveFilterCount == 0 ? Strings.FiltersOpenedNoneOn : Strings.Format(Strings.FiltersXOn, ActiveFilterCount);

    [ObservableProperty]
    public partial bool IsFilterSheetOpen { get; set; }

    [RelayCommand]
    private void OpenFilterSheet() => IsFilterSheetOpen = true;

    [RelayCommand]
    private void CloseFilterSheet() => IsFilterSheetOpen = false;

    /// <summary>Called from the constructor: the sheet's properties follow the layout and the chips.</summary>
    private void WatchFilterSheetInputs() => PropertyChanged += OnFilterSheetInput;

    private void OnFilterSheetInput(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsTvMode) or nameof(TvTab))
        {
            OnPropertyChanged(nameof(ShowTvFocusLine));
        }

        if (Array.IndexOf(FilterSheetInputs, e.PropertyName) < 0)
        {
            return;
        }

        OnPropertyChanged(nameof(UseFilterSheet));
        OnPropertyChanged(nameof(ShowInlineFilters));
        OnPropertyChanged(nameof(ShowInlineLibraryGenres));
        OnPropertyChanged(nameof(ShowFiltersButton));
        if (IsFilterSheetOpen && !ShowFiltersButton)
        {
            IsFilterSheetOpen = false;
        }
    }

    /// <summary>After the chips change: the button's count.</summary>
    private void OnActiveFiltersChanged()
    {
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(FiltersButtonText));
        OnPropertyChanged(nameof(FiltersButtonName));
    }
}
