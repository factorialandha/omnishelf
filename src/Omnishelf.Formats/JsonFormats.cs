using System.Text.Json;

namespace Omnishelf.Formats;

/// <summary>One Epic Games Launcher <c>.item</c> manifest.</summary>
public sealed record EpicManifest(
    string? AppName,
    string? DisplayName,
    string? InstallLocation,
    string? CatalogNamespace,
    string? CatalogItemId,
    IReadOnlyList<string> AppCategories,
    bool IsIncompleteInstall,
    string? MainGameAppName,
    long? InstallSize);

/// <summary>One entry in Epic's <c>LauncherInstalled.dat</c>.</summary>
public sealed record EpicInstalledEntry(string? AppName, string? InstallLocation, string? NamespaceId, string? ItemId);

/// <summary>One base game from Epic's local catalog cache (the account's library, not the store).</summary>
public sealed record EpicCatalogGame(string Title, string Namespace, string ItemId, string AppName);

/// <summary>The base games in Epic's catalog cache, and why the other items were skipped (counts only).</summary>
public sealed record EpicCatalogScan(IReadOnlyList<EpicCatalogGame> Games, int Items, int NotGames, int AddOns, int NoWindowsRelease, int Incomplete)
{
    /// <summary>Epic's category paths on skipped items (not in games or add-ons), with counts (most first, at most 10).</summary>
    public IReadOnlyList<(string Path, int Count)> SkippedCategories { get; init; } = [];

    /// <summary>Items whose mainGameItem names another item, and items whose mainGameItem names the item itself.</summary>
    public int LinkedToOtherItem { get; init; }

    public int LinkedToItself { get; init; }

    /// <summary>Editions or upgrades dropped because their main game is listed too.</summary>
    public int EditionsOfListedGames { get; init; }

    /// <summary>Betas and test builds dropped because the game itself is listed too.</summary>
    public int TestBuildsOfListedGames { get; init; }

    /// <summary>Counts and Epic's own category names only, for the detection report: no titles or IDs.</summary>
    public string Describe() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{Items} catalog items: {Games.Count} games; skipped {NotGames} not in games, {AddOns} add-ons, {NoWindowsRelease} without a Windows release, {Incomplete} missing a title or ID, {EditionsOfListedGames} editions and {TestBuildsOfListedGames} test builds of a listed game; main game link to another item on {LinkedToOtherItem}, to itself on {LinkedToItself}")
        + (SkippedCategories.Count == 0 ? "" : "; categories of skipped items: " + string.Join(", ", SkippedCategories.Select(c => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{c.Path} {c.Count}"))));
}

/// <summary>A GOG <c>goggame-&lt;id&gt;.info</c> file.</summary>
public sealed record GogInfo(string? GameId, string? RootGameId, string? Name, IReadOnlyList<GogPlayTask> PlayTasks);

public sealed record GogPlayTask(bool IsPrimary, string? Type, string? Path, string? Arguments, string? WorkingDir);

/// <summary>Bounded JSON readers for launcher files. Unknown fields are ignored.</summary>
public static partial class JsonFormats
{
    private static readonly JsonDocumentOptions Options = new()
    {
        MaxDepth = FormatLimits.MaxDepth,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static EpicManifest ParseEpicManifest(string json)
    {
        using var doc = Parse(json);
        var r = doc.RootElement;
        return new EpicManifest(
            Str(r, "AppName"),
            Str(r, "DisplayName"),
            Str(r, "InstallLocation"),
            Str(r, "CatalogNamespace"),
            Str(r, "CatalogItemId"),
            StrArray(r, "AppCategories"),
            Bool(r, "bIsIncompleteInstall"),
            Str(r, "MainGameAppName"),
            Long(r, "InstallSize"));
    }

    public static IReadOnlyList<EpicInstalledEntry> ParseEpicLauncherInstalled(string json)
    {
        using var doc = Parse(json);
        if (!doc.RootElement.TryGetProperty("InstallationList", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => new EpicInstalledEntry(
            Str(e, "AppName"), Str(e, "InstallLocation"), Str(e, "NamespaceId"), Str(e, "ItemId")))];
    }

    public static GogInfo ParseGogInfo(string json)
    {
        using var doc = Parse(json);
        var r = doc.RootElement;
        var tasks = new List<GogPlayTask>();
        if (r.TryGetProperty("playTasks", out var pt) && pt.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in pt.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object).Take(64))
            {
                tasks.Add(new GogPlayTask(Bool(t, "isPrimary"), Str(t, "type"), Str(t, "path"), Str(t, "arguments"), Str(t, "workingDir")));
            }
        }

        return new GogInfo(Str(r, "gameId"), Str(r, "rootGameId"), Str(r, "name"), tasks);
    }

    /// <summary>Largest catcache.bin we read, and the most items we look at.</summary>
    public const int MaxCatalogCacheBytes = 8 * 1024 * 1024;
    public const int MaxCatalogItems = 20_000;

    /// <summary>
    /// Epic's <c>Data\Catalog\catcache.bin</c>: base64 of a JSON array of catalog items. Returns base
    /// games only, with a Windows app name: an item with a "games" category (or one under it, such as
    /// "games/edition/base") that isn't an add-on, and isn't an edition of another listed game.
    /// Nothing here is validated as an ID; the caller checks every part.
    /// </summary>
    public static IReadOnlyList<EpicCatalogGame> ParseEpicCatalogCache(byte[] base64) => ScanEpicCatalogCache(base64).Games;

    /// <inheritdoc cref="ParseEpicCatalogCache"/>
    public static EpicCatalogScan ScanEpicCatalogCache(byte[] base64)
    {
        if (base64.Length > MaxCatalogCacheBytes)
        {
            throw new FormatException("Catalog cache is too large");
        }

        byte[] json;
        try
        {
            json = Convert.FromBase64String(System.Text.Encoding.ASCII.GetString(base64).Trim());
        }
        catch (System.FormatException)
        {
            throw new FormatException("Catalog cache is not base64");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, Options);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid JSON at line {ex.LineNumber}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("Catalog cache root is not an array");
            }

            return ScanEpicItems(doc.RootElement.EnumerateArray().Select(item => (item, (EpicLibraryItem?)null)));
        }
    }

    /// <summary>
    /// The shared rules for both launchers' catalogs. An item from the new launcher comes with its library
    /// entry, which names its IDs; the old launcher's items carry their own.
    /// </summary>
    private static EpicCatalogScan ScanEpicItems(IEnumerable<(JsonElement Item, EpicLibraryItem? Owned)> source)
    {
        var games = new List<EpicCatalogGame>();
        int items = 0, notGames = 0, addOns = 0, noWindows = 0, incomplete = 0, linkedOther = 0, linkedSelf = 0;
        var mainOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var skippedCategories = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (item, owned) in source.Take(MaxCatalogItems))
        {
            items++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                incomplete++;
                continue;
            }

            var categories = Categories(item);
            var link = MainGameLink(item, owned?.ItemId);
            linkedOther += link == MainLink.OtherItem ? 1 : 0;
            linkedSelf += link == MainLink.Itself ? 1 : 0;
            var isAddOn = IsEpicAddOn(categories, link);
            if (isAddOn || !IsEpicGame(categories))
            {
                if (isAddOn)
                {
                    addOns++;
                }
                else
                {
                    notGames++;
                }

                foreach (var name in categories.Take(8).Select(CategoryName).Distinct(StringComparer.Ordinal))
                {
                    skippedCategories[name] = skippedCategories.GetValueOrDefault(name) + 1;
                }

                continue;
            }

            if ((WindowsAppName(item) ?? (NamesNoPlatform(item) ? owned?.AppName : null)) is not { } app)
            {
                noWindows++;
                continue;
            }

            if ((Str(item, "title") ?? owned?.Title) is { } title && (owned?.Namespace ?? Str(item, "namespace")) is { } ns && (owned?.ItemId ?? Str(item, "id")) is { } id)
            {
                games.Add(new EpicCatalogGame(EpicTitle(title), ns, id, app));
                if (link == MainLink.OtherItem && item.TryGetProperty("mainGameItem", out var main))
                {
                    mainOf[id] = Str(main, "id")!;
                }
            }
            else
            {
                incomplete++;
            }
        }

        // An edition or upgrade whose main game is also listed is that game (kept once, as the main game).
        var listed = games.Select(g => g.ItemId).ToHashSet(StringComparer.Ordinal);
        var editions = games.RemoveAll(g => FoldsInto(g.ItemId, mainOf, listed));

        // A beta or test build listed as its own game ("KillingFloor2Beta" next to "Killing Floor 2").
        var keys = games.Select(g => TitleKey(g.Title)).ToHashSet(StringComparer.Ordinal);
        var testBuilds = games.RemoveAll(g => IsTestBuildOf(TitleKey(g.Title), keys));

        return new EpicCatalogScan(games, items, notGames, addOns, noWindows, incomplete)
        {
            EditionsOfListedGames = editions,
            TestBuildsOfListedGames = testBuilds,
            SkippedCategories = [.. skippedCategories.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Take(10).Select(c => (c.Key, c.Value))],
            LinkedToOtherItem = linkedOther,
            LinkedToItself = linkedSelf,
        };
    }

    // True when following main game links from this item reaches a listed game that links nowhere else.
    // A cycle (A -> B -> A, as a messy cache can have) reaches no such game, so every item in it is kept.
    private static bool FoldsInto(string itemId, Dictionary<string, string> mainOf, HashSet<string> listed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { itemId };
        var current = itemId;
        while (mainOf.TryGetValue(current, out var next))
        {
            if (!listed.Contains(next) || !seen.Add(next))
            {
                return false;
            }

            current = next;
        }

        return current != itemId;
    }

    private static readonly string[] TestBuildSuffixes = ["beta", "openbeta", "closedbeta", "playtest", "publictest", "testserver", "staging"];

    // Lower-case letters and digits only, so "KillingFloor2Beta" and "Killing Floor 2 Beta" compare alike.
    private static string TitleKey(string title) =>
        string.Concat(title.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    // True when the title is another listed game's title followed only by a test-build word.
    private static bool IsTestBuildOf(string key, HashSet<string> keys) =>
        TestBuildSuffixes.Any(suffix => key.Length > suffix.Length && key.EndsWith(suffix, StringComparison.Ordinal)
            && keys.Contains(key[..^suffix.Length]));

    /// <summary>Categories that mark a catalog item as something other than a game.</summary>
    private static readonly string[] NotGamePrefixes = ["addons", "engines", "plugins", "assets", "digitalextras", "software"];

    internal enum MainLink { None, Itself, OtherItem }

    // Epic sets mainGameItem on DLC, but also on editions and upgrades that are in games, so on its own it
    // doesn't make an add-on. A link with no usable id counts as none.
    private static MainLink MainGameLink(JsonElement item, string? itemId = null)
    {
        if (!item.TryGetProperty("mainGameItem", out var main) || main.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return MainLink.None;
        }

        if (main.ValueKind != JsonValueKind.Object || Str(main, "id") is not { Length: > 0 } mainId)
        {
            return MainLink.None;
        }

        return mainId == (itemId ?? Str(item, "id")) ? MainLink.Itself : MainLink.OtherItem;
    }

    /// <summary>An add-on has Epic's addons category, or names another main game while not being in games.</summary>
    internal static bool IsEpicAddOn(IReadOnlyList<string> categories, MainLink link) =>
        categories.Any(c => c == "addons" || c.StartsWith("addons/", StringComparison.Ordinal))
        || (link == MainLink.OtherItem && !categories.Any(c => c == "games" || c.StartsWith("games/", StringComparison.Ordinal)));

    // Only "games" or a path under it. "applications" alone also covers Twinmotion, betas and other tools
    // (seen in a real detection report), so it doesn't make a game.
    internal static bool IsEpicGame(IReadOnlyList<string> categories) =>
        categories.Any(c => c == "games" || c.StartsWith("games/", StringComparison.Ordinal));

    /// <summary>
    /// Epic's cache stores some symbols as "?" (a real cache has "Rocket League?" and "RollerCoaster Tycoon? 3"
    /// for the trademark sign). A "?" right after a letter or digit and before a space, ":", ")" or the end is
    /// dropped, unless the title reads as a question ("Who Wants to Be a Millionaire?"); any other "?" is kept.
    /// The raw bytes can't tell them apart: the cache holds a plain "?".
    /// </summary>
    private static readonly string[] QuestionWords =
    [
        "who", "what", "why", "where", "when", "how", "which", "whose", "whom", "are", "is", "am", "do", "does", "did",
        "can", "could", "will", "would", "should", "shall", "have", "has", "was", "were", "may", "might", "must",
    ];

    internal static string EpicTitle(string title)
    {
        var t = title.Trim();
        var first = t.Split(' ', 2)[0];
        if (QuestionWords.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            return t;
        }

        var sb = new System.Text.StringBuilder(t.Length);
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] == '?' && i > 0 && char.IsLetterOrDigit(t[i - 1]) && (i + 1 == t.Length || t[i + 1] is ' ' or ':' or ')'))
            {
                continue;
            }

            sb.Append(t[i]);
        }

        return sb.ToString();
    }

    /// <summary>A category path as the report may print it: Epic's lower-case taxonomy, cut short; anything else is "other".</summary>
    private static readonly string[] KnownRoots = ["games", "applications", .. NotGamePrefixes];

    // Only Epic's own top-level category names are printed, so a game's name never reaches the report.
    private static string CategoryName(string path)
    {
        var slash = path.IndexOf('/', StringComparison.Ordinal);
        var root = slash < 0 ? path : path[..slash];
        if (!KnownRoots.Contains(root, StringComparer.Ordinal))
        {
            return "other";
        }

        return path.Length <= 40 && path.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '/' or '-' or '_') ? path : root;
    }

    private static List<string> Categories(JsonElement item) =>
        item.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array
            ? [.. cats.EnumerateArray().Take(64).Select(c => c.ValueKind == JsonValueKind.Object ? Str(c, "path") : null).OfType<string>()]
            : [];

    // True when no release says which platform it is for, so there is nothing to tell a Windows game by.
    private static bool NamesNoPlatform(JsonElement item) =>
        !item.TryGetProperty("releaseInfo", out var releases) || releases.ValueKind != JsonValueKind.Array
        || !releases.EnumerateArray().Take(64).Any(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("platform", out _));

    private static string? WindowsAppName(JsonElement item)
    {
        if (!item.TryGetProperty("releaseInfo", out var releases) || releases.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var r in releases.EnumerateArray().Take(64).Where(r => r.ValueKind == JsonValueKind.Object))
        {
            if (StrArray(r, "platform").Contains("Windows") && Str(r, "appId") is { } app)
            {
                return app;
            }
        }

        return null;
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            var doc = JsonDocument.Parse(json, Options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new FormatException("JSON root is not an object");
            }

            return doc;
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid JSON at line {ex.LineNumber}");
        }
    }

    private static string? Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return null;
        }

        var s = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
        return s is { Length: > FormatLimits.MaxStringLength } ? null : s;
    }

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    private static string[] StrArray(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(64)];
    }
}
