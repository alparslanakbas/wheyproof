using IndirimTakip.Core.Entities;
using IndirimTakip.Infrastructure.Deals;
using IndirimTakip.Infrastructure.Images;
using IndirimTakip.Infrastructure.Subscribers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IndirimTakip.Infrastructure.Tests;

/// <summary>
/// A test that runs only when <c>TEST_DB</c> is set. Locally, when it isn't,
/// it shows as "skipped" (it doesn't silently pass). In CI it is NOT skipped:
/// if the variable goes missing there the test runs and fails, otherwise the
/// gate would turn green without ever running it (a test that counts as passed
/// but measures nothing is worse than no test).
/// </summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEST_DB"))
            && Environment.GetEnvironmentVariable("CI") != "true")
            Skip = "TEST_DB isn't set; the real database test was skipped.";
    }
}

/// <summary>
/// Migrates an empty test database and fills it with a small catalog full of
/// traps. Does NOTHING unless the database name contains "test": the database
/// is dropped and recreated at the start, and a wrong connection string would
/// take real data with it.
/// </summary>
public sealed class DealsListDatabase : IAsyncLifetime
{
    public string? ConnectionString { get; } = Environment.GetEnvironmentVariable("TEST_DB");

    /// <summary>Products the unfiltered list must show.</summary>
    public int VisibleProducts { get; private set; }

    /// <summary>Products with a real discount (latest price below the 30-day reference).</summary>
    public int DiscountedProducts { get; private set; }

    public AppDbContext Context() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(ConnectionString))
        {
            if (Environment.GetEnvironmentVariable("CI") == "true")
                throw new InvalidOperationException("TEST_DB isn't set in CI; the database tests can't run.");
            return;
        }

        var name = new NpgsqlConnectionStringBuilder(ConnectionString).Database ?? string.Empty;
        if (!name.Contains("test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"TEST_DB points at '{name}'; the name must contain 'test'.");

        await using var db = Context();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        await SeedAsync(db);
        await new PriceSummaryRefresher(db, NullLogger<PriceSummaryRefresher>.Instance).RefreshAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SeedAsync(AppDbContext db)
    {
        var now = DateTimeOffset.UtcNow;
        var naked = new Brand { Name = "Naked Nutrition", BaseUrl = "https://www.nakednutrition.com" };
        var optimum = new Brand { Name = "Optimum Nutrition", BaseUrl = "https://www.optimumnutrition.com" };
        var vivo = new Brand { Name = "Vivo Life", BaseUrl = "https://www.vivolife.com" };
        var hiddenBrand = new Brand { Name = "Hidden Brand", BaseUrl = "https://hidden.example", IsActive = false };
        db.Brands.AddRange(naked, optimum, vivo, hiddenBrand);

        var n = 0;
        Product Add(Brand brand, string name, string? category, string? seller, params decimal[] prices)
        {
            n++;
            var product = new Product
            {
                Brand = brand,
                Name = name,
                Url = $"https://source.example/{n}",
                Category = category,
                Seller = seller,
            };
            // Prices oldest to newest; the last one today, the others a day apart.
            for (var i = 0; i < prices.Length; i++)
            {
                product.PriceHistories.Add(new PriceHistory
                {
                    Price = prices[i],
                    ScrapedAt = now.AddDays(-(prices.Length - 1 - i)).AddMinutes(-1),
                });
            }
            db.Products.Add(product);
            return product;
        }

        // A real discount: the earlier price held for at least a week (the usual
        // price), then a drop.
        static decimal[] Week(decimal earlier, decimal latest) =>
            [.. Enumerable.Repeat(earlier, PriceSummaryRefresher.UsualPriceDays), latest];

        // Visible products. Deliberately tricky: the same name on two sellers
        // (without a tie-breaker the order shifts between pages), mixed case.
        for (var i = 1; i <= 8; i++)
            Add(naked, $"Naked Whey {i} lb", "protein-powder", null, Week(60m + i, 50m + i));
        for (var i = 1; i <= 5; i++)
            Add(naked, $"Naked Creatine {i}", "creatine", null, 30m);
        Add(naked, "VITAMIN D3 5000 IU", "vitamins", null, Week(20m, 15m));
        Add(naked, "Vitamin C", "vitamins", null, 12m);
        Add(naked, "Naked EAA", "amino-acids", null, 25m, 28m);

        // Visible but NOT discounted (the 2026-10-03 rule): the earlier price
        // was seen for less than a week. The old calculation (the 30-day high)
        // counted both as discounted; the spiked one would have shown 75%.
        Add(naked, "Short History Drop", "creatine", null, 30m, 25m);
        Add(naked, "Spiked Creatine", "creatine", null,
            [.. Enumerable.Repeat(50m, 8), 200m, 200m, 50m]);

        // The gap rule (2026-10-06): eight days at $41.50, then six days unseen, then three days at $35.26.
        // The old calculation kept $41.50 as the usual price (a 15% "real drop"); after the break there is
        // no usual price yet, so no drop.
        var returned = Add(naked, "Returned After Gap", "protein-powder", null,
            [.. Enumerable.Repeat(41.50m, 8), 35.26m, 35.26m, 35.26m]);
        foreach (var p in returned.PriceHistories.Where(p => p.Price == 41.50m))
            p.ScrapedAt = p.ScrapedAt.AddDays(-5);
        // Control: a two-day break is under the threshold (one missed run at a daily source); the drop stays.
        var shortGap = Add(naked, "Short Gap Drop", "protein-powder", null, Week(100m, 90m));
        foreach (var p in shortGap.PriceHistories.Where(p => p.Price == 100m))
            p.ScrapedAt = p.ScrapedAt.AddDays(-1);

        // Same name, same price, two retailers: the sort keys are identical.
        for (var i = 0; i < 4; i++)
        {
            Add(optimum, "Gold Standard 100% Whey 5 lb", "protein-powder", "amazon.com", Week(80m, 75m));
            Add(optimum, "Gold Standard 100% Whey 5 lb", "protein-powder", "bodybuilding.com", Week(80m, 75m));
        }
        Add(vivo, "Vivo Life Perform", null, null, 55m);
        Add(vivo, "Vivo Life Magnesium", "vitamins", "vivolife.com", Week(18m, 14m));

        // The "lowest since" badge (TrackedLow): forty-day histories. All four sit at their 30-day low, only the
        // first should get the badge. Their own brand and category so other tests' counts aren't affected.
        var low = new Brand { Name = "Low Brand", BaseUrl = "https://low.example" };
        db.Brands.Add(low);
        Add(low, "Low Real", "fat-burners", null, [.. Enumerable.Repeat(100m, 35), .. Enumerable.Repeat(90m, 5)]);
        // Sold for $80 35-39 days ago: the 30-day low, not the low since tracking started.
        Add(low, "Low Once Cheaper", "fat-burners", null,
            [.. Enumerable.Repeat(80m, 5), .. Enumerable.Repeat(100m, 30), .. Enumerable.Repeat(90m, 5)]);
        Add(low, "Low Short History", "fat-burners", null, Week(100m, 90m));
        // A six-day break in the window: the product counts as restarted, tracking starts after the break.
        var afterGap = Add(low, "Low After Gap", "fat-burners", null, [.. Enumerable.Repeat(100m, 38), 90m, 90m]);
        foreach (var p in afterGap.PriceHistories.Take(30))
            p.ScrapedAt = p.ScrapedAt.AddDays(-5);

        // A price raised and taken back (2026-12-24 and 25): sold for today's price or less on a week of the 30 days,
        // or a third of the 90 days, before today's price began, the product isn't discounted. The long histories
        // start with a cheaper day so they don't earn the "lowest since" badge (it has its own test).
        var rise = new Brand { Name = "Rise Brand", BaseUrl = "https://rise.example" };
        db.Brands.Add(rise);
        static decimal[] Spans(params (int Days, decimal Price)[] spans) =>
            [.. spans.SelectMany(s => Enumerable.Repeat(s.Price, s.Days))];
        // An eight-day rise, then the old price again. The old rule said 66%.
        Add(rise, "Rise Full Return", "protein-snacks", null, Spans((12, 14.99m), (8, 43.99m), (2, 14.99m)));
        // Now below the price before the rise. The old rule said 75%, really 13%.
        Add(rise, "Rise Half Return", "protein-snacks", null, Spans((8, 22.99m), (10, 79.99m), (2, 19.99m)));
        // The price before the rise is over 30 days old today and still counts: the 30 days run back from the drop.
        Add(rise, "Rise Return To Older Price", "protein-snacks", null,
            Spans((1, 9.50m), (20, 10m), (20, 15m), (12, 10m)));
        // The rise lasted 25 days, so the 30 days before the drop hold less than a week of the old price. The rule of
        // 2026-12-24 said 33%.
        Add(rise, "Rise Of Almost A Month", "protein-snacks", null,
            Spans((1, 9.50m), (20, 10m), (25, 15m), (10, 10m)));
        // Past two months the raised price is the usual one, and the old price is a real drop.
        Add(rise, "Rise Became Usual", "protein-snacks", null,
            Spans((1, 9.50m), (20, 10m), (65, 15m), (10, 10m)));
        // $38 raised to $50 and "cut" to $40, after five days or after a month.
        Add(rise, "Rise Five Days Part Way", "protein-snacks", null, Spans((40, 38m), (5, 50m), (2, 40m)));
        Add(rise, "Rise One Month Part Way", "protein-snacks", null, Spans((40, 38m), (35, 50m), (2, 40m)));
        // The same rise, but now it really is cheaper: the percentage comes from the price before the rise.
        Add(rise, "Rise One Month Then Cheaper", "protein-snacks", null,
            Spans((1, 35m), (40, 38m), (35, 50m), (2, 36.10m)));
        // Myprotein: a new price every few days, so no low price fills seven days. The old rule said 13%.
        Add(rise, "Rise Of A Moving Price", "protein-snacks", null,
            Spans((3, 14.99m), (2, 19.99m), (6, 15.99m), (2, 18.99m), (21, 23.99m), (1, 20.99m)));
        // A 27-day sale two months ago must not hide today's real drop (less than a third of the 90 days).
        Add(rise, "Rise None An Old Sale", "protein-snacks", null,
            Spans((35, 22.90m), (27, 16.03m), (50, 22.90m), (1, 18.32m)));
        // Eight days into a sale its price went up a little: the sale's own days must not erase the label.
        Add(rise, "Rise None A Running Sale", "protein-snacks", null, Spans((40, 54.90m), (8, 43.90m), (1, 46.60m)));
        // A half-price sale ended and the price is on its way back up: that is no drop today.
        Add(rise, "Rise Part Way Back From A Sale", "protein-snacks", null, Spans((40, 100m), (10, 50m), (1, 80m)));
        // Gone from the store for five days and back at a raised price: the $5 from before the break still counts.
        var riseAfterGap = Add(rise, "Rise After Gap", "protein-snacks", null, Spans((8, 5m), (10, 9m), (2, 8m)));
        foreach (var p in riseAfterGap.PriceHistories.Where(p => p.Price == 5m))
            p.ScrapedAt = p.ScrapedAt.AddDays(-5);

        // An own store that stopped updating (Kaged, 2026-11-17): its own product is stale (below), a retailer's
        // are fresh. Its own brand and category so other tests' counts aren't affected.
        var staleStore = new Brand { Name = "Stale Store", BaseUrl = "https://stalestore.example" };
        db.Brands.Add(staleStore);
        Add(staleStore, "Stale Store Electrolyte A", "electrolytes", "bodybuilding.com", 40m);
        Add(staleStore, "Stale Store Electrolyte B", "electrolytes", "bodybuilding.com", 45m);

        // The closest alternatives by price. Their own category, and a brand each: the page shows one product per brand.
        Product Alternative(string brand, string name, decimal price, bool? inStock = null)
        {
            var owner = db.Brands.Local.FirstOrDefault(b => b.Name == brand)
                ?? db.Brands.Add(new Brand { Name = brand, BaseUrl = $"https://{brand.ToLowerInvariant()}.example" }).Entity;
            var product = Add(owner, name, "hydration", null, price);
            product.InStock = inStock;
            return product;
        }
        Alternative("Near", "Near Electrolyte", 30m);
        Alternative("Near", "Near Electrolyte Berry", 30m);              // the same brand
        Alternative("Second", "Second Salts", 31m);
        Alternative("Second", "Second Salts Lemon", 30.50m);             // the closer one of its brand
        Alternative("Third", "Third Sea Drink", 28m, inStock: true);
        Alternative("Fourth", "Fourth Far Drink", 50m);
        Alternative("Fifth", "Fifth Farther Drink", 60m);
        Alternative("Soldout", "Soldout Drink", 30m, inStock: false);
        Alternative("Other", "Other Clear Whey Hydrate", 30.10m);        // sits in the category, is something else
        Alternative("Other", "Other Electrolyte Bundle", 29.90m);        // several products sold as one

        // The "popular with shoppers" strip.
        void Rate(Product product, decimal value, int count) => (product.RatingValue, product.RatingCount) = (value, count);
        var rated = new Brand { Name = "Rated Brand", BaseUrl = "https://rated.example" };
        var ratedToo = new Brand { Name = "Rated Too", BaseUrl = "https://ratedtoo.example" };
        // Two sizes with the brand's one review pool: the cheaper one stands for both.
        Rate(Add(rated, "Rated Greens 60", "greens", null, 60m), 4.5m, 500);
        Rate(Add(rated, "Rated Greens 30", "greens", null, 35m), 4.5m, 500);
        Rate(Add(rated, "Rated Greens Bar", "greens", null, 20m), 4.8m, 100);
        Rate(Add(rated, "Rated Below Four", "greens", null, 10m), 3.9m, 900);
        Rate(Add(ratedToo, "Rated Too Greens", "greens", null, Week(25m, 20m)), 4.9m, 300);

        VisibleProducts = n;
        // wheys, D3, Gold Standards, magnesium, short gap drop; the four low-brand products; of the rise brand the
        // half return, the one that became usual, the one that got cheaper, the old sale and the running sale; one of
        // the rated products
        DiscountedProducts = 8 + 1 + 8 + 1 + 1 + 4 + 5 + 1;

        // Products that must NOT show.
        var stale = Add(naked, "Stale Product", "protein-powder", null, 99m);
        foreach (var p in stale.PriceHistories)
            p.ScrapedAt = now.AddDays(-5);
        var inactive = Add(naked, "Inactive Product", "protein-powder", null, 99m);
        inactive.IsActive = false;
        Add(hiddenBrand, "Hidden Brand Product", "protein-powder", null, 99m);
        var staleOwn = Add(staleStore, "Stale Store Own Electrolyte", "electrolytes", null, 50m);
        foreach (var p in staleOwn.PriceHistories)
            p.ScrapedAt = now.AddDays(-30);
        Add(hiddenBrand, "Hidden Brand Drink", "hydration", null, 30m);
        Alternative("Gone", "Gone Drink", 30m).PriceHistories.Single().ScrapedAt = now.AddDays(-5);
        var ratedGone = Add(rated, "Rated Gone", "greens", null, 5m);
        Rate(ratedGone, 5m, 1000);
        ratedGone.PriceHistories.Single().ScrapedAt = now.AddDays(-5);

        await db.SaveChangesAsync();
    }
}

/// <summary>
/// <see cref="DealsQueryService.GetDealsAsync"/> against real PostgreSQL
/// (security/architecture review, 2026-09-26, finding 11). This class took the
/// Turkish site down twice and both bugs were in the SQL translation, which
/// neither the build nor in-memory tests can see. The key check is paging:
/// walking every page must return each product EXACTLY once.
/// </summary>
public partial class DealsListDatabaseTests(DealsListDatabase data) : IClassFixture<DealsListDatabase>
{
    private static readonly string?[] Sorts =
        [null, "name_asc", "name_desc", "price_asc", "price_desc", "newest", "oldest"];

    private static readonly string[]?[] Sellers =
        [null, [DealsQueryService.BrandDirectSellerLabel], [DealsQueryService.DealerSellerLabel]];

    private static readonly string?[] Searches = [null, "whey", "vitamin", "VITAMIN", "naked whey", "gold"];

    private static DealsQueryService Service(AppDbContext db) =>
        new(db, Options.Create(new AffiliateOptions()), new ProductImageOptions());

    private static Task<PagedResult<DealDto>> Get(
        DealsQueryService service, string? sort, string[]? sellers, string? search,
        bool discounted, int page, int pageSize) =>
        service.GetDealsAsync(
            PriceSummaryRefresher.WindowDays, null, null, sellers, search, null, null,
            discounted, false, sort, page, pageSize);

    [DatabaseFact]
    public async Task Walking_every_page_returns_each_product_exactly_once()
    {
        await using var db = data.Context();
        var service = Service(db);
        var tried = 0;

        foreach (var sort in Sorts)
        foreach (var sellers in Sellers)
        foreach (var search in Searches)
        foreach (var discounted in new[] { false, true })
        {
            var first = await Get(service, sort, sellers, search, discounted, 1, 4);
            var seen = new List<int>();
            for (var page = 1; page <= Math.Max(first.TotalPages, 1); page++)
            {
                var result = page == 1 ? first : await Get(service, sort, sellers, search, discounted, page, 4);
                Assert.True(result.Items.Count <= 4);
                seen.AddRange(result.Items.Select(d => d.ProductId));
            }

            var state = $"sort={sort}, seller={sellers?[0]}, search={search}, discounted={discounted}";
            Assert.True(seen.Count == seen.Distinct().Count(), $"Repeated product: {state}");
            Assert.True(seen.Count == first.TotalCount, $"Missing product ({seen.Count}/{first.TotalCount}): {state}");

            // The same request must give the same order.
            var again = await Get(service, sort, sellers, search, discounted, 1, 4);
            Assert.Equal(first.Items.Select(d => d.ProductId), again.Items.Select(d => d.ProductId));
            tried++;
        }

        Assert.Equal(Sorts.Length * Sellers.Length * Searches.Length * 2, tried);
    }

    // Brand x category pairs feed the sitemap and the brand page's category links, so each pair must be
    // a page that lists exactly that many products. The brand page prefers the brand's own store; the pairs
    // counted every seller, and /brand/kaged/vitamins (bodybuilding.com only) went to the sitemap as an
    // empty page that answers 404 (2026-11-16, Search Console).
    [DatabaseFact]
    public async Task Every_brand_category_pair_counts_what_its_brand_page_lists()
    {
        await using var db = data.Context();
        var service = Service(db);

        var pairs = await service.GetBrandCategoryPairsAsync();

        Assert.NotEmpty(pairs);
        foreach (var pair in pairs)
        {
            var page = await service.GetDealsAsync(
                PriceSummaryRefresher.WindowDays, [pair.BrandName], [pair.Category], null, null, null, null,
                false, false, null, 1, 1, preferBrandStore: true);
            Assert.True(page.TotalCount == pair.ProductCount,
                $"{pair.BrandName}/{pair.Category}: pair {pair.ProductCount}, brand page {page.TotalCount}");
        }

        // Vivo Life sells from its own store, so its retailer magnesium is not on its brand page.
        Assert.DoesNotContain(pairs, p => p.BrandName == "Vivo Life" && p.Category == "vitamins");
        // Optimum Nutrition has no store of its own: its retailer products are its brand page.
        Assert.Contains(pairs, p => p.BrandName == "Optimum Nutrition" && p.Category == "protein-powder" && p.ProductCount == 8);
    }

    // Kaged (2026-11-17): its own store stopped updating on 13 Oct, but its stale products still counted as "its
    // own store", so the brand page hid the retailer products and listed nothing. Only fresh own products count.
    [DatabaseFact]
    public async Task A_brand_whose_own_store_went_stale_lists_its_retailer_products()
    {
        await using var db = data.Context();

        var page = await Service(db).GetDealsAsync(
            PriceSummaryRefresher.WindowDays, ["Stale Store"], null, null, null, null, null,
            false, false, null, 1, 10, preferBrandStore: true);

        Assert.Equal(2, page.TotalCount);
        Assert.All(page.Items, d => Assert.Equal("bodybuilding.com", d.Seller));
    }

    [DatabaseFact]
    public async Task Unfiltered_list_hides_stale_inactive_and_hidden_brand()
    {
        await using var db = data.Context();

        var result = await Get(Service(db), null, null, null, false, 1, 100);

        Assert.Equal(data.VisibleProducts, result.TotalCount);
        Assert.DoesNotContain(result.Items,
            d => d.ProductName is "Stale Product" or "Inactive Product" or "Hidden Brand Product");
    }

    [DatabaseFact]
    public async Task Discounted_filter_returns_only_real_discounts()
    {
        await using var db = data.Context();

        var result = await Get(Service(db), null, null, null, true, 1, 100);

        Assert.Equal(data.DiscountedProducts, result.TotalCount);
        Assert.All(result.Items, d => Assert.True(d.DiscountPercent > 0, d.ProductName));
        Assert.DoesNotContain(result.Items, d => d.ProductName is "Short History Drop" or "Spiked Creatine");
    }

    // A product back from a price rise must not look discounted (2026-12-24). The old rule took any rise longer than a
    // week for the usual price; Bodybuilding.com's Signature CLA led the list at "40%" that way.
    [DatabaseFact]
    public async Task A_product_back_from_a_price_rise_is_measured_against_the_price_before_the_rise()
    {
        await using var db = data.Context();

        var products = (await Get(Service(db), null, null, "rise", false, 1, 100)).Items
            .Where(d => d.BrandName == "Rise Brand")
            .ToDictionary(d => d.ProductName, d => (d.ReferencePrice, d.DiscountPercent));

        Assert.Equal(13, products.Count);
        Assert.Equal((14.99m, 0m), products["Rise Full Return"]);
        Assert.Equal((22.99m, 13.0m), products["Rise Half Return"]);
        Assert.Equal((10m, 0m), products["Rise Return To Older Price"]);
        Assert.Equal((10m, 0m), products["Rise Of Almost A Month"]);
        Assert.Equal((15m, 33.3m), products["Rise Became Usual"]);
        Assert.Equal((40m, 0m), products["Rise Five Days Part Way"]);
        Assert.Equal((40m, 0m), products["Rise One Month Part Way"]);
        Assert.Equal((38m, 5.0m), products["Rise One Month Then Cheaper"]);
        Assert.Equal((20.99m, 0m), products["Rise Of A Moving Price"]);
        Assert.Equal((22.90m, 20.0m), products["Rise None An Old Sale"]);
        Assert.Equal((54.90m, 15.1m), products["Rise None A Running Sale"]);
        Assert.Equal((80m, 0m), products["Rise Part Way Back From A Sale"]);
        Assert.Equal((8m, 0m), products["Rise After Gap"]);
    }

    // A product back after a break longer than the threshold earns its usual price again; a short break
    // (a missed run) must not erase a drop.
    [DatabaseFact]
    public async Task A_product_back_after_a_gap_gets_its_usual_price_from_after_the_gap()
    {
        await using var db = data.Context();

        var result = await Get(Service(db), null, null, null, false, 1, 100);

        var returned = Assert.Single(result.Items, d => d.ProductName == "Returned After Gap");
        Assert.Equal(0m, returned.DiscountPercent);
        Assert.Equal(35.26m, returned.ReferencePrice);
        var shortGap = Assert.Single(result.Items, d => d.ProductName == "Short Gap Drop");
        Assert.Equal(100m, shortGap.ReferencePrice);
    }

    // Favorites take the latest price from one batch query rather than the projection (2026-10-06; the
    // projection's FirstOrDefault windowed the whole price history). Each product must match its product page.
    [DatabaseFact]
    public async Task Favorites_give_every_product_the_same_latest_price_as_its_product_page()
    {
        await using var db = data.Context();
        var service = Service(db);
        var ids = await db.Products.Select(p => p.Id).ToListAsync();

        var favorites = await service.GetDealsByIdsAsync(ids);

        Assert.True(favorites.Count >= data.VisibleProducts, $"{favorites.Count} products returned");
        foreach (var f in favorites)
        {
            var product = await service.GetProductByIdAsync(f.ProductId);
            Assert.NotNull(product);
            Assert.Equal((product.CurrentPrice, product.ScrapedAt, product.ReferencePrice, product.DiscountPercent),
                (f.CurrentPrice, f.ScrapedAt, f.ReferencePrice, f.DiscountPercent));
        }
    }

    // A product with no usual price stays in the list with a 0 discount: the
    // reference is the current price. A NULL reference would have made the list
    // query drop the product entirely.
    [DatabaseFact]
    public async Task Short_history_product_stays_listed_with_zero_discount()
    {
        await using var db = data.Context();

        var result = await Get(Service(db), null, null, null, false, 1, 100);

        var shortHistory = Assert.Single(result.Items, d => d.ProductName == "Short History Drop");
        Assert.Equal(0m, shortHistory.DiscountPercent);
        Assert.Equal(shortHistory.CurrentPrice, shortHistory.ReferencePrice);
        var spiked = Assert.Single(result.Items, d => d.ProductName == "Spiked Creatine");
        Assert.Equal(50m, spiked.ReferencePrice);
    }

    // The product page, favorites and stats computed the reference themselves
    // (the window's high): on the Turkish site the first version moved only the
    // lists to the usual price and the product page kept showing the spiked
    // product's old percentage. The same product must show the same reference
    // everywhere.
    [DatabaseFact]
    public async Task Product_page_favorites_and_stats_use_the_list_reference()
    {
        await using var db = data.Context();
        var service = Service(db);
        var spiked = await db.Products.Where(p => p.Name == "Spiked Creatine").Select(p => p.Id).SingleAsync();
        var shortHistory = await db.Products.Where(p => p.Name == "Short History Drop").Select(p => p.Id).SingleAsync();

        var product = await service.GetProductByIdAsync(spiked);
        Assert.NotNull(product);
        Assert.Equal(50m, product.ReferencePrice);
        Assert.Equal(0m, product.DiscountPercent);

        var favorites = await service.GetDealsByIdsAsync([spiked, shortHistory]);
        Assert.Equal(2, favorites.Count);
        Assert.All(favorites, d => Assert.Equal(0m, d.DiscountPercent));

        var catalog = new CatalogStatsQueryService(db);
        Assert.Equal(data.DiscountedProducts, (await catalog.GetHomepageStatsAsync()).DiscountCount);
        Assert.Equal(8 + 1 + 1, (await catalog.GetBrandStatsAsync("Naked Nutrition")).DiscountCount); // wheys, D3, short gap drop (not the returned one)
    }

    // The review page chose its "closest alternatives by price" among the first four products of the category's list:
    // half of them were more than 40% away in price (2026-12-25).
    [DatabaseFact]
    public async Task The_closest_alternatives_are_one_per_other_brand_nearest_price_first()
    {
        await using var db = data.Context();
        var service = Service(db);

        async Task<IEnumerable<string>> Alternatives(string name)
        {
            var id = await db.Products.Where(p => p.Name == name).Select(p => p.Id).SingleAsync();
            return (await service.GetAlternativesAsync(id)).Select(d => d.ProductName);
        }

        // Not the same brand, the sold out, the stale, the hidden brand's, the whey or the bundle, all at a nearer price.
        Assert.Equal(["Second Salts Lemon", "Third Sea Drink", "Fourth Far Drink"], await Alternatives("Near Electrolyte"));
        // What only sits in the category has too few of its own kind to be close in price: it is compared with all of it.
        Assert.Equal(["Near Electrolyte", "Second Salts Lemon", "Third Sea Drink"], await Alternatives("Other Clear Whey Hydrate"));

        Assert.Empty(await Alternatives("Vivo Life Perform")); // no category
        Assert.Empty(await service.GetAlternativesAsync(999_999));
    }

    // Its prices moved from the price history to the summary columns (2026-12-25): the home page waited 3.5 s for it.
    [DatabaseFact]
    public async Task The_popular_strip_takes_the_brands_in_turn_with_the_price_the_lists_show()
    {
        await using var db = data.Context();
        var service = Service(db);

        var popular = await service.GetPreferredProductsAsync(10);

        // By number of reviews, a product per brand in each round; not the stale one or the one rated below four.
        Assert.Equal(["Rated Greens 30", "Rated Too Greens", "Rated Greens Bar"], popular.Select(d => d.ProductName));
        Assert.Equal(["Rated Greens 30", "Rated Too Greens"], (await service.GetPreferredProductsAsync(2)).Select(d => d.ProductName));
        Assert.Equal((20m, 25m, 20m), (popular[1].CurrentPrice, popular[1].ReferencePrice, popular[1].DiscountPercent));

        var listed = (await Get(service, null, null, null, false, 1, 100)).Items.ToDictionary(d => d.ProductId);
        Assert.All(popular, d => Assert.Equal(listed[d.ProductId] with { SizeCount = null }, d));
    }

    // The "lowest since" badge (2026-10-20, ported from the Turkish site). The price summary writes the tracking
    // start and the lowest price since then; the badge only goes to a product at its 30-day low with at least 30 days
    // of history and at the lowest of its whole history. The list, favorites and product page share one mapping;
    // all three must give the same badge.
    [DatabaseFact]
    public async Task The_lowest_since_badge_goes_only_to_the_product_at_the_lowest_of_its_whole_history()
    {
        await using var db = data.Context();
        var service = Service(db);
        var products = await db.Products.Include(p => p.PriceHistories)
            .Where(p => p.Brand!.Name == "Low Brand")
            .ToDictionaryAsync(p => p.Name);
        var real = products["Low Real"];
        var firstScrape = real.PriceHistories.Min(p => p.ScrapedAt);
        var firstAfterGap = products["Low After Gap"].PriceHistories
            .Where(p => p.ScrapedAt > DateTimeOffset.UtcNow.AddDays(-12))
            .Min(p => p.ScrapedAt);

        Assert.Equal((firstScrape, 90m), (real.TrackedSince, real.LowestTrackedPrice));
        Assert.Equal(80m, products["Low Once Cheaper"].LowestTrackedPrice);
        Assert.Equal((firstAfterGap, 90m),
            (products["Low After Gap"].TrackedSince, products["Low After Gap"].LowestTrackedPrice));

        var list = (await Get(service, null, null, null, false, 1, 100)).Items;
        Assert.All(list.Where(d => d.BrandName == "Low Brand"), d => Assert.True(d.IsAtThirtyDayLow, d.ProductName));
        var badged = Assert.Single(list, d => d.LowestSince is not null);
        Assert.Equal(("Low Real", firstScrape), (badged.ProductName, badged.LowestSince!.Value));

        var favorite = Assert.Single(await service.GetDealsByIdsAsync([real.Id]));
        var page = await service.GetProductByIdAsync(real.Id);
        Assert.Equal(firstScrape, favorite.LowestSince);
        Assert.Equal(firstScrape, page!.LowestSince);
    }

    // Indexing (4 Dec 2026): a product page asks to be indexed only once its price has moved. The sitemap
    // entry and the product page carry the same flag; one price so far is a flat line, however long it lasted.
    [DatabaseFact]
    public async Task Sitemap_and_product_page_flag_only_products_whose_price_moved()
    {
        await using var db = data.Context();
        var entries = await new CatalogStatsQueryService(db).GetSitemapEntriesAsync();
        var moved = entries.Single(e => e.Name == "Naked EAA");   // $25, then $28
        var flat = entries.Single(e => e.Name == "Vitamin C");    // $12 only
        Assert.True(moved.PriceMoved);
        Assert.False(flat.PriceMoved);

        var service = Service(db);
        Assert.True((await service.GetProductByIdAsync(moved.Id))!.PriceMoved);
        Assert.False((await service.GetProductByIdAsync(flat.Id))!.PriceMoved);
    }

    [DatabaseFact]
    public async Task Uppercase_search_matches_lowercase()
    {
        await using var db = data.Context();
        var service = Service(db);

        var upper = await Get(service, "name_asc", null, "VITAMIN", false, 1, 100);
        var lower = await Get(service, "name_asc", null, "vitamin", false, 1, 100);

        Assert.Equal(lower.Items.Select(d => d.ProductId), upper.Items.Select(d => d.ProductId));
        Assert.Contains(upper.Items, d => d.ProductName == "VITAMIN D3 5000 IU");
    }

    [DatabaseFact]
    public async Task Retailer_filter_returns_only_retailer_records()
    {
        await using var db = data.Context();

        var retailers = await Get(Service(db), null, [DealsQueryService.DealerSellerLabel], null, false, 1, 100);
        var own = await Get(Service(db), null, [DealsQueryService.BrandDirectSellerLabel], null, false, 1, 100);

        Assert.All(retailers.Items, d => Assert.NotNull(d.Seller));
        Assert.All(own.Items, d => Assert.Null(d.Seller));
        Assert.Equal(data.VisibleProducts, retailers.TotalCount + own.TotalCount);
    }

    // The admin subscriber list (2026-10-04): page, status filter and email search run
    // in the query. The test adds its own subscribers with a "list-" prefix so other
    // tests' rows don't change the counts.
    [DatabaseFact]
    public async Task Subscriber_list_pages_filters_and_searches()
    {
        await using var db = data.Context();
        var now = DateTimeOffset.UtcNow;
        for (var i = 1; i <= 12; i++)
        {
            // i % 3: 0 active, 1 pending, 2 unsubscribed; four of each.
            db.Subscribers.Add(new Subscriber
            {
                Email = $"list-{i:00}@example.test",
                Token = Guid.NewGuid().ToString("N"),
                IsConfirmed = i % 3 == 0,
                SubscribedAt = now.AddMinutes(-i),
                UnsubscribedAt = i % 3 == 2 ? now : null,
            });
        }
        await db.SaveChangesAsync();
        var service = Subscribers(db);

        var first = await service.ListForAdminAsync("list-", null, 1, 10);
        var second = await service.ListForAdminAsync("list-", null, 2, 10);
        Assert.Equal(12, first.Total);
        Assert.Equal(10, first.Subscribers.Count);
        Assert.Equal(2, second.Subscribers.Count);
        Assert.Equal("list-01@example.test", first.Subscribers[0].Email); // newest first
        Assert.Equal(12, first.Subscribers.Concat(second.Subscribers).Select(s => s.Id).Distinct().Count());

        foreach (var status in new[] { SubscriberStatus.Active, SubscriberStatus.Pending, SubscriberStatus.Unsubscribed })
        {
            var filtered = await service.ListForAdminAsync("list-", status, 1, 50);
            Assert.Equal(4, filtered.Total);
            Assert.All(filtered.Subscribers, s => Assert.Equal(status, s.Status));
        }

        // An uppercase search must match too.
        var single = await service.ListForAdminAsync("LIST-07", null, 1, 50);
        Assert.Equal("list-07@example.test", Assert.Single(single.Subscribers).Email);
    }

    // Permanent delete: the watchlist and favorites go through the cascade, another
    // subscriber's rows stay. The constraint lives in the database (migration), not in code.
    [DatabaseFact]
    public async Task Deleting_a_subscriber_removes_their_watches_and_favorites()
    {
        await using var db = data.Context();
        var product = await db.Products.OrderBy(p => p.Id).FirstAsync();
        Subscriber New(string email) => new()
        {
            Email = email, Token = Guid.NewGuid().ToString("N"), IsConfirmed = true, SubscribedAt = DateTimeOffset.UtcNow,
        };
        var troll = New("delete-troll@example.test");
        var real = New("delete-real@example.test");
        db.Subscribers.AddRange(troll, real);
        await db.SaveChangesAsync();
        db.ProductWatches.AddRange(
            new ProductWatch { SubscriberId = troll.Id, ProductId = product.Id, CreatedAt = DateTimeOffset.UtcNow },
            new ProductWatch { SubscriberId = real.Id, ProductId = product.Id, CreatedAt = DateTimeOffset.UtcNow });
        db.ProductFavorites.Add(new ProductFavorite { SubscriberId = troll.Id, ProductId = product.Id, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        var service = Subscribers(db);
        Assert.True(await service.DeleteAsync(troll.Id));
        Assert.False(await service.DeleteAsync(troll.Id)); // the second time: gone

        await using var check = data.Context();
        Assert.False(await check.Subscribers.AnyAsync(s => s.Id == troll.Id));
        Assert.False(await check.ProductWatches.IgnoreQueryFilters().AnyAsync(w => w.SubscriberId == troll.Id));
        Assert.False(await check.ProductFavorites.IgnoreQueryFilters().AnyAsync(f => f.SubscriberId == troll.Id));
        Assert.True(await check.ProductWatches.IgnoreQueryFilters().AnyAsync(w => w.SubscriberId == real.Id));
    }

    // A price alert means cheaper than when the subscriber asked for it (2026-12-25). It used to compare only the last
    // two prices, so a rise that was partly taken back sent "price drop" to someone who had seen a lower price.
    [DatabaseFact]
    public async Task A_price_alert_waits_until_the_price_is_below_the_one_the_subscriber_saw()
    {
        await using var db = data.Context();
        var now = DateTimeOffset.UtcNow;
        PriceHistory Point(decimal price, int daysAgo) => new() { Price = price, ScrapedAt = now.AddDays(-daysAgo) };
        var product = new Product
        {
            Brand = await db.Brands.FirstAsync(b => b.IsActive), Name = "Watched Whey", Url = "https://source.example/watched",
            PriceHistories = { Point(31.26m, 6), Point(38.98m, 4), Point(35.86m, 2) },
        };
        ProductWatch Watch(string email, int daysAgo) => new()
        {
            Product = product, CreatedAt = now.AddDays(-daysAgo),
            Subscriber = new Subscriber
            {
                Email = email, Token = Guid.NewGuid().ToString("N"), IsConfirmed = true, SubscribedAt = now,
            },
        };
        var before = Watch("watch-before@example.test", 5); // asked at 31.26
        var raised = Watch("watch-raised@example.test", 3); // asked at 38.98
        db.ProductWatches.AddRange(before, raised);
        await db.SaveChangesAsync();
        try
        {
            var mail = new RecordingEmail();
            var notifier = new ProductWatchNotifier(db, mail, new ConfigurationBuilder().Build(), new ProductImageOptions());

            await notifier.CheckAndNotifyAsync([product.Id]);
            var first = Assert.Single(mail.Sent);
            Assert.Equal("watch-raised@example.test", first.To);
            Assert.Null(before.NotifiedAt);
            Assert.NotNull(raised.NotifiedAt);

            product.PriceHistories.Add(Point(29.99m, 0));
            await db.SaveChangesAsync();
            await notifier.CheckAndNotifyAsync([product.Id]);
            Assert.Equal(2, mail.Sent.Count);
            Assert.Equal("watch-before@example.test", mail.Sent[1].To);
            // The struck-through price is the one they saw, not the raised one.
            Assert.Contains("31.26", mail.Sent[1].Body);
            Assert.DoesNotContain("35.86", mail.Sent[1].Body);
        }
        finally
        {
            db.Products.Remove(product);
            db.Subscribers.RemoveRange(before.Subscriber!, raised.Subscriber!);
            await db.SaveChangesAsync();
        }
    }

    private sealed class RecordingEmail : IEmailSender
    {
        public List<(string To, string Body)> Sent { get; } = [];

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            Sent.Add((toEmail, htmlBody));
            return Task.CompletedTask;
        }
    }

    private static SubscriberService Subscribers(AppDbContext db) =>
        new(db, new NoEmail(), new ConfigurationBuilder().Build(), NullLogger<SubscriberService>.Instance);

    // Listing and deleting send no email; if they do, the test should catch it.
    private sealed class NoEmail : IEmailSender
    {
        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This test must not send email.");
    }
}
