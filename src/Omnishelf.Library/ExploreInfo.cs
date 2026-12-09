using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Omnishelf.Library;

/// <summary>
/// One game as IGDB describes it for the Explore page: its tags, rating and cover. From the metadata proxy's
/// /v1/explore route, which is not trusted: <see cref="ExploreInfo.Parse"/> checks every field again.
/// </summary>
public sealed record ExploreGame(
    long IgdbId,
    string Name,
    string? Slug,
    string? Cover,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Themes,
    IReadOnlyList<string> Modes,
    IReadOnlyList<string> Developers,
    double? Rating,
    int RatingCount,
    DateOnly? Released)
{
    /// <summary>The IGDB page for this game, built only from a checked slug; null when there's none.</summary>
    public Uri? IgdbPage => Slug is null ? null : new Uri("https://www.igdb.com/games/" + Slug);
}

/// <summary>An owned game's Explore info: what it is, and IGDB's similar games for it (the suggestions).</summary>
public sealed partial record ExploreInfo(ExploreGame Game, IReadOnlyList<ExploreGame> Similar)
{
    public const int MaxBytes = 64 * 1024;
    public const int MaxSimilar = 10;

    /// <summary>The info from the proxy's JSON, checked and capped; null when it isn't explore info at all.</summary>
    public static ExploreInfo? Parse(ReadOnlySpan<byte> json)
    {
        if (json.Length == 0 || json.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = 6 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1
                || ParseGame(root) is not { } game)
            {
                return null;
            }

            var similar = new List<ExploreGame>();
            if (root.TryGetProperty("similar", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray().Take(32))
                {
                    if (ParseGame(item) is { } s && s.IgdbId != game.IgdbId && similar.All(x => x.IgdbId != s.IgdbId))
                    {
                        similar.Add(s);
                    }

                    if (similar.Count == MaxSimilar)
                    {
                        break;
                    }
                }
            }

            return new ExploreInfo(game, similar);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static ExploreGame? ParseGame(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object
            || !e.TryGetProperty("igdb", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var igdb) || igdb <= 0
            || GameDetails.Line(Str(e, "name"), 120) is not { } name)
        {
            return null;
        }

        double? rating = e.TryGetProperty("rating", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out var rv)
            && double.IsFinite(rv) ? Math.Clamp(rv, 0, 100) : null;
        var count = rating is not null && e.TryGetProperty("ratings", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var cv)
            ? Math.Clamp(cv, 0, 1_000_000) : 0;

        return new ExploreGame(
            igdb,
            name,
            Str(e, "slug") is { } slug && SlugPattern().IsMatch(slug) ? slug : null,
            GameDetails.IsImageId(Str(e, "cover")) ? Str(e, "cover") : null,
            Lines(e, "genres", 40, 6),
            Lines(e, "themes", 40, 6),
            Lines(e, "modes", 40, 6),
            Lines(e, "developers", 80, 3),
            rating,
            count,
            Str(e, "released") is { Length: 10 } d && DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date.Year is >= 1950 and <= 2100 ? date : null);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static List<string> Lines(JsonElement e, string name, int max, int count)
    {
        if (!e.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return list.EnumerateArray().Take(32)
            .Select(i => i.ValueKind == JsonValueKind.String ? GameDetails.Line(i.GetString(), max) : null)
            .OfType<string>().Distinct(StringComparer.Ordinal).Take(count).ToList();
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,119}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();
}
