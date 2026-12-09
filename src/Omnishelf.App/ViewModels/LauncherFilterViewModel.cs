using CommunityToolkit.Mvvm.ComponentModel;
using Omnishelf.Core.Sources;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>One chip under the library header: All, a launcher with its game count, or Favourites.</summary>
public sealed partial class LauncherFilterViewModel(string label, SourceId? source, bool favourites, int? count) : ObservableObject
{
    public string Label { get; } = label;

    /// <summary>The launcher this chip shows, or null for All and Favourites.</summary>
    public SourceId? Source { get; } = source;

    public bool IsFavourites { get; } = favourites;

    public bool IsAll => Source is null && !IsFavourites;

    public int? Count { get; } = count;

    public bool HasCount => Count is not null;

    public string AccessibleName => Count is { } n ? (n == 1 ? Strings.Format(Strings.FilterNameOneGame, Label) : Strings.Format(Strings.FilterNameGames, Label, n)) : Label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Same chip after a rescan (so the selection survives it).</summary>
    internal bool SameAs(LauncherFilterViewModel other) =>
        other.IsFavourites == IsFavourites && other.Source == Source;

    internal bool Matches(GameTileViewModel tile) =>
        IsFavourites ? tile.IsFavourite : Source is not { } s || tile.IsIn(s);
}
