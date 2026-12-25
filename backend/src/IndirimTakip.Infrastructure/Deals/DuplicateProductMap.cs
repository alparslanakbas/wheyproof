using Microsoft.EntityFrameworkCore;

namespace IndirimTakip.Infrastructure.Deals;

/// <remarks>
/// The product page's canonical (DealsQueryService) and the sitemap
/// (CatalogStatsQueryService) MUST use the same map: if they drifted apart, a
/// page missing from the sitemap would claim to be the main page, or the other
/// way round. So this is the one copy both services share.
/// </remarks>
internal static class DuplicateProductMap
{
    private sealed record PageRow(int ProductId, int PageId, int BrandId, string PageName, DateTimeOffset? LatestScrapedAt);

    /// <summary>
    /// Decides which page is the "main" one among PAGES (see ProductPageRefresher) of the SAME BRAND + SAME NAME and
    /// returns a <c>secondary page id -> main page id</c> map. Main pages and pages outside any group are NOT in the map.
    ///
    /// WHY: stores publish the same product at several URLs (an old URL, a
    /// "copy-of-..." draft, a repeat with "-1" appended). Each URL becomes a
    /// separate product page here with the same content. Google treats them as
    /// DUPLICATES and picks its own canonical: on the Turkish site Search Console's
    /// "Duplicate, Google chose different canonical than user" validation FAILED
    /// on 21 pages (measured: 67 groups, 140 products, 73 extra URLs).
    ///
    /// Rows are NOT deleted: their price history stays, and the next scrape would
    /// recreate them anyway (the source URLs are still in the store's sitemap).
    /// The only thing done is telling Google which page is the main one:
    /// secondary pages stay out of the sitemap and their canonical points to it.
    ///
    /// MAIN PAGE CHOICE: a page still being scraped before one that isn't, then the one with the richest price history
    /// (the record tracked longest); on a tie the smallest id. The choice must give the SAME result on every call,
    /// otherwise the canonical would flip between pages.
    ///
    /// The first condition is from 2026-12-25. Without it a store that moved a product to a new URL kept the old, frozen
    /// record as the main page: the new page pointed to the old one while the old one redirected to the new, and
    /// neither was in the sitemap (UK 70 current pages, 39 of them asking to be indexed; US 21).
    /// </summary>
    public static async Task<Dictionary<int, int>> BuildAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        // A few thousand products; loading the rows and grouping in memory is both simpler and safer than a grouped
        // subquery EF would struggle to translate.
        var rows = await RowsAsync(db.Products, cancellationToken);
        var groups = rows
            .GroupBy(r => (r.BrandId, r.PageName))
            .Where(g => g.Select(r => r.PageId).Distinct().Skip(1).Any())
            .ToList();
        if (groups.Count == 0)
            return [];

        var history = await HistoryCountsAsync(db, groups.SelectMany(g => g), cancellationToken);
        var map = new Dictionary<int, int>();
        foreach (var group in groups)
        {
            var main = MainPage(group, history);
            foreach (var pageId in group.Select(r => r.PageId).Distinct().Where(id => id != main))
                map[pageId] = main;
        }

        return map;
    }

    /// <summary>
    /// What <see cref="BuildAsync"/> would answer for one page: the main page's id when this one is secondary,
    /// otherwise null. Same rule, but only this page's group is read.
    /// </summary>
    /// <remarks>
    /// The product endpoint (<c>GetProductByIdAsync</c>) used to build the whole map on every
    /// request: every product, plus a count of all history rows of every duplicate-group product
    /// (2026-10-06). Google requests each product page uncached, so every crawl paid for it.
    /// </remarks>
    public static async Task<int?> MainIdAsync(
        AppDbContext db, int pageId, int brandId, string pageName, CancellationToken cancellationToken)
    {
        var group = await RowsAsync(
            db.Products.Where(p => p.BrandId == brandId && (p.PageName ?? p.Name) == pageName), cancellationToken);
        if (!group.Any(r => r.PageId != pageId))
            return null;

        var main = MainPage(group, await HistoryCountsAsync(db, group, cancellationToken));
        return main == pageId ? null : main;
    }

    private static int MainPage(IEnumerable<PageRow> group, Dictionary<int, int> history)
    {
        var staleSince = DateTimeOffset.UtcNow.Subtract(DealsQueryService.StaleThreshold);
        return group
            .GroupBy(r => r.PageId)
            .OrderByDescending(page => page.Any(r => r.LatestScrapedAt >= staleSince))
            .ThenByDescending(page => page.Sum(r => history.GetValueOrDefault(r.ProductId)))
            .ThenBy(page => page.Key)
            .First().Key;
    }

    private static Task<List<PageRow>> RowsAsync(IQueryable<Core.Entities.Product> products, CancellationToken cancellationToken) =>
        products
            .AsNoTracking()
            .Select(p => new PageRow(p.Id, p.PageProductId ?? p.Id, p.BrandId, p.PageName ?? p.Name, p.LatestScrapedAt))
            .ToListAsync(cancellationToken);

    private static async Task<Dictionary<int, int>> HistoryCountsAsync(
        AppDbContext db, IEnumerable<PageRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.ProductId).ToList();
        return await db.PriceHistories
            .AsNoTracking()
            .Where(h => ids.Contains(h.ProductId))
            .GroupBy(h => h.ProductId)
            .Select(g => new { ProductId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProductId, x => x.Count, cancellationToken);
    }
}
