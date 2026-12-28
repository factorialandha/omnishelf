namespace Omnishelf.Library;

/// <summary>
/// How close two games are by their genres and themes. Every shared tag counts, so five shared tags mean more
/// than two, and a rare tag (Stealth) counts for more than one most games have (Action). How rare a tag is
/// comes from the player's own games and the games IGDB lists as similar to them.
/// </summary>
internal sealed class TagFit
{
    /// <summary>Less overlap than this (0 to 1) isn't a likeness worth naming, however many hours were played.</summary>
    public const double MinOverlap = 0.5;

    /// <summary>What the most common tag counts for, against 1 for the rarest.</summary>
    private const double CommonTag = 0.2;

    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);
    private readonly Dictionary<ExploreGame, (HashSet<string> Tags, double Sum)> known = new(ReferenceEqualityComparer.Instance);
    private readonly double scale;
    private readonly int total;

    public TagFit(IEnumerable<OwnedGame> owned)
    {
        var games = owned.Where(o => o.Info is not null).ToList();
        foreach (var g in games.SelectMany(o => o.Info!.Similar.Prepend(o.Info.Game)).DistinctBy(g => g.IgdbId))
        {
            total++;
            foreach (var t in Tags(g))
            {
                counts[t] = counts.GetValueOrDefault(t) + 1;
            }
        }

        scale = Math.Log(total + 1);

        // Every candidate is compared with every played game, so their tags are kept ready.
        foreach (var o in games)
        {
            known[o.Info!.Game] = Tagged(o.Info.Game);
        }
    }

    /// <summary>A game's genres and themes, each once, with the prefixes the taste profile uses.</summary>
    public static HashSet<string> Tags(ExploreGame g) =>
        g.Genres.Select(x => "g:" + x).Concat(g.Themes.Select(x => "t:" + x)).ToHashSet(StringComparer.Ordinal);

    /// <summary>What one shared tag counts for: from 0.2 when every known game has it, up to 1 when hardly any does.</summary>
    public double Rarity(string tag) => scale <= 0 ? 1
        : CommonTag + ((1 - CommonTag) * Math.Clamp(Math.Log((total + 1d) / (counts.GetValueOrDefault(tag) + 1)) / scale, 0, 1));

    /// <summary>
    /// How many tags the games share, how much of both games those tags cover (0 to 1), and how close that makes
    /// them: the shared tags' rarities added up, less up to 30% for the tags they don't share.
    /// </summary>
    public (int Shared, double Overlap, double Closeness) Compare(ExploreGame a, ExploreGame b) => Compare(Tagged(a), b);

    /// <summary>The same, for one game against many: its tags are worked out once, with <see cref="Tagged"/>.</summary>
    public (int Shared, double Overlap, double Closeness) Compare((HashSet<string> Tags, double Sum) a, ExploreGame b)
    {
        var ((ta, sa), (tb, sb)) = (a, Tagged(b));
        var shared = ta.Where(tb.Contains).ToList();
        if (shared.Count == 0)
        {
            return (0, 0, 0);
        }

        var sum = shared.Sum(Rarity);
        var overlap = 2 * sum / (sa + sb);
        return (shared.Count, overlap, sum * (0.7 + (0.3 * overlap)));
    }

    /// <summary>A game's tags and their rarities added up; ready-made for the player's own games.</summary>
    public (HashSet<string> Tags, double Sum) Tagged(ExploreGame g)
    {
        if (known.TryGetValue(g, out var ready))
        {
            return ready;
        }

        var tags = Tags(g);
        return (tags, tags.Sum(Rarity));
    }
}
