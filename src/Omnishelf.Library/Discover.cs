using System.Text.Json;
using System.Text.RegularExpressions;

namespace Omnishelf.Library;

/// <summary>Explore's two shared lists: PC games out in the last 90 days, and those due in the next year.</summary>
public enum DiscoverKind
{
    New,
    Upcoming,
}

/// <summary>How exact a release date is, so "Coming 2027" never pretends to know the day.</summary>
public enum DatePrecision
{
    Day,
    Month,
    Quarter,
    Year,
}

/// <summary>A game on the New or Upcoming list: its Explore fields, IGDB followers, and how exact its date is.</summary>
public sealed record DiscoverGame(ExploreGame Game, int Hypes, DatePrecision Precision);

/// <summary>An IGDB genre: its ID (for the proxy's ?genre=) and name (as games carry it).</summary>
public sealed record Genre(long Id, string Name);

/// <summary>
/// A listed game the player doesn't own, with the taste genres it shares (most played first) and, when the
/// player has a taste profile, how well it matches it.
/// </summary>
public sealed record DiscoverPick(DiscoverGame Listed, IReadOnlyList<string> Fits, TasteMatch? Match = null);

/// <summary>
/// Reads the metadata proxy's /v1/discover and /v1/genres answers. The proxy is not trusted: every field is
/// checked again, like <see cref="ExploreInfo.Parse"/>, and the lists are capped.
/// </summary>
public static partial class DiscoverList
{
    public const int MaxBytes = 256 * 1024;
    public const int MaxGames = 60;
    public const int MaxGenres = 60;

    /// <summary>The listed games, in the proxy's order (most followed first); null when it isn't a list at all.</summary>
    public static IReadOnlyList<DiscoverGame>? Parse(ReadOnlySpan<byte> json)
    {
        if (Root(json, "games") is not { } doc)
        {
            return null;
        }

        using (doc)
        {
            var games = new List<DiscoverGame>();
            foreach (var item in doc.RootElement.GetProperty("games").EnumerateArray().Take(MaxGames * 2))
            {
                if (ExploreInfo.ParseGame(item) is not { } g || games.Any(x => x.Game.IgdbId == g.IgdbId))
                {
                    continue;
                }

                var hypes = item.TryGetProperty("hypes", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt64(out var hv)
                    ? (int)Math.Clamp(hv, 0, 10_000_000) : 0;
                var precision = item.TryGetProperty("precision", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() switch
                {
                    "day" => DatePrecision.Day,
                    "month" => DatePrecision.Month,
                    "quarter" => DatePrecision.Quarter,
                    _ => DatePrecision.Year,
                } : DatePrecision.Year;
                games.Add(new DiscoverGame(g, hypes, precision));
                if (games.Count == MaxGames)
                {
                    break;
                }
            }

            return games;
        }
    }

    /// <summary>IGDB's genres; null when the answer isn't a genre list.</summary>
    public static IReadOnlyList<Genre>? ParseGenres(ReadOnlySpan<byte> json)
    {
        if (Root(json, "genres") is not { } doc)
        {
            return null;
        }

        using (doc)
        {
            var genres = new List<Genre>();
            foreach (var item in doc.RootElement.GetProperty("genres").EnumerateArray().Take(MaxGenres * 2))
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var v) && IsGenreId(v)
                    && item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                    && GameDetails.Line(n.GetString(), 40) is { } name && GenreName().IsMatch(name)
                    && genres.All(g => g.Id != v && g.Name != name))
                {
                    genres.Add(new Genre(v, name));
                }

                if (genres.Count == MaxGenres)
                {
                    break;
                }
            }

            return genres;
        }
    }

    /// <summary>A genre ID the proxy accepts: 1 to 999,999.</summary>
    public static bool IsGenreId(long id) => id is > 0 and < 1_000_000;

    /// <summary>
    /// The listed games worth showing: not owned (by IGDB ID or title), not hidden (Not interested or I own
    /// this), in the list's order, each with the taste genres it shares (at most two).
    /// </summary>
    /// <remarks>
    /// With a <paramref name="taste"/> profile each pick carries its match; <paramref name="bestMatchFirst"/>
    /// then orders them by it (the list's own order, most followed first, breaks ties). The "Like …" games they
    /// name vary down the page.
    /// </remarks>
    public static IReadOnlyList<DiscoverPick> Pick(IReadOnlyList<DiscoverGame> listed, IReadOnlyList<OwnedGame> owned,
        IReadOnlySet<long> hidden, IReadOnlyList<string> tasteGenres, TasteProfile? taste = null, bool bestMatchFirst = false)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(hidden);
        ArgumentNullException.ThrowIfNull(tasteGenres);
        var ownedIds = owned.Where(o => o.Info is not null).Select(o => o.Info!.Game.IgdbId).ToHashSet();
        var ownedTitles = owned.Select(o => Recommender.TitleKey(o.Title))
            .Concat(owned.Where(o => o.Info is not null).Select(o => Recommender.TitleKey(o.Info!.Game.Name)))
            .Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        var tasteTop = tasteGenres.Take(3).ToList();
        var picks = listed
            .Where(d => !ownedIds.Contains(d.Game.IgdbId) && !hidden.Contains(d.Game.IgdbId) && !ownedTitles.Contains(Recommender.TitleKey(d.Game.Name)))
            .Select(d => new DiscoverPick(d, [.. tasteTop.Where(t => d.Game.Genres.Contains(t, StringComparer.Ordinal)).Take(2)], taste?.Score(d.Game)))
            .ToList();
        if (taste is null)
        {
            return picks;
        }

        if (bestMatchFirst)
        {
            picks = [.. picks.Select((p, i) => (p, i)).OrderByDescending(x => x.p.Match!.Value).ThenBy(x => x.i).Select(x => x.p)];
        }

        return [.. picks.Zip(TasteProfile.VaryLikes(picks.Select(p => p.Match!)), (p, m) => p with { Match = m })];
    }

    private static JsonDocument? Root(ReadOnlySpan<byte> json, string list)
    {
        if (json.Length == 0 || json.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            var doc = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = 6 });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var version) && version == 1
                && root.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
            {
                return doc;
            }

            doc.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\A[\p{L}\p{N} &'/(),.+-]{1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex GenreName();
}
