using IndirimTakip.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace IndirimTakip.Infrastructure.Deals;

/// <summary>
/// Catalog queries that DON'T use the list query's filter/sort/paging
/// pipeline: sitemap, homepage and brand stats, category price summary, filter
/// options.
/// </summary>
/// <remarks>
/// <b>WHY SEPARATE (security/architecture review, 2026-09-26).</b>
/// DealsQueryService had grown past 1,000 lines and 13 public methods; the
/// same class took the Turkish site down twice, and methods that never enter the
/// list pipeline were only noise there. These share just the staleness
/// threshold and the seller labels with it. A PURE MOVE: the bodies are
/// unchanged; endpoint JSON output and route metadata were compared before and
/// after.
///
/// <b>A PRODUCT COUNTS ONCE, however many sizes it has</b> (2026-12-25), like in
/// the lists (<see cref="ProductCards"/>): the counts are of distinct pages, and
/// a product is discounted when at least one of its sizes is. Average, lowest
/// and highest prices stay per size, because every size has its own.
/// </remarks>
public sealed class CatalogStatsQueryService(AppDbContext db)
{
    /// <summary>
    /// A brand none of whose products was seen for this long is gone from the stores. Much longer than the 48 hours of
    /// the lists (StaleThreshold): a store that can't be read for some days must not cost a brand its page.
    /// </summary>
    public static readonly TimeSpan BrandGoneAfter = TimeSpan.FromDays(14);

    // A light list for building sitemap.xml: no DealDto price calculations, only
    // the id and a lastmod to build URLs. Frozen/ghost products are excluded here
    // too (see StaleThreshold); otherwise the sitemap would keep telling Google to
    // crawl URLs no longer linked from anywhere on the site.
    public async Task<IReadOnlyList<SitemapEntryDto>> GetSitemapEntriesAsync(CancellationToken cancellationToken = default)
    {
        var staleSince = DateTimeOffset.UtcNow.Subtract(DealsQueryService.StaleThreshold);

        var rows = await (
            from p in db.Products
            join b in db.Brands on p.BrandId equals b.Id
            where b.IsActive
                && p.PriceHistories.OrderByDescending(ph => ph.ScrapedAt).Select(ph => ph.ScrapedAt).FirstOrDefault() >= staleSince
            select new
            {
                PageId = p.PageProductId ?? p.Id,
                PageName = p.PageName ?? p.Name,
                // <lastmod> is not the last SCRAPE but the moment the content last
                // really changed. The scrape measures the whole catalog every 6
                // hours, so every URL used to carry the same stamp and Google
                // ignored the signal (see Product.ContentUpdatedAt).
                LastModifiedAt = p.ContentUpdatedAt
                    ?? p.PriceHistories.OrderByDescending(ph => ph.ScrapedAt).Select(ph => ph.ScrapedAt).FirstOrDefault(),
                HasReviewContent = p.Description != null || p.NutritionJson != null,
                PriceMoved = p.PriceHistories.Select(ph => ph.Price).Distinct().Count() > 1,
            })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        // Secondary copies of a product page stay OUT of the sitemap; offering
        // duplicate pages to Google for indexing is pointless (see
        // DuplicateProductMap).
        var secondaryPages = await DuplicateProductMap.BuildAsync(db, cancellationToken);

        // One entry per page: it changed when any of its sizes did, and one size
        // whose price moved is enough to index it (DealDto.PriceMoved).
        return rows
            .GroupBy(r => r.PageId)
            .Where(page => !secondaryPages.ContainsKey(page.Key))
            .Select(page => new SitemapEntryDto(
                page.Key,
                page.First().PageName,
                page.Max(r => r.LastModifiedAt),
                page.Any(r => r.HasReviewContent),
                page.Any(r => r.PriceMoved)))
            .ToList();
    }

    /// <summary>
    /// What the lists show: products of an active brand that are still being scraped (see StaleThreshold; frozen/ghost
    /// products are hidden). Their prices are in the summary columns, written after every scrape
    /// (<see cref="PriceSummaryRefresher"/>).
    /// </summary>
    private IQueryable<Product> CurrentProducts()
    {
        var staleSince = DateTimeOffset.UtcNow.Subtract(DealsQueryService.StaleThreshold);
        return db.Products.AsNoTracking().Where(p => p.Brand!.IsActive && p.LatestScrapedAt >= staleSince);
    }

    // The same conditions as the lists' discount filter and "30-day low" badge.
    private static IQueryable<Product> Discounted(IQueryable<Product> products) =>
        products.Where(p => p.LatestPrice < p.ReferencePrice30);

    private static IQueryable<Product> AtThirtyDayLow(IQueryable<Product> products) =>
        products.Where(p => p.LatestPrice <= p.LowestPrice30 && p.LowestPrice30 < p.ReferencePrice30);

    private static Task<int> CountPagesAsync(IQueryable<Product> products, CancellationToken cancellationToken) =>
        products.Select(p => p.PageProductId ?? p.Id).Distinct().CountAsync(cancellationToken);

    // For the home page's live scraping strip: summary numbers counted by the
    // database on every request; only the numbers cross the network, never rows.
    //
    // They used to be looked up in PriceHistories for every product (latest price,
    // the window's high and low): 3.1 s on the US database and 1.7 s on the UK one
    // (2026-12-25), and a visitor who met an empty cache waited for it. From the
    // summary columns it takes about 10 ms.
    public async Task<HomepageStatsDto> GetHomepageStatsAsync(CancellationToken cancellationToken = default)
    {
        var products = CurrentProducts();

        return new HomepageStatsDto(
            await CountPagesAsync(products, cancellationToken),
            await CountPagesAsync(Discounted(products), cancellationToken),
            await CountPagesAsync(AtThirtyDayLow(products), cancellationToken),
            await db.Products.MaxAsync(p => p.LatestScrapedAt, cancellationToken));
    }

    // For the brand page's original statistics section built on our own data: the
    // brand-filtered version of GetHomepageStatsAsync. Competitor analysis showed
    // brand pages to be the weakest link (ours and theirs); instead of copied
    // history/mission text about the brand, it shows real data only we have
    // (discount frequency and depth). With a category, statistics come ONLY from
    // the brand's products in that category; that is how brand x category pages
    // get their own data.
    public async Task<BrandStatsDto> GetBrandStatsAsync(
        string brandName, string? category = null, CancellationToken cancellationToken = default)
    {
        var products = CurrentProducts()
            .Where(p => p.Brand!.Name == brandName && (category == null || p.Category == category));

        var totalProducts = await CountPagesAsync(products, cancellationToken);
        var discountCount = await CountPagesAsync(Discounted(products), cancellationToken);
        var averageDiscountPercent = discountCount > 0
            ? Math.Round(
                await Discounted(products).AverageAsync(
                    p => (double)((p.ReferencePrice30!.Value - p.LatestPrice!.Value) / p.ReferencePrice30.Value * 100), cancellationToken),
                1)
            : (double?)null;
        var thirtyDayLowCount = await CountPagesAsync(AtThirtyDayLow(products), cancellationToken);

        var lastScanAt = totalProducts > 0
            ? await db.Products.Where(p => p.Brand!.Name == brandName).MaxAsync(p => p.LatestScrapedAt, cancellationToken)
            : null;
        var averagePrice = await products.AverageAsync(p => p.LatestPrice, cancellationToken);

        return new BrandStatsDto(
            totalProducts, discountCount, thirtyDayLowCount, averageDiscountPercent, lastScanAt,
            averagePrice is null ? null : Math.Round(averagePrice.Value, 2));
    }

    // For the product review page: average/range of the current price of active
    // products in the same category. Scalar aggregation only (AverageAsync/Min/Max);
    // no product rows are pulled into .NET (the same "CountAsync, no rows" pattern
    // as GetHomepageStatsAsync).
    public async Task<CategoryPriceStatsDto?> GetCategoryPriceStatsAsync(string category, CancellationToken cancellationToken = default)
    {
        var staleSince = DateTimeOffset.UtcNow.Subtract(DealsQueryService.StaleThreshold);

        var sizes =
            from p in db.Products
            join b in db.Brands on p.BrandId equals b.Id
            where b.IsActive && p.Category == category
            let latest = p.PriceHistories.OrderByDescending(ph => ph.ScrapedAt).FirstOrDefault()
            where latest != null && latest.ScrapedAt >= staleSince
            select new { PageId = p.PageProductId ?? p.Id, latest.Price };
        var latestPrices = sizes.Select(s => s.Price);

        var count = await sizes.Select(s => s.PageId).Distinct().CountAsync(cancellationToken);
        if (count == 0) return null;

        var avg = await latestPrices.AverageAsync(cancellationToken);
        var min = await latestPrices.MinAsync(cancellationToken);
        var max = await latestPrices.MaxAsync(cancellationToken);

        return new CategoryPriceStatsDto(count, Math.Round(avg, 2), min, max);
    }

    public async Task<FilterOptionsDto> GetFilterOptionsAsync(CancellationToken cancellationToken = default)
    {
        // A brand has a page only while a store sells it. On 2026-12-25, 60 of the 206 brand pages on the US site were
        // empty ("No 226ERS products in this view"), 48 of them for more than two weeks, yet they were in the sitemap
        // and in the footer of every page: a retailer was gone, or had stopped selling the brand. This list decides all
        // of those, and the page of a brand that isn't in it answers 404.
        var goneBefore = DateTimeOffset.UtcNow - BrandGoneAfter;

        // Distinct: two brand rows with the same name can exist, when two scrapes
        // run at once and both decide "brand missing, create it" (the permanent
        // fix would be a unique index on the name). The same brand must not show
        // up as two chips in the UI.
        var brands = await db.Brands
            .AsNoTracking()
            .Where(b => b.IsActive && b.Products.Any(p => p.LatestScrapedAt >= goneBefore))
            .Select(b => b.Name)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);

        var categories = await db.Products
            .AsNoTracking()
            .Where(p => p.Category != null)
            .Select(p => p.Category!)
            .Distinct()
            .OrderBy(c => c)
            .ToListAsync(cancellationToken);

        // The seller filter only makes sense when retailer products really exist;
        // if everything comes from brands' own stores the filter shouldn't show
        // (the UI hides the box for an empty list). Retailer NAMES aren't listed:
        // the filter has two options, see DealerSellerLabel for why.
        var hasRetailerProducts = await db.Products
            .AsNoTracking()
            .AnyAsync(p => p.Seller != null, cancellationToken);

        List<string> sellers = hasRetailerProducts
            ? [DealsQueryService.BrandDirectSellerLabel, DealsQueryService.DealerSellerLabel]
            : [];

        return new FilterOptionsDto(brands, categories, sellers);
    }
}
