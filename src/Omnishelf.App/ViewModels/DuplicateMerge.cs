using Omnishelf.Core.Sources;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// The same game from different launchers shows once (P1, "same-title merge"): tiles whose titles match
/// after <see cref="TitleMatch.Key"/> are combined. The tile shown (the copy Play uses) is the one the user
/// picked if it's installed, else the installed copy, then the one played last, then the one played most; the others are listed on its page ("Also in Epic Games").
/// One launcher can bring two editions (Steam's "Grand Theft Auto V Legacy" and "Enhanced"); those merge
/// and are told apart by name. Two copies from one launcher with the same title stay apart. Nothing is
/// stored: turning it off splits them again.
/// </summary>
internal static class DuplicateMerge
{
    /// <summary>The tiles to show, each with its <see cref="GameTileViewModel.Alternates"/> set (empty when alone).</summary>
    public static List<GameTileViewModel> Combine(IEnumerable<GameTileViewModel> tiles)
    {
        var shown = new List<GameTileViewModel>();
        foreach (var group in tiles.GroupBy(t => TitleMatch.Key(t.Title), StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(Rank).ToList();
            var primary = ordered[0];
            var taken = new HashSet<(SourceId, string)> { (primary.Game.Source, primary.SortKey) };
            var alternates = new List<GameTileViewModel>();
            foreach (var t in ordered.Skip(1))
            {
                t.SetAlternates([]);
                if (group.Key.Length > 0 && taken.Add((t.Game.Source, t.SortKey)))
                {
                    alternates.Add(t);
                }
                else
                {
                    // A second copy from the same launcher with the same title (or no usable title) stays its own tile.
                    t.SetEdition(null);
                    shown.Add(t);
                }
            }

            // Name the edition where one launcher brings two, so its rows and buttons can be told apart.
            var copies = alternates.Prepend(primary).ToList();
            foreach (var c in copies)
            {
                c.SetEdition(copies.Count(o => o.Game.Source == c.Game.Source) > 1 ? EditionName(c.Title, copies) : null);
            }

            primary.SetAlternates(alternates);
            shown.Add(primary);
        }

        return shown;
    }

    /// <summary>Leaves every tile on its own.</summary>
    public static List<GameTileViewModel> Split(IEnumerable<GameTileViewModel> tiles)
    {
        var list = tiles.ToList();
        foreach (var t in list)
        {
            t.SetAlternates([]);
            t.SetEdition(null);
        }

        return list;
    }

    /// <summary>
    /// What a copy's title adds to the words every copy shares: "Legacy" for "Grand Theft Auto V Legacy"
    /// next to "Grand Theft Auto V Enhanced". The whole title when it adds nothing.
    /// </summary>
    internal static string EditionName(string title, IReadOnlyList<GameTileViewModel> copies)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shared = words.Length;
        foreach (var other in copies)
        {
            var o = other.Title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var n = 0;
            while (n < shared && n < o.Length && GameTileViewModel.TitleKey(o[n]) == GameTileViewModel.TitleKey(words[n]))
            {
                n++;
            }

            shared = n;
        }

        var rest = string.Join(' ', words.Skip(shared)).Trim(' ', ':', '-', '–', '—', '(', ')', ',');
        return rest.Length > 0 ? rest : title;
    }

    private static (int, int, long, long, int) Rank(GameTileViewModel t) =>
    (
        t.IsPlayCopy && t.IsInstalled ? 0 : 1, // The user's pick, while it's installed.
        t.IsInstalled ? 0 : 1,
        -(t.Game.LastPlayed?.UtcTicks ?? 0),
        -t.Played.Ticks,
        SourceOrder(t.Game.Source)
    );

    private static int SourceOrder(SourceId id) => id.Value switch
    {
        "steam" => 0,
        "epic" => 1,
        "gog" => 2,
        "ubisoft" => 3,
        "xbox" => 4,
        "ea" => 5,
        "battlenet" => 6,
        "amazon" => 7,
        "itch" => 8,
        "riot" => 9,
        "rockstar" => 10,
        _ => 11,
    };
}
