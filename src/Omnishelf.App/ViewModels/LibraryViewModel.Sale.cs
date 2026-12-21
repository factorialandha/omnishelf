using Omnishelf.App.Resources;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Explore's On sale view: For you's suggestions that are discounted right now. Prices come from IsThereAnyDeal
/// through the metadata proxy, which is sent only the suggestions' IGDB IDs and the Windows region (prices are
/// regional). They're kept in memory for an hour, never on disk, and only asked for while art downloads are on.
/// </summary>
public sealed partial class LibraryViewModel
{
    /// <summary>How long a price is used before it's asked for again (the proxy refreshes hourly too).</summary>
    internal static TimeSpan SaleRefresh { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The country prices are for; Windows' region (tests set their own).</summary>
    internal Func<string> SaleCountry { get; set; } = () => SaleList.Country();

    private readonly Dictionary<long, (SaleDeal? Deal, DateTimeOffset At)> sales = [];
    private CancellationTokenSource? saleRun;
    private Task? saleTask;

    /// <summary>A lookup has answered (or couldn't) since On sale opened, so "nothing on sale" can be said.</summary>
    private bool salesChecked;

    /// <summary>This game's deal, when it's known, on sale, and hasn't ended.</summary>
    private SaleDeal? SaleFor(long igdbId, DateTimeOffset now) =>
        sales.TryGetValue(igdbId, out var known) && known.Deal is { } d && (d.Expiry is not { } end || end > now) ? d : null;

    private List<long> SaleCandidates() => [.. Suggestions.Where(s => !s.IsDismissed).Select(s => s.IgdbId).Take(SaleList.MaxGames)];

    /// <summary>After For you changes: asks about new suggestions, unless a lookup is already running.</summary>
    private void RefreshSalesIfShown()
    {
        if (IsSaleView && saleTask is null or { IsCompleted: true })
        {
            var now = DateTimeOffset.Now;
            if (SaleCandidates().Any(id => !sales.TryGetValue(id, out var k) || now - k.At >= SaleRefresh))
            {
                saleTask = LoadSalesAsync();
            }
        }
    }

    private async Task LoadSalesAsync()
    {
        saleRun?.Cancel();
        saleRun?.Dispose();
        // Linked to art downloads too: turning them off stops a lookup on its way, like every other proxy request.
        var run = saleRun = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ArtDownloadsToken);
        var ct = run.Token;
        GenreEmpty = null;
        DiscoverEmpty = null;
        var ids = SaleCandidates();
        var now = DateTimeOffset.Now;
        var ask = ids.Where(id => !sales.TryGetValue(id, out var k) || now - k.At >= SaleRefresh).ToList();
        if (covers is null || !DownloadCovers || ask.Count == 0)
        {
            salesChecked = true;
            IsDiscoverLoading = false;
            DiscoverEmpty = covers is null ? Strings.ExploreNeedsOmnishelfsArtServer
                : !DownloadCovers && !ids.Any(sales.ContainsKey) && ids.Count > 0 ? Strings.TurnOnArtDownloadsForSales
                : null;
            UpdateExploreCards();
            return;
        }

        // Skeletons only when there's nothing at all to show yet.
        IsDiscoverLoading = !ids.Any(sales.ContainsKey);
        if (IsDiscoverLoading)
        {
            ExploreCards.Clear();
        }

        UpdateExploreCards();
        try
        {
            var answer = await covers.GetSalesAsync(ask, SaleCountry(), ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            var at = DateTimeOffset.Now;
            foreach (var (id, deal) in answer.Deals)
            {
                sales[id] = (deal, at);
            }

            salesChecked = true;
            IsDiscoverLoading = false;
            var known = ids.Any(sales.ContainsKey);
            DiscoverEmpty = known ? null : answer.Status switch
            {
                SaleStatus.NotAvailable => Strings.SalePricesNotAvailable,
                SaleStatus.Failed => Strings.CouldntGetSalePrices,
                _ => null,
            };
            UpdateExploreCards();
        }
        catch (OperationCanceledException) when (saleRun == run && !lifetime.IsCancellationRequested)
        {
            // Art downloads were turned off on the way: no more requests; say why if there's nothing to show.
            IsDiscoverLoading = false;
            salesChecked = true;
            DiscoverEmpty = SaleCandidates().Any(sales.ContainsKey) ? null : Strings.TurnOnArtDownloadsForSales;
            UpdateExploreCards();
        }
        catch (OperationCanceledException)
        {
            // Another view took over, or the app is closing.
        }
    }

    /// <summary>Tests: finishes when every library-file write queued so far is done (so settings a test put back are saved).</summary>
    internal Task StoreIdleForTest => storeQueue;

    /// <summary>Tests: the sale lookup running now, if any.</summary>
    internal Task? SaleLoadForTest => saleTask;

    /// <summary>Tests: prices as the proxy would send them, without a proxy.</summary>
    internal void SetSales(IReadOnlyDictionary<long, SaleDeal?> deals)
    {
        var at = DateTimeOffset.Now;
        foreach (var (id, deal) in deals)
        {
            sales[id] = (deal, at);
        }

        salesChecked = true;
        UpdateExploreCards();
    }
}
