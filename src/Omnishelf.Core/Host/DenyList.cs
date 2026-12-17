namespace Omnishelf.Core.Host;

/// <summary>
/// Launcher account, token and settings files that no source may ever read, enforced even if a
/// source's own policy is wrong (tech design, "Handling launcher files and credentials"; threat T8).
/// </summary>
public static class DenyList
{
    public static readonly IReadOnlyList<Glob> Files =
    [
        // Steam account and login state.
        new(@"**\config\config.vdf"),
        new(@"**\config\loginusers.vdf"),
        new(@"**\ssfn*"),

        // Epic: Saved\Config holds the remember-me token.
        new(@"**\EpicGamesLauncher\Saved\**"),

        // EA app: encrypted install state and its local data. Never read, never decrypted.
        new(@"*:\ProgramData\EA Desktop\**"),
        new(@"**\AppData\Local\Electronic Arts\**"),
        new(@"**\AppData\Roaming\Electronic Arts\**"),

        // Battle.net settings and credential caches.
        new(@"**\Battle.net.config"),
        new(@"**\AppData\Roaming\Battle.net\**"),
        new(@"**\AppData\Local\Battle.net\**"),

        // GOG Galaxy settings, token stores and databases.
        new(@"*:\ProgramData\GOG.com\**"),
        new(@"**\AppData\Local\GOG.com\**"),

        // Ubisoft Connect account data. The ownership cache is never read or decoded (like the EA file);
        // the rest of the cache, logs, settings and the save files themselves are denied as well.
        new(@"**\Ubisoft Game Launcher\user.dat"),
        new(@"**\Ubisoft Game Launcher\cache\ownership\**"),
        new(@"**\Ubisoft Game Launcher\cache\**"),
        new(@"**\Ubisoft Game Launcher\logs\**"),
        new(@"**\Ubisoft Game Launcher\savegames\*\*\**"),
        new(@"**\AppData\Local\Ubisoft Game Launcher\**"),

        // Amazon Games: only its install database is read (exception below).
        new(@"**\AppData\Local\Amazon Games\Data\**"),

        // itch.io: butler.db also holds the account's API key in a table that is never queried (exception below).
        new(@"**\AppData\Roaming\itch\**"),

        // Riot Client: account data, cookies and logs. Only the client list and per-game settings are read.
        new(@"**\AppData\Local\Riot Games\**"),
        new(@"*:\ProgramData\Riot Games\**"),

        // Rockstar Games Launcher and Social Club profiles.
        new(@"**\Documents\Rockstar Games\**"),
        new(@"*:\ProgramData\Rockstar Games\**"),
        new(@"**\AppData\Local\Rockstar Games\**"),

        // Store app packages: names and logos come through the package API only.
        new(@"*:\Program Files\WindowsApps\**"),

        // Linux (Z:\ is the Linux file system). Heroic and its tools' account files: Legendary's and Nile's
        // user.json and GOG's auth.json hold sign-in tokens.
        new(@"Z:\**\legendary\user.json"),
        new(@"Z:\**\nile\user.json"),
        new(@"Z:\**\heroic\gog_store\auth.json"),
        new(@"Z:\**\heroic\**\*.auth"),

        // Lutris: only its games database is read (exception below); service logins and caches stay closed.
        new(@"Z:\**\lutris\**"),

        // Generic token and cookie stores, and any browser profile.
        new(@"**\*.token"),
        new(@"**\Cookies"),
        new(@"**\Cookies\**"),
        new(@"**\User Data\**"),
        new(@"**\Firefox\Profiles\**"),
    ];

    /// <summary>
    /// Exact files carved out of the list above, and still readable only when a source's policy names
    /// them. Galaxy's library database lists owned GOG games; it is read into memory and opened
    /// read-only with fixed queries. Galaxy's settings, tokens and other
    /// databases stay denied.
    /// </summary>
    public static readonly IReadOnlyList<Glob> Exceptions =
    [
        new(@"*:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db"),

        // Ubisoft Connect's product cache: names only, line-matched.
        new(@"**\Ubisoft Game Launcher\cache\configuration\configurations"),

        // Installed games only, opened read-only from memory with fixed queries (SafeSqlite).
        new(@"**\AppData\Local\Amazon Games\Data\Games\Sql\GameInstallInfo.sqlite"),
        new(@"**\AppData\Roaming\itch\db\butler.db"),

        // Riot: the client's location and each game's install path.
        new(@"*:\ProgramData\Riot Games\RiotClientInstalls.json"),
        new(@"*:\ProgramData\Riot Games\Metadata"),
        new(@"*:\ProgramData\Riot Games\Metadata\*\*.product_settings.yaml"),

        // Lutris (Linux): the games list, opened read-only from memory with one fixed query.
        new(@"Z:\**\lutris\pga.db"),
    ];

    public static bool IsDenied(string canonicalPath) =>
        Files.Any(g => g.IsMatch(canonicalPath)) && !Exceptions.Any(g => g.IsMatch(canonicalPath));
}
