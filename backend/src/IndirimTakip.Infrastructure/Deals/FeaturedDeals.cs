namespace IndirimTakip.Infrastructure.Deals;

/// <summary>
/// Picks the products for a short list (the weekly email) from the site's real-discount ranking.
/// No database and no network, so it is tested directly.
/// </summary>
public static class FeaturedDeals
{
    /// <summary>At most this many products from one brand, unless the list can't be filled without more.</summary>
    /// <remarks>
    /// A brand with a store-wide sale takes the top of the ranking alone. On 2026-12-26 all six UK picks
    /// would have been Warrior creatine, 14.99 down to 7.99, and four of the six US ones a single retailer's
    /// own label, while 9 UK and 20 US brands had a real discount.
    /// </remarks>
    public const int MaxPerBrand = 2;

    /// <param name="ranked">The site's real-discount order, biggest drop first.</param>
    /// <param name="count">How many products the list has room for.</param>
    /// <remarks>
    /// Left out: a stale record or one known to be out of stock (the link should lead to something that can
    /// be bought; unknown stock stays in), and a second row of a product already picked: a copied page
    /// (canonical id), the same name, or the same brand at the same two prices, which is what the flavours of
    /// one product look like.
    /// </remarks>
    public static IReadOnlyList<DealDto> Pick(IEnumerable<DealDto> ranked, int count)
    {
        var picked = new List<DealDto>();
        var overBrandLimit = new List<DealDto>();
        var perBrand = new Dictionary<string, int>();
        var seenIds = new HashSet<int>();
        var seenNames = new HashSet<(string Brand, string Name)>();
        var seenPrices = new HashSet<(string Brand, decimal Price, decimal Usual)>();

        foreach (var deal in ranked)
        {
            if (deal.IsStale || deal.InStock == false || deal.DiscountPercent <= 0)
                continue;

            var brand = deal.BrandName.Trim().ToLowerInvariant();

            // | and not ||: all three have to be recorded, also when the first one already repeats.
            if (!seenIds.Add(deal.CanonicalProductId ?? deal.ProductId)
                | !seenNames.Add((brand, deal.ProductName.Trim().ToLowerInvariant()))
                | !seenPrices.Add((brand, deal.CurrentPrice, deal.ReferencePrice)))
                continue;

            var fromBrand = perBrand.GetValueOrDefault(brand);
            if (fromBrand >= MaxPerBrand)
            {
                overBrandLimit.Add(deal);
                continue;
            }

            perBrand[brand] = fromBrand + 1;
            picked.Add(deal);
            if (picked.Count >= count)
                break;
        }

        // A short list is worse than a less varied one.
        picked.AddRange(overBrandLimit.Take(count - picked.Count));
        return picked;
    }
}
