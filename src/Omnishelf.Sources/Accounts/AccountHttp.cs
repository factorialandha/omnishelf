using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Omnishelf.Sources.Accounts;

/// <summary>One response from a store's library endpoint: the status and up to <see cref="AccountHttp.MaxBodyBytes"/> of body.</summary>
public sealed record AccountResponse(HttpStatusCode Status, string Body, string? MediaType)
{
    public bool IsJson => Status == HttpStatusCode.OK && MediaType is not null && MediaType.Contains("json", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// GET to the store's allow-listed library endpoints, plus (Epic) the one OAuth code exchange. Tests swap
/// in a fake.
/// </summary>
public interface IAccountHttp
{
    /// <summary>A GET with the sign-in window's cookies for the URL's host.</summary>
    Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct);

    /// <summary>A GET with a token (and the store's fixed headers) and no cookies.</summary>
    Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct) =>
        throw new NotSupportedException("This store has no token.");

    /// <summary>A POST to one of the store's fixed POST endpoints, no cookies. Code builds <paramref name="body"/>.</summary>
    Task<AccountResponse> PostAsync(Uri uri, AccountBody body, AccountAuth? auth, CancellationToken ct) =>
        throw new NotSupportedException("This store has no POST endpoints.");
}

/// <summary>An Authorization header value and the store's fixed extra headers (such as an API version).</summary>
public sealed record AccountAuth(string? Authorization, IReadOnlyList<KeyValuePair<string, string>> Headers)
{
    public static AccountAuth Bearer(string token) => new("bearer " + token, []);

    public static AccountAuth Basic(string user, string password) =>
        new("basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(user + ":" + password)), []);

    /// <summary>Never print the token.</summary>
    public override string ToString() => "AccountAuth { (redacted) }";
}

/// <summary>A POST body: a form (OAuth) or JSON that code serialised. Tests read it back.</summary>
public sealed record AccountBody(IReadOnlyList<KeyValuePair<string, string>>? Form, string? Json)
{
    public static AccountBody FormOf(params KeyValuePair<string, string>[] fields) => new(fields, null);

    public static AccountBody JsonOf<T>(T value) => new(null, System.Text.Json.JsonSerializer.Serialize(value));

    /// <summary>Never print a form: it holds one-time codes.</summary>
    public override string ToString() => "AccountBody { (redacted) }";
}

/// <summary>A cookie copied out of the sign-in window, kept in memory only for the length of one import.</summary>
public sealed record SessionCookie(string Name, string Value, string Domain, string Path);

/// <summary>Raised when code asks for a URL that isn't on the store's read-only list. A bug, never retried.</summary>
public sealed class AccountEndpointDeniedException(string message) : Exception(message)
{
    public AccountEndpointDeniedException()
        : this("Endpoint not allowed.")
    {
    }

    public AccountEndpointDeniedException(string message, Exception inner)
        : this(message + " " + inner.Message)
    {
    }
}

/// <summary>
/// Sends the sign-in window's cookies for the store's API hosts, by hand, to allow-listed GET endpoints.
/// No redirects are followed (a redirect to a sign-in page means "not signed in", and following one could
/// leave the list), the platform's normal certificate checks apply unchanged, bodies are capped, and the
/// cookies are never written anywhere or logged (threat rows T19, T22).
/// </summary>
public sealed class AccountHttp : IAccountHttp, IDisposable
{
    public const int MaxBodyBytes = 4 * 1024 * 1024;

    private readonly AccountEndpoints endpoints;
    private readonly IReadOnlyList<SessionCookie> cookies;
    private readonly HttpClient client;

    public AccountHttp(AccountEndpoints endpoints, IEnumerable<SessionCookie> cookies, string? userAgent)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(cookies);
        this.endpoints = endpoints;
        this.cookies = [.. cookies.Where(c => endpoints.AllowsCookieDomain(c.Domain))];
        client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = endpoints.MaxBodyBytes,
        };
        if (!string.IsNullOrWhiteSpace(userAgent) && userAgent.Length <= 512)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        }

        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct)
    {
        if (!endpoints.AllowsApi(uri))
        {
            throw new AccountEndpointDeniedException("Not a read-only library endpoint.");
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var header = CookieHeaderFor(uri);
        if (header.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("Cookie", header);
        }

        return SendAsync(request, ct);
    }

    public Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        if (!endpoints.AllowsApi(uri))
        {
            throw new AccountEndpointDeniedException("Not a read-only library endpoint.");
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        AddAuth(request, auth);
        return SendAsync(request, ct);
    }

    public Task<AccountResponse> PostAsync(Uri uri, AccountBody body, AccountAuth? auth, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!endpoints.AllowsPost(uri))
        {
            throw new AccountEndpointDeniedException("Not one of the store's POST endpoints.");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = body.Form is { } form ? new FormUrlEncodedContent(form)
                : new StringContent(body.Json ?? "{}", Encoding.UTF8, "application/json"),
        };
        if (auth is not null)
        {
            AddAuth(request, auth);
        }

        return SendAsync(request, ct);
    }

    private static void AddAuth(HttpRequestMessage request, AccountAuth auth)
    {
        if (auth.Authorization is { } value)
        {
            if (!IsHeaderValue(value))
            {
                throw new ArgumentException("Not a usable Authorization value.", nameof(auth));
            }

            request.Headers.TryAddWithoutValidation("Authorization", value);
        }

        foreach (var (name, v) in auth.Headers)
        {
            if (!IsToken(name) || !IsHeaderValue(v) || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Not a usable header.", nameof(auth));
            }

            request.Headers.TryAddWithoutValidation(name, v);
        }
    }

    // Printable ASCII only, so a value from a response can't add a header line.
    private static bool IsHeaderValue(string value) => value.Length is > 0 and <= 16384 && value.All(c => c is >= ' ' and < (char)127);

    private async Task<AccountResponse> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var owned = request;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > endpoints.MaxBodyBytes)
        {
            throw new InvalidDataException("Response too large.");
        }

        var body = await ReadCappedAsync(response.Content, ct, endpoints.MaxBodyBytes).ConfigureAwait(false);
        return new AccountResponse(response.StatusCode, body, response.Content.Headers.ContentType?.MediaType);
    }

    internal string CookieHeaderFor(Uri uri)
    {
        var sb = new StringBuilder();
        foreach (var c in cookies)
        {
            var domain = c.Domain.TrimStart('.');
            var hostMatches = uri.IdnHost.Equals(domain, StringComparison.OrdinalIgnoreCase)
                || uri.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
            var path = string.IsNullOrEmpty(c.Path) ? "/" : c.Path;
            if (!hostMatches || !uri.AbsolutePath.StartsWith(path, StringComparison.Ordinal) || !IsToken(c.Name) || c.Value.Any(ch => ch is ';' or '\r' or '\n'))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append("; ");
            }

            sb.Append(c.Name).Append('=').Append(c.Value);
        }

        return sb.ToString();
    }

    private static bool IsToken(string name) =>
        name.Length is > 0 and <= 256 && name.All(ch => ch > ' ' && ch < 127 && "()<>@,;:\\\"/[]?={}".IndexOf(ch, StringComparison.Ordinal) < 0);

    internal static async Task<string> ReadCappedAsync(HttpContent content, CancellationToken ct, int max = MaxBodyBytes)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        try
        {
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > max)
                {
                    throw new InvalidDataException("Response too large.");
                }

                buffer.Write(chunk, 0, read);
            }
        }
        catch (IOException ex)
        {
            // A connection cut in the middle of the answer is the same network failure as one cut before it,
            // which HttpClient reports as HttpRequestException.
            throw new HttpRequestException("The connection was cut.", ex);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public void Dispose() => client.Dispose();
}
