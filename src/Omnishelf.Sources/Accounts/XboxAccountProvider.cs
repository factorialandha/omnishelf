using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// A sign-in that ends on a redirect carrying a one-time code (Xbox): the window starts at
/// <see cref="SignInUri"/>, watches each navigation with <see cref="MatchRedirect"/>, cancels the redirect
/// before it renders and hands the code to <see cref="ImportWithCodeAsync"/>. No cookies are used.
/// </summary>
public interface IRedirectSignIn
{
    Uri SignInUri(string state, string codeChallenge);

    /// <summary>Null when <paramref name="uri"/> isn't the redirect; otherwise its code or its error.</summary>
    RedirectOutcome? MatchRedirect(Uri? uri, string expectedState);

    Task<AccountImport> ImportWithCodeAsync(IAccountHttp http, string code, string codeVerifier, DateTimeOffset now, CancellationToken ct);
}

/// <summary>What the redirect carried: a code, or an error (also for a wrong state).</summary>
public sealed record RedirectOutcome(string? Code, string? Error);

/// <summary>PKCE (RFC 7636) and state values for one sign-in, from the OS random generator.</summary>
public static class Pkce
{
    public static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string NewState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Xbox account import: Microsoft's own sign-in page with
/// the Xbox app's public client (from the signed rules bundle, never Playnite's), then the Xbox Live user
/// and XSTS tokens, the title history (every game the account played, Game Pass included) and minutes
/// played. Tokens stay in memory for this import only; the refresh token is never read. Endpoints as in
/// PlayniteExtensions' XboxLibrary (MIT, see THIRD-PARTY-NOTICES.md); the code is written for this project.
/// </summary>
public sealed partial class XboxAccountProvider(string clientId) : IAccountProvider, IRedirectSignIn
{
    /// <summary>Most title IDs sent for playtime in one import.</summary>
    public const int MaxStatsTitles = 1000;

    /// <summary>Title IDs per userstats batch request.</summary>
    public const int StatsBatch = 100;

    private const string Redirect = "https://login.live.com/oauth20_desktop.srf";
    private const string Scope = "service::user.auth.xboxlive.com::MBI_SSL";

    [System.Text.RegularExpressions.GeneratedRegex(@"^[0-9]{1,20}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant, 100)]
    private static partial System.Text.RegularExpressions.Regex Digits();

    /// <summary>Longest sign-in code taken from the redirect.</summary>
    public const int MaxCodeLength = 2048;

    public SourceId Source => SourceId.Xbox;

    public AccountEndpoints Endpoints => AccountEndpoints.Xbox;

    /// <summary>Never by cookies: the redirect code is the only way in.</summary>
    public Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct) => Task.FromResult<AccountImport?>(null);

    public Uri SignInUri(string state, string codeChallenge) => new(
        "https://login.live.com/oauth20_authorize.srf?client_id=" + Uri.EscapeDataString(clientId)
        + "&response_type=code&redirect_uri=" + Uri.EscapeDataString(Redirect)
        + "&scope=" + Uri.EscapeDataString(Scope)
        + "&state=" + Uri.EscapeDataString(state)
        + "&code_challenge=" + Uri.EscapeDataString(codeChallenge) + "&code_challenge_method=S256"
        + "&prompt=select_account");

    public RedirectOutcome? MatchRedirect(Uri? uri, string expectedState)
    {
        // Exactly https://login.live.com/oauth20_desktop.srf; anything else is an ordinary page.
        if (uri is not { IsAbsoluteUri: true } || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0
            || !uri.IdnHost.Equals("login.live.com", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath != "/oauth20_desktop.srf")
        {
            return null;
        }

        // Some Microsoft sign-in paths answer in the fragment (#code=...) instead of the query; read it only when
        // the query has none of the answer's fields.
        var query = Query(uri.Query);
        if (!query.ContainsKey("code") && !query.ContainsKey("error") && !query.ContainsKey("state") && uri.Fragment.Length > 1)
        {
            query = Query(uri.Fragment.TrimStart('#'));
        }

        if (query.TryGetValue("error", out var error))
        {
            return new RedirectOutcome(null, error.Length <= 64 && error.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? error : "error");
        }

        if (!query.TryGetValue("state", out var state) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(state), Encoding.ASCII.GetBytes(expectedState)))
        {
            return new RedirectOutcome(null, "state");
        }

        if (!query.TryGetValue("code", out var code))
        {
            return new RedirectOutcome(null, "no code");
        }

        // A refused code is described by its length and the odd characters in it, never the code itself.
        var odd = new string([.. code.Where(c => !(char.IsAsciiLetterOrDigit(c) || "-._!*$".Contains(c, StringComparison.Ordinal))).Distinct().Take(8)]);
        // Microsoft's codes for this sign-in run to about 700 characters (692 on a real run, 2026-12-07); 2048 caps it.
        return code.Length is > 0 and <= MaxCodeLength && odd.Length == 0
            ? new RedirectOutcome(code, null)
            : new RedirectOutcome(null, "code length " + code.Length.ToString(CultureInfo.InvariantCulture) + (odd.Length > 0 ? " odd " + string.Concat(odd.Select(c => ((int)c).ToString("x2", CultureInfo.InvariantCulture) + " ")).TrimEnd() : ""));
    }

    public async Task<AccountImport> ImportWithCodeAsync(IAccountHttp http, string code, string codeVerifier, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var posts = AccountEndpoints.Xbox.PostEndpoints;

        var msa = await http.PostAsync(posts[0], AccountBody.FormOf(
            new("client_id", clientId), new("code", code), new("grant_type", "authorization_code"),
            new("redirect_uri", Redirect), new("scope", Scope), new("code_verifier", codeVerifier)), null, ct).ConfigureAwait(false);
        var accessToken = Field(Require(msa, "Microsoft sign-in"), "access_token");

        // The Xbox app's MBI_SSL ticket goes as "t="; tools differ, so if Xbox Live refuses it, try "d=" once.
        AccountResponse? user = null;
        foreach (var prefix in new[] { "t=", "d=" })
        {
            user = await http.PostAsync(posts[1], AccountBody.JsonOf(new
            {
                RelyingParty = "http://auth.xboxlive.com",
                TokenType = "JWT",
                Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = prefix + accessToken },
            }), Contract("1"), ct).ConfigureAwait(false);
            if (user.IsJson)
            {
                break;
            }
        }

        var userToken = Field(Require(user!, "Xbox Live user token"), "Token");

        var xsts = await http.PostAsync(posts[2], AccountBody.JsonOf(new
        {
            RelyingParty = "http://xboxlive.com",
            TokenType = "JWT",
            Properties = new { UserTokens = new[] { userToken }, SandboxId = "RETAIL" },
        }), Contract("1"), ct).ConfigureAwait(false);
        var (xstsToken, uhs, xuid) = ParseXsts(Require(xsts, "Xbox Live XSTS token"));
        var auth = new AccountAuth("XBL3.0 x=" + uhs + ";" + xstsToken, [new("x-xbl-contract-version", "2"), new("Accept-Language", "en-US")]);

        var history = await http.GetAsync(new Uri("https://titlehub.xboxlive.com/users/xuid(" + xuid + ")/titles/titlehistory/decoration/detail"), auth, ct).ConfigureAwait(false);
        var titles = ParseTitleHistory(Require(history, "Xbox title history"));

        // Playtime is a bonus: the list still imports if the stats service won't answer.
        var minutes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var batch in titles.Select(t => t.TitleId).Distinct(StringComparer.Ordinal).Take(MaxStatsTitles).Chunk(StatsBatch))
        {
            var stats = await http.PostAsync(posts[3], AccountBody.JsonOf(new
            {
                arrangebyfield = "xuid",
                xuids = new[] { xuid },
                stats = batch.Select(id => new { name = "MinutesPlayed", titleid = id }).ToArray(),
            }), auth, ct).ConfigureAwait(false);
            if (stats.IsJson)
            {
                foreach (var (id, m) in ParseMinutesPlayed(stats.Body))
                {
                    minutes[id] = m;
                }
            }
        }

        var games = new Dictionary<string, AccountGame>(StringComparer.Ordinal);
        foreach (var t in titles)
        {
            games.TryAdd(t.Pfn, new AccountGame(t.Pfn, t.Name, minutes.TryGetValue(t.TitleId, out var m) && m > 0 ? m : null, t.LastPlayed));
        }

        return new AccountImport(Source, now, [.. games.Values]);
    }

    private static AccountAuth Contract(string version) => new(null, [new("x-xbl-contract-version", version)]);

    private static string Require(AccountResponse response, string what) =>
        response.IsJson ? response.Body : throw new InvalidDataException(what + " failed (" + (int)response.Status + ").");

    internal sealed record Title(string TitleId, string Pfn, string Name, DateTimeOffset? LastPlayed);

    /// <summary>One top-level string field; nothing else in the answer (it carries a refresh token) is read.</summary>
    internal static string Field(string json, string name)
    {
        using var doc = Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 16384 } s && s.All(c => c is >= ' ' and < (char)127 && c != ';')
            ? s
            : throw new InvalidDataException("Xbox answer had no " + name + ".");
    }

    /// <summary>The XSTS token and the first user's uhs and xid; the xid must be digits only (it goes into a URL path).</summary>
    internal static (string Token, string Uhs, string Xuid) ParseXsts(string json)
    {
        var token = Field(json, "Token");
        using var doc = Parse(json);
        if (!doc.RootElement.TryGetProperty("DisplayClaims", out var claims) || claims.ValueKind != JsonValueKind.Object
            || !claims.TryGetProperty("xui", out var xui) || xui.ValueKind != JsonValueKind.Array || xui.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Xbox XSTS answer had no user.");
        }

        var first = xui[0];
        var uhs = first.ValueKind == JsonValueKind.Object && first.TryGetProperty("uhs", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        var xid = first.ValueKind == JsonValueKind.Object && first.TryGetProperty("xid", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
        if (uhs is null || uhs.Length is 0 or > 64 || !uhs.All(char.IsAsciiLetterOrDigit) || xid is null || !Digits().IsMatch(xid))
        {
            throw new InvalidDataException("Xbox XSTS answer had an unexpected user hash or ID.");
        }

        return (token, uhs, xid);
    }

    /// <summary>Games from the title history with a package family name in the shape a local Xbox install uses; apps skipped.</summary>
    internal static List<Title> ParseTitleHistory(string json)
    {
        using var doc = Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("titles", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Xbox title history had no titles.");
        }

        var titles = new List<Title>();
        foreach (var t in list.EnumerateArray())
        {
            if (t.ValueKind != JsonValueKind.Object || Str(t, "type") != "Game")
            {
                continue;
            }

            var titleId = t.TryGetProperty("titleId", out var id) ? id.ValueKind switch
            {
                JsonValueKind.String => id.GetString(),
                JsonValueKind.Number => id.GetRawText(),
                _ => null,
            } : null;
            var pfn = Str(t, "pfn");
            var name = TitleSanitizer.Clean(Str(t, "name"));
            if (titleId is null || !Digits().IsMatch(titleId) || pfn is null || !IdPatterns.IsValid(SourceId.Xbox, pfn) || name is null || name.Length > 200)
            {
                continue;
            }

            DateTimeOffset? last = null;
            if (t.TryGetProperty("titleHistory", out var h) && h.ValueKind == JsonValueKind.Object && Str(h, "lastTimePlayed") is { } lp
                && DateTimeOffset.TryParse(lp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var lv))
            {
                last = lv;
            }

            titles.Add(new Title(titleId, pfn, name, last));
            if (titles.Count > AccountImport.MaxGames)
            {
                throw new InvalidDataException("Too many titles.");
            }
        }

        return titles;
    }

    /// <summary>{ statlistscollection: [ { stats: [ { titleid, name: "MinutesPlayed", value } ] } ] } to minutes per title ID.</summary>
    internal static Dictionary<string, int> ParseMinutesPlayed(string json)
    {
        using var doc = Parse(json);
        var minutes = new Dictionary<string, int>(StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("statlistscollection", out var lists) || lists.ValueKind != JsonValueKind.Array)
        {
            return minutes;
        }

        foreach (var l in lists.EnumerateArray())
        {
            if (l.ValueKind != JsonValueKind.Object || !l.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var s in stats.EnumerateArray())
            {
                if (s.ValueKind == JsonValueKind.Object && Str(s, "name") == "MinutesPlayed" && Str(s, "titleid") is { } id && Digits().IsMatch(id)
                    && Str(s, "value") is { } v && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var m))
                {
                    minutes[id] = m;
                }
            }
        }

        return minutes;
    }

    private static Dictionary<string, string> Query(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            var key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
            var value = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            values.TryAdd(key, value);
        }

        return values;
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
            throw new InvalidDataException("Xbox answer was not valid JSON.", ex);
        }
    }
}
