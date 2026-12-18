using System.Text.Json;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// A store whose sign-in is an API key the user makes on the store's own site and pastes in (itch.io).
/// The key is used for this one import and never stored.
/// </summary>
public interface IKeySignIn
{
    /// <summary>The store's page where the user makes a key; opened in the user's own browser.</summary>
    Uri KeyPage { get; }

    /// <summary>True when <paramref name="key"/> has the store's key shape (checked before anything is sent).</summary>
    bool IsKeyShaped(string key);

    Task<AccountImport> ImportWithKeyAsync(IAccountHttp http, string key, DateTimeOffset now, CancellationToken ct);
}

/// <summary>
/// itch.io account import through itch.io's documented server-side API
/// (https://itch.io/docs/api/serverside): the user's own API key reads profile/owned-keys, every game they
/// bought, claimed or got in a bundle. Read-only; no sign-in window.
/// </summary>
public sealed class ItchAccountProvider : IAccountProvider, IKeySignIn
{
    /// <summary>Most pages read (500 keys a page).</summary>
    public const int MaxPages = 100;

    public SourceId Source => SourceId.Itch;

    public AccountEndpoints Endpoints => AccountEndpoints.Itch;

    public Uri KeyPage { get; } = new("https://itch.io/user/settings/api-keys");

    /// <summary>Never by cookies: the key is the only way in.</summary>
    public Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct) => Task.FromResult<AccountImport?>(null);

    public bool IsKeyShaped(string key) => key.Length is >= 20 and <= 128 && key.All(char.IsAsciiLetterOrDigit);

    public async Task<AccountImport> ImportWithKeyAsync(IAccountHttp http, string key, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!IsKeyShaped(key))
        {
            throw new ArgumentException("Not an itch.io API key.", nameof(key));
        }

        // api.itch.io is itch.io's v2 API: the key goes in Authorization as is (no "Bearer"), and the v2
        // Accept header picks the v2 answers. "Bearer <key>" is read as the whole key and refused.
        var auth = new AccountAuth(key, [new("Accept", "application/vnd.itch.v2")]);
        var games = new Dictionary<string, AccountGame>(StringComparer.Ordinal);
        for (var page = 1; page <= MaxPages; page++)
        {
            var answer = await http.GetAsync(new Uri("https://api.itch.io/profile/owned-keys?per_page=500&page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture)), auth, ct).ConfigureAwait(false);
            if (answer.Status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                throw new UnauthorizedAccessException("itch.io refused the key.");
            }

            if (!answer.IsJson)
            {
                throw new InvalidDataException("itch.io answer was not JSON.");
            }

            var (pageGames, count, perPage) = ParseOwnedKeys(answer.Body);
            foreach (var g in pageGames)
            {
                games.TryAdd(g.ExternalId, g);
            }

            if (games.Count > AccountImport.MaxGames)
            {
                throw new InvalidDataException("Too many games.");
            }

            if (count == 0 || count < perPage)
            {
                break;
            }
        }

        return new AccountImport(Source, now, [.. games.Values]);
    }

    /// <summary>One page of owned keys: games with classification "game" only (no tools, soundtracks or assets).</summary>
    internal static (List<AccountGame> Games, int Count, int PerPage) ParseOwnedKeys(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("itch.io answer was not valid JSON.", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("itch.io answer had no owned keys.");
            }

            if (root.TryGetProperty("errors", out _))
            {
                throw new UnauthorizedAccessException("itch.io refused the key.");
            }

            // The page size itch.io used (it may not honour ours); an empty list comes back as {}.
            var perPage = root.TryGetProperty("per_page", out var pp) && pp.ValueKind == JsonValueKind.Number && pp.TryGetInt32(out var n) && n > 0 ? n : 500;
            if (!root.TryGetProperty("owned_keys", out var keys))
            {
                throw new InvalidDataException("itch.io answer had no owned keys.");
            }

            if (keys.ValueKind == JsonValueKind.Object && !keys.EnumerateObject().Any())
            {
                return ([], 0, perPage);
            }

            if (keys.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("itch.io answer had no owned keys.");
            }

            var games = new List<AccountGame>();
            foreach (var k in keys.EnumerateArray())
            {
                if (k.ValueKind != JsonValueKind.Object || !k.TryGetProperty("game", out var g) || g.ValueKind != JsonValueKind.Object
                    || !g.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.Number || !idElement.TryGetInt64(out var id) || id <= 0)
                {
                    continue;
                }

                var kind = g.TryGetProperty("classification", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : "game";
                var title = g.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? TitleSanitizer.Clean(t.GetString()) : null;
                var externalId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (kind != "game" || title is null || title.Length > 200 || !IdPatterns.IsValid(SourceId.Itch, externalId))
                {
                    continue;
                }

                games.Add(new AccountGame(externalId, title));
            }

            return (games, keys.GetArrayLength(), perPage);
        }
    }
}
