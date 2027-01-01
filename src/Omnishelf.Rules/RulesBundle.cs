using System.Globalization;
using System.Text.Json;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Rules;

/// <summary>
/// The rules bundle: offline data the app uses to classify what it detects. It holds no code, no
/// commands and no launch targets, so a bundle can never make the app start something new (threat
/// table, rules row). Everything that matters (format, version, issue date) is inside the signed bytes.
/// </summary>
public sealed record RulesBundle(
    int Format,
    long Version,
    DateOnly Issued,
    IReadOnlySet<string> XboxGames,
    IReadOnlySet<string> XboxNotGames)
{
    /// <summary>
    /// Format 2 adds the optional <c>rockstar</c> section. Format 1 bundles still parse (no Rockstar
    /// titles); apps from before format 2 refuse a format 2 download and keep their own bundle.
    /// </summary>
    public const int CurrentFormat = 2;

    /// <summary>Rockstar titles: proper names and the exe that marks an install (data only, never run as given).</summary>
    public IReadOnlyList<RockstarTitle> RockstarTitles { get; init; } = [];

    /// <summary>
    /// Store sign-ins switched off by the project (threat row T23): source IDs from the optional
    /// <c>accounts.off</c> list. It can only turn a store's sign-in off; hosts and endpoints are compiled
    /// in and nothing here can add one.
    /// </summary>
    public IReadOnlySet<string> AccountsOff { get; init; } = new HashSet<string>();

    /// <summary>
    /// The Epic Games Launcher's public OAuth client, used for Epic sign-in as PlayniteExtensions does.
    /// Kept in the signed bundle, not the source, so it can be changed or removed
    /// without a release; null turns Epic sign-in off.
    /// </summary>
    public OAuthClient? EpicClient { get; init; }

    /// <summary>
    /// The Xbox app's public Microsoft account client ID (16 hex characters), used for Xbox sign-in in place
    /// of Playnite's own. Null turns Xbox sign-in off.
    /// </summary>
    public string? XboxClientId { get; init; }

    /// <summary>
    /// Ubisoft Connect's own public app ID and sign-in page ID, used for the Ubisoft sign-in. Null turns it off.
    /// A top-level section (<c>ubisoftClient</c>), not part of <c>accountClients</c>: released apps refuse a bundle
    /// with a store they don't know in there, but skip a section they don't know.
    /// </summary>
    public UbisoftClient? UbisoftClient { get; init; }

    /// <summary>The store sign-ins that may be offered (a store's sign-in is off when the bundle lists it).</summary>
    public bool AllowsSignIn(SourceId source) => !AccountsOff.Contains(source.Value);

    /// <summary>Largest bundle accepted, before or after download.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Most entries in any one list.</summary>
    public const int MaxEntries = 20_000;

    public static RulesBundle Empty { get; } = new(CurrentFormat, 0, DateOnly.MinValue, new HashSet<string>(), new HashSet<string>());

    /// <summary>
    /// Strict parse: exact field names and types, no unknown or repeated fields, size and count caps,
    /// and every Xbox entry must be a valid package family name. Throws <see cref="RulesFormatException"/>.
    /// Only call this on bytes that are trusted (built in) or whose signature has already verified.
    /// </summary>
    public static RulesBundle Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length == 0 || utf8.Length > MaxBytes)
        {
            throw new RulesFormatException($"Bundle must be 1 to {MaxBytes} bytes.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 5, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
        }
        catch (JsonException ex)
        {
            throw new RulesFormatException("Bundle is not valid JSON.", ex);
        }

        using (doc)
        {
            // Top level: unknown sections are skipped (the bundle is signed, and a newer section must not make an
            // older app drop the whole bundle). Inside a known section the schema stays strict.
            var root = Object(doc.RootElement, "bundle", ignoreUnknown: true, "$comment", "format", "version", "issued", "xbox", "rockstar", "accounts", "accountClients", "ubisoftClient");

            var format = root.TryGetValue("format", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetInt32(out var fv) ? fv : throw new RulesFormatException("format must be an integer.");
            if (format is < 1 or > CurrentFormat)
            {
                throw new RulesFormatException($"Unsupported format {format}.");
            }

            var version = root.TryGetValue("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var vv) && vv >= 1 ? vv : throw new RulesFormatException("version must be a positive integer.");

            var issued = root.TryGetValue("issued", out var i) && i.ValueKind == JsonValueKind.String
                && DateOnly.TryParseExact(i.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iv)
                ? iv
                : throw new RulesFormatException("issued must be a yyyy-MM-dd date.");

            if (root.TryGetValue("$comment", out var c) && c.ValueKind != JsonValueKind.String)
            {
                throw new RulesFormatException("$comment must be a string.");
            }

            if (!root.TryGetValue("xbox", out var xboxElement))
            {
                throw new RulesFormatException("xbox is required.");
            }

            var xbox = Object(xboxElement, "xbox", "games", "notGames");
            var rockstar = root.TryGetValue("rockstar", out var r)
                ? format >= 2 ? Rockstar(r) : throw new RulesFormatException("rockstar needs format 2.")
                : [];
            return new RulesBundle(format, version, issued, FamilyNames(xbox, "games"), FamilyNames(xbox, "notGames")) 
            {
                RockstarTitles = rockstar,
                AccountsOff = root.TryGetValue("accounts", out var accounts) ? AccountsOffList(accounts) : new HashSet<string>(),
                EpicClient = root.TryGetValue("accountClients", out var clients) ? EpicClientFrom(clients) : null,
                XboxClientId = root.TryGetValue("accountClients", out var xclients) ? XboxClientFrom(xclients) : null,
                UbisoftClient = root.TryGetValue("ubisoftClient", out var ubisoft) ? UbisoftClientFrom(ubisoft) : null,
            };
        }
    }

    private static List<RockstarTitle> Rockstar(JsonElement element)
    {
        var section = Object(element, "rockstar", "titles");
        if (!section.TryGetValue("titles", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new RulesFormatException("rockstar.titles must be an array.");
        }

        if (list.GetArrayLength() > 1_000)
        {
            throw new RulesFormatException("rockstar.titles has more than 1000 entries.");
        }

        var titles = new List<RockstarTitle>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in list.EnumerateArray())
        {
            var t = Object(e, "rockstar title", "id", "name", "exe", "registryKey");
            var id = Text(t, "id", 32);
            if (!Omnishelf.Core.Launch.IdPatterns.IsRockstarTitle(id) || !ids.Add(id))
            {
                throw new RulesFormatException("rockstar title id is malformed or repeated.");
            }

            var name = Text(t, "name", 200);
            if (name.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format))
            {
                throw new RulesFormatException("rockstar title name has control or format characters.");
            }

            var exe = Text(t, "exe", 200);
            if (!RockstarTitle.IsSafeExe(exe))
            {
                throw new RulesFormatException("rockstar title exe must be a relative .exe path inside the game folder.");
            }

            string? key = null;
            if (t.ContainsKey("registryKey"))
            {
                key = Text(t, "registryKey", 100);
                if (!RockstarTitle.IsSafeKeyName(key))
                {
                    throw new RulesFormatException("rockstar title registryKey must be one plain key name.");
                }
            }

            titles.Add(new RockstarTitle(id, name, exe, key));
        }

        return titles;
    }

    private static string Text(Dictionary<string, JsonElement> obj, string name, int max) =>
        obj.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s && s.Length <= max && s.Trim() == s
            ? s
            : throw new RulesFormatException($"{name} must be a string of 1 to {max} characters.");

    private static Dictionary<string, JsonElement> Object(JsonElement element, string what, params string[] allowed) =>
        Object(element, what, ignoreUnknown: false, allowed);

    private static Dictionary<string, JsonElement> Object(JsonElement element, string what, bool ignoreUnknown, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new RulesFormatException($"{what} must be an object.");
        }

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in element.EnumerateObject())
        {
            if (!seen.Add(p.Name))
            {
                throw new RulesFormatException($"Field '{p.Name}' appears twice in {what}.");
            }

            if (!allowed.Contains(p.Name, StringComparer.Ordinal))
            {
                if (ignoreUnknown)
                {
                    continue;
                }

                throw new RulesFormatException($"Unknown field '{p.Name}' in {what}.");
            }

            fields.Add(p.Name, p.Value);
        }

        return fields;
    }

    /// <summary>Optional <c>accountClients: { "epic": { "clientId", "clientSecret" } }</c>: 32 hex characters each.</summary>
    private static OAuthClient? EpicClientFrom(JsonElement element)
    {
        var clients = Object(element, "accountClients", "epic", "xbox");
        if (!clients.TryGetValue("epic", out var epic))
        {
            return null;
        }

        var e = Object(epic, "accountClients.epic", "clientId", "clientSecret");
        var id = Text(e, "clientId", 32);
        var secret = Text(e, "clientSecret", 32);
        return OAuthClient.IsHex32(id) && OAuthClient.IsHex32(secret)
            ? new OAuthClient(id, secret)
            : throw new RulesFormatException("accountClients.epic needs a 32-character hex clientId and clientSecret.");
    }

    /// <summary>Optional <c>accountClients.xbox: { "clientId" }</c>: 16 hex characters (a Microsoft account client).</summary>
    private static string? XboxClientFrom(JsonElement element)
    {
        var clients = Object(element, "accountClients", "epic", "xbox");
        if (!clients.TryGetValue("xbox", out var xbox))
        {
            return null;
        }

        var x = Object(xbox, "accountClients.xbox", "clientId");
        var id = Text(x, "clientId", 16);
        return id.Length == 16 && id.All(char.IsAsciiHexDigit)
            ? id
            : throw new RulesFormatException("accountClients.xbox needs a 16-character hex clientId.");
    }

    /// <summary>Optional <c>ubisoftClient: { "appId", "genomeId" }</c>: two lower-case UUIDs, which go into fixed URLs and one header.</summary>
    private static UbisoftClient UbisoftClientFrom(JsonElement element)
    {
        var u = Object(element, "ubisoftClient", "appId", "genomeId");
        return new UbisoftClient(Uuid(Text(u, "appId", 36)), Uuid(Text(u, "genomeId", 36)));

        static string Uuid(string value) => Guid.TryParseExact(value, "D", out var id) && id.ToString("D") == value
            ? value
            : throw new RulesFormatException("ubisoftClient needs an appId and genomeId, each a lower-case UUID.");
    }

    /// <summary>Optional <c>accounts: { "off": ["gog", ...] }</c>: known store IDs only, at most 16.</summary>
    private static HashSet<string> AccountsOffList(JsonElement element)
    {
        var accounts = Object(element, "accounts", "off");
        if (!accounts.TryGetValue("off", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 16)
        {
            throw new RulesFormatException("accounts.off must be an array of at most 16 store IDs.");
        }

        // An off-switch only: a store ID this build doesn't know (a store added later) is skipped, never a reason
        // to reject the whole bundle. Entries must still be short plain IDs.
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in list.EnumerateArray())
        {
            var value = e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new RulesFormatException("accounts.off entries must be strings.");
            if (value.Length is 0 or > 32 || !value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                throw new RulesFormatException("accounts.off entries must be plain store IDs.");
            }

            set.Add(value);
        }

        return set;
    }

    private static HashSet<string> FamilyNames(Dictionary<string, JsonElement> parent, string name)
    {
        if (!parent.TryGetValue(name, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new RulesFormatException($"xbox.{name} must be an array.");
        }

        if (list.GetArrayLength() > MaxEntries)
        {
            throw new RulesFormatException($"xbox.{name} has more than {MaxEntries} entries.");
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list.EnumerateArray())
        {
            var value = e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new RulesFormatException($"xbox.{name} entries must be strings.");
            if (!IdPatterns.IsValid(SourceId.Xbox, value))
            {
                throw new RulesFormatException($"xbox.{name} has an invalid package family name.");
            }

            set.Add(value);
        }

        return set;
    }
}

public sealed class RulesFormatException : Exception
{
    public RulesFormatException()
    {
    }

    public RulesFormatException(string message)
        : base(message)
    {
    }

    public RulesFormatException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// One Rockstar title from the rules bundle. <see cref="Exe"/> is only checked for existence inside the
/// game's install folder (it marks a real install and is the process to watch); the game itself always
/// starts through the Rockstar Games Launcher.
/// </summary>
/// <param name="Id">Rockstar's title ID, as the launcher's uninstall entries name it (<c>gta5</c>).</param>
/// <param name="Name">Display name.</param>
/// <param name="Exe">The game's executable, relative to its install folder.</param>
/// <param name="RegistryKey">The key under <c>HKLM\SOFTWARE\Rockstar Games</c> whose InstallFolder holds the install, if any.</param>
public sealed record RockstarTitle(string Id, string Name, string Exe, string? RegistryKey = null)
{
    /// <summary>A relative path of plain segments ending in .exe: no drive, no root, no "." or "..", no ":".</summary>
    public static bool IsSafeExe(string exe)
    {
        var parts = exe.Split('/', '\\');
        return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && parts.Length <= 6
            && parts.All(p => p.Length > 0 && p != "." && p != ".." && p.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or '-' or '.'));
    }

    /// <summary>One registry key name: letters, digits, spaces and a little punctuation, no separators.</summary>
    public static bool IsSafeKeyName(string key) =>
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' or ':' or '\'');
}
