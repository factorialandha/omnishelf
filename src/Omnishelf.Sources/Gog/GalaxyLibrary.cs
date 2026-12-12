using System.Text.Json;

namespace Omnishelf.Sources.Gog;

/// <summary>One owned GOG game from Galaxy's library database, with Galaxy's own playtime and last played when it has them.</summary>
public sealed record GalaxyOwnedGame(string ProductId, string Title, int? PlaytimeMinutes = null, DateTimeOffset? LastPlayed = null);

/// <summary>
/// Reads owned GOG games from a copy of Galaxy's <c>galaxy-2.0.db</c> held in memory (the bytes come
/// through the guarded host; SQLite never opens a file). Hardened after security review:
/// read-only deserialize, defensive mode, untrusted schema, no extensions, a step budget and length
/// limits, only real tables with the expected names, and fixed queries on three tables.
/// </summary>
public static class GalaxyLibrary
{
    public const int MaxBytes = SafeSqlite.MaxBytes;

    private static readonly string[] Tables = ["LibraryReleases", "GamePieces", "GamePieceTypes"];

    // Playtime tables: read when present (older Galaxy versions may not have them), never required.
    private const string TimesSql =
        "SELECT releaseKey, minutesInGame FROM GameTimes WHERE releaseKey LIKE 'gog\\_%' ESCAPE '\\'";

    private const string LastPlayedSql =
        "SELECT gameReleaseKey, lastPlayedDate FROM LastPlayedDates WHERE gameReleaseKey LIKE 'gog\\_%' ESCAPE '\\'";

    private const string OwnedSql =
        "SELECT DISTINCT releaseKey FROM LibraryReleases WHERE releaseKey LIKE 'gog\\_%' ESCAPE '\\'";

    private const string TitlesSql =
        "SELECT gp.releaseKey, t.type, gp.value FROM GamePieces gp JOIN GamePieceTypes t ON gp.gamePieceTypeId = t.id " +
        "WHERE t.type IN ('title', 'originalTitle', 'dlcs') AND gp.releaseKey LIKE 'gog\\_%' ESCAPE '\\'";

    /// <summary>Owned GOG games, or a <see cref="Omnishelf.Formats.FormatException"/> when the database can't be read safely.</summary>
    public static IReadOnlyList<GalaxyOwnedGame> Read(byte[] database)
    {
        using var db = SafeSqlite.Open(database, "Galaxy database");
        {
            var found = db.Tables("LibraryReleases", "GamePieces", "GamePieceTypes", "GameTimes", "LastPlayedDates");
            if (!Tables.All(found.Contains))
            {
                throw new Omnishelf.Formats.FormatException("Galaxy database doesn't have the expected tables");
            }

            var owned = db.Query(OwnedSql, r => r.Text(0)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var titles = new Dictionary<string, string>(StringComparer.Ordinal);
            var addOns = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, type, value) in db.Query(TitlesSql, r => (r.Text(0), r.Text(1), r.Text(2))))
            {
                // Galaxy has no type flag: DLC and bonus items (discount codes) are the releases listed
                // in another owned release's "dlcs" (checked on a real library, 2026-11-23).
                if (type == "dlcs")
                {
                    addOns.UnionWith(ReleaseKeys(value, "dlcs"));
                    continue;
                }

                // "title" is what Galaxy shows; "originalTitle" only fills a gap.
                if (key is not null && owned.Contains(key) && TitleFrom(value) is { } title && (type == "title" || !titles.ContainsKey(key)))
                {
                    titles[key] = title;
                }
            }

            // Galaxy can hold a row per signed-in user: the biggest total and the latest date win.
            var minutes = new Dictionary<string, int>(StringComparer.Ordinal);
            if (found.Contains("GameTimes"))
            {
                foreach (var (key, value) in db.Query(TimesSql, r => (r.Text(0), r.Text(1))))
                {
                    if (key is not null && Minutes(value) is { } m && (!minutes.TryGetValue(key, out var prev) || m > prev))
                    {
                        minutes[key] = m;
                    }
                }
            }

            var played = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            if (found.Contains("LastPlayedDates"))
            {
                foreach (var (key, value) in db.Query(LastPlayedSql, r => (r.Text(0), r.Text(1))))
                {
                    if (key is not null && PlayedAt(value) is { } t && (!played.TryGetValue(key, out var prev) || t > prev))
                    {
                        played[key] = t;
                    }
                }
            }

            return [.. owned
                .Where(k => k.Length > 4 && !addOns.Contains(k))
                .Select(k => new GalaxyOwnedGame(k[4..], titles.GetValueOrDefault(k) ?? "",
                    minutes.TryGetValue(k, out var m) ? m : null,
                    played.TryGetValue(k, out var t) ? t : null))
                .Where(g => g.Title.Length > 0)];
        }
    }

    /// <summary>Minutes from GameTimes.minutesInGame: a whole number above 0 and under 100 years, else nothing.</summary>
    internal static int? Minutes(string? value) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) && m is > 0 and < 52_560_000 ? m : null;

    /// <summary>LastPlayedDates.lastPlayedDate, which Galaxy writes in UTC ("2026-11-20 21:14:03" or ISO 8601). Future dates are dropped.</summary>
    internal static DateTimeOffset? PlayedAt(string? value)
    {
        if (value is not { Length: > 0 and <= 40 }
            || !DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t))
        {
            return null;
        }

        return t.Year >= 2008 && t <= DateTimeOffset.UtcNow.AddDays(1) ? t : null;
    }

    /// <summary>The release keys in a piece like {"dlcs": ["gog_1", …]}.</summary>
    internal static IReadOnlyList<string> ReleaseKeys(string? json, string property)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(property, out var list)
                && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Take(10_000).Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The value is JSON like {"title": "…"}. Text that isn't valid UTF-8 is decoded leniently.</summary>
    internal static string? TitleFrom(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("title", out var t)
                && t.ValueKind == JsonValueKind.String
                && t.GetString()?.Trim() is { Length: > 0 and <= 512 } title
                ? title
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
