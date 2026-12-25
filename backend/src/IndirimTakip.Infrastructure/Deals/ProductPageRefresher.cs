using IndirimTakip.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IndirimTakip.Infrastructure.Deals;

/// <summary>What <see cref="ProductPageRefresher"/> reads of a product.</summary>
internal sealed record ProductPageRow(
    int Id, int BrandId, string Name, string Url, bool IsActive, DateTimeOffset? LatestScrapedAt,
    int? PageProductId, string? PageName);

/// <summary>A row whose page fields have to change.</summary>
internal sealed record ProductPageChange(int Id, int? PageProductId, string? PageName);

/// <summary>
/// Puts the sizes of one product on one page: fills <see cref="Product.PageProductId"/> and
/// <see cref="Product.PageName"/>.
/// </summary>
/// <remarks>
/// <b>WHY (2026-12-25).</b> Every size is a row, because every size has its own price, and every row used to be a page
/// too. On the US site 1,458 indexed pages were only 720 products and on the UK one 874 were 457: the same page again
/// with another size in the title. That is the "scaled content" Google's guidance describes, and a shopper had to open
/// 23 pages to see the sizes of one whey.
///
/// <b>A page is a brand plus the store's address without its query.</b> Stores put the size in the query (?variant=,
/// ?variation=, ?o=), so what is left is the store's own product page. Names don't decide: a store that renames a
/// product would split it. Measured on both catalogs: no address holds two brands, and the names of every
/// group share their beginning.
///
/// <b>The page's id is the lowest row id on that address, hidden and stale rows included.</b> Ids only grow, so the
/// page keeps its address whichever sizes come and go.
///
/// <b>DERIVED DATA</b>, like the price summary: it can be dropped and computed again.
/// </remarks>
public sealed class ProductPageRefresher(AppDbContext db, ILogger<ProductPageRefresher> logger)
{
    private const string NameSeparator = " - ";

    public async Task<int> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Products
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(p => new ProductPageRow(
                p.Id, p.BrandId, p.Name, p.Url, p.IsActive, p.LatestScrapedAt, p.PageProductId, p.PageName))
            .ToListAsync(cancellationToken);

        var changes = Changes(rows, DateTimeOffset.UtcNow.Subtract(DealsQueryService.StaleThreshold));
        if (changes.Count == 0)
            return 0;

        // A page that got another name or another size has really changed, so the sitemap's lastmod moves with it.
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "Products" p
            SET "PageProductId" = c.page, "PageName" = c.name, "ContentUpdatedAt" = @now
            FROM unnest(@ids, @pages, @names) AS c(id, page, name)
            WHERE p."Id" = c.id
            """,
            [
                new NpgsqlParameter<int[]>("ids", changes.Select(c => c.Id).ToArray()),
                new NpgsqlParameter<int?[]>("pages", changes.Select(c => c.PageProductId).ToArray()),
                new NpgsqlParameter<string?[]>("names", changes.Select(c => c.PageName).ToArray()),
                new NpgsqlParameter("now", DateTimeOffset.UtcNow),
            ],
            cancellationToken);

        logger.LogInformation("Product pages updated: {Count} products changed.", changes.Count);
        return changes.Count;
    }

    internal static IReadOnlyList<ProductPageChange> Changes(
        IReadOnlyCollection<ProductPageRow> rows, DateTimeOffset staleSince)
    {
        var changes = new List<ProductPageChange>();
        foreach (var page in rows.GroupBy(r => (r.BrandId, Address: StorePageAddress(r.Url))))
        {
            var members = page.OrderBy(r => r.Id).ToList();
            var alone = members.Count == 1;
            int? pageId = alone ? null : members[0].Id;
            var name = alone ? null : NameFor(members, staleSince);
            changes.AddRange(members
                .Where(m => m.PageProductId != pageId || m.PageName != name)
                .Select(m => new ProductPageChange(m.Id, pageId, name)));
        }
        return changes;
    }

    /// <summary>The store's product page: its address without the query, which only picks the size.</summary>
    internal static string StorePageAddress(string url)
    {
        var end = url.AsSpan().IndexOfAny('?', '#');
        return end < 0 ? url : url[..end];
    }

    /// <summary>
    /// The part the names share: "Gold Standard Whey - 2 lb" and "Gold Standard Whey - 5 lb" give "Gold Standard Whey".
    /// Only whole parts between " - " count, so no word is cut; null when even the first part differs.
    /// </summary>
    internal static string? CommonName(IReadOnlyCollection<string> names)
    {
        var parts = names.Select(n => n.Split(NameSeparator)).ToList();
        var shared = 0;
        while (parts.All(p => p.Length > shared) && parts.All(p => p[shared] == parts[0][shared]))
            shared++;
        return shared == 0 ? null : string.Join(NameSeparator, parts[0].Take(shared));
    }

    private static string NameFor(List<ProductPageRow> members, DateTimeOffset staleSince)
    {
        // Sizes on sale now decide the name. A size the store dropped keeps the name it had then, and a store that has
        // renamed the product since would leave nothing in common.
        var current = members
            .Where(m => m.IsActive && (m.LatestScrapedAt is null || m.LatestScrapedAt >= staleSince))
            .Select(m => m.Name)
            .ToList();

        // With one size left (or none) the page keeps the name it has. The name is part of the address, and a size that
        // sells out and comes back would move it back and forth.
        if (members[0].PageName is { } kept
            && (current.Count == 0
                || (current.Count == 1 && (current[0] == kept || current[0].StartsWith(kept + NameSeparator, StringComparison.Ordinal)))))
            return kept;

        if (current.Count == 0)
            current = members.Select(m => m.Name).ToList();
        return CommonName(current) ?? current[0];
    }
}
