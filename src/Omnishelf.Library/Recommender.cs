using System.Text;

namespace Omnishelf.Library;

/// <summary>One game the player owns, as the recommender sees it. Key is the app's own game key.</summary>
public sealed record OwnedGame(
    string Key,
    string Title,
    TimeSpan Played,
    DateTimeOffset? LastPlayed,
    bool IsFavourite,
    ExploreInfo? Info)
{
    /// <summary>
    /// False when the launcher doesn't share its playtime: <see cref="Played"/> is then only what Omnishelf saw,
    /// so a low or zero figure doesn't mean the game is unplayed.
    /// </summary>
    public bool PlaytimeKnown { get; init; } = true;
}

/// <summary>Why a game was suggested. The app turns each into a sentence.</summary>
public enum ReasonKind
{
    /// <summary>IGDB lists it as similar to <see cref="Reason.Game"/>, which was played for <see cref="Reason.Played"/>.</summary>
    SimilarToPlayed,

    /// <summary>IGDB lists it as similar to <see cref="Reason.Game"/>, a favourite.</summary>
    SimilarToFavourite,

    /// <summary>Made by <see cref="Reason.Tag"/>, who also made <see cref="Reason.Game"/>, which was played.</summary>
    SameDeveloper,

    /// <summary>Its genres and themes (<see cref="Reason.Tags"/>) are among those the player plays most.</summary>
    Tags,

    /// <summary>Rated highly on IGDB (<see cref="Reason.Rating"/> from <see cref="Reason.RatingCount"/> ratings).</summary>
    WellRated,
}

public sealed record Reason(ReasonKind Kind, string? Game = null, TimeSpan Played = default, string? Tag = null,
    IReadOnlyList<string>? Tags = null, int Rating = 0, int RatingCount = 0);

/// <summary>A game IGDB knows that the player doesn't own, with its score (0 to 1) and reasons, best first.</summary>
public sealed record Suggestion(ExploreGame Game, double Score, IReadOnlyList<Reason> Reasons)
{
    /// <summary>Keys of the played games whose IGDB similar-games lists name it (play-time evidence for its match).</summary>
    public IReadOnlyList<string> ListedBy { get; init; } = [];
}

/// <summary>A game the player owns but has barely played, that fits what they do play.</summary>
public sealed record BacklogPick(OwnedGame Owned, double Score, IReadOnlyList<Reason> Reasons);

public sealed record Recommendations(IReadOnlyList<Suggestion> NewToYou, IReadOnlyList<BacklogPick> Backlog, IReadOnlyList<string> Taste)
{
    public static Recommendations Empty { get; } = new([], [], []);

    /// <summary>The genres the player plays most, most first (Explore's genre chips and "Fits your taste" lines).</summary>
    public IReadOnlyList<string> TasteGenres { get; init; } = [];
}

/// <summary>
/// Explore's scoring, all on the player's PC. A taste profile comes from the games they play, each weighted by
/// play time (log scale, so one 2,000-hour game doesn't drown the rest), how recently it was played, and
/// favourites; a short try long ago counts slightly against its tags. Suggestions are IGDB's similar games
/// for the games they play, scored by how many and how loved the games that list them are, how well their
/// genres, themes, modes and developers fit the profile, and their IGDB rating (weighted by how many
/// ratings it has). Nothing here touches the network.
/// </summary>
public static class Recommender
{
    public const int MaxNewToYou = 24;
    public const int MaxBacklog = 12;

    /// <summary>Reasons kept per game; the page shows up to two of them.</summary>
    public const int MaxReasons = 4;

    /// <summary>Owned games played less than this are backlog candidates.</summary>
    public static readonly TimeSpan BacklogUnder = TimeSpan.FromHours(2);

    private const string Genre = "g:";
    private const string Theme = "t:";
    private const string Mode = "m:";
    private const string Developer = "d:";

    /// <summary>How much one owned game says about the player's taste; 0 says nothing, below 0 is a dislike.</summary>
    public static double Weight(OwnedGame g, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(g);
        var hours = Math.Max(0, g.Played.TotalHours);
        var w = hours <= 0 ? 0 : Math.Log2(1 + hours);
        if (g.IsFavourite)
        {
            w += 2;
        }

        if (g.LastPlayed is { } last)
        {
            var ago = now - last;
            w *= ago.TotalDays switch
            {
                <= 14 => 1.5,
                <= 90 => 1.25,
                > 730 => 0.7,
                _ => 1,
            };

            // Tried it, gave up, and hasn't come back in two months: a mild "not this".
            // Only when the hours are the whole story.
            if (g.PlaytimeKnown && !g.IsFavourite && hours is > 0 and < 1 && ago.TotalDays > 60)
            {
                w = -0.3;
            }
        }

        return w;
    }

    public static Recommendations Recommend(IReadOnlyList<OwnedGame> owned, IReadOnlySet<long> dismissed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(dismissed);

        // One entry per IGDB game: merged copies or a game in two stores count once, with their best weight.
        // Its playtime is known only when every copy's is.
        var known = owned.Where(o => o.Info is not null)
            .GroupBy(o => o.Info!.Game.IgdbId)
            .Select(grp => grp.MaxBy(o => Weight(o, now))! with { PlaytimeKnown = grp.All(o => o.PlaytimeKnown) })
            .ToList();
        var weights = known.ToDictionary(o => o, o => Weight(o, now));
        var played = known.Where(o => weights[o] > 0).ToList();
        if (played.Count == 0)
        {
            return Recommendations.Empty;
        }

        var profile = Profile(known, weights);
        var tagFit = new TagFit(known);
        var ownedIds = known.Select(o => o.Info!.Game.IgdbId).ToHashSet();
        var ownedTitles = owned.Select(o => TitleKey(o.Title)).Concat(known.Select(o => TitleKey(o.Info!.Game.Name))).ToHashSet(StringComparer.Ordinal);
        var maxWeight = played.Max(o => weights[o]);

        // Votes: each played game votes for its similar games with its weight.
        var votes = new Dictionary<long, (ExploreGame Game, double Sum, List<OwnedGame> From)>();
        foreach (var o in played)
        {
            foreach (var s in o.Info!.Similar)
            {
                if (ownedIds.Contains(s.IgdbId) || dismissed.Contains(s.IgdbId) || ownedTitles.Contains(TitleKey(s.Name)))
                {
                    continue;
                }

                (ExploreGame Game, double Sum, List<OwnedGame> From) v = votes.TryGetValue(s.IgdbId, out var cur) ? cur : (s, 0d, new List<OwnedGame>());
                v.From.Add(o);
                votes[s.IgdbId] = (Richer(v.Game, s), v.Sum + weights[o], v.From);
            }
        }

        var affinities = votes.Values.ToDictionary(v => v.Game.IgdbId, v => Affinity(v.Game, profile));
        var maxAffinity = Math.Max(1e-9, affinities.Values.DefaultIfEmpty(0).Max());
        var maxVotes = Math.Max(1e-9, votes.Values.Select(v => v.Sum).DefaultIfEmpty(0).Max());

        var suggestions = votes.Values
            .Select(v =>
            {
                var vote = Math.Sqrt(v.Sum / maxVotes);
                var fit = Math.Max(0, affinities[v.Game.IgdbId]) / maxAffinity;
                var score = 0.5 * vote + 0.35 * fit + 0.15 * Quality(v.Game);
                return new Suggestion(v.Game, Math.Round(score, 4), SuggestionReasons(v.Game, v.From, weights, played, profile, tagFit)) { ListedBy = [.. v.From.Select(f => f.Key).Distinct(StringComparer.Ordinal)] };
            })
            .OrderByDescending(s => s.Score).ThenBy(s => s.Game.Name, StringComparer.Ordinal)
            .Take(MaxNewToYou)
            .ToList();

        // Backlog: owned, barely played, scored by fit, by whether a played game lists it as similar, and rating.
        // Games whose playtime isn't known may have been played for years, so they only fill the places left over.
        var similarFrom = new Dictionary<long, List<OwnedGame>>();
        foreach (var o in played)
        {
            foreach (var s in o.Info!.Similar)
            {
                (similarFrom.TryGetValue(s.IgdbId, out var l) ? l : similarFrom[s.IgdbId] = []).Add(o);
            }
        }

        var backlogPool = known.Where(o => o.Played < BacklogUnder && weights[o] >= 0 && !o.IsFavourite).ToList();
        var backlogAffinity = backlogPool.ToDictionary(o => o, o => Affinity(o.Info!.Game, profile));
        var maxBacklogAffinity = Math.Max(1e-9, backlogAffinity.Values.DefaultIfEmpty(0).Max());
        var backlog = backlogPool
            .Select(o =>
            {
                var from = similarFrom.TryGetValue(o.Info!.Game.IgdbId, out var l) ? l : [];
                var vote = from.Count == 0 ? 0 : Math.Sqrt(Math.Min(1, from.Sum(f => weights[f]) / maxWeight));
                var fit = Math.Max(0, backlogAffinity[o]) / maxBacklogAffinity;
                var score = 0.55 * fit + 0.25 * vote + 0.2 * Quality(o.Info.Game);
                return new BacklogPick(o, Math.Round(score, 4), SuggestionReasons(o.Info.Game, from, weights, played, profile, tagFit));
            })
            .Where(b => b.Score > 0.15)
            .OrderByDescending(b => b.Owned.PlaytimeKnown).ThenByDescending(b => b.Score).ThenBy(b => b.Owned.Title, StringComparer.Ordinal)
            .Take(MaxBacklog)
            .ToList();

        var taste = profile.Where(p => p.Value > 0 && !p.Key.StartsWith(Developer, StringComparison.Ordinal))
            .OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key[2..]).Take(5).ToList();

        var tasteGenres = profile.Where(p => p.Value > 0 && p.Key.StartsWith(Genre, StringComparison.Ordinal))
            .OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key[2..]).Take(8).ToList();

        return new Recommendations(suggestions, backlog, taste) { TasteGenres = tasteGenres };
    }

    /// <summary>The player's taste: each tag's share of the total weight of the games that have it.</summary>
    internal static Dictionary<string, double> Profile(IEnumerable<OwnedGame> games, IReadOnlyDictionary<OwnedGame, double> weights)
    {
        var profile = new Dictionary<string, double>(StringComparer.Ordinal);
        var total = 0d;
        foreach (var o in games)
        {
            var w = weights[o];
            if (w == 0)
            {
                continue;
            }

            total += Math.Max(0, w);
            foreach (var f in Features(o.Info!.Game))
            {
                profile[f] = profile.GetValueOrDefault(f) + w;
            }
        }

        foreach (var k in profile.Keys.ToList())
        {
            profile[k] /= Math.Max(1e-9, total);
        }

        return profile;
    }

    /// <summary>How well a game's tags fit the profile: the sum of their shares, damped by how many tags it has.</summary>
    internal static double Affinity(ExploreGame g, IReadOnlyDictionary<string, double> profile)
    {
        var features = Features(g).ToList();
        return features.Count == 0 ? 0 : features.Sum(f => profile.GetValueOrDefault(f)) / Math.Sqrt(features.Count);
    }

    /// <summary>0 to 1: how highly rated, trusted more with more ratings. Below 60 counts as nothing.</summary>
    internal static double Quality(ExploreGame g) =>
        g.Rating is not { } r ? 0 : Math.Clamp((r - 60) / 35, 0, 1) * Math.Min(1, Math.Log10(1 + g.RatingCount) / 2.5);

    private static IEnumerable<string> Features(ExploreGame g) =>
        g.Genres.Select(x => Genre + x).Concat(g.Themes.Select(x => Theme + x)).Concat(g.Modes.Select(x => Mode + x))
            .Concat(g.Developers.Select(x => Developer + x)).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Every reason worth showing, strongest first (at most <see cref="MaxReasons"/>, always at least one): the
    /// two closest of the played games that list it as similar (by shared genres and themes), a shared developer,
    /// the player's favourite tags it has, and a high rating. The page shows two, and can skip one that every card would repeat.
    /// </summary>
    private static List<Reason> SuggestionReasons(ExploreGame g, List<OwnedGame> from, Dictionary<OwnedGame, double> weights,
        List<OwnedGame> played, Dictionary<string, double> profile, TagFit tagFit)
    {
        var reasons = new List<Reason>();
        var seeds = from.Distinct().OrderByDescending(o => tagFit.Compare(g, o.Info!.Game).Closeness).ThenByDescending(o => weights[o]).Take(2).ToList();
        if (seeds.Count > 0)
        {
            reasons.Add(LikeReason(seeds[0]));
        }

        var dev = g.Developers.Where(IsRealDeveloper)
            .Select(d => (d, game: played.Where(o => o.Info!.Game.Developers.Contains(d, StringComparer.Ordinal) && o.Info.Game.IgdbId != g.IgdbId)
                .OrderByDescending(o => weights[o]).FirstOrDefault()))
            .FirstOrDefault(x => x.game is not null);
        if (dev.game is not null)
        {
            reasons.Add(new Reason(ReasonKind.SameDeveloper, dev.game.Title, dev.game.Played, dev.d));
        }

        if (seeds.Count > 1)
        {
            reasons.Add(LikeReason(seeds[1]));
        }

        var tags = g.Genres.Select(x => (x, Genre + x)).Concat(g.Themes.Select(x => (x, Theme + x)))
            .Where(t => profile.GetValueOrDefault(t.Item2) >= 0.25)
            .OrderByDescending(t => profile[t.Item2]).Select(t => t.x).Distinct(StringComparer.Ordinal).Take(2).ToList();
        if (tags.Count > 0)
        {
            reasons.Add(new Reason(ReasonKind.Tags, Tags: tags));
        }

        if (g.Rating is { } r && r >= 80 && g.RatingCount >= 20)
        {
            reasons.Add(new Reason(ReasonKind.WellRated, Rating: (int)Math.Round(r), RatingCount: g.RatingCount));
        }

        if (tags.Count == 0 && g.Genres.Count > 0)
        {
            reasons.Add(new Reason(ReasonKind.Tags, Tags: g.Genres.Take(2).ToList()));
        }

        if (reasons.Count == 0)
        {
            reasons.Add(new Reason(ReasonKind.Tags, Tags: []));
        }

        return reasons.Take(MaxReasons).ToList();
    }

    /// <summary>"Like …" naming a played game: by its hours, or as a favourite when it has hardly any.</summary>
    internal static Reason LikeReason(OwnedGame o) => o.Played >= TimeSpan.FromMinutes(30) || !o.IsFavourite
        ? new Reason(ReasonKind.SimilarToPlayed, o.Title, o.Played)
        : new Reason(ReasonKind.SimilarToFavourite, o.Title);

    /// <summary>A developer name worth a "who made" reason: not a placeholder like "Other" or "Unknown".</summary>
    internal static bool IsRealDeveloper(string name) =>
        name.Length > 1 && !PlaceholderDevelopers.Contains(name.Trim());

    private static readonly HashSet<string> PlaceholderDevelopers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Other", "Others", "Unknown", "N/A", "NA", "None", "TBA", "TBD", "Various", "Various Artists", "Independent", "Indie",
    };

    /// <summary>Of two copies of the same IGDB game from different lists, the one with more to show.</summary>
    private static ExploreGame Richer(ExploreGame a, ExploreGame b) =>
        (b.Cover is not null ? 1 : 0) + b.Genres.Count + b.Developers.Count > (a.Cover is not null ? 1 : 0) + a.Genres.Count + a.Developers.Count ? b : a;

    /// <summary>A title for "do they own it" checks: letters and digits only, lower case, no ™ or edition marks.</summary>
    internal static string TitleKey(string title)
    {
        var sb = new StringBuilder(title.Length);
        // Trademark signs first: compatibility normalising would turn ™ into "TM".
        foreach (var c in title.Replace("™", "", StringComparison.Ordinal).Replace("®", "", StringComparison.Ordinal).Replace("©", "", StringComparison.Ordinal).Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }
}
