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

    /// <summary>Its genres are among those the player plays most; each one that is counts.</summary>
    Genre,

    /// <summary>Made by a developer whose game the player has played.</summary>
    Developer,

    /// <summary>Its themes are among those the player plays most; each one that is counts.</summary>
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

    /// <summary>The played games it's like, closest first; the first is the one <see cref="Reasons"/> names.</summary>
    public IReadOnlyList<Likeness> Likes { get; init; } = [];

    /// <summary>Its genres that the player seldom or never plays: what an "outside your usual" card can truthfully say so about.</summary>
    public IReadOnlyList<string> RareGenres { get; init; } = [];

    /// <summary>The same match naming another of its <see cref="Likes"/>, or none.</summary>
    internal TasteMatch Naming(Likeness? like)
    {
        var others = Reasons.Where(r => r.Kind is not (ReasonKind.SimilarToPlayed or ReasonKind.SimilarToFavourite));
        return this with { Reasons = like is null ? [.. others] : [like.Reason, .. others] };
    }
}

/// <summary>A played game that another is like: the reason that names it, and how close it is (higher is closer).</summary>
public sealed record Likeness(string Key, Reason Reason, double Fit);

/// <summary>
/// The player's taste, built like Explore's For you (play time, recency and favourites weigh each owned game's
/// genres, themes, modes and developers), so any IGDB game can be scored against it and the score explained.
/// The more criteria a game matches, the higher it scores; play time counts most. All on the PC.
/// </summary>
public sealed class TasteProfile
{
    /// <summary>Played games needed before a match means anything: fewer and the cards show none.</summary>
    public const int MinPlayed = 3;

    /// <summary>A page names the same played game in at most this many "Like …" lines.</summary>
    public const int MaxSameLike = 3;

    /// <summary>Another played game may take the closest one's place in a "Like …" line only when it's at least this close.</summary>
    private const double NearlyAsClose = 0.75;

    /// <summary>A tag in at least this share of what the player plays is part of their usual.</summary>
    private const double UsualShare = 0.25;

    /// <summary>Likes kept per match, to choose from when the page would repeat one.</summary>
    private const int MaxLikes = 5;

    private readonly TagFit fit;
    private readonly Dictionary<string, double> profile;
    private readonly List<OwnedGame> played;
    private readonly Dictionary<OwnedGame, double> weights;
    private readonly double maxWeight;
    private readonly double maxGenre;
    private readonly double maxTheme;

    private TasteProfile(Dictionary<string, double> profile, List<OwnedGame> played, Dictionary<OwnedGame, double> weights, TagFit fit)
    {
        this.fit = fit;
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
        return played.Count < MinPlayed ? null : new TasteProfile(Recommender.Profile(known, weights), played, weights, new TagFit(known));
    }

    /// <summary>
    /// How well a game fits. <paramref name="listedBy"/> are played games whose IGDB "similar games" list it
    /// (For you): the strongest play-time evidence. Otherwise a played game counts when it's close enough by its
    /// genres and themes, or has the same developer; the closer it is, the more its play time counts.
    /// </summary>
    public TasteMatch Score(ExploreGame game, IReadOnlyCollection<string>? listedBy = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        var others = played.Where(o => o.Info!.Game.IgdbId != game.IgdbId).ToList();

        // Play time: the best of the played games it's like, each one's play time (against the player's most-played
        // game; square root, so a 20-hour game still counts next to a 500-hour one) times how close it is.
        var playtime = 0d;
        var likeAny = false;
        var likes = new List<Likeness>();
        var tagged = fit.Tagged(game);
        foreach (var o in others)
        {
            var (shared, overlap, closeness) = fit.Compare(tagged, o.Info!.Game);
            var listed = listedBy?.Contains(o.Key) == true;
            var alike = listed || (shared >= 2 && overlap >= TagFit.MinOverlap);
            var sameMaker = SharesDeveloper(o, game);
            if (!alike && !sameMaker && shared < 2)
            {
                continue;
            }

            var time = Math.Sqrt(Math.Clamp(weights[o] / maxWeight, 0, 1));
            var close = 1 - Math.Exp(-(closeness + (sameMaker ? 1 : 0)) / 0.9);
            if (!alike && !sameMaker)
            {
                // Some tags in common, but not enough to be like it: it says a little, and names nothing.
                close *= Math.Pow(overlap / TagFit.MinOverlap, 2) * 0.75;
            }
            else
            {
                likeAny = true;
            }

            playtime = Math.Max(playtime, time * (listed ? 0.75 + (0.25 * close) : close));

            // The closest game is the one to name; play time only decides between games about as close.
            // The same developer alone gets its own line instead.
            if (alike && time >= 0.3)
            {
                likes.Add(new Likeness(o.Key, Recommender.LikeReason(o), (closeness + (listed ? 1 : 0)) * (0.85 + (0.15 * time))));
            }
        }

        likes = [.. likes.OrderByDescending(l => l.Fit).Take(MaxLikes)];

        var genre = Shared(game.Genres.Select(g => "g:" + g), maxGenre);
        var theme = Shared(game.Themes.Select(t => "t:" + t), maxTheme);
        var maker = others.FirstOrDefault(o => SharesDeveloper(o, game));
        var developer = maker is null ? 0 : 1;
        var rating = Recommender.Quality(game);

        // Played games all have weight > 0 and the tag maxima are floored, but keep NaN out of the order anyway.
        var value = Math.Clamp(
            (TasteMatch.PlaytimeWeight * playtime) + (TasteMatch.GenreWeight * genre) + (TasteMatch.DeveloperWeight * developer)
            + (TasteMatch.ThemeWeight * theme) + (TasteMatch.RatingWeight * rating), 0, 1);
        if (double.IsNaN(value))
        {
            value = 0;
        }

        var criteria = new List<MatchCriterion>();
        if (likeAny && playtime >= 0.3)
        {
            criteria.Add(MatchCriterion.Playtime);
        }

        if (genre >= 0.35)
        {
            criteria.Add(MatchCriterion.Genre);
        }

        if (developer > 0)
        {
            criteria.Add(MatchCriterion.Developer);
        }

        if (theme >= 0.35)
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
        if (likes.Count > 0 && criteria.Contains(MatchCriterion.Playtime))
        {
            reasons.Add(likes[0].Reason);
        }
        else
        {
            likes.Clear();
        }

        if (maker is not null)
        {
            var d = game.Developers.First(x => Recommender.IsRealDeveloper(x) && maker.Info!.Game.Developers.Contains(x, StringComparer.Ordinal));
            reasons.Add(new Reason(ReasonKind.SameDeveloper, maker.Title, maker.Played, d));
        }

        // The tags that say most: those the player plays a lot, rarer ones before the ones nearly every game has.
        var liked = game.Genres.Select(x => (x, k: "g:" + x)).Concat(game.Themes.Select(x => (x, k: "t:" + x)))
            .Where(t => profile.GetValueOrDefault(t.k) >= UsualShare)
            .OrderByDescending(t => profile[t.k] * fit.Rarity(t.k)).Select(t => t.x).Distinct(StringComparer.Ordinal).Take(2).ToList();
        if (liked.Count > 0)
        {
            reasons.Add(new Reason(ReasonKind.Tags, Tags: liked));
        }

        return new TasteMatch(Math.Round(value, 3), level, steps, criteria, reasons)
        {
            Likes = likes,
            RareGenres = [.. game.Genres.Where(g => profile.GetValueOrDefault("g:" + g) < UsualShare)],
        };
    }

    /// <summary>
    /// For the cards of one page, in the order they show: which played game each "Like …" line names, so one game
    /// doesn't fill the page. A game named before gives way to one nearly as close, and after
    /// <see cref="MaxSameLike"/> lines the card gives its other reasons instead. The scores don't change.
    /// </summary>
    public static IReadOnlyList<TasteMatch> VaryLikes(IEnumerable<TasteMatch> page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<TasteMatch>();
        foreach (var m in page)
        {
            // An "outside your usual" card doesn't show its reasons, so it uses up no name.
            if (m.Likes.Count == 0 || m.Level == MatchLevel.OutsideYourUsual)
            {
                result.Add(m);
                continue;
            }

            var like = m.Likes.Where(l => l.Fit >= m.Likes[0].Fit * NearlyAsClose)
                .OrderBy(l => used.GetValueOrDefault(l.Key)).ThenByDescending(l => l.Fit).First();
            var times = used.GetValueOrDefault(like.Key);
            if (times >= MaxSameLike && m.Reasons.Count > 1)
            {
                result.Add(m.Naming(null));
                continue;
            }

            used[like.Key] = times + 1;
            result.Add(m.Naming(like));
        }

        return result;
    }

    /// <summary>
    /// 0 to 1: how much of what the player plays is in these tags. Each tag adds to it (by how much the player plays
    /// it, against their most-played, and how rare it is), so several matching tags beat one.
    /// </summary>
    private double Shared(IEnumerable<string> tags, double max) =>
        1 - tags.Distinct(StringComparer.Ordinal)
            .Aggregate(1d, (left, t) => left * (1 - (Math.Clamp(profile.GetValueOrDefault(t) / max, 0, 1) * (0.4 + (0.5 * fit.Rarity(t))))));

    private static bool SharesDeveloper(OwnedGame o, ExploreGame g) =>
        g.Developers.Any(d => Recommender.IsRealDeveloper(d) && o.Info!.Game.Developers.Contains(d, StringComparer.Ordinal));
}
