using IndirimTakip.Core.Entities;
using IndirimTakip.Infrastructure.Deals;
using Microsoft.Extensions.Logging.Abstractions;

namespace IndirimTakip.Infrastructure.Tests;

// The order of a list and what may be in it (2026-12-25). Each test adds products of its own and removes them again: in
// the shared catalog they would change what the other tests count.
public partial class DealsListDatabaseTests
{
    private static int _ownProducts;

    private static Product Own(Brand brand, string name, decimal price, bool? inStock = true, int daysAgo = 0, params decimal[] earlier)
    {
        var product = new Product
        {
            Brand = brand,
            Name = name,
            Url = $"https://own.example/{++_ownProducts}",
            Category = "protein-powder",
            InStock = inStock,
            PriceHistories = { new PriceHistory { Price = price, ScrapedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo).AddMinutes(-1) } },
        };
        for (var i = 0; i < earlier.Length; i++)
            product.PriceHistories.Add(new PriceHistory { Price = earlier[i], ScrapedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo - 1 - i) });
        return product;
    }

    private async Task WithOwnProducts(Product[] products, Func<AppDbContext, Task> test)
    {
        await using var db = data.Context();
        db.Products.AddRange(products);
        await db.SaveChangesAsync();
        try
        {
            await new PriceSummaryRefresher(db, NullLogger<PriceSummaryRefresher>.Instance).RefreshAsync();
            await test(db);
        }
        finally
        {
            // Products and prices go with the brand.
            db.Brands.RemoveRange(products.Select(p => p.Brand!).Distinct());
            await db.SaveChangesAsync();
        }
    }

    [DatabaseFact]
    public async Task A_chosen_order_applies_to_a_search_too()
    {
        var brand = new Brand { Name = "Order Brand", BaseUrl = "https://own.example" };
        await WithOwnProducts(
        [
            Own(brand, "Orderly", 30m),
            Own(brand, "Orderly Middle", 10m),
            Own(brand, "A Rather Long Orderly", 20m),
        ], async db =>
        {
            async Task<IEnumerable<decimal>> Prices(string? sort) =>
                (await Get(Service(db), sort, null, "orderly", false, 1, 10)).Items.Select(d => d.CurrentPrice);

            // Without a choice the best match: the exact name, a name that starts with it, one that contains it.
            Assert.Equal([30m, 10m, 20m], await Prices(null));
            Assert.Equal([10m, 20m, 30m], await Prices("price_asc"));
            Assert.Equal([30m, 20m, 10m], await Prices("price_desc"));
            Assert.Equal([20m, 30m, 10m], await Prices("name_asc"));
            Assert.Equal([20m, 10m, 30m], await Prices("newest"));
        });
    }

    // One review count means the sizes of one product: when the cheapest is sold out, one that is on sale stands for it.
    [DatabaseFact]
    public async Task The_popular_strip_has_nothing_that_is_sold_out()
    {
        static Product Rated(Product product, int reviews)
        {
            (product.RatingValue, product.RatingCount) = (4.9m, reviews);
            return product;
        }

        var first = new Brand { Name = "Strip First", BaseUrl = "https://own.example" };
        var second = new Brand { Name = "Strip Second", BaseUrl = "https://own.example" };
        await WithOwnProducts(
        [
            Rated(Own(first, "Strip First 1 lb", 10m, inStock: false), 9000),
            Rated(Own(first, "Strip First 5 lb", 30m), 9000),
            Rated(Own(second, "Strip Second Gone", 10m, inStock: false), 8000),
            Rated(Own(second, "Strip Second Unknown", 10m, inStock: null), 7000),
        ], async db =>
            Assert.Equal(["Strip First 5 lb", "Strip Second Unknown"],
                (await Service(db).GetPreferredProductsAsync(2)).Select(d => d.ProductName)));
    }

    [DatabaseFact]
    public async Task A_drop_under_one_percent_is_no_discount()
    {
        var brand = new Brand { Name = "Cents Brand", BaseUrl = "https://own.example" };
        decimal[] week = [.. Enumerable.Repeat(100m, 10)];
        await WithOwnProducts(
        [
            Own(brand, "Cents Off", 99.5m, earlier: week),
            Own(brand, "Cents One Percent Off", 99m, earlier: week),
        ], async db =>
        {
            var list = await Get(Service(db), "price_desc", null, "cents", false, 1, 10);

            Assert.Equal([(99.5m, 99.5m), (99m, 100m)], list.Items.Select(d => (d.CurrentPrice, d.ReferencePrice)));
        });
    }

    [DatabaseFact]
    public async Task What_is_sold_out_comes_after_the_discounts_that_can_be_bought()
    {
        var brand = new Brand { Name = "Stock Brand", BaseUrl = "https://own.example" };
        decimal[] week = [.. Enumerable.Repeat(100m, 10)];
        await WithOwnProducts(
        [
            Own(brand, "Stockwise Gone", 50m, inStock: false, earlier: week),
            Own(brand, "Stockwise Here", 80m, earlier: week),
            Own(brand, "Stockwise Unknown", 90m, inStock: null, earlier: week),
        ], async db =>
        {
            async Task<IEnumerable<string>> Names(string? sort) =>
                (await Get(Service(db), sort, null, null, true, 1, 100)).Items
                    .Where(d => d.BrandName == "Stock Brand").Select(d => d.ProductName);

            Assert.Equal(["Stockwise Here", "Stockwise Unknown", "Stockwise Gone"], await Names(null));
            Assert.Equal(["Stockwise Gone", "Stockwise Here", "Stockwise Unknown"], await Names("price_asc"));
        });
    }

    // The brand list decides which brands have a page, a sitemap entry and a footer link.
    [DatabaseFact]
    public async Task A_brand_no_store_sells_anymore_is_not_listed()
    {
        Brand Named(string name) => new() { Name = name, BaseUrl = "https://own.example" };
        var gone = (int)CatalogStatsQueryService.BrandGoneAfter.TotalDays;
        await WithOwnProducts(
        [
            Own(Named("Listed Now"), "Listed Now Whey", 10m),
            Own(Named("Listed Store Down"), "Listed Store Down Whey", 10m, daysAgo: gone - 1),
            Own(Named("Listed Long Gone"), "Listed Long Gone Whey", 10m, daysAgo: gone + 1),
        ], async db =>
        {
            var empty = Named("Listed Without Products");
            db.Brands.Add(empty);
            await db.SaveChangesAsync();
            try
            {
                var brands = (await new CatalogStatsQueryService(db).GetFilterOptionsAsync()).Brands;
                Assert.Equal(["Listed Now", "Listed Store Down"], brands.Where(b => b.StartsWith("Listed")));
            }
            finally
            {
                db.Brands.Remove(empty);
                await db.SaveChangesAsync();
            }
        });
    }
}
