using System.Text.Json;

namespace Omnishelf.Formats;

/// <summary>
/// The current state of one install in the new Epic launcher's log.
/// <see cref="Installed"/> is false for a removed game and for a first download that hasn't finished.
/// </summary>
public sealed record EpicInstallation(
    string InstallationId, string? AppName, string? Namespace, string? ItemId, string? Directory, bool Installed, bool Deleted, bool IsPart);

/// <summary>One entry in the new launcher's library list: something the account owns, not only games.</summary>
public sealed record EpicLibraryItem(string? Title, string Namespace, string ItemId, string AppName);

/// <summary>What the new launcher's catalog says about one installed item.</summary>
public sealed record EpicCatalogDetails(string? Title, IReadOnlyList<string> Categories, bool IsAddOn);

/// <summary>
/// The files of Epic's rebuilt launcher (a preview since October 2026), in <c>com.epicgames.eglv2</c>.
/// Epic doesn't document them and can still change them, so unknown fields are ignored.
/// </summary>
public static partial class JsonFormats
{
    /// <summary>Largest files we read from the new launcher.</summary>
    public const int MaxInstallLogBytes = 16 * 1024 * 1024;
    public const int MaxNewCatalogBytes = 32 * 1024 * 1024;

    /// <summary>
    /// <c>installations.jsonl</c>: a header line, then one JSON object per change. The last line of an
    /// <c>installationId</c> is its state. A line that doesn't parse is skipped (the last can be half
    /// written), but a log with no readable line at all is refused.
    /// </summary>
    public static IReadOnlyList<EpicInstallation> ParseEpicInstallLog(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var latest = new Dictionary<string, EpicInstallation>(StringComparer.Ordinal);
        int lines = 0, readable = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.IsWhiteSpace())
            {
                continue;
            }

            if (++lines > FormatLimits.MaxNodes)
            {
                throw new FormatException("Install log has too many lines");
            }

            JsonDocument doc;
            try
            {
                doc = Parse(line.ToString());
            }
            catch (FormatException)
            {
                continue;
            }

            using (doc)
            {
                readable++;
                var r = doc.RootElement;
                if (Str(r, "installationId") is not { Length: > 0 } id)
                {
                    continue; // The header.
                }

                var before = latest.GetValueOrDefault(id);
                var deleted = Bool(r, "deleted");

                // "complete": false is also how an installed game waiting for an update looks. That one
                // still has the version it is on, or was complete earlier in the log.
                var installed = !deleted
                    && (!r.TryGetProperty("complete", out var complete) || complete.ValueKind != JsonValueKind.False
                        || Str(r, "version") is { Length: > 0 } || before is { Installed: true });

                latest[id] = new EpicInstallation(
                    id,
                    Str(r, "artifactId") ?? before?.AppName,
                    Str(r, "namespace") ?? before?.Namespace,
                    Str(r, "itemId") ?? before?.ItemId,
                    Str(r, "dir") ?? before?.Directory,
                    installed,
                    deleted,
                    Str(r, "parentInstallationId") is { Length: > 0 } || Bool(r, "isFab") || before is { IsPart: true });
            }
        }

        return lines > 0 && readable == 0 ? throw new FormatException("Install log has no readable line") : [.. latest.Values];
    }

    /// <summary><c>catalog-cache.json</c>, for the items in <paramref name="wanted"/> only.</summary>
    public static IReadOnlyDictionary<string, EpicCatalogDetails> ParseEpicCatalogDetails(byte[] json, IReadOnlySet<string> wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        using var doc = ParseNewCatalog(json);
        var found = new Dictionary<string, EpicCatalogDetails>(StringComparer.Ordinal);
        foreach (var (id, item) in CatalogItems(doc))
        {
            if (wanted.Contains(id))
            {
                var categories = Categories(item);
                found[id] = new EpicCatalogDetails(
                    Str(item, "title") is { } title ? EpicTitle(title) : null, categories, IsEpicAddOn(categories, MainGameLink(item, id)));
            }
        }

        return found;
    }

    /// <summary>One account's <c>library-cache.json</c>. Entries without all three IDs are skipped.</summary>
    public static IReadOnlyList<EpicLibraryItem> ParseEpicLibrary(byte[] json)
    {
        using var doc = ParseBytes(json, MaxInstallLogBytes, "Library list");
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("Library list has no items");
        }

        var list = new List<EpicLibraryItem>();
        foreach (var e in items.EnumerateArray().Take(MaxCatalogItems))
        {
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("appId", out var ids) && ids.ValueKind == JsonValueKind.Object
                && Str(ids, "namespaceId") is { Length: > 0 } ns && Str(ids, "itemId") is { Length: > 0 } item && Str(ids, "appName") is { Length: > 0 } app)
            {
                list.Add(new EpicLibraryItem(Str(e, "title"), ns, item, app));
            }
        }

        return list;
    }

    /// <summary>
    /// The games in the account's library, by the same rules as the old launcher's cache. The library also
    /// lists add-ons, engines and assets, and only the catalog tells them apart, so an entry the catalog
    /// doesn't have is left out and counted in <paramref name="unknown"/>.
    /// </summary>
    public static EpicCatalogScan ScanEpicLibrary(IReadOnlyList<EpicLibraryItem> library, byte[] catalog, out int unknown)
    {
        ArgumentNullException.ThrowIfNull(library);
        using var doc = ParseNewCatalog(catalog);
        var owned = new Dictionary<string, EpicLibraryItem>(StringComparer.Ordinal);
        foreach (var item in library)
        {
            owned.TryAdd(item.ItemId, item);
        }

        var known = CatalogItems(doc).Where(c => owned.ContainsKey(c.Id)).Select(c => (c.Item, (EpicLibraryItem?)owned[c.Id])).ToList();
        unknown = owned.Count - known.Count;
        return ScanEpicItems(known);
    }

    private static JsonDocument ParseNewCatalog(byte[] json)
    {
        var doc = ParseBytes(json, MaxNewCatalogBytes, "Catalog");
        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            return doc;
        }

        doc.Dispose();
        throw new FormatException("Catalog has no items");
    }

    // { "items": { "<itemId>": { "item": { ... } } } }; a repeated ID counts once.
    private static IEnumerable<(string Id, JsonElement Item)> CatalogItems(JsonDocument doc) =>
        doc.RootElement.GetProperty("items").EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("item", out var i) && i.ValueKind == JsonValueKind.Object)
            .Select(p => (p.Name, p.Value.GetProperty("item")))
            .DistinctBy(p => p.Name, StringComparer.Ordinal);

    private static JsonDocument ParseBytes(byte[] json, int max, string what)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > max)
        {
            throw new FormatException($"{what} is too large");
        }

        // Straight from the bytes: a catalog this size isn't copied into a string first.
        var bom = json.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
        try
        {
            var doc = JsonDocument.Parse(json.AsMemory(bom), Options);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc;
            }

            doc.Dispose();
            throw new FormatException("JSON root is not an object");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid JSON at line {ex.LineNumber}");
        }
    }
}
