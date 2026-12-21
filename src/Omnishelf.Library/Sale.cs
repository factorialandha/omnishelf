using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Omnishelf.Library;

/// <summary>
/// A suggested game's best current deal, from IsThereAnyDeal through the metadata proxy: the shop, the sale and
/// regular price in the player's currency, the cut, when it ends, and ITAD's link to it.
/// </summary>
/// <param name="Low">The lowest price IsThereAnyDeal has seen for the game.</param>
public sealed record SaleDeal(string Shop, decimal Price, decimal Regular, string Currency, int Cut, DateTimeOffset? Expiry, Uri Url, bool Low);

/// <summary>How a sale lookup went.</summary>
public enum SaleStatus
{
    /// <summary>The proxy answered; games it didn't get to this time have no entry.</summary>
    Answered,

    /// <summary>The proxy has no sale prices (an older Worker, or no IsThereAnyDeal key yet).</summary>
    NotAvailable,

    /// <summary>Offline, busy or a damaged answer: try again later.</summary>
    Failed,
}

/// <summary>A sale lookup: each answered game's deal, or null when it isn't on sale.</summary>
public sealed record SaleAnswer(SaleStatus Status, IReadOnlyDictionary<long, SaleDeal?> Deals);

/// <summary>
/// Reads the proxy's /v1/sale answer. The proxy is not trusted: every field is checked again, links must be
/// https on IsThereAnyDeal's own hosts, and the answer must line up with what was asked.
/// </summary>
public static partial class SaleList
{
    /// <summary>Games one request asks about (the proxy's own cap).</summary>
    public const int MaxGames = 30;

    public const int MaxBytes = 32 * 1024;

    /// <summary>The only hosts a deal link may point at; ITAD's link then redirects to the shop.</summary>
    public static readonly IReadOnlySet<string> DealHosts = new HashSet<string>(StringComparer.Ordinal) { "itad.link", "isthereanydeal.com", "next.isthereanydeal.com" };

    /// <summary>The player's country for regional prices: Windows' region, or US when it isn't a plain two-letter code.</summary>
    public static string Country(RegionInfo? region = null)
    {
        string code;
        try
        {
            code = (region ?? RegionInfo.CurrentRegion).TwoLetterISORegionName;
        }
        catch (ArgumentException)
        {
            return "US";
        }

        return CountryPattern().IsMatch(code) ? code : "US";
    }

    /// <summary>
    /// The deals for <paramref name="asked"/>, in order; null when the answer isn't a sale list for them.
    /// A game whose entry is "later" or damaged has no entry, so it's asked about again next time.
    /// </summary>
    public static IReadOnlyDictionary<long, SaleDeal?>? Parse(ReadOnlySpan<byte> json, IReadOnlyList<long> asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        if (json.Length == 0 || json.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 6 });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != 1
                || !root.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array || games.GetArrayLength() != asked.Count)
            {
                return null;
            }

            var result = new Dictionary<long, SaleDeal?>();
            var i = 0;
            foreach (var item in games.EnumerateArray())
            {
                var id = asked[i++];
                if (item.ValueKind != JsonValueKind.Object || item.TryGetProperty("later", out _))
                {
                    continue;
                }

                if (item.TryGetProperty("none", out _))
                {
                    result[id] = null;
                }
                else if (ParseDeal(item) is { } deal)
                {
                    result[id] = deal;
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>One deal with every field checked; null when anything is off.</summary>
    internal static SaleDeal? ParseDeal(JsonElement e)
    {
        if (!e.TryGetProperty("shop", out var shopEl) || shopEl.ValueKind != JsonValueKind.String
            || !e.TryGetProperty("price", out var priceEl) || priceEl.ValueKind != JsonValueKind.Number || !priceEl.TryGetDecimal(out var price)
            || !e.TryGetProperty("regular", out var regularEl) || regularEl.ValueKind != JsonValueKind.Number || !regularEl.TryGetDecimal(out var regular)
            || !e.TryGetProperty("currency", out var curEl) || curEl.ValueKind != JsonValueKind.String
            || !e.TryGetProperty("cut", out var cutEl) || cutEl.ValueKind != JsonValueKind.Number || !cutEl.TryGetInt32(out var cut)
            || !e.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var shop = shopEl.GetString()!.Normalize().Trim();
        var currency = curEl.GetString()!;
        if (!ShopPattern().IsMatch(shop) || !CurrencyPattern().IsMatch(currency) || cut is < 1 or > 100
            || price < 0 || regular <= price || regular >= 100_000)
        {
            return null;
        }

        var raw = urlEl.GetString()!;
        if (raw.Length > 200 || !Uri.TryCreate(raw, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps
            || !DealHosts.Contains(url.Host) || !url.IsDefaultPort || url.UserInfo.Length > 0)
        {
            return null;
        }

        DateTimeOffset? expiry = null;
        if (e.TryGetProperty("expiry", out var expEl) && expEl.ValueKind != JsonValueKind.Null)
        {
            if (expEl.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(expEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
            {
                return null;
            }

            expiry = when;
        }

        var low = e.TryGetProperty("low", out var lowEl) && lowEl.ValueKind == JsonValueKind.True;
        return new SaleDeal(shop, Math.Round(price, 2), Math.Round(regular, 2), currency, cut, expiry, url, low);
    }

    [GeneratedRegex(@"^[A-Z]{2}$")]
    private static partial Regex CountryPattern();

    [GeneratedRegex(@"^[A-Z]{3}$")]
    private static partial Regex CurrencyPattern();

    [GeneratedRegex(@"^[\p{L}\p{N} .&'!+:()-]{1,40}$")]
    private static partial Regex ShopPattern();
}
