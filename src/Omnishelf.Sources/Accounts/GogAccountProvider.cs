using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// GOG account import: owned games from the account's product list (every page), with playtime from
/// the profile's game stats pages where GOG has it. The stats pages alone can miss games, so they only
/// add playtime and any game the product list lacks. Endpoints as in PlayniteExtensions' GogAccountClient
/// (MIT, see THIRD-PARTY-NOTICES.md); the code is written for this project.
/// </summary>
public sealed partial class GogAccountProvider : IAccountProvider
{
    /// <summary>Most pages read from one list; GOG pages hold 50 games.</summary>
    public const int MaxPages = 200;

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,64}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex UserName();

    [GeneratedRegex(@"^[0-9]{1,20}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex UserId();

    public SourceId Source => SourceId.Gog;

    public AccountEndpoints Endpoints => AccountEndpoints.Gog;

    public async Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var basic = await http.GetAsync(new Uri("https://menu.gog.com/v1/account/basic"), ct).ConfigureAwait(false);
        if (!basic.IsJson || ParseAccount(basic.Body) is not { } account)
        {
            return null;
        }

        var owned = new Dictionary<string, AccountGame>(StringComparer.Ordinal);
        var stats = new Dictionary<string, AccountGame>(StringComparer.Ordinal);
        var productsRead = await TryReadPagesAsync(http, page => new Uri($"https://www.gog.com/account/getFilteredProducts?hiddenFlag=0&mediaType=1&page={page}&sortBy=title"),
            ParseProductsPage, owned, ct).ConfigureAwait(false);
        var statsRead = await TryReadPagesAsync(http, page => new Uri($"https://www.gog.com/u/{Uri.EscapeDataString(account.UserName)}/games/stats?sort=recent_playtime&order=desc&page={page}"),
            body => ParseStatsPage(body, account.UserId), stats, ct).ConfigureAwait(false);
        if (!productsRead && !statsRead)
        {
            throw new InvalidDataException("Neither GOG game list could be read.");
        }

        // Owned list first; stats add playtime to those games and any game the owned list lacks.
        foreach (var (id, s) in stats)
        {
            owned[id] = owned.TryGetValue(id, out var o) ? o with { PlaytimeMinutes = s.PlaytimeMinutes, LastPlayed = s.LastPlayed } : s;
        }

        if (owned.Count > AccountImport.MaxGames)
        {
            throw new InvalidDataException("Too many games.");
        }

        return new AccountImport(Source, now, [.. owned.Values]);
    }

    /// <summary>Reads every page of one list; false (and nothing kept) when that list can't be read.</summary>
    private static async Task<bool> TryReadPagesAsync(IAccountHttp http, Func<int, Uri> pageUri, Func<string, (List<AccountGame> Games, int Pages)> parse, Dictionary<string, AccountGame> into, CancellationToken ct)
    {
        try
        {
            await ReadPagesAsync(http, pageUri, parse, into, ct).ConfigureAwait(false);
            return true;
        }
        catch (InvalidDataException)
        {
            into.Clear();
            return false;
        }
    }

    private static async Task ReadPagesAsync(IAccountHttp http, Func<int, Uri> pageUri, Func<string, (List<AccountGame> Games, int Pages)> parse, Dictionary<string, AccountGame> into, CancellationToken ct)
    {
        var pages = 1;
        for (var page = 1; page <= pages; page++)
        {
            ct.ThrowIfCancellationRequested();
            var response = await http.GetAsync(pageUri(page), ct).ConfigureAwait(false);
            if (!response.IsJson)
            {
                throw new InvalidDataException("GOG library page was not JSON.");
            }

            var (games, total) = parse(response.Body);
            pages = Math.Clamp(total, 1, MaxPages);
            foreach (var g in games)
            {
                into.TryAdd(g.ExternalId, g);
                if (into.Count > AccountImport.MaxGames)
                {
                    throw new InvalidDataException("Too many games.");
                }
            }
        }
    }

    internal sealed record Account(string UserName, string UserId);

    /// <summary>Only isLoggedIn, username and userId are read; everything else in the answer (it carries a token) is dropped unread.</summary>
    internal static Account? ParseAccount(string json)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("isLoggedIn", out var logged) || logged.ValueKind != JsonValueKind.True
            || !root.TryGetProperty("username", out var u) || u.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("userId", out var id))
        {
            return null;
        }

        var userName = u.GetString()!;
        var userId = id.ValueKind switch
        {
            JsonValueKind.String => id.GetString()!,
            JsonValueKind.Number => id.GetRawText(),
            _ => "",
        };
        if (!UserName().IsMatch(userName) || !UserId().IsMatch(userId))
        {
            throw new InvalidDataException("GOG account answer had an unexpected user name or ID.");
        }

        return new Account(userName, userId);
    }

    /// <summary>One page of /u/&lt;user&gt;/games/stats: <c>_embedded.items[].game</c> and <c>stats[userId]</c> (playtime in minutes).</summary>
    internal static (List<AccountGame> Games, int Pages) ParseStatsPage(string json, string userId)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("_embedded", out var embedded) || embedded.ValueKind != JsonValueKind.Object
            || !embedded.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("GOG stats page has no items.");
        }

        var games = new List<AccountGame>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("game", out var game) || Game(game) is not { } g)
            {
                continue;
            }

            int? minutes = null;
            DateTimeOffset? last = null;
            if (item.TryGetProperty("stats", out var stats) && stats.ValueKind == JsonValueKind.Object
                && stats.TryGetProperty(userId, out var mine) && mine.ValueKind == JsonValueKind.Object)
            {
                if (mine.TryGetProperty("playtime", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pv) && pv > 0)
                {
                    minutes = pv;
                }

                if (mine.TryGetProperty("lastSession", out var l) && l.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(l.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var lv))
                {
                    last = lv;
                }
            }

            games.Add(g with { PlaytimeMinutes = minutes, LastPlayed = last });
        }

        return (games, Pages(root, "pages"));
    }

    /// <summary>One page of /account/getFilteredProducts: <c>products[]</c> with id and title, and <c>totalPages</c>.</summary>
    internal static (List<AccountGame> Games, int Pages) ParseProductsPage(string json)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("products", out var products) || products.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("GOG product list has no products.");
        }

        var games = new List<AccountGame>();
        foreach (var p in products.EnumerateArray())
        {
            if (Game(p) is { } g)
            {
                games.Add(g);
            }
        }

        return (games, Pages(root, "totalPages"));
    }

    private static AccountGame? Game(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var idElement) || !e.TryGetProperty("title", out var t) || t.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var id = idElement.ValueKind switch
        {
            JsonValueKind.String => idElement.GetString(),
            JsonValueKind.Number => idElement.GetRawText(),
            _ => null,
        };
        var title = TitleSanitizer.Clean(t.GetString());
        return id is not null && title is not null && IdPatterns.IsValid(SourceId.Gog, id) ? new AccountGame(id, title) : null;
    }

    private static int Pages(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : 1;

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("GOG answer was not valid JSON.", ex);
        }
    }
}
