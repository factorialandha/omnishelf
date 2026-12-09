using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Omnishelf.Library;

/// <summary>
/// What the game page shows about a game, from the metadata proxy (which gets it from IGDB). The proxy is
/// not trusted: <see cref="Parse"/> checks every field again, with the same caps, and drops anything else.
/// Every field can be empty, and the page hides whatever is.
/// </summary>
public sealed partial record GameDetails(
    string? Summary,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Developers,
    IReadOnlyList<string> Publishers,
    DateOnly? Released,
    IReadOnlyList<string> Artworks,
    IReadOnlyList<string> Screenshots)
{
    public const int MaxSummary = 3000;
    public const int MaxBytes = 64 * 1024;

    public static GameDetails Empty { get; } = new(null, [], [], [], null, [], []);

    public bool IsEmpty => Summary is null && Genres.Count == 0 && Developers.Count == 0 && Publishers.Count == 0
        && Released is null && Artworks.Count == 0 && Screenshots.Count == 0;

    /// <summary>An IGDB image ID: what the proxy's /v1/image route accepts, and nothing else.</summary>
    public static bool IsImageId(string? id) => id is not null && ImageIdPattern().IsMatch(id);

    /// <summary>The details from the proxy's JSON, checked and capped; null when it isn't details at all.</summary>
    public static GameDetails? Parse(ReadOnlySpan<byte> json)
    {
        if (json.Length == 0 || json.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != 1)
            {
                return null;
            }

            return new GameDetails(
                Prose(Str(root, "summary")),
                Lines(root, "genres", 40, 6),
                Lines(root, "developers", 80, 3),
                Lines(root, "publishers", 80, 3),
                Date(Str(root, "released")),
                Images(root, "artworks", 4),
                Images(root, "screenshots", 12));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static List<string> Lines(JsonElement root, string name, int max, int count) =>
        Strings(root, name).Select(s => Line(s, max)).OfType<string>().Distinct(StringComparer.Ordinal).Take(count).ToList();

    private static List<string> Images(JsonElement root, string name, int count) =>
        Strings(root, name).Where(IsImageId).Distinct(StringComparer.Ordinal).Take(count).ToList();

    private static IEnumerable<string> Strings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        // Read only a bounded number of entries, whatever the array holds.
        foreach (var item in list.EnumerateArray().Take(32))
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
            {
                yield return s;
            }
        }
    }

    /// <summary>One line of plain text: control, zero-width and bidi characters become spaces, spaces collapse, capped at max.</summary>
    internal static string? Line(string? value, int max)
    {
        if (value is null)
        {
            return null;
        }

        var text = Spaces().Replace(Unsafe().Replace(value.Normalize(NormalizationForm.FormC), " "), " ").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 1).TrimEnd(), "…");
    }

    /// <summary>Plain text paragraphs, nothing else: no markup is ever interpreted, and it's capped at a word.</summary>
    internal static string? Prose(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var paragraphs = Paragraphs().Split(value.Normalize(NormalizationForm.FormC)).Select(p => Line(p, MaxSummary)).OfType<string>();
        var text = string.Join("\n\n", paragraphs);
        if (text.Length > MaxSummary)
        {
            var cut = text.LastIndexOf(' ', MaxSummary - 1);
            text = string.Concat(text.AsSpan(0, cut > MaxSummary / 2 ? cut : MaxSummary - 1).TrimEnd(), "…");
        }

        return text.Length == 0 ? null : text;
    }

    private static DateOnly? Date(string? value) =>
        value is { Length: 10 } && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        && d.Year is >= 1950 and <= 2100 ? d : null;

    [GeneratedRegex(@"\A[a-z0-9]{1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageIdPattern();

    [GeneratedRegex(@"[\u0000-\u001f\u007f-\u009f​-‏‪-‮⁦-⁩]", RegexOptions.CultureInvariant)]
    private static partial Regex Unsafe();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n\s*\n", RegexOptions.CultureInvariant)]
    private static partial Regex Paragraphs();
}
