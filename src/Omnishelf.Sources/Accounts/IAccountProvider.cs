using Omnishelf.Core.Accounts;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// A store's optional sign-in: the pages its sign-in window may show and the read-only import that runs
/// once the window is signed in. Import once: the window's session is thrown away
/// right after, and only the parsed list is kept.
/// </summary>
public interface IAccountProvider
{
    SourceId Source { get; }

    AccountEndpoints Endpoints { get; }

    /// <summary>
    /// The library, read through <paramref name="http"/>; null while the window isn't signed in yet.
    /// Throws <see cref="InvalidDataException"/> when the store answers in a shape we don't know.
    /// </summary>
    Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct);
}

public static class AccountProviders
{
    /// <summary>Stores with sign-in in this build, in the order Settings lists them.</summary>
    public static IReadOnlyList<SourceId> Sources { get; } = [SourceId.Xbox, SourceId.Epic, SourceId.Gog, SourceId.BattleNet, SourceId.Ubisoft, SourceId.Itch];

    /// <summary>
    /// The store's provider, or null when this build or the rules can't offer it: Epic needs the launcher
    /// client, Xbox the Xbox app's client ID and Ubisoft its public app ID, all from the signed rules bundle.
    /// </summary>
    /// <param name="source">The store.</param>
    /// <param name="rules">The current rules.</param>
    /// <param name="ubisoftGames">The library's Ubisoft games, which its sign-in reads playtime for.</param>
    public static IAccountProvider? For(SourceId source, Omnishelf.Rules.RulesBundle? rules, Func<IReadOnlyList<UbisoftGame>>? ubisoftGames = null) => source.Value switch
    {
        "gog" => new GogAccountProvider(),
        "battlenet" => new BattleNetAccountProvider(),
        "itch" => new ItchAccountProvider(),
        "epic" when rules?.EpicClient is { } epic => new EpicAccountProvider(epic),
        "xbox" when rules?.XboxClientId is { } xbox => new XboxAccountProvider(xbox),
        "ubisoft" when rules?.UbisoftClient is { } ubisoft => new UbisoftAccountProvider(ubisoft, ubisoftGames),
        _ => null,
    };
}
