using Microsoft.EntityFrameworkCore;

namespace IndirimTakip.Infrastructure.Deals;

// The product page: one product with all its sizes. A separate file because DealsQueryService.cs is at its size cap.
public partial class DealsQueryService
{
    // Single product query for the product page: needed to load a product
    // independently of any list, both for a visitor arriving from a shared link
    // and during SSR (the list may not be loaded yet).
    //
    // The answer is always the row that was asked for, with its page's id, name and sizes; which size the page shows
    // is the front end's choice (core/product-sizes.ts). The one exception is a HIDDEN row: its address is still known
    // to people and search engines, so it answers with a size that is left, and with 404 when none is.
    public async Task<DealDto?> GetProductByIdAsync(
        int productId, int referenceWindowDays = 30, CancellationToken cancellationToken = default)
    {
        var requested = await db.Products
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.Id == productId && p.Brand!.IsActive)
            .Select(p => new
            {
                p.BrandId,
                p.Name,
                PageId = p.PageProductId ?? p.Id,
                PageName = p.PageName ?? p.Name,
                HasSizes = p.PageProductId != null,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (requested is null)
            return null;

        List<int> rowIds = requested.HasSizes
            ? await db.Products.Where(p => p.PageProductId == requested.PageId).Select(p => p.Id).ToListAsync(cancellationToken)
            : [productId];
        var rows = await GetDealsByIdsAsync(rowIds, referenceWindowDays, cancellationToken);

        // This endpoint is DELIBERATELY exempt from the lists' frozen-product filter (so a directly shared link
        // doesn't break), but a size the store no longer returns isn't offered as a size of the page.
        var staleSince = DateTimeOffset.UtcNow.Subtract(StaleThreshold);
        var sizes = rows
            .Where(d => d.ScrapedAt >= staleSince)
            .OrderBy(d => d.CurrentPrice)
            .ThenBy(d => d.ProductId)
            .ToList();

        var deal = rows.FirstOrDefault(d => d.ProductId == productId)
            ?? sizes.FirstOrDefault(d => d.InStock != false)
            ?? sizes.FirstOrDefault();
        if (deal is null)
            return null;

        // Indexing (see DealDto.PriceMoved): the page asks to be indexed once the price of any of its sizes has moved.
        // The sitemap applies the same rule.
        List<int> currentIds = sizes.Count > 0 ? sizes.Select(d => d.ProductId).ToList() : [deal.ProductId];
        deal = deal with
        {
            PriceMoved = await db.PriceHistories.AsNoTracking()
                .Where(ph => currentIds.Contains(ph.ProductId))
                .GroupBy(ph => ph.ProductId)
                .AnyAsync(g => g.Min(ph => ph.Price) != g.Max(ph => ph.Price), cancellationToken),
            // A SECONDARY page of a same brand + name group points its canonical to the main page. Only this
            // endpoint computes it (lists are the hot path; the canonical is a product-page tag).
            CanonicalProductId = await DuplicateProductMap.MainIdAsync(
                db, requested.PageId, requested.BrandId, requested.PageName, cancellationToken),
            // The store's own text is the same for every size and only needed once, so the sizes go without it. The
            // nutrition table stays: at some stores it differs from flavor to flavor (8 UK pages, 25 Dec 2026).
            Sizes = requested.HasSizes
                ? sizes.Select(d => d with { Description = null }).ToList()
                : null,
            IsStale = deal.ScrapedAt < staleSince,
        };
        if (sizes.Count > 0)
            return deal;

        // No size of the page is scraped any more. The record isn't deleted: keeping price history was a deliberate
        // choice from the start. But the page gets no internal links because lists hide it, yet it stays in the search
        // index and often competes with the current record of the same product (on the Turkish site 51 of one brand's
        // 141 products, frozen each time the brand changed a product URL). So the page is told it isn't
        // current and, if there is one, which page replaced it (the store only changed its URL).
        var replacementId = await db.Products
            .Where(p => p.BrandId == requested.BrandId
                && (p.PageProductId ?? p.Id) != requested.PageId
                && (p.Name == requested.Name || (p.PageName ?? p.Name) == requested.PageName)
                && p.LatestScrapedAt >= staleSince)
            .OrderByDescending(p => p.Name == requested.Name)
            .ThenByDescending(p => p.Id)
            .Select(p => (int?)(p.PageProductId ?? p.Id))
            .FirstOrDefaultAsync(cancellationToken);

        return deal with { ReplacementProductId = replacementId };
    }

    // What a card in a list says about the product's other sizes: how many are on sale, and from which price to which.
    // These are the sizes the product page shows, not only the ones the list's filters let through.
    private async Task<Dictionary<int, SizesOnSale>> SizesOnSaleAsync(
        List<int> pageIds, DateTimeOffset staleSince, CancellationToken cancellationToken) =>
        await db.Products
            .Where(p => p.PageProductId != null && pageIds.Contains(p.PageProductId.Value)
                && p.LatestScrapedAt >= staleSince && p.LatestPrice != null)
            .GroupBy(p => p.PageProductId!.Value)
            .Select(g => new SizesOnSale(g.Key, g.Count(), g.Min(p => p.LatestPrice!.Value), g.Max(p => p.LatestPrice!.Value)))
            .ToDictionaryAsync(s => s.PageId, cancellationToken);

    private sealed record SizesOnSale(int PageId, int Count, decimal Lowest, decimal Highest);
}
