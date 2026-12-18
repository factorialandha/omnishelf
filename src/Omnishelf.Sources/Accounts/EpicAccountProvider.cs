using System.Globalization;
using System.Net;
using System.Text.Json;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Rules;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// Epic account import: the website's sign-in gives a one-time authorization code, which is swapped for a
/// short-lived token with the Epic Games Launcher's public client (from the signed rules bundle). The token reads the library, playtime and the catalog entries for titles and categories,
/// then is dropped: import once, nothing kept but the parsed list. Endpoints as in PlayniteExtensions'
/// EpicLibrary (MIT, see THIRD-PARTY-NOTICES.md); the code is written for this project.
/// </summary>
public sealed class EpicAccountProvider(OAuthClient client) : IAccountProvider
{
    /// <summary>Most library pages read.</summary>
    public const int MaxPages = 100;

    /// <summary>Most catalog lookups (one per namespace) in one import.</summary>
    public const int MaxCatalogCalls = 2000;

    private const string Library = "https://library-service.live.use1a.on.epicgames.com/library/api/public/";
    private const string Catalog = "https://catalog-public-service-prod06.ol.epicgames.com/catalog/api/shared/namespace/";

    public SourceId Source => SourceId.Epic;

    public AccountEndpoints Endpoints => AccountEndpoints.Epic;

    public async Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        // Signed in yet? The code page answers with a fresh one-time code only when the session is.
        var codePage = await http.GetAsync(new Uri("https://www.epicgames.com/id/api/redirect?clientId=" + client.ClientId + "&responseType=code"), ct).ConfigureAwait(false);
        if (!codePage.IsJson || ParseAuthorizationCode(codePage.Body) is not { } code)
        {
            return null;
        }

        var tokenAnswer = await http.PostAsync(AccountEndpoints.Epic.PostEndpoints[0],
            AccountBody.FormOf(new("grant_type", "authorization_code"), new("code", code), new("token_type", "eg1")),
            AccountAuth.Basic(client.ClientId, client.ClientSecret), ct).ConfigureAwait(false);
        if (!tokenAnswer.IsJson)
        {
            throw new InvalidDataException("Epic didn't swap the sign-in code for a token.");
        }

        var (accessToken, accountId) = ParseToken(tokenAnswer.Body);
        var token = AccountAuth.Bearer(accessToken);

        var items = new List<LibraryItem>();
        string? cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var url = Library + "items?includeMetadata=true&platform=Windows" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var answer = await http.GetAsync(new Uri(url), token, ct).ConfigureAwait(false);
            if (!answer.IsJson)
            {
                throw new InvalidDataException("Epic library page was not JSON.");
            }

            (var pageItems, cursor) = ParseLibraryPage(answer.Body);
            items.AddRange(pageItems);
            if (cursor is null)
            {
                break;
            }
        }

        // Playtime is a bonus: the library still imports if Epic won't give it.
        var minutes = new Dictionary<string, int>(StringComparer.Ordinal);
        var playtime = await http.GetAsync(new Uri(Library + "playtime/account/" + accountId + "/all"), token, ct).ConfigureAwait(false);
        if (playtime.IsJson)
        {
            minutes = ParsePlaytime(playtime.Body);
        }

        var games = new Dictionary<string, AccountGame>(StringComparer.Ordinal);
        var calls = 0;
        foreach (var ns in items.GroupBy(i => i.Namespace, StringComparer.Ordinal))
        {
            // Unreal Engine marketplace assets share the library but aren't games.
            if (ns.Key == "ue")
            {
                continue;
            }

            foreach (var chunk in ns.Chunk(50))
            {
                if (++calls > MaxCatalogCalls)
                {
                    throw new InvalidDataException("Too many catalog lookups.");
                }

                var ids = string.Join(",", chunk.Select(i => i.ItemId).Distinct(StringComparer.Ordinal));
                var answer = await http.GetAsync(new Uri(Catalog + ns.Key + "/bulk/items?id=" + ids + "&includeDLCDetails=true&includeMainGameDetails=true&country=US&locale=en-US"), token, ct).ConfigureAwait(false);
                if (!answer.IsJson)
                {
                    continue;
                }

                var catalog = ParseCatalog(answer.Body);
                foreach (var item in chunk)
                {
                    if (!catalog.TryGetValue(item.ItemId, out var entry) || !entry.IsGame || games.ContainsKey(item.AppName))
                    {
                        continue;
                    }

                    games[item.AppName] = new AccountGame(item.AppName, entry.Title, minutes.TryGetValue(item.AppName, out var m) && m > 0 ? m : null, null,
                        new Dictionary<string, string>(StringComparer.Ordinal) { ["namespace"] = item.Namespace, ["itemId"] = item.ItemId });
                    if (games.Count > AccountImport.MaxGames)
                    {
                        throw new InvalidDataException("Too many games.");
                    }
                }
            }
        }

        return new AccountImport(Source, now, [.. games.Values]);
    }

    internal sealed record LibraryItem(string AppName, string Namespace, string ItemId);

    internal sealed record CatalogEntry(string Title, bool IsGame);

    /// <summary>The one-time code from www.epicgames.com/id/api/redirect; null while not signed in.</summary>
    internal static string? ParseAuthorizationCode(string json)
    {
        using var doc = Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("authorizationCode", out var c) && c.ValueKind == JsonValueKind.String
            && c.GetString() is { Length: > 0 and <= 64 } code && code.All(char.IsAsciiLetterOrDigit)
            ? code
            : null;
    }

    /// <summary>Only access_token and account_id are read; the refresh token and everything else are dropped unread.</summary>
    internal static (string Token, string AccountId) ParseToken(string json)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("access_token", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() is not { Length: > 0 } token
            || !root.TryGetProperty("account_id", out var a) || a.ValueKind != JsonValueKind.String || a.GetString() is not { } accountId
            || accountId.Length is 0 or > 64 || !accountId.All(char.IsAsciiHexDigit))
        {
            throw new InvalidDataException("Epic token answer had no token or account ID.");
        }

        return (token, accountId);
    }

    internal static (List<LibraryItem> Items, string? Cursor) ParseLibraryPage(string json)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Epic library page has no records.");
        }

        var items = new List<LibraryItem>();
        foreach (var r in records.EnumerateArray())
        {
            if (r.ValueKind == JsonValueKind.Object
                && Str(r, "appName") is { } app && Str(r, "namespace") is { } ns && Str(r, "catalogItemId") is { } item
                && IdPatterns.IsValid(SourceId.Epic, app) && IdPatterns.IsShortEpicPart(app) && IdPatterns.IsShortEpicPart(ns) && IdPatterns.IsShortEpicPart(item))
            {
                items.Add(new LibraryItem(app, ns, item));
            }
        }

        string? cursor = null;
        if (root.TryGetProperty("responseMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object
            && Str(meta, "nextCursor") is { Length: <= 512 } next)
        {
            cursor = next;
        }

        return (items, cursor);
    }

    /// <summary>[{ artifactId, totalTime (seconds) }] to minutes per app name.</summary>
    internal static Dictionary<string, int> ParsePlaytime(string json)
    {
        using var doc = Parse(json);
        var minutes = new Dictionary<string, int>(StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return minutes;
        }

        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.Object && Str(e, "artifactId") is { } app && IdPatterns.IsShortEpicPart(app)
                && e.TryGetProperty("totalTime", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt64(out var seconds) && seconds is > 0 and < int.MaxValue * 60L)
            {
                minutes[app] = minutes.GetValueOrDefault(app) + (int)(seconds / 60);
            }
        }

        return minutes;
    }

    /// <summary>
    /// The catalog's bulk answer, keyed by item ID: title and whether it is a game. A game is in "games" or
    /// "games/*" with no add-on category and no main game other than itself, the same test as the local
    /// catalog cache (seen in a real detection report).
    /// </summary>
    internal static Dictionary<string, CatalogEntry> ParseCatalog(string json)
    {
        using var doc = Parse(json);
        var entries = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return entries;
        }

        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var e = p.Value;
            if (e.ValueKind != JsonValueKind.Object || TitleSanitizer.Clean(Str(e, "title")) is not { } title)
            {
                continue;
            }

            var categories = new List<string>();
            if (e.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in cats.EnumerateArray())
                {
                    if (c.ValueKind == JsonValueKind.Object && Str(c, "path") is { } path)
                    {
                        categories.Add(path);
                    }
                }
            }

            var mainIsOther = e.TryGetProperty("mainGameItem", out var main) && main.ValueKind == JsonValueKind.Object
                && Str(main, "id") is { } mainId && !string.Equals(mainId, p.Name, StringComparison.Ordinal);
            var isGame = categories.Any(c => c == "games" || c.StartsWith("games/", StringComparison.Ordinal))
                && !categories.Any(c => c == "addons" || c.StartsWith("addons/", StringComparison.Ordinal))
                && !mainIsOther;
            entries[p.Name] = new CatalogEntry(title, isGame);
        }

        return entries;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Epic answer was not valid JSON.", ex);
        }
    }
}
