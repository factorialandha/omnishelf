using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// What a store sign-in may touch, compiled in (threat rows T20, T22). The sign-in window may only
/// show pages on <see cref="NavigationHosts"/> (anything else opens in the user's own browser), and
/// Omnishelf itself may only send GET requests to <see cref="ApiPrefixes"/>: read-only library pages,
/// never anything that buys, changes the account or adds friends. The rules bundle can turn a store
/// off but can never add a host or an endpoint here.
/// </summary>
/// <param name="SignInPage">Where the sign-in window starts.</param>
/// <param name="NavigationHosts">The store's own domains: the only top-level pages the window shows.</param>
/// <param name="ApiPrefixes">The read-only library endpoints (exact host, path prefix).</param>
/// <param name="CookieDomains">The store's own registrable domains, whose cookies may be copied out besides the API hosts' own.</param>
/// <param name="FrameHosts">Outside hosts a frame inside the sign-in page may load besides <see cref="NavigationHosts"/>: the captcha and the cookie banner, without which sign-in can stall. Ad and tracker frames are cancelled.</param>
public sealed record AccountEndpoints(Uri SignInPage, IReadOnlyList<string> NavigationHosts, IReadOnlyList<Uri> ApiPrefixes, IReadOnlyList<string> CookieDomains, IReadOnlyList<string> FrameHosts)
{
    /// <summary>
    /// The only URLs Omnishelf may POST to for this store (threat row T22), compiled in and never taken from
    /// the rules: the sign-in code exchange and, for Xbox, the token steps and the read-only stats batch.
    /// Exact https URLs with no query; empty for cookie-only stores. Code builds every request body.
    /// </summary>
    public IReadOnlyList<Uri> PostEndpoints { get; init; } = [];

    /// <summary>When set, a GET must also match this whole URL, query included (after <see cref="ApiPrefixes"/>).</summary>
    public System.Text.RegularExpressions.Regex? ApiPattern { get; init; }

    /// <summary>Largest answer read from this store.</summary>
    public int MaxBodyBytes { get; init; } = AccountHttp.MaxBodyBytes;

    /// <summary>True only for exactly one of <see cref="PostEndpoints"/>, with no query.</summary>
    public bool AllowsPost(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0
        && PostEndpoints.Any(p => uri.IdnHost.Equals(p.IdnHost, StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath == p.AbsolutePath);

    /// <summary>True for an https page on one of the store's sign-in hosts (the host itself or a subdomain of it).</summary>
    public bool AllowsNavigation(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        // about:blank is where every window starts; nothing else that isn't https is shown.
        if (uri.Scheme == "about" && uri.AbsolutePath == "blank")
        {
            return true;
        }

        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
        {
            return false;
        }

        return OnHosts(uri, NavigationHosts);
    }

    /// <summary>
    /// True for a frame the sign-in page may load: an https page on the store's own hosts or on one of
    /// <see cref="FrameHosts"/> (the host itself or a subdomain), or an empty frame (about:blank, about:srcdoc).
    /// </summary>
    public bool AllowsFrame(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (uri.Scheme == "about")
        {
            return uri.AbsolutePath is "blank" or "srcdoc";
        }

        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
        {
            return false;
        }

        // "host/path/" allows only that part of a host that serves much else (Google's captcha).
        return OnHosts(uri, NavigationHosts) || OnHosts(uri, FrameHosts)
            || FrameHosts.Any(f => f.Contains('/', StringComparison.Ordinal) && (uri.IdnHost + uri.AbsolutePath).StartsWith(f, StringComparison.OrdinalIgnoreCase));
    }

    private static bool OnHosts(Uri uri, IReadOnlyList<string> hosts)
    {
        var host = uri.IdnHost;
        return hosts.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True for an https URL under one of the read-only library endpoints (same host, path prefix).</summary>
    public bool AllowsApi(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
        {
            return false;
        }

        // Compare the escaped path so "%2e%2e" or a backslash can't climb out of a prefix.
        var path = uri.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        // A prefix ending in "/" or "(" covers what follows; any other entry is an exact path (so
        // ".../redirect" doesn't also allow ".../redirectX").
        return (ApiPattern?.IsMatch(uri.AbsoluteUri) ?? true) && ApiPrefixes.Any(p => uri.IdnHost.Equals(p.IdnHost, StringComparison.OrdinalIgnoreCase)
            && path.StartsWith(p.AbsolutePath, StringComparison.Ordinal)
            && (path.Length == p.AbsolutePath.Length || p.AbsolutePath[^1] is '/' or '('));
    }

    /// <summary>
    /// Cookies Omnishelf may copy out of the sign-in window: a cookie whose domain is exactly an API host or
    /// one of the store's own registrable domains. Never a bare suffix such as "com".
    /// </summary>
    public bool AllowsCookieDomain(string? domain)
    {
        if (string.IsNullOrEmpty(domain))
        {
            return false;
        }

        var d = domain.TrimStart('.');
        return ApiPrefixes.Any(p => p.IdnHost.Equals(d, StringComparison.OrdinalIgnoreCase))
            || CookieDomains.Any(c => c.Equals(d, StringComparison.OrdinalIgnoreCase));
    }

    public static AccountEndpoints? For(SourceId source) => source.Value switch
    {
        "gog" => Gog,
        "battlenet" => BattleNet,
        "epic" => Epic,
        "xbox" => Xbox,
        "itch" => Itch,
        "ubisoft" => Ubisoft,
        _ => null,
    };

    /// <summary>GOG: the website's own sign-in; library and playtime from the account pages (as PlayniteExtensions' GogLibrary).</summary>
    public static AccountEndpoints Gog { get; } = new(
        new Uri("https://www.gog.com/account/"),
        ["gog.com"],
        [
            new Uri("https://menu.gog.com/v1/account/basic"),
            new Uri("https://www.gog.com/u/"),
            new Uri("https://www.gog.com/account/getFilteredProducts"),
        ],
        ["gog.com"],
        // Seen on a real sign-in (2026-12-07): Cloudflare Turnstile and the Cookiebot consent banner.
        ["challenges.cloudflare.com", "consentcdn.cookiebot.com"]);

    /// <summary>Battle.net: the account site's sign-in; the games-and-subs list (as PlayniteExtensions' BattleNetLibrary).</summary>
    public static AccountEndpoints BattleNet { get; } = new(
        new Uri("https://account.battle.net/"),
        ["battle.net", "blizzard.com"],
        [
            new Uri("https://account.battle.net/api/games-and-subs"),
        ],
        ["battle.net"],
        // Captcha providers Battle.net's sign-in is known to use.
        ["challenges.cloudflare.com", "hcaptcha.com", "arkoselabs.com"]);

    /// <summary>
    /// Epic: the website's sign-in, then the launcher's OAuth code exchange, the library and playtime
    /// services and the catalog (as PlayniteExtensions' EpicLibrary). Cookies only reach the code page;
    /// the library calls carry the short-lived token instead.
    /// </summary>
    public static AccountEndpoints Epic { get; } = new(
        new Uri("https://www.epicgames.com/id/login?redirectUrl=https%3A%2F%2Fwww.epicgames.com%2Faccount%2Fpersonal"),
        ["epicgames.com"],
        [
            new Uri("https://www.epicgames.com/id/api/redirect"),
            new Uri("https://library-service.live.use1a.on.epicgames.com/library/api/public/items"),
            new Uri("https://library-service.live.use1a.on.epicgames.com/library/api/public/playtime/account/"),
            new Uri("https://catalog-public-service-prod06.ol.epicgames.com/catalog/api/shared/namespace/"),
        ],
        ["epicgames.com"],
        // Epic's sign-in loads its captcha (hCaptcha, Arkose) and Cloudflare's check in frames; to confirm on a real run.
        ["hcaptcha.com", "arkoselabs.com", "challenges.cloudflare.com"])
    {
        PostEndpoints = [new Uri("https://account-public-service-prod03.ol.epicgames.com/account/api/oauth/token")],
    };

    /// <summary>
    /// Xbox: Microsoft's consumer sign-in pages only (login.live.com, account.live.com); the code comes back
    /// on a redirect, so no cookies are ever copied. Four fixed POSTs (code exchange, Xbox Live user token,
    /// XSTS token, the read-only stats batch) and one GET pattern (title history).
    /// </summary>
    public static AccountEndpoints Xbox { get; } = new(
        new Uri("https://login.live.com/oauth20_authorize.srf"),
        // login.microsoft.com: Microsoft's sign-in moves there after the email step (seen on a real run,
        // 2026-12-07); the code still only comes back on login.live.com/oauth20_desktop.srf.
        ["login.live.com", "account.live.com", "login.microsoft.com"],
        [new Uri("https://titlehub.xboxlive.com/users/xuid(")],
        [],
        // Microsoft's own sign-in risk check frames (fingerprint and device check) on the email page.
        ["fpt.live.com", "df.cfp.microsoft.com"])
    {
        PostEndpoints =
        [
            new Uri("https://login.live.com/oauth20_token.srf"),
            new Uri("https://user.auth.xboxlive.com/user/authenticate"),
            new Uri("https://xsts.auth.xboxlive.com/xsts/authorize"),
            new Uri("https://userstats.xboxlive.com/batch"),
        ],
    };

    /// <summary>
    /// Ubisoft: its sign-in page only, and one read: a game's statistics for the signed-in account. No cookies and
    /// no POST. Frames: the captcha its page loads (seen 2026-12-28), limited to the captcha's own path.
    /// </summary>
    public static AccountEndpoints Ubisoft { get; } = new(
        new Uri("https://connect.ubisoft.com/login"),
        ["connect.ubisoft.com"],
        [new Uri("https://public-ubiservices.ubi.com/v1/profiles/")],
        [],
        ["www.google.com/recaptcha/"])
    {
        ApiPattern = new System.Text.RegularExpressions.Regex(
            @"^https://public-ubiservices\.ubi\.com/v1/profiles/[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}/statscard\?spaceId=[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)),
        MaxBodyBytes = 64 * 1024,
    };

    /// <summary>itch.io: no sign-in window (the user pastes an API key); one documented read-only endpoint.</summary>
    public static AccountEndpoints Itch { get; } = new(
        new Uri("https://itch.io/user/settings/api-keys"),
        [],
        [new Uri("https://api.itch.io/profile/owned-keys")],
        [],
        []);
}
