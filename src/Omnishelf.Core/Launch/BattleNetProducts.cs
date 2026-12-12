namespace Omnishelf.Core.Launch;

/// <summary>
/// Battle.net uninstall-entry UIDs mapped to the product codes that <c>--exec="launch CODE"</c> takes.
/// Launch codes must come from this table (tech design: "Product code must be in the shipped lookup table").
/// Written from public knowledge of Battle.net product codes, not copied from any project.
/// Phase 0 checks each row on a real install. Games always start through the client, never from
/// their own executable, because only the client passes the game the signed-in account.
/// </summary>
public static class BattleNetProducts
{
    /// <param name="OneClick">
    /// True when <c>--exec="launch CODE"</c> was seen to start the game itself. For the others the
    /// client only opens the game's page (Phase 0, client 2.53.8) and the user presses Play.
    /// </param>
    public sealed record Product(string Uid, string Code, string Title, bool OneClick = false);

    /// <summary>True when launching this code starts the game without the user pressing Play.</summary>
    public static bool StartsInOneClick(string code) => ByCode(code)?.OneClick ?? false;

    public static readonly IReadOnlyList<Product> All =
    [
        new("prometheus", "Pro", "Overwatch 2"),
        new("wow", "WoW", "World of Warcraft"),
        new("wow_classic", "WoWC", "World of Warcraft Classic"),
        new("wowf", "WoWF", "World of Warcraft (forever)", OneClick: true), // the _forever_ flavor, seen in Phase 0 (2026-11-21)
        new("diablo3", "D3", "Diablo III"),
        new("fenris", "Fen", "Diablo IV", OneClick: true), // started by --exec once updated (2026-11-21)
        new("osi", "OSI", "Diablo II: Resurrected"),
        new("anbs", "ANBS", "Diablo Immortal"),
        new("s2", "S2", "StarCraft II"),
        new("s1", "S1", "StarCraft Remastered"),
        new("heroes", "Hero", "Heroes of the Storm"),
        new("hs_beta", "WTCG", "Hearthstone"),
        new("w3", "W3", "Warcraft III: Reforged"),
        new("viper", "VIPR", "Call of Duty: Black Ops 4"),
        new("odin", "ODIN", "Call of Duty: Modern Warfare"),
        new("lazarus", "LAZR", "Call of Duty: Modern Warfare 2 Campaign Remastered"),
        new("zeus", "ZEUS", "Call of Duty: Black Ops Cold War"),
        new("fore", "FORE", "Call of Duty: Vanguard"),
        new("auks", "AUKS", "Call of Duty"),
        new("rtro", "RTRO", "Blizzard Arcade Collection"),
        new("wlby", "WLBY", "Crash Bandicoot 4: It's About Time"),
    ];

    /// <summary>
    /// The Battle.net account site's title IDs (account.battle.net/api/games-and-subs, "titleId") for the
    /// product codes above. Values from PlayniteExtensions' BattleNetGames.cs (MIT, see
    /// THIRD-PARTY-NOTICES.md). WoW Classic and the forever flavor share World of Warcraft's account entry.
    /// </summary>
    private static readonly Dictionary<long, string> CodesByAccountTitleId = new()
    {
        [5272175] = "Pro",
        [5730135] = "WoW",
        [17459] = "D3",
        [4613486] = "Fen",
        [5198665] = "OSI",
        [1095647827] = "ANBS",
        [21298] = "S2",
        [21297] = "S1",
        [1214607983] = "Hero",
        [1465140039] = "WTCG",
        [22323] = "W3",
        [1447645266] = "VIPR",
        [1329875278] = "ODIN",
        [1279351378] = "LAZR",
        [1514493267] = "ZEUS",
        [1179603525] = "FORE",
        [1096108883] = "AUKS",
        [1381257807] = "RTRO",
        [1464615513] = "WLBY",
    };

    /// <summary>The product for an account-site title ID, or null when it isn't one we know.</summary>
    public static Product? ByAccountTitleId(long titleId) =>
        CodesByAccountTitleId.TryGetValue(titleId, out var code) ? ByCode(code) : null;

    /// <summary>
    /// Every product an account-site title ID covers: one World of Warcraft licence also gives the Classic
    /// and other WoW flavours the Battle.net app installs separately (WoWC, WoWF).
    /// </summary>
    public static IReadOnlyList<Product> AllByAccountTitleId(long titleId) =>
        ByAccountTitleId(titleId) is not { } p ? []
        : p.Code == "WoW" ? [.. All.Where(x => x.Code is "WoW" or "WoWC" or "WoWF")]
        : [p];

    public static Product? ByUid(string uid) =>
        All.FirstOrDefault(p => string.Equals(p.Uid, uid, StringComparison.OrdinalIgnoreCase));

    public static Product? ByCode(string code) =>
        All.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.Ordinal));
}
