using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Library;

/// <summary>Which IGDB image: a wide artwork (the game page backdrop), a screenshot, or a cover (Explore suggestions).</summary>
public enum IgdbImage
{
    Art,
    Shot,
    Cover,
}

/// <summary>
/// Cover art, and the game page's details and images, from the Omnishelf metadata proxy, kept on disk under <c>%LOCALAPPDATA%\Omnishelf\art</c>.
/// Only the store ID and title are sent. Files are named by a hash of the ID, never the ID itself, and
/// only real JPEG, PNG or WebP data up to 2 MB is written. A game with no cover is asked about again
/// after a day (the proxy remembers its own misses, so that costs it no upstream call). A 429 or 503 pauses every download for its Retry-After (at most five minutes).
/// </summary>
public sealed class CoverCache(HttpClient http, Uri proxyBase, string folder, TimeProvider? time = null) : IDisposable
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public static readonly TimeSpan MissRetry = TimeSpan.FromDays(1);

    /// <summary>
    /// New, Upcoming and genre lists are asked for again sooner after a "none": a 404 there usually means a
    /// server that doesn't have the lists yet, and they're one request each, not one per game.
    /// </summary>
    public static readonly TimeSpan ListMissRetry = TimeSpan.FromMinutes(15);

    /// <summary>Backdrops and screenshots are bigger than covers.</summary>
    public const int MaxWideBytes = 4 * 1024 * 1024;

    /// <summary>How long saved game details are used before they're asked for again.</summary>
    public static readonly TimeSpan DetailsRefresh = TimeSpan.FromDays(30);

    /// <summary>Longest pause a 429 or 503 can ask for, and the pause when it doesn't say.</summary>
    public static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultPause = TimeSpan.FromMinutes(1);

    /// <summary>How many times one cover is asked for again after being told to wait.</summary>
    private const int ThrottledAttempts = 3;

    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly SemaphoreSlim gate = new(4);

    /// <summary>The wait the proxy asked for on art, details and lists. Prices have their own, so a price outage never stops art.</summary>
    private readonly Pauser artPause = new(time ?? TimeProvider.System);
    private readonly Pauser salePause = new(time ?? TimeProvider.System);

    public void Dispose() => gate.Dispose();

    /// <summary>How much longer every art download waits because the proxy said "wait"; zero when it didn't.</summary>
    public TimeSpan PausedFor => artPause.Left;

    /// <summary>
    /// The local cover file for this game, downloading it first if needed (and <paramref name="download"/>
    /// allows); null when there is none. With downloads off, only covers already saved are used.
    /// </summary>
    public async Task<string?> GetAsync(DetectedGame game, CancellationToken ct, bool download = true)
    {
        ArgumentNullException.ThrowIfNull(game);
        // Games added by hand have no store ID the proxy could look up; they use a custom cover.
        if (game.Source == SourceId.Manual || !IdPatterns.IsValid(game.Source, game.ExternalId))
        {
            return null;
        }

        var stem = Path.Combine(folder, game.Source.Value, Hash(game.ExternalId));
        var file = stem + ".img";
        if (File.Exists(file))
        {
            return file;
        }

        if (!download)
        {
            return null;
        }

        // ".miss", not the ".none" that 0.1.1716 wrote: those were remembered for a week, some of them for
        // games the proxy can now find (trademark signs in names, newer Steam games), so they're dropped.
        DeleteQuietly(stem + ".none");
        return await FetchAsync(CoverUri(game), file, stem + ".miss", MaxBytes, IsImage, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The game page's details for this game (from IGDB, through the proxy), downloading them first if
    /// needed and allowed; null when there are none. Kept on disk and asked for again after a month.
    /// </summary>
    public async Task<GameDetails?> GetDetailsAsync(DetectedGame game, CancellationToken ct, bool download = true)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.Source == SourceId.Manual || !IdPatterns.IsValid(game.Source, game.ExternalId))
        {
            return null;
        }

        // Keyed by ID and title, like the proxy, so a renamed game asks again.
        var stem = Path.Combine(folder, "details", game.Source.Value, Hash(game.ExternalId + "\n" + game.Title));
        var file = stem + ".json";
        var saved = File.Exists(file) ? Read(file) : null;
        if (saved is not null && (!download || clock.GetUtcNow() - File.GetLastWriteTimeUtc(file) < DetailsRefresh))
        {
            return saved;
        }

        if (!download)
        {
            return null;
        }

        var path = await FetchAsync(DetailsUri(game), file, stem + ".miss", GameDetails.MaxBytes,
            data => GameDetails.Parse(data) is { IsEmpty: false }, ct).ConfigureAwait(false);
        return path is null ? saved : Read(path);

        static GameDetails? Read(string file)
        {
            try
            {
                return GameDetails.Parse(File.ReadAllBytes(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// A game's Explore info (its IGDB tags and similar games), downloading it first if needed and allowed;
    /// null when there is none. Sends only the store ID and title, like a cover. Kept on disk for a month.
    /// </summary>
    public async Task<ExploreInfo?> GetExploreAsync(DetectedGame game, CancellationToken ct, bool download = true)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.Source == SourceId.Manual || !IdPatterns.IsValid(game.Source, game.ExternalId))
        {
            return null;
        }

        var stem = ExploreStem(game);
        var file = stem + ".json";
        var saved = File.Exists(file) ? Read(file) : null;
        if (saved is not null && (!download || clock.GetUtcNow() - File.GetLastWriteTimeUtc(file) < DetailsRefresh))
        {
            return saved;
        }

        if (!download)
        {
            return null;
        }

        var uri = new Uri(proxyBase, string.Create(CultureInfo.InvariantCulture,
            $"v1/explore/{game.Source.Value}/{Uri.EscapeDataString(game.ExternalId)}?title={Uri.EscapeDataString(game.Title)}"));
        var path = await FetchAsync(uri, file, stem + ".miss", ExploreInfo.MaxBytes, data => ExploreInfo.Parse(data) is not null, ct).ConfigureAwait(false);
        return path is null ? saved : Read(path);

        static ExploreInfo? Read(string file)
        {
            try
            {
                return ExploreInfo.Parse(File.ReadAllBytes(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Forget every remembered "none" (covers, details, Explore, images), so a switch of art server asks
    /// again instead of trusting a week of misses from the other one. Saved art and info stay.
    /// </summary>
    public void ClearMisses()
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        // Never through a junction or symlink, and the exact extension (not the 8.3 wildcard match).
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            if (string.Equals(Path.GetExtension(file), ".miss", StringComparison.Ordinal))
            {
                DeleteQuietly(file);
            }
        }
    }

    /// <summary>Games one Explore batch asks about (the proxy's own cap).</summary>
    public const int ExploreBatchSize = 20;

    /// <summary>
    /// Explore info for up to <see cref="ExploreBatchSize"/> games in one request (POST v1/explore), saved
    /// exactly like <see cref="GetExploreAsync"/> saves one. The result has an entry for every game asked
    /// about: its info, or null (IGDB has none, or the proxy didn't get to it this time). Null overall when
    /// the proxy has no batch route yet (an older Worker), so the caller asks one game at a time instead.
    /// </summary>
    public async Task<IReadOnlyDictionary<DetectedGame, ExploreInfo?>?> GetExploreBatchAsync(IReadOnlyList<DetectedGame> games, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(games);
        var result = new Dictionary<DetectedGame, ExploreInfo?>();
        var ask = new List<DetectedGame>();
        foreach (var game in games.Distinct())
        {
            result[game] = null;
            if (game.Source == SourceId.Manual || !IdPatterns.IsValid(game.Source, game.ExternalId) || ask.Count == ExploreBatchSize)
            {
                continue;
            }

            var miss = ExploreStem(game) + ".miss";
            if (!File.Exists(miss) || clock.GetUtcNow() - File.GetLastWriteTimeUtc(miss) >= MissRetry)
            {
                ask.Add(game);
            }
        }

        if (ask.Count == 0)
        {
            return result;
        }

        // Shuffled, so the order never tells the proxy which games are played most (the caller sorts by play time).
        var shuffled = ask.ToArray();
        Random.Shared.Shuffle(shuffled);
        ask = [.. shuffled];

        // The proxy takes titles up to 120 characters and bodies up to 8 KB: a longer title isn't sent (the
        // proxy would drop it), and a batch that would still be too big asks about fewer games this time.
        byte[] body;
        while (true)
        {
            body = JsonSerializer.SerializeToUtf8Bytes(
                new BatchRequest([.. ask.Select(g => new BatchGame(g.Source.Value, g.ExternalId, g.Title.Length <= MaxBatchTitle ? g.Title : null))]),
                BatchJson.Relaxed.BatchRequest);
            if (body.Length <= MaxBatchRequestBytes || ask.Count == 1)
            {
                break;
            }

            ask.RemoveAt(ask.Count - 1);
        }
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            byte[]? answer = null;
            for (var attempt = 1; ; attempt++)
            {
                await artPause.WaitAsync(ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var content = new ByteArrayContent(body);
                content.Headers.ContentType = new("application/json");
                using var response = await http.PostAsync(new Uri(proxyBase, "v1/explore"), content, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                {
                    return null;
                }

                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    artPause.Set(RetryAfter(response, clock.GetUtcNow()));
                    if (attempt == ThrottledAttempts)
                    {
                        return result;
                    }

                    continue;
                }

                response.EnsureSuccessStatusCode();
                answer = await ReadCappedAsync(response, MaxBatchBytes, timeout.Token).ConfigureAwait(false);
                break;
            }

            if (answer is null)
            {
                return result;
            }

            using var doc = JsonDocument.Parse(answer, new JsonDocumentOptions { MaxDepth = 8 });
            if (!doc.RootElement.TryGetProperty("games", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() != ask.Count)
            {
                return result;
            }

            var i = 0;
            foreach (var item in list.EnumerateArray())
            {
                var game = ask[i++];
                if (item.ValueKind != JsonValueKind.Object || item.TryGetProperty("later", out _))
                {
                    continue;
                }

                var stem = ExploreStem(game);
                Directory.CreateDirectory(Path.GetDirectoryName(stem)!);
                if (item.TryGetProperty("none", out _))
                {
                    await File.WriteAllBytesAsync(stem + ".miss", [], ct).ConfigureAwait(false);
                    continue;
                }

                var bytes = Encoding.UTF8.GetBytes(item.GetRawText());
                if (ExploreInfo.Parse(bytes) is not { } info)
                {
                    continue;
                }

                var temp = stem + ".json.tmp";
                await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
                File.Move(temp, stem + ".json", overwrite: true);
                DeleteQuietly(stem + ".miss");
                result[game] = info;
            }

            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or JsonException
            || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // Offline, a slow proxy, a damaged answer or a locked folder: nothing this time, ask again next run.
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private const int MaxBatchTitle = 120;
    private const int MaxBatchRequestBytes = 8000;

    /// <summary>Largest batch answer read: every game at its own cap, plus the wrapper.</summary>
    private const int MaxBatchBytes = (ExploreBatchSize * ExploreInfo.MaxBytes) + 1024;

    private string ExploreStem(DetectedGame game) =>
        Path.Combine(folder, "explore", game.Source.Value, Hash(game.ExternalId + "\n" + game.Title));

    private static async Task<byte[]?> ReadCappedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>True when this game's Explore info is already saved (fresh or not), so asking costs no download.</summary>
    public bool HasExplore(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return game.Source != SourceId.Manual && IdPatterns.IsValid(game.Source, game.ExternalId)
            && File.Exists(ExploreStem(game) + ".json");
    }

    /// <summary>
    /// Explore info for this game would be asked for: none saved, and no recent "IGDB has none" (a miss is
    /// asked about again only after <see cref="MissRetry"/>). Background lookups skip the rest without waiting.
    /// </summary>
    public bool NeedsExplore(DetectedGame game)
    {
        if (HasExplore(game) || game.Source == SourceId.Manual || !IdPatterns.IsValid(game.Source, game.ExternalId))
        {
            return false;
        }

        var miss = ExploreStem(game) + ".miss";
        return !File.Exists(miss) || clock.GetUtcNow() - File.GetLastWriteTimeUtc(miss) >= MissRetry;
    }

    /// <summary>How long a saved New or Upcoming list is used before it's asked for again (the proxy refreshes every 6 hours).</summary>
    public static readonly TimeSpan DiscoverRefresh = TimeSpan.FromHours(6);

    /// <summary>How long the saved genre list is used before it's asked for again.</summary>
    public static readonly TimeSpan GenresRefresh = TimeSpan.FromDays(7);

    /// <summary>
    /// IGDB's genres (for the New and Upcoming genre chips), downloading them first if needed and allowed; the
    /// saved list when the proxy can't answer; null when there's none. Sends nothing about the player.
    /// </summary>
    public Task<IReadOnlyList<Genre>?> GetGenresAsync(CancellationToken ct, bool download = true) =>
        GetListAsync("v1/genres", Path.Combine(folder, "discover", "genres"), GenresRefresh, b => DiscoverList.ParseGenres(b), download, ct);

    /// <summary>
    /// The New or Upcoming list, for every genre or one (an ID from <see cref="GetGenresAsync"/>), downloading
    /// it first if needed and allowed; the saved list when the proxy can't answer; null when there's none.
    /// The lists are the same for everyone: nothing about the player is sent.
    /// </summary>
    public Task<IReadOnlyList<DiscoverGame>?> GetDiscoverAsync(DiscoverKind kind, long? genre, CancellationToken ct, bool download = true)
    {
        if (!Enum.IsDefined(kind) || (genre is { } g && !DiscoverList.IsGenreId(g)))
        {
            return Task.FromResult<IReadOnlyList<DiscoverGame>?>(null);
        }

        var name = kind == DiscoverKind.New ? "new" : "upcoming";
        var id = genre?.ToString(CultureInfo.InvariantCulture);
        return GetListAsync(id is null ? $"v1/discover/{name}" : $"v1/discover/{name}?genre={id}",
            Path.Combine(folder, "discover", $"{name}-{id ?? "all"}"), DiscoverRefresh, b => DiscoverList.Parse(b), download, ct);
    }

    /// <summary>
    /// The best current deal for each of these IGDB games in <paramref name="country"/> (POST v1/sale), for
    /// Explore's On sale view. Sends only the IGDB IDs (games Explore suggested, at most
    /// <see cref="SaleList.MaxGames"/>, shuffled) and the two-letter country; nothing is saved on disk, as prices change hourly.
    /// </summary>
    public async Task<SaleAnswer> GetSalesAsync(IReadOnlyList<long> igdbIds, string country, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(igdbIds);
        var none = new Dictionary<long, SaleDeal?>();
        var ask = igdbIds.Where(i => i is > 0 and <= 10_000_000).Distinct().Take(SaleList.MaxGames).ToArray();
        if (ask.Length == 0 || country is not { Length: 2 } || !country.All(char.IsAsciiLetterUpper))
        {
            return new(SaleStatus.Answered, none);
        }

        // Shuffled, so the order never tells the proxy which suggestion fits best.
        Random.Shared.Shuffle(ask);
        var body = JsonSerializer.SerializeToUtf8Bytes(new SaleRequest(country, ask), BatchJson.Default.SaleRequest);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                // Waited out before taking a download slot, so covers keep loading meanwhile.
                await salePause.WaitAsync(ct).ConfigureAwait(false);
                using var slot = await TakeSlotAsync(ct).ConfigureAwait(false);
                await artPause.WaitAsync(ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var content = new ByteArrayContent(body);
                content.Headers.ContentType = new("application/json");
                using var response = await http.PostAsync(new Uri(proxyBase, "v1/sale"), content, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                {
                    return new(SaleStatus.NotAvailable, none);
                }

                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    salePause.Set(RetryAfter(response, clock.GetUtcNow()));
                    if (attempt == ThrottledAttempts)
                    {
                        return new(SaleStatus.Failed, none);
                    }

                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new(SaleStatus.Failed, none);
                }

                var answer = await ReadCappedAsync(response, SaleList.MaxBytes, timeout.Token).ConfigureAwait(false);
                return answer is not null && SaleList.Parse(answer, ask) is { } deals
                    ? new(SaleStatus.Answered, deals)
                    : new(SaleStatus.Failed, none);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return new(SaleStatus.Failed, none);
        }
    }

    private async Task<Slot> TakeSlotAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new(gate);
    }

    /// <summary>One of the four download slots, given back when disposed.</summary>
    private readonly struct Slot(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private async Task<T?> GetListAsync<T>(string relative, string stem, TimeSpan refresh, Func<byte[], T?> parse, bool download, CancellationToken ct)
        where T : class
    {
        var file = stem + ".json";
        var saved = File.Exists(file) ? Read(file) : null;
        if (saved is not null && (!download || clock.GetUtcNow() - File.GetLastWriteTimeUtc(file) < refresh))
        {
            return saved;
        }

        if (!download)
        {
            return null;
        }

        var path = await FetchAsync(new Uri(proxyBase, relative), file, stem + ".miss", DiscoverList.MaxBytes, data => parse(data) is not null, ct,
            ListMissRetry).ConfigureAwait(false);
        return path is null ? saved : Read(path) ?? saved;

        T? Read(string f)
        {
            try
            {
                return parse(File.ReadAllBytes(f));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>An IGDB artwork (wide, for the page backdrop), screenshot or cover, as a local file; null when there is none.</summary>
    public async Task<string?> GetImageAsync(IgdbImage kind, string imageId, CancellationToken ct, bool download = true)
    {
        if (!GameDetails.IsImageId(imageId) || !Enum.IsDefined(kind))
        {
            return null;
        }

        var name = kind switch
        {
            IgdbImage.Art => "art",
            IgdbImage.Cover => "cover",
            _ => "shot",
        };
        var stem = Path.Combine(folder, "igdb", name, imageId);
        var file = stem + ".img";
        if (File.Exists(file))
        {
            return file;
        }

        return download
            ? await FetchAsync(new Uri(proxyBase, $"v1/image/{name}/{imageId}"), file, stem + ".miss", MaxWideBytes, IsImage, ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>The proxy URL for a game's details.</summary>
    public Uri DetailsUri(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return new Uri(proxyBase, string.Create(CultureInfo.InvariantCulture,
            $"v1/details/{game.Source.Value}/{Uri.EscapeDataString(game.ExternalId)}?title={Uri.EscapeDataString(game.Title)}"));
    }

    /// <summary>
    /// Download uri into file when valid() accepts the bytes; remember a miss (asked again after missRetry, a
    /// day by default) when the proxy says there's nothing or sends something invalid. Null when there's no file.
    /// </summary>
    private async Task<string?> FetchAsync(Uri uri, string file, string miss, int maxBytes, Func<byte[], bool> valid, CancellationToken ct,
        TimeSpan? missRetry = null)
    {
        if (File.Exists(miss) && clock.GetUtcNow() - File.GetLastWriteTimeUtc(miss) < (missRetry ?? MissRetry))
        {
            return null;
        }

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            byte[]? bytes = null;
            for (var attempt = 1; ; attempt++)
            {
                // When the proxy said "wait" (429 or 503), every download waits, so nothing hammers it.
                await artPause.WaitAsync(ct).ConfigureAwait(false);
                var fetched = await DownloadAsync(uri, maxBytes, ct).ConfigureAwait(false);
                if (fetched.Pause is not { } pause)
                {
                    bytes = fetched.Data is { } d && valid(d) ? d : null;
                    break;
                }

                artPause.Set(pause);
                if (attempt == ThrottledAttempts)
                {
                    // Still busy: nothing this run, and no miss remembered, so it's asked for next time.
                    return null;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (bytes is null)
            {
                await File.WriteAllBytesAsync(miss, [], ct).ConfigureAwait(false);
                return null;
            }

            var temp = file + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            File.Move(temp, file, overwrite: true);
            File.Delete(miss);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
            || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // Offline, a slow proxy or a locked folder: nothing this time, ask again next run.
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The proxy URL for a game's cover. The title is a hint for stores the proxy can't look up by ID.</summary>
    public Uri CoverUri(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var path = string.Create(CultureInfo.InvariantCulture,
            $"v1/cover/{game.Source.Value}/{Uri.EscapeDataString(game.ExternalId)}?title={Uri.EscapeDataString(game.Title)}");
        return new Uri(proxyBase, path);
    }

    /// <summary>The image bytes (null: the game has no cover), or how long the proxy asked us to wait.</summary>
    private readonly record struct Fetched(byte[]? Data, TimeSpan? Pause);

    /// <summary>When requests of one kind may be sent again after the proxy said "wait".</summary>
    private sealed class Pauser(TimeProvider clock)
    {
        private readonly Lock gate = new();
        private DateTimeOffset resumeAt = DateTimeOffset.MinValue;

        /// <summary>How much longer to wait; zero when nothing has to.</summary>
        public TimeSpan Left
        {
            get
            {
                lock (gate)
                {
                    var left = resumeAt - clock.GetUtcNow();
                    return left > TimeSpan.Zero ? left : TimeSpan.Zero;
                }
            }
        }

        public void Set(TimeSpan pause)
        {
            var until = clock.GetUtcNow() + (pause > MaxPause ? MaxPause : pause < TimeSpan.Zero ? TimeSpan.Zero : pause);
            lock (gate)
            {
                if (until > resumeAt)
                {
                    resumeAt = until;
                }
            }
        }

        /// <summary>
        /// Called before every request is sent. It first checks <paramref name="ct"/>: a request cancelled while it
        /// waited for a slot can still be handed the slot (a slot freed by a cancelled download is given to the
        /// next waiter before that waiter's own cancellation runs), and must never be sent.
        /// </summary>
        public async Task WaitAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            while (Left is var wait && wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, clock, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Retry-After as seconds or a date; the default pause when it's missing or odd.</summary>
    internal static TimeSpan RetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } date ? date - now : DefaultPause);
        return wait <= TimeSpan.Zero ? DefaultPause : wait > MaxPause ? MaxPause : wait;
    }

    private async Task<Fetched> DownloadAsync(Uri uri, int maxBytes, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return default;
        }

        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            return new Fetched(null, RetryAfter(response, clock.GetUtcNow()));
        }

        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            return default;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return default;
            }

            buffer.Write(chunk, 0, read);
        }

        return new Fetched(buffer.ToArray(), null);
    }

    /// <summary>JPEG, PNG or WebP by their first bytes; anything else is never written to disk.</summary>
    internal static bool IsImage(byte[] data) => IsImage(data.AsSpan());

    internal static bool IsImage(ReadOnlySpan<byte> b) =>
        (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        || (b.Length >= 8 && b[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        || (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8));

    private static string Hash(string id) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];
}

internal sealed record BatchGame(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string? Title);

internal sealed record BatchRequest([property: JsonPropertyName("games")] IReadOnlyList<BatchGame> Games);

internal sealed record SaleRequest(
    [property: JsonPropertyName("country")] string Country,
    [property: JsonPropertyName("games")] IReadOnlyList<long> Games);

[JsonSerializable(typeof(BatchRequest))]
[JsonSerializable(typeof(SaleRequest))]
internal sealed partial class BatchJson : JsonSerializerContext
{
    /// <summary>Titles as UTF-8, not \uXXXX escapes, so non-Latin titles don't use up the proxy's 8 KB six bytes a letter.</summary>
    public static BatchJson Relaxed { get; } = new(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
