using IndirimTakip.Infrastructure.Deals;

namespace IndirimTakip.Infrastructure.Tests;

public class FeaturedDealsTests
{
    private static DealDto Deal(
        int id, string name, decimal price, decimal usual, string brand = "Warrior",
        bool stale = false, bool? inStock = true, int? canonical = null) =>
        new(ProductId: id, ProductName: name, ProductUrl: "https://example.com/p", ImageUrl: null, Category: "creatine",
            Size: null, Flavor: null, ServingSizeGrams: null, ServingsPerPackage: null, Description: null,
            NutritionJson: null, ProteinPerServingGrams: null, BrandName: brand, CurrentPrice: price,
            ReferencePrice: usual, DiscountPercent: 100 * (usual - price) / usual, StoreOldPrice: null,
            StoreDiscountPercent: null, ScrapedAt: DateTimeOffset.UtcNow, IsAtThirtyDayLow: false,
            IsStale: stale, InStock: inStock, CanonicalProductId: canonical);

    private static int[] Ids(IEnumerable<DealDto> ranked, int count) =>
        [.. FeaturedDeals.Pick(ranked, count).Select(d => d.ProductId)];

    [Fact]
    public void One_brand_does_not_fill_the_list_alone()
    {
        var ranked = Enumerable.Range(1, 6).Select(i => Deal(i, $"Creatine {i}", 7 + i, 15 + i))
            .Concat(Enumerable.Range(11, 4).Select(i => Deal(i, $"Bar {i}", 17 + i, 24 + i, "Grenade")))
            .Append(Deal(21, "Whey 1 kg", 18, 24, "Bulk"))
            .Append(Deal(31, "Clear Whey", 20, 25, "Myprotein"))
            .ToList();

        Assert.Equal([1, 2, 11, 12, 21, 31], Ids(ranked, 6));
    }

    [Fact]
    public void The_spelling_of_the_brand_does_not_get_around_the_limit() =>
        Assert.Equal([1, 2, 4], Ids(
            [Deal(1, "A", 1, 2, "Think!"), Deal(2, "B", 2, 4, "THINK! "), Deal(3, "C", 3, 6, "think!"), Deal(4, "D", 4, 8, "Ghost")], 3));

    [Fact]
    public void Empty_places_go_to_the_products_over_the_limit_when_no_other_brand_is_left()
    {
        var ranked = Enumerable.Range(1, 4).Select(i => Deal(i, $"Creatine {i}", 7 + i, 15 + i))
            .Append(Deal(11, "Bar", 17, 24, "Grenade"))
            .ToList();

        Assert.Equal([1, 2, 11, 3, 4], Ids(ranked, 6));
        Assert.Equal([1, 2, 11, 3], Ids(ranked, 4));
    }

    [Fact]
    public void Flavours_at_the_same_two_prices_count_as_one_product()
    {
        // The UK list on 2026-12-26: every row 14.99 -> 7.99.
        var ranked = new[]
        {
            Deal(245, "Warrior Creatine Plus EAA - 30 Servings", 7.99m, 14.99m),
            Deal(211, "Warrior Creatine Plus EAA Unflavoured - 30 Servings", 7.990m, 14.99m),
            Deal(301, "Creatine 300 g", 7.99m, 14.99m, "Bulk"),
        };

        Assert.Equal([245, 301], Ids(ranked, 6));
    }

    [Fact]
    public void Stale_sold_out_and_copied_rows_stay_out_and_unknown_stock_stays_in()
    {
        var ranked = new[]
        {
            Deal(1, "Whey 5 lb", 40, 60, stale: true),
            Deal(2, "Whey 2 lb", 20, 30, inStock: false),
            Deal(3, "Isolate 2 lb", 25, 36),
            Deal(4, "isolate 2 lb ", 26, 36),
            Deal(5, "Isolate 2lb", 27, 36, canonical: 3),
            Deal(6, "BCAA", 12, 18, inStock: null),
        };

        Assert.Equal([3, 6], Ids(ranked, 6));
    }
}
