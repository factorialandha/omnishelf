using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Rules;

namespace Omnishelf.Sources.Accounts;

/// <summary>
/// A sign-in that ends on one answer the store's own page receives (Ubisoft): there is no redirect or usable
/// cookie, so the window passively watches for that exact answer. Nothing is injected, and what the page
/// sends (the password is in there) is never looked at.
/// </summary>
public interface IResponseSignIn
{
    Uri SignInUri { get; }

    /// <summary>Largest answer read.</summary>
    int MaxAnswerBytes { get; }

    /// <summary>True only for the one sign-in answer: exact method and URL, success, JSON, asked for by the store's own page.</summary>
    bool IsSignInAnswer(string? method, string? uri, int status, string? contentType, string? askedBy);

    /// <summary>The short-lived session in the answer; null when it has none yet (a two-step code is still to come).</summary>
    SessionTicket? ReadTicket(string json);

    Task<AccountImport> ImportWithTicketAsync(IAccountHttp http, SessionTicket ticket, DateTimeOffset now, CancellationToken ct);
}

/// <summary>A signed-in session, held in memory for one import only.</summary>
public sealed record SessionTicket(string Ticket, string SessionId, string UserId)
{
    /// <summary>Never print any of it.</summary>
    public override string ToString() => "SessionTicket { (redacted) }";
}

/// <summary>A game already in the library, and the ID Ubisoft's statistics know it by.</summary>
public sealed record UbisoftGame(string ExternalId, string Title, string SpaceId);

/// <summary>
/// Ubisoft Connect playtime: Ubisoft's own sign-in page with Ubisoft Connect's public app ID (from the signed
/// rules bundle), then one read per game Omnishelf already lists. It never adds a game: Ubisoft's local files
/// say which games there are. Ubisoft keeps the time as one of each game's statistics, under a name that
/// differs per game, and some games have none; those stay without a playtime. The session lives in memory
/// for this import only. The code is written for this project from the service's own answers.
/// </summary>
/// <param name="client">Ubisoft Connect's public IDs.</param>
/// <param name="games">The library's Ubisoft games, looked up only once signed in.</param>
/// <param name="pause">Waits between reads; tests pass their own.</param>
public sealed partial class UbisoftAccountProvider(UbisoftClient client, Func<IReadOnlyList<UbisoftGame>>? games = null, Func<TimeSpan, CancellationToken, Task>? pause = null)
    : IAccountProvider, IResponseSignIn
{
    /// <summary>Most games asked about in one import.</summary>
    public const int MaxGames = 300;

    public const int MaxTicketLength = 4096;

    /// <summary>Above this a figure isn't believed (100,000 hours).</summary>
    public const long MaxSeconds = 100_000L * 3600;

    /// <summary>About five reads a second.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(200);

    private const string SessionsUrl = "https://public-ubiservices.ubi.com/v3/profiles/sessions";

    /// <summary>One statistic holding the whole time played, in the order they are believed. Games use one of these.</summary>
    private static readonly string[] TotalNames = ["TotalAbsolutePlaytime", "TotalPlaytime", "Playtime", "PlaytimeCustom", "PPTotalPlayTime"];

    /// <summary>Games without a total split it in these, which don't overlap.</summary>
    private static readonly string[] PartNames = ["SoloGlobalPlaytime", "CoopGlobalPlaytime", "PvPGlobalPlaytime"];

    [GeneratedRegex(@"^[A-Za-z0-9+/=_.\-]+\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex TicketShape();

    public SourceId Source => SourceId.Ubisoft;

    public AccountEndpoints Endpoints => AccountEndpoints.Ubisoft;

    public int MaxAnswerBytes => 16 * 1024;

    public Uri SignInUri => new(
        "https://connect.ubisoft.com/login?appId=" + client.AppId + "&genomeId=" + client.GenomeId
        + "&lang=en-US&nextUrl=https%3A%2F%2Fconnect.ubisoft.com%2Fready");

    /// <summary>Never by cookies: the sign-in answer is the only way in.</summary>
    public Task<AccountImport?> TryImportAsync(IAccountHttp http, DateTimeOffset now, CancellationToken ct) => Task.FromResult<AccountImport?>(null);

    public bool IsSignInAnswer(string? method, string? uri, int status, string? contentType, string? askedBy) =>
        method == "POST" && uri == SessionsUrl && status == 200
        && contentType is not null && contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase)
        && Uri.TryCreate(askedBy, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps
        && page.IsDefaultPort && page.UserInfo.Length == 0 && page.IdnHost.Equals(SignInUri.IdnHost, StringComparison.OrdinalIgnoreCase);

    public SessionTicket? ReadTicket(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && Str(root, "ticket") is { Length: > 0 and <= MaxTicketLength } ticket && TicketShape().IsMatch(ticket)
                && Uuid(Str(root, "sessionId")) is { } session && Uuid(Str(root, "userId")) is { } user
                ? new SessionTicket(ticket, session, user)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<AccountImport> ImportWithTicketAsync(IAccountHttp http, SessionTicket ticket, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(ticket);
        var user = Uuid(ticket.UserId) ?? throw new InvalidDataException("Ubisoft sign-in had an unexpected user.");
        var auth = new AccountAuth("Ubi_v1 t=" + ticket.Ticket,
        [
            new("Ubi-AppId", client.AppId),
            new("Ubi-SessionId", ticket.SessionId),
            new("Ubi-LocaleCode", "en-US"),
            new("Ubi-RequestedPlatformType", "uplay"),
        ]);

        var wait = pause ?? Task.Delay;
        var found = new List<AccountGame>();
        var answered = 0;
        var failed = 0;
        var asked = 0;
        var known = await Task.Run(() => games?.Invoke() ?? [], ct).ConfigureAwait(false);
        foreach (var game in known.DistinctBy(g => g.ExternalId).Take(MaxGames))
        {
            if (!IdPatterns.IsValid(Source, game.ExternalId) || Uuid(game.SpaceId) is not { } space)
            {
                continue;
            }

            if (asked++ > 0)
            {
                await wait(Gap, ct).ConfigureAwait(false);
            }

            var response = await http.GetAsync(new Uri("https://public-ubiservices.ubi.com/v1/profiles/" + user + "/statscard?spaceId=" + space), auth, ct).ConfigureAwait(false);
            if (response.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                // Signed out, refused or asked to slow down: stop here, never try again by ourselves.
                throw new InvalidDataException("Ubisoft statistics refused (" + (int)response.Status + ").");
            }

            if (response.IsJson)
            {
                answered++;
                if (ParseMinutes(response.Body) is { } minutes)
                {
                    found.Add(new AccountGame(game.ExternalId, game.Title, minutes));
                }
            }
            else if (response.Status is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
            {
                answered++; // The game keeps no statistics, or this account has none for it.
            }
            else
            {
                failed++;
            }
        }

        return answered == 0 && failed > 0
            ? throw new InvalidDataException("Ubisoft statistics didn't answer.")
            : new AccountImport(Source, now, found);
    }

    /// <summary>
    /// <c>{ "Statscards": [ { "statName", "value", "unit" } ] }</c> to whole minutes played: the first known total,
    /// or the sum of the known parts. Null when the game reports neither, or a figure that can't be right.
    /// </summary>
    internal static int? ParseMinutes(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Ubisoft statistics weren't valid JSON.", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Statscards", out var cards) || cards.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Ubisoft statistics had an unexpected shape.");
            }

            var seconds = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var c in cards.EnumerateArray())
            {
                if (c.ValueKind == JsonValueKind.Object && Str(c, "statName") is { } name && (TotalNames.Contains(name) || PartNames.Contains(name))
                    && Str(c, "unit") is { } unit && unit.Equals("Seconds", StringComparison.OrdinalIgnoreCase)
                    && Number(c) is { } value && double.IsFinite(value) && value > 0 && value <= MaxSeconds)
                {
                    seconds.TryAdd(name, value);
                }
            }

            var total = TotalNames.Where(seconds.ContainsKey).Select(n => seconds[n]).FirstOrDefault();
            if (total <= 0)
            {
                total = PartNames.Sum(n => seconds.GetValueOrDefault(n));
            }

            var minutes = (int)(Math.Min(total, MaxSeconds) / 60);
            return minutes > 0 ? minutes : null;
        }
    }

    private static double? Number(JsonElement card) =>
        !card.TryGetProperty("value", out var v) ? null
        : v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d
        : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s) ? s
        : null;

    private static string? Uuid(string? value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? id.ToString("D") : null;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
