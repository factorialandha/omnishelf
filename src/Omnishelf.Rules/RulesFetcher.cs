using System.Net;

namespace Omnishelf.Rules;

/// <summary>
/// Downloads a newer rules bundle and hands it to <see cref="RulesStore.TryAccept"/>, which checks the
/// signature against the pinned keys before anything parses the bytes (threat T6). The address is built
/// into the app; the only override is turning it off. No cookies, no auth header, nothing about the user:
/// two plain GETs, each streamed to a hard cap (bundle 1 MB, signature exactly 64 bytes), 30 s timeout.
/// GitHub serves "latest" assets through two redirects (to the tagged release, then to storage), so at
/// most those two are followed, each checked against where it may go.
/// </summary>
public sealed class RulesFetcher(HttpMessageHandler handler, Uri bundleUrl)
{
    /// <summary>The latest release's bundle (the release job publishes it with its .sig next to it).</summary>
    public static readonly Uri DefaultUrl = new(Omnishelf.Core.PublicRepo.LatestDownloadUrl + "omnishelf-rules.json");

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Where GitHub sends release-asset downloads.</summary>
    private static readonly string[] AssetHosts = ["objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    /// <summary>A handler that never follows redirects and keeps no cookies, for <see cref="RulesFetcher"/>.</summary>
    public static HttpMessageHandler CreateHandler() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };

    /// <summary>The address to use: the built-in one, or null when OMNISHELF_RULES_URL is "off".</summary>
    public static Uri? Configured(string? setting) =>
        string.Equals(setting, "off", StringComparison.OrdinalIgnoreCase) ? null : DefaultUrl;

    /// <summary>Fetch, verify and (if newer) save. Never throws for a network or server problem.</summary>
    public async Task<RulesAcceptResult?> CheckAsync(RulesStore store, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!store.CanAcceptDownloads)
        {
            // No key pinned in this build: nothing could be trusted, so nothing is asked for.
            return null;
        }

        using var http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Omnishelf/0.1");
        try
        {
            var (bundle, release) = await GetCappedAsync(http, bundleUrl, RulesBundle.MaxBytes, cancel).ConfigureAwait(false);
            if (bundle is null)
            {
                return RulesAcceptResult.TooLarge;
            }

            // The signature comes from the same release the bundle did ("latest" can move between the two).
            var sigUrl = new Uri((release ?? bundleUrl).AbsoluteUri + ".sig");
            var (signature, _) = await GetCappedAsync(http, sigUrl, RulesSignature.SignatureLength, cancel).ConfigureAwait(false);
            if (signature is null || signature.Length != RulesSignature.SignatureLength)
            {
                return RulesAcceptResult.BadSignature;
            }

            return store.TryAccept(bundle, signature);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or RulesFetchException)
        {
            return null;
        }
    }

    /// <summary>
    /// The body, read up to <paramref name="cap"/> bytes (null when it's longer), and the tagged release
    /// address GitHub resolved "latest" to, if it did.
    /// </summary>
    internal static async Task<(byte[]? Body, Uri? Release)> GetCappedAsync(HttpClient http, Uri url, int cap, CancellationToken cancel)
    {
        var (response, release) = await SendFollowingGitHubRedirectsAsync(http, url, cancel).ConfigureAwait(false);
        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new RulesFetchException($"Rules server answered {(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentLength > cap)
            {
                return (null, release);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            var buffer = new byte[cap + 1];
            var total = 0;
            int n;
            while (total < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(total), cancel).ConfigureAwait(false)) > 0)
            {
                total += n;
            }

            return (total > cap ? null : buffer[..total], release);
        }
    }

    /// <summary>
    /// GitHub answers releases/latest/download/X with a redirect to releases/download/TAG/X on github.com,
    /// which redirects to its release-asset storage. So at most two redirects are followed: one that stays
    /// on github.com in this repository's release downloads for the same file, and one to an asset host,
    /// after which nothing more is followed.
    /// </summary>
    private static async Task<(HttpResponseMessage Response, Uri? Release)> SendFollowingGitHubRedirectsAsync(HttpClient http, Uri url, CancellationToken cancel)
    {
        Uri? release = null;
        var current = url;
        for (var hop = 0; ; hop++)
        {
            var response = await http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
            {
                return (response, release);
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (hop >= MaxRedirects || location is null)
            {
                throw new RulesFetchException(location is null ? "Redirect without a location." : "Too many redirects.");
            }

            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            if (next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo.Length > 0)
            {
                throw new RulesFetchException("Redirect that isn't plain https.");
            }

            if (AssetHosts.Contains(next.Host, StringComparer.OrdinalIgnoreCase))
            {
                // Storage is the end of the chain: anything it redirects to is refused above on the next pass.
                hop = MaxRedirects - 1;
            }
            else if (release is null && IsTaggedRelease(next, url))
            {
                release = next;
            }
            else
            {
                throw new RulesFetchException("Redirect to somewhere other than this repository's release files.");
            }

            current = next;
        }
    }

    private const int MaxRedirects = 2;

    private const string ReleaseDownloads = Omnishelf.Core.PublicRepo.ReleaseDownloadsPath;

    /// <summary>https://github.com/OWNER/NAME/releases/download/TAG/FILE (<see cref="Omnishelf.Core.PublicRepo"/>), for the same FILE.</summary>
    internal static bool IsTaggedRelease(Uri next, Uri requested)
    {
        if (!string.Equals(next.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || next.Query.Length > 0
            || !next.AbsolutePath.StartsWith(ReleaseDownloads, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = next.AbsolutePath[ReleaseDownloads.Length..].Split('/');
        var file = requested.AbsolutePath[(requested.AbsolutePath.LastIndexOf('/') + 1)..];
        return rest.Length == 2 && rest[0].Length > 0 && rest[0] is not ("." or "..") && rest[1] == file;
    }
}

public sealed class RulesFetchException : Exception
{
    public RulesFetchException()
    {
    }

    public RulesFetchException(string message)
        : base(message)
    {
    }

    public RulesFetchException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
