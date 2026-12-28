using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Accounts;

/// <summary>
/// Folds an account import into a source's scan result, entirely on this PC. Local data wins: an
/// installed game only takes the account's playtime or last-played when the launcher's own files have
/// none, and an account game is only ever listed as owned (not installed), so it can never be launched;
/// its one action is the launcher's install page (threat row T21).
/// </summary>
public static class AccountMerge
{
    /// <remarks>Ubisoft's import is playtime for games this PC already lists, so it never adds one.</remarks>
    /// <param name="result">The source's scan result.</param>
    /// <param name="import">The last import for that source, or null.</param>
    /// <param name="includeOwned">The "Show games I own but haven't installed" setting.</param>
    public static SourceResult Apply(SourceResult result, AccountImport? import, bool includeOwned)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (import is null || import.Source != result.Source.Id || result.Status != SourceStatus.Ok)
        {
            return result;
        }

        var games = result.Games.ToList();
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < games.Count; i++)
        {
            at.TryAdd(games[i].ExternalId, i);
        }

        var added = false;
        foreach (var a in import.Games)
        {
            if (at.TryGetValue(a.ExternalId, out var i))
            {
                var g = games[i];
                if ((g.PlaytimeMinutes is null && a.PlaytimeMinutes is not null) || (g.LastPlayed is null && a.LastPlayed is not null))
                {
                    games[i] = g with { PlaytimeMinutes = g.PlaytimeMinutes ?? a.PlaytimeMinutes, LastPlayed = g.LastPlayed ?? a.LastPlayed };
                }
            }
            else if (includeOwned && import.Source != SourceId.Ubisoft && games.Count < DetectionRunner.MaxGamesPerSource)
            {
                at[a.ExternalId] = games.Count;
                games.Add(new DetectedGame(result.Source.Id, a.ExternalId, a.Title, null, AccountGameExtras.Clean(a.Extra))
                {
                    IsInstalled = false,
                    PlaytimeMinutes = a.PlaytimeMinutes,
                    LastPlayed = a.LastPlayed,
                });
                added = true;
            }
        }

        if (added)
        {
            games.Sort((x, y) => string.Compare(x.Title, y.Title, StringComparison.OrdinalIgnoreCase));
        }

        return result with { Games = games };
    }

    /// <summary>
    /// How many games this PC found for the source (installed, or in the launcher's local owned files)
    /// that the last import didn't list: the "New games found since your last scan" check. It compares
    /// IDs on this PC only and never signs in by itself.
    /// </summary>
    public static int CountNewSinceImport(SourceResult localResult, AccountImport? import) => NewSinceImport(localResult, import).Count;

    /// <summary>
    /// Games this PC found for the store that neither the import listed nor the PC already had when the
    /// import ran: games added since the last scan. A fresh import never reports any.
    /// </summary>
    public static IReadOnlyList<DetectedGame> NewSinceImport(SourceResult localResult, AccountImport? import)
    {
        ArgumentNullException.ThrowIfNull(localResult);
        if (import is null || import.Source != localResult.Source.Id || localResult.Status != SourceStatus.Ok)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. localResult.Games.Where(g => !import.Ids.Contains(g.ExternalId) && !import.KnownAtImport.Contains(g.ExternalId) && seen.Add(g.ExternalId))];
    }

    /// <summary>The import to save: <paramref name="import"/> with the PC's own games for the store that it didn't list remembered as already there.</summary>
    public static AccountImport WithLocalBaseline(AccountImport import, SourceResult? localResult)
    {
        ArgumentNullException.ThrowIfNull(import);
        if (localResult is null || localResult.Source.Id != import.Source || localResult.Status != SourceStatus.Ok)
        {
            return import;
        }

        var extra = localResult.Games.Select(g => g.ExternalId).Where(id => !import.Ids.Contains(id)).Distinct(StringComparer.Ordinal).Take(AccountImport.MaxGames).ToList();
        // A new record, not 'with': Ids and KnownAtImport are computed once in the constructor.
        return new AccountImport(import.Source, import.ImportedAt, import.Games, extra);
    }
}
