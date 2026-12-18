using System.Runtime;
using Avalonia.Media.Imaging;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Memory while the window is out of sight (minimised, or closed to the notification area): decoded covers are
/// let go and the heap is compacted, so a game played meanwhile gets that memory back. Covers come back from
/// the disk cache, nothing is downloaded again, when the window is shown.
/// </summary>
public sealed partial class LibraryViewModel
{
    /// <summary>Covers were let go and haven't been asked for again yet.</summary>
    internal bool ImagesReleased { get; private set; }

    /// <summary>
    /// Drop the decoded covers (library and Explore), except the art the window opens on. Nothing is disposed here: an image may still be in the
    /// last frame drawn, so each goes once nothing holds it, at the collection that follows.
    /// </summary>
    public void ReleaseImages()
    {
        if (ImagesReleased)
        {
            return;
        }

        ImagesReleased = true;

        // The art the window opens on stays: the shelf's focused game (TV backdrop and hero), the featured
        // game and an open game page, so coming back from a game never shows an empty hero.
        var kept = new HashSet<GameKey>([.. new[] { ShelfFocus, ShelfFeatured, Selected }.OfType<GameTileViewModel>().Select(t => t.Key)]);
        foreach (var tile in LibraryTiles().Where(t => !kept.Contains(t.Key)))
        {
            // The tile keeps its size and shows its placeholder (title on its tint) until the cover is back.
            tile.Cover = null;
        }

        foreach (var s in Suggestions.Concat(ExploreCards))
        {
            s.Cover = null;
        }

        // Covers still loading keep their place in the queue; only finished ones are dropped.
        foreach (var key in coverBitmaps.Where(p => p.Value is not null && !kept.Contains(p.Key)).Select(p => p.Key).ToList())
        {
            coverBitmaps.Remove(key);
        }

        suggestionCovers.Clear();
        Compact();
    }

    /// <summary>The window is back: covers for what it shows load again from the disk cache.</summary>
    public void RestoreImages()
    {
        if (!ImagesReleased)
        {
            return;
        }

        ImagesReleased = false;
        _ = LoadCoversAsync([.. Continue, .. ShelfCovers, .. RecentlyAdded, .. installedTiles, .. HiddenGames, .. BacklogPicks.Select(b => b.Tile),
            .. Selected is { } open ? [open] : Array.Empty<GameTileViewModel>()]);
        _ = LoadSuggestionCoversAsync([.. Suggestions, .. ExploreCards]);
    }

    /// <summary>Every tile object a cover can be shown on.</summary>
    private HashSet<GameTileViewModel> LibraryTiles()
    {
        var all = new HashSet<GameTileViewModel>(ReferenceEqualityComparer.Instance);
        foreach (var t in Continue.Concat(ShelfCovers).Concat(RecentlyAdded).Concat(AllGames).Concat(MoreGames)
            .Concat(visibleTiles).Concat(HiddenGames).Concat(BacklogPicks.Select(b => b.Tile)))
        {
            all.Add(t);
        }

        if (Selected is { } open)
        {
            all.Add(open);
        }

        return all;
    }

    /// <summary>A full, compacting collection (large objects too), so the freed memory goes back to Windows.</summary>
    private static void Compact()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    /// <summary>For tests: the covers decoded and kept.</summary>
    internal int KeptCoverCount => coverBitmaps.Values.Count(b => b is not null) + suggestionCovers.Values.Count(b => b is not null);

    /// <summary>For tests: the bitmap kept for this tile, if any.</summary>
    internal Bitmap? KeptCover(GameTileViewModel tile) => coverBitmaps.GetValueOrDefault(tile.Key);
}
