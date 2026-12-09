namespace Omnishelf.Library;

/// <summary>How well a game fits the player's taste, in words: Explore's match levels.</summary>
public enum MatchLevel
{
    OutsideYourUsual,
    SomeMatch,
    GoodMatch,
    StrongMatch,
}

/// <summary>What a match was made on, in the order the cards list them (play time counts most).</summary>
public enum MatchCriterion
{
    /// <summary>Like a game the player has played a lot (IGDB lists it as similar, or it shares its tags or maker).</summary>
    Playtime,

    /// <summary>Its genres are among those the player plays most.</summary>
    Genre,

    /// <summary>Made by a developer whose game the player has played.</summary>
    Developer,

    /// <summary>Its themes are among those the player plays most.</summary>
    Theme,

    /// <summary>Rated highly on IGDB, by enough people to trust it.</summary>
    Rating,
}

/// <summary>
/// One game against the player's taste: a value from 0 to 1, its level, how many of five meter steps to fill,
/// the criteria it matched (play time first), and the reasons to say.
/// </summary>
public sealed record TasteMatch(double Value, MatchLevel Level, int Steps, IReadOnlyList<MatchCriterion> Criteria, IReadOnlyList<Reason> Reasons)
{
    /// <summary>Weights of each criterion in <see cref="Value"/>: play time most, then genre, developer, theme, rating.</summary>
    public const double PlaytimeWeight = 0.45, GenreWeight = 0.25, DeveloperWeight = 0.12, ThemeWeight = 0.10, RatingWeight = 0.08;
}

/// <summary>
/// The player's taste, built like Explore's For you (play time, recency and favourites weigh each owned game's
/// genres, themes, modes and developers), so any IGDB game can be scored against it and the score explained.
/// The more criteria a game matches, the higher it scores; play time counts most. All on the PC.
/// </summary>
public sealed class TasteProfile
{
    /// <summary>Played games needed before a match means anything: fewer and the cards show none.</summary>
    public const int MinPlayed = 3;

    private readonly Dictionary<string, double> profile;
    private readonly List<OwnedGame> played;
    private readonly Dictionary<OwnedGame, double> weights;
    private readonly double maxWeight;
    private readonly double maxGenre;
    private readonly double maxTheme;

    private TasteProfile(Dictionary<string, double> profile, List<OwnedGame> played, Dictionary<OwnedGame, double> weights)
    {
        this.profile = profile;
        this.played = played;
        this.weights = weights;
        maxWeight = played.Max(o => weights[o]);
        maxGenre = Math.Max(1e-9, profile.Where(p => p.Key.StartsWith("g:", StringComparison.Ordinal)).Select(p => p.Value).DefaultIfEmpty(0).Max());
        maxTheme = Math.Max(1e-9, profile.Where(p => p.Key.StartsWith("t:", StringComparison.Ordinal)).Select(p => p.Value).DefaultIfEmpty(0).Max());
    }

    /// <summary>The profile from the library; null until at least <see cref="MinPlayed"/> games with IGDB info have been played.</summary>
    public static TasteProfile? From(IReadOnlyList<OwnedGame> owned, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(owned);
        var known = owned.Where(o => o.Info is not null)
            .GroupBy(o => o.Info!.Game.IgdbId)
            .Select(grp => grp.MaxBy(o => Recommender.Weight(o, now))!)
            .ToList();
        var weights = known.ToDictionary(o => o, o => Recommender.Weight(o, now));
        var played = known.Where(o => weights[o] > 0).OrderByDescending(o => weights[o]).ThenBy(o => o.Title, StringComparer.Ordinal).ToList();
        return played.Count < MinPlayed ? null : new TasteProfile(Recommender.Profile(known, weights), played, weights);
    }

    /// <summary>
    /// How well a game fits. <paramref name="listedBy"/> are played games whose IGDB "similar games" list it
    /// (For you): the strongest play-time evidence. Without them, a played game that shares two of its genres
    /// and themes, or its developer, stands in.
    /// </summary>
    public TasteMatch Score(ExploreGame game, IReadOnlyCollection<string>? listedBy = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        var tags = game.Genres.Select(x => "g:" + x).Concat(game.Themes.Select(x => "t:" + x)).ToHashSet(StringComparer.Ordinal);
        var others = played.Where(o => o.Info!.Game.IgdbId != game.IgdbId).ToList();

        // Play time: the most-played game it's like, against the player's most-played game (square root, so
        // a 20-hour game still counts next to a 500-hour one).
        var like = others.FirstOrDefault(o => listedBy?.Contains(o.Key) == true)
            ?? others.FirstOrDefault(o => SharedTags(o, tags) >= 2 || SharesDeveloper(o, game));
        var playtime = like is null ? 0 : Math.Sqrt(Math.Clamp(weights[like] / maxWeight, 0, 1));

        var genre = game.Genres.Select(g => profile.GetValueOrDefault("g:" + g)).DefaultIfEmpty(0).Max() / maxGenre;
        var theme = game.Themes.Select(t => profile.GetValueOrDefault("t:" + t)).DefaultIfEmpty(0).Max() / maxTheme;
        var maker = others.FirstOrDefault(o => SharesDeveloper(o, game));
        var developer = maker is null ? 0 : 1;
        var rating = Recommender.Quality(game);

        // Played games all have weight > 0 and the tag maxima are floored, but keep NaN out of the order anyway.
        var value = Math.Clamp(
            (TasteMatch.PlaytimeWeight * playtime) + (TasteMatch.GenreWeight * Math.Clamp(genre, 0, 1)) + (TasteMatch.DeveloperWeight * developer)
            + (TasteMatch.ThemeWeight * Math.Clamp(theme, 0, 1)) + (TasteMatch.RatingWeight * rating), 0, 1);
        if (double.IsNaN(value))
        {
            value = 0;
        }

        var criteria = new List<MatchCriterion>();
        if (playtime >= 0.3)
        {
            criteria.Add(MatchCriterion.Playtime);
        }

        if (genre >= 0.5)
        {
            criteria.Add(MatchCriterion.Genre);
        }

        if (developer > 0)
        {
            criteria.Add(MatchCriterion.Developer);
        }

        if (theme >= 0.5)
        {
            criteria.Add(MatchCriterion.Theme);
        }

        if (rating >= 0.5)
        {
            criteria.Add(MatchCriterion.Rating);
        }

        var level = value switch
        {
            >= 0.65 => MatchLevel.StrongMatch,
            >= 0.45 => MatchLevel.GoodMatch,
            >= 0.25 => MatchLevel.SomeMatch,
            _ => MatchLevel.OutsideYourUsual,
        };
        var steps = level switch
        {
            MatchLevel.StrongMatch => 5,
            MatchLevel.GoodMatch => 4,
            MatchLevel.SomeMatch => value >= 0.35 ? 3 : 2,
            _ => 1,
        };

        var reasons = new List<Reason>();
        if (like is not null && criteria.Contains(MatchCriterion.Playtime))
        {
            reasons.Add(new Reason(ReasonKind.SimilarToPlayed, like.Title, like.Played));
        }

        if (maker is not null)
        {
            var d = game.Developers.First(x => Recommender.IsRealDeveloper(x) && maker.Info!.Game.Developers.Contains(x, StringComparer.Ordinal));
            reasons.Add(new Reason(ReasonKind.SameDeveloper, maker.Title, maker.Played, d));
        }

        var liked = game.Genres.Select(x => (x, k: "g:" + x)).Concat(game.Themes.Select(x => (x, k: "t:" + x)))
            .Where(t => profile.GetValueOrDefault(t.k) >= 0.15)
            .OrderByDescending(t => profile[t.k]).Select(t => t.x).Distinct(StringComparer.Ordinal).Take(2).ToList();
        if (liked.Count > 0)
        {
            reasons.Add(new Reason(ReasonKind.Tags, Tags: liked));
        }

        return new TasteMatch(Math.Round(value, 3), level, steps, criteria, reasons);
    }

    private static int SharedTags(OwnedGame o, HashSet<string> tags) =>
        o.Info!.Game.Genres.Count(g => tags.Contains("g:" + g)) + o.Info.Game.Themes.Count(t => tags.Contains("t:" + t));

    private static bool SharesDeveloper(OwnedGame o, ExploreGame g) =>
        g.Developers.Any(d => Recommender.IsRealDeveloper(d) && o.Info!.Game.Developers.Contains(d, StringComparer.Ordinal));
}
