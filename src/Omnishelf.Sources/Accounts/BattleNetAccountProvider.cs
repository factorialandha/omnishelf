using System.Net;
using System.Text.Json;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// Battle.net account import: owned games from the account site's games-and-subs list, mapped to the
/// product codes Omnishelf already knows (unknown titles are skipped). Battle.net keeps no playtime
/// there. Endpoint as in PlayniteExtensions' BattleNetAccountClient (MIT, see THIRD-PARTY-NOTICES.md);
/// the code is written for this project. Classic games (CD keys) are not imported: they don't install
/// through the Battle.net app.
/// </summary>
public sealed class BattleNetAccountProvider : IAccountProvider
{
    public SourceId Source => SourceId.BattleNet;

    public AccountEndpoints Endpoints => AccountEndpoints.BattleNet;

    public async Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var response = await http.GetAsync(new Uri("https://account.battle.net/api/games-and-subs"), ct).ConfigureAwait(false);

        // Not signed in yet: the site redirects to its sign-in page or answers 401/403.
        if (response.Status != HttpStatusCode.OK || !response.IsJson)
        {
            return null;
        }

        return new AccountImport(Source, now, ParseGamesAndSubs(response.Body));
    }

    internal static List<AccountGame> ParseGamesAndSubs(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Battle.net answer was not valid JSON.", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("gameAccounts", out var accounts) || accounts.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Battle.net answer has no gameAccounts.");
            }

            var games = new List<AccountGame>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in accounts.EnumerateArray())
            {
                // Several regions or WoW licences can list one game more than once: keep it once.
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("titleId", out var t) || t.ValueKind != JsonValueKind.Number || !t.TryGetInt64(out var titleId))
                {
                    continue;
                }

                foreach (var product in BattleNetProducts.AllByAccountTitleId(titleId))
                {
                    if (seen.Add(product.Code))
                    {
                        games.Add(new AccountGame(product.Code, product.Title));
                    }
                }
            }

            return games;
        }
    }
}
