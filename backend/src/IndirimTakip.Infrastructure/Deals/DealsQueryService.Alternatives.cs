using Microsoft.EntityFrameworkCore;

namespace IndirimTakip.Infrastructure.Deals;

public partial class DealsQueryService
{
    // The review page shows two of them as cards, and three in its table when no product of the category has serving data.
    private const int AlternativeCount = 3;

    /// <summary>
    /// The products closest in price to this one, closest first: same category, other brands, one product per brand,
    /// nothing that is out of stock.
    /// </summary>
    /// <remarks>
    /// The review page used to choose the "closest" among the first four products of the category's list: half of its
    /// choices were more than 40% away in price on the US site and 50% on the UK one (2026-12-25), while a product at
    /// nearly the same price existed. Price alone isn't enough: on the Turkish site it made 43% of the cards the same
    /// brand's, mostly the same product in another flavor or from another seller, and 22% out of stock.
    /// </remarks>
    public async Task<IReadOnlyList<DealDto>> GetAlternativesAsync(int productId, CancellationToken cancellationToken = default)
    {
        var product = await db.Products
            .AsNoTracking()
            .Where(p => p.Id == productId)
            .Select(p => new { p.BrandId, p.Category, p.Name, p.LatestPrice })
            .FirstOrDefaultAsync(cancellationToken);
        if (product is not { Category: { } category, LatestPrice: { } price })
            return [];

        var staleSince = DateTimeOffset.UtcNow.Subtract(StaleThreshold);
        var candidates = await db.Products
            .AsNoTracking()
            .Where(p => p.Category == category && p.BrandId != product.BrandId && p.Brand!.IsActive
                && p.LatestScrapedAt >= staleSince && p.LatestPrice != null
                // A store that doesn't report stock (null) stays.
                && p.InStock != false)
            .Select(p => new { p.Id, p.BrandId, p.Name, Price = p.LatestPrice!.Value })
            .ToListAsync(cancellationToken);

        // An ordinary product isn't compared with a bundle, or with something that only sits in its category (collagen
        // under protein powder). Those themselves are compared with everything: there are too few of their own kind to be
        // close in price.
        bool IsOrdinary(string name) => !ValuePickRanker.IsOtherProduct(category, name) && !ValuePickRanker.IsBundle(name);
        var ordinaryOnly = IsOrdinary(product.Name);

        var closest = candidates
            .Where(c => !ordinaryOnly || IsOrdinary(c.Name))
            .OrderBy(c => Math.Abs(c.Price - price))
            .ThenBy(c => c.Id)
            .DistinctBy(c => c.BrandId)
            .Take(AlternativeCount)
            .Select(c => c.Id)
            .ToList();

        var deals = (await GetDealsByIdsAsync(closest, cancellationToken: cancellationToken)).ToDictionary(d => d.ProductId);
        return closest.Where(deals.ContainsKey).Select(id => deals[id]).ToList();
    }
}
