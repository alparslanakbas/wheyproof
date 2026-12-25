using IndirimTakip.Core.Entities;
using IndirimTakip.Infrastructure.Deals;
using IndirimTakip.Infrastructure.Images;
using IndirimTakip.Infrastructure.Scraping;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IndirimTakip.Infrastructure.Tests;

// One product, one page (2026-12-25): which rows share a page, what the page is called and where it lives.
public class ProductPageGroupingTests
{
    private static readonly DateTimeOffset StaleSince = DateTimeOffset.UtcNow.AddHours(-48);
    private const string Whey = "https://store.example/products/whey?variant=";

    private static ProductPageRow Row(
        int id, string name, string url, bool fresh = true, bool active = true,
        int? pageId = null, string? pageName = null, int brandId = 1) =>
        new(id, brandId, name, url, active, StaleSince.AddHours(fresh ? 40 : -40), pageId, pageName);

    [Theory]
    [InlineData("https://s.example/products/whey?variant=42", "https://s.example/products/whey")]
    [InlineData("https://s.example/whey/123.html?variation=9&x=1", "https://s.example/whey/123.html")]
    [InlineData("https://s.example/whey#/7-dose", "https://s.example/whey")]
    [InlineData("https://s.example/whey", "https://s.example/whey")]
    public void The_store_page_is_the_address_without_its_query(string url, string expected) =>
        Assert.Equal(expected, ProductPageRefresher.StorePageAddress(url));

    [Theory]
    [InlineData("Gold Whey", "Gold Whey - 2 lb", "Gold Whey - 5 lb")]
    // The title has a dash of its own.
    [InlineData("Creatine Capsules | Naked Creatine - 75 Servings", "Creatine Capsules | Naked Creatine - 75 Servings - 1 Bag",
        "Creatine Capsules | Naked Creatine - 75 Servings - 3 Bags")]
    // No word is cut: "Mass Gainer 1" and "Mass Gainer 12" share letters, not parts.
    [InlineData("Mass", "Mass - Gainer 1", "Mass - Gainer 12")]
    [InlineData("Whey", "Whey", "Whey - 5 lb")]
    [InlineData(null, "Whey 2 lb", "Whey 5 lb")]
    public void The_page_name_is_what_the_size_names_share(string? expected, params string[] names) =>
        Assert.Equal(expected, ProductPageRefresher.CommonName(names));

    [Fact]
    public void Sizes_on_one_store_page_share_the_lowest_id()
    {
        var changes = ProductPageRefresher.Changes(
            [Row(7, "Whey - 5 lb", Whey + "2"), Row(3, "Whey - 2 lb", Whey + "1"),
             Row(9, "Creatine", "https://store.example/products/creatine"),
             // Another brand on the same address stays apart.
             Row(11, "Whey - 2 lb", Whey + "1", brandId: 2)],
            StaleSince);

        Assert.Equal(
            [new ProductPageChange(3, 3, "Whey"), new ProductPageChange(7, 3, "Whey")],
            changes.OrderBy(c => c.Id));
    }

    [Fact]
    public void Nothing_changes_when_the_pages_are_already_right() =>
        Assert.Empty(ProductPageRefresher.Changes(
            [Row(3, "Whey - 2 lb", Whey + "1", pageId: 3, pageName: "Whey"),
             Row(7, "Whey - 5 lb", Whey + "2", pageId: 3, pageName: "Whey"),
             Row(9, "Creatine", "https://store.example/products/creatine")],
            StaleSince));

    // The address must survive its own size: a hidden or discontinued first size still owns the page.
    [Fact]
    public void A_hidden_first_size_keeps_the_page_address_but_not_its_name()
    {
        var changes = ProductPageRefresher.Changes(
            [Row(3, "Old Title - 2 lb", Whey + "1", active: false), Row(7, "Whey - 5 lb", Whey + "2"), Row(8, "Whey - 10 lb", Whey + "3")],
            StaleSince);

        Assert.All(changes, c => Assert.Equal((3, "Whey"), (c.PageProductId, c.PageName)));
        Assert.Equal(3, changes.Count);
    }

    // The name is part of the address: a size selling out must not move the page.
    [Fact]
    public void The_page_keeps_its_name_when_one_size_is_left()
    {
        Assert.Empty(ProductPageRefresher.Changes(
            [Row(3, "Whey - 2 lb", Whey + "1", fresh: false, pageId: 3, pageName: "Whey"),
             Row(7, "Whey - 5 lb", Whey + "2", pageId: 3, pageName: "Whey")],
            StaleSince));
        Assert.Empty(ProductPageRefresher.Changes(
            [Row(3, "Whey - 2 lb", Whey + "1", fresh: false, pageId: 3, pageName: "Whey"),
             Row(7, "Whey - 5 lb", Whey + "2", fresh: false, pageId: 3, pageName: "Whey")],
            StaleSince));
    }

    [Fact]
    public void A_renamed_product_renames_its_page()
    {
        var changes = ProductPageRefresher.Changes(
            [Row(3, "Whey - 2 lb", Whey + "1", fresh: false, pageId: 3, pageName: "Whey"),
             Row(7, "Platinum Whey - 5 lb", Whey + "2", pageId: 3, pageName: "Whey")],
            StaleSince);

        Assert.All(changes, c => Assert.Equal("Platinum Whey - 5 lb", c.PageName));
        Assert.Equal(2, changes.Count);
    }
}

/// <summary>Its own database (TEST_DB's name + "_pages"), for the reason given at <see cref="CampaignDatabase"/>.</summary>
public sealed class ProductPageDatabase : IAsyncLifetime
{
    public string? ConnectionString { get; } = Derive(Environment.GetEnvironmentVariable("TEST_DB"));

    private static string? Derive(string? testDb)
    {
        if (string.IsNullOrEmpty(testDb))
            return null;
        var builder = new NpgsqlConnectionStringBuilder(testDb);
        builder.Database += "_pages";
        return builder.ConnectionString;
    }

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
        await new ProductPageRefresher(db, NullLogger<ProductPageRefresher>.Instance).RefreshAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task SeedAsync(AppDbContext db)
    {
        var now = DateTimeOffset.UtcNow;
        var brand = new Brand { Name = "Page Brand", BaseUrl = "https://pages.example" };
        // A comparison needs a second brand; this one has nothing to sell.
        db.Brands.AddRange(brand, new Brand { Name = "Empty Brand", BaseUrl = "https://empty.example" });
        await db.SaveChangesAsync();

        // Saved one by one, so ids follow the order here.
        async Task Add(string name, string path, int daysAgo, bool active, params decimal[] prices)
        {
            var product = new Product
            {
                BrandId = brand.Id, Name = name, Url = $"https://pages.example/products/{path}", Category = "protein-powder",
                IsActive = active, InStock = true, Description = "Text", NutritionJson = "{}",
                // "Whey - 5 lb": what the store calls the size. Only these products have a price per serving.
                Size = name.EndsWith(" lb") ? name[(name.IndexOf(" - ") + 3)..] : null, ServingSizeGrams = 30,
            };
            for (var i = 0; i < prices.Length; i++)
            {
                product.PriceHistories.Add(new PriceHistory
                {
                    Price = prices[i],
                    ScrapedAt = now.AddDays(-daysAgo - (prices.Length - 1 - i)).AddMinutes(-1),
                });
            }
            db.Products.Add(product);
            await db.SaveChangesAsync();
        }

        // Three sizes, only the 5 lb's price moved; the 1 lb is gone from the store, the 3 lb is hidden.
        await Add("Whey - 5 lb", "whey?variant=1", 0, true, 60m, 55m);
        await Add("Whey - 2 lb", "whey?variant=2", 0, true, 30m, 30m);
        await Add("Whey - 10 lb", "whey?variant=3", 0, true, 100m, 100m);
        await Add("Whey - 1 lb", "whey?variant=4", 10, true, 20m, 20m);
        await Add("Whey - 3 lb", "whey?variant=5", 0, false, 40m, 40m);

        await Add("Creatine", "creatine", 0, true, 25m, 25m);

        // The first size was hidden by hand; its address still is the page's.
        await Add("Gainer - 6 lb", "gainer?variant=1", 0, false, 50m, 50m);
        await Add("Gainer - 12 lb", "gainer?variant=2", 0, true, 90m, 80m);

        // The store moved the product to a new address. The old record has more history, and it must not be the main page.
        await Add("Casein - 2 lb", "casein-old?variant=1", 20, true, 45m, 45m, 45m, 45m, 45m, 45m);
        await Add("Casein - 4 lb", "casein-old?variant=2", 20, true, 80m, 80m, 80m, 80m, 80m, 80m);
        await Add("Casein - 2 lb", "casein?variant=1", 0, true, 45m, 44m);
        await Add("Casein - 4 lb", "casein?variant=2", 0, true, 80m, 79m);

        // Two current pages with one name: the one with more history is the main page.
        await Add("Vitamin C", "vitamin-c-copy", 0, true, 10m, 9m);
        await Add("Vitamin C", "vitamin-c", 0, true, 10m, 10m, 9m);

        // Hidden altogether.
        await Add("Package Guarantee - $1", "guarantee?variant=1", 0, false, 1m);
        await Add("Package Guarantee - $2", "guarantee?variant=2", 0, false, 2m);
    }
}

public class ProductPageDatabaseTests(ProductPageDatabase database) : IClassFixture<ProductPageDatabase>
{
    private static DealsQueryService Service(AppDbContext db) =>
        new(db, Options.Create(new AffiliateOptions()), new ProductImageOptions());

    // By the store address, because two rows can share a name.
    private static async Task<int> Id(AppDbContext db, string path) =>
        await db.Products.IgnoreQueryFilters().Where(p => p.Url.EndsWith("/products/" + path)).Select(p => p.Id).SingleAsync();

    [DatabaseFact]
    public async Task A_size_answers_with_its_page_and_the_sizes_on_sale()
    {
        await using var db = database.Context();
        var page = await Id(db, "whey?variant=1");
        var twoPound = await Id(db, "whey?variant=2");

        var deal = (await Service(db).GetProductByIdAsync(twoPound))!;

        Assert.Equal((twoPound, page, "Whey"), (deal.ProductId, deal.PageProductId, deal.PageName));
        // Cheapest first; the stale and the hidden size are not on sale.
        Assert.Equal(["Whey - 2 lb", "Whey - 5 lb", "Whey - 10 lb"], deal.Sizes!.Select(s => s.ProductName));
        Assert.All(deal.Sizes!, s => Assert.Equal((null, "{}"), (s.Description, s.NutritionJson)));
        Assert.Equal("Text", deal.Description);
        // This size never moved, another size of the page did.
        Assert.True(deal.PriceMoved);
        Assert.False(deal.IsStale);
        Assert.Null(deal.CanonicalProductId);
    }

    [DatabaseFact]
    public async Task A_product_sold_in_one_size_has_no_size_list()
    {
        await using var db = database.Context();
        var id = await Id(db, "creatine");

        var deal = (await Service(db).GetProductByIdAsync(id))!;

        Assert.Equal((id, null, null, false), (deal.PageProductId, deal.PageName, deal.Sizes, deal.PriceMoved));
    }

    [DatabaseFact]
    public async Task A_size_that_is_gone_or_hidden_still_leads_to_its_page()
    {
        await using var db = database.Context();
        var service = Service(db);

        // Gone from the store: its own record, marked stale, with the sizes that are left.
        var gone = (await service.GetProductByIdAsync(await Id(db, "whey?variant=4")))!;
        Assert.True(gone.IsStale);
        Assert.Equal((3, null), (gone.Sizes!.Count, gone.ReplacementProductId));

        // Hidden: a size that is left answers for it. The page keeps the hidden first size's id.
        var firstGainer = await Id(db, "gainer?variant=1");
        var gainer = (await service.GetProductByIdAsync(firstGainer))!;
        Assert.Equal(("Gainer - 12 lb", firstGainer), (gainer.ProductName, gainer.PageProductId));

        Assert.Null(await service.GetProductByIdAsync(await Id(db, "guarantee?variant=1")));
        Assert.Null(await service.GetProductByIdAsync(999_999));
    }

    // The old rule made the record with more history the main page even when the store had left it: the new page
    // pointed to the old one, the old one redirected to the new, and neither was in the sitemap.
    [DatabaseFact]
    public async Task A_page_the_store_left_is_replaced_by_its_new_address()
    {
        await using var db = database.Context();
        var service = Service(db);
        var newPage = await Id(db, "casein?variant=1");

        var old = (await service.GetProductByIdAsync(await Id(db, "casein-old?variant=2")))!;
        Assert.Equal((true, 0, newPage), (old.IsStale, old.Sizes!.Count, old.ReplacementProductId));

        Assert.Null((await service.GetProductByIdAsync(newPage))!.CanonicalProductId);
        Assert.Contains(await new CatalogStatsQueryService(db).GetSitemapEntriesAsync(), e => e.Id == newPage);
    }

    [DatabaseFact]
    public async Task The_sitemap_lists_each_page_once_and_agrees_with_the_product_page()
    {
        await using var db = database.Context();
        var entries = await new CatalogStatsQueryService(db).GetSitemapEntriesAsync();

        Assert.Equal(["Casein", "Creatine", "Gainer - 12 lb", "Vitamin C", "Whey"], entries.Select(e => e.Name).Order());
        Assert.Equal(await Id(db, "vitamin-c"), entries.Single(e => e.Name == "Vitamin C").Id);

        var service = Service(db);
        foreach (var entry in entries)
        {
            var deal = (await service.GetProductByIdAsync(entry.Id))!;
            Assert.Equal((entry.Id, entry.Name), (deal.PageProductId!.Value, deal.PageName ?? deal.ProductName));
            Assert.Equal(entry.PriceMoved, deal.PriceMoved);
            Assert.Null(deal.CanonicalProductId);
        }
        Assert.Equal(await Id(db, "vitamin-c"), (await service.GetProductByIdAsync(await Id(db, "vitamin-c-copy")))!.CanonicalProductId);
    }

    [DatabaseFact]
    public async Task One_page_gets_the_answer_of_the_whole_duplicate_map()
    {
        await using var db = database.Context();
        var map = await DuplicateProductMap.BuildAsync(db, default);
        var pages = await db.Products
            .Select(p => new { Id = p.PageProductId ?? p.Id, p.BrandId, Name = p.PageName ?? p.Name })
            .Distinct().ToListAsync();

        Assert.NotEmpty(map);
        foreach (var page in pages)
        {
            Assert.Equal(
                map.TryGetValue(page.Id, out var main) ? main : null,
                await DuplicateProductMap.MainIdAsync(db, page.Id, page.BrandId, page.Name, default));
        }
    }

    [DatabaseFact]
    public async Task A_second_run_changes_nothing()
    {
        await using var db = database.Context();
        Assert.Equal(0, await new ProductPageRefresher(db, NullLogger<ProductPageRefresher>.Instance).RefreshAsync());
    }

    // The lists had a card per size until 2026-12-25. The filters still look at sizes, and the card shows one that fits.
    [DatabaseFact]
    public async Task A_list_shows_a_product_once_with_the_size_that_fits()
    {
        await using var db = database.Context();
        var service = Service(db);
        var page = await Id(db, "whey?variant=1");

        async Task<DealDto> Card(string search, string? sort = null, decimal? min = null, decimal? max = null)
        {
            var list = await service.GetDealsAsync(30, null, null, null, search, min, max, false, false, sort, 1, 50);
            Assert.Equal(1, list.TotalCount);
            return Assert.Single(list.Items);
        }

        foreach (var (card, size) in new[]
        {
            (await Card("whey"), "Whey - 5 lb"), // the page's own size: no drop to rank by
            (await Card("whey", "price_asc"), "Whey - 2 lb"),
            (await Card("whey", "price_desc"), "Whey - 10 lb"),
            (await Card("whey", "price_desc", min: 40m, max: 60m), "Whey - 5 lb"),
            (await Card("10 lb"), "Whey - 10 lb"),
        })
        {
            Assert.Equal((size, page, "Whey"), (card.ProductName, card.PageProductId!.Value, card.PageName));
            // The product's sizes on sale, also the ones the filter left out; not the stale or the hidden one.
            Assert.Equal((3, 30m, 100m), (card.SizeCount, card.LowestSizePrice, card.HighestSizePrice));
        }

        Assert.Null((await Card("creatine")).SizeCount);
        // Its other size is hidden: one left on sale, on the hidden size's page.
        var gainer = await Card("gainer");
        Assert.Equal(("Gainer - 12 lb", await Id(db, "gainer?variant=1"), null),
            (gainer.ProductName, gainer.PageProductId!.Value, gainer.SizeCount));
    }

    // Whey, Creatine, Gainer, Casein and the two Vitamin C pages: 6 products in 9 sizes. A count that disagrees with
    // the list under it is what a visitor notices first.
    [DatabaseFact]
    public async Task Every_count_agrees_with_the_list()
    {
        await using var db = database.Context();
        var service = Service(db);
        var catalog = new CatalogStatsQueryService(db);

        foreach (var sort in new[] { null, "name_asc", "name_desc", "price_asc", "price_desc", "newest", "oldest" })
        {
            var products = new List<int>();
            for (var page = 1; page <= 3; page++)
            {
                var list = await service.GetDealsAsync(30, null, null, null, null, null, null, false, false, sort, page, 2);
                Assert.Equal((6, 2), (list.TotalCount, list.Items.Count));
                products.AddRange(list.Items.Select(d => d.PageProductId!.Value));
            }
            Assert.Equal(6, products.Distinct().Count());
        }

        Assert.Equal(6, (await catalog.GetHomepageStatsAsync()).TotalProducts);
        Assert.Equal(6, (await catalog.GetBrandStatsAsync("Page Brand")).TotalProducts);
        Assert.Equal(6, (await catalog.GetCategoryPriceStatsAsync("protein-powder"))!.ProductCount);
        Assert.Equal(6, Assert.Single(await service.GetBrandProductCountsAsync()).ProductCount);
        var pair = Assert.Single(await service.GetBrandCategoryPairsAsync());
        Assert.Equal((6, 9), (pair.ProductCount, pair.SizeCount));

        // Stale sizes counted here before: the store left the old casein page and the 1 lb whey.
        var comparison = (await service.GetBrandComparisonAsync("Page Brand", "Empty Brand"))!;
        Assert.Equal((6, 6, 0), (comparison.Brand1TotalProducts, Assert.Single(comparison.Categories).Brand1Count, comparison.Brand2TotalProducts));
    }

    [DatabaseFact]
    public async Task The_value_table_ranks_each_product_by_its_best_size()
    {
        await using var db = database.Context();
        var service = Service(db);

        var table = await service.GetBestValuePerServingAsync("protein-powder", null, null, 1, 10);

        // No creatine or vitamin C: the size isn't known, so neither is the number of servings. The gainer has the lowest
        // price per serving, but it isn't a protein powder.
        Assert.Equal(["Whey - 10 lb", "Casein - 4 lb"], table.Items.Select(d => d.ProductName));
        Assert.Equal(2, table.TotalCount);
        Assert.Equal(["Page Brand"], await service.GetBestValueBrandsAsync("protein-powder"));
    }

    // IndexNow: a page opens to search engines when a price of the product first moves, so that is the moment to
    // report it. The point of the running scrape itself must not count as an earlier move.
    [DatabaseFact]
    public async Task Only_a_first_price_move_is_reported_with_the_address_of_the_page()
    {
        await using var db = database.Context();
        var fiveLb = await Id(db, "whey?variant=1");   // 60, then 55 in the last scrape
        var vitamin = await Id(db, "vitamin-c");       // 10, 10, then 9 in the last scrape
        var lastScrape = await db.PriceHistories.Where(ph => ph.ProductId == vitamin).MaxAsync(ph => ph.ScrapedAt);

        var pages = await ScrapeIngestionService.PagesOfFirstMovesAsync(db, [fiveLb, vitamin], lastScrape, default);
        Assert.Equal([(fiveLb, "Whey"), (vitamin, "Vitamin C")], pages.Order());

        // A scrape later the same products have already moved.
        Assert.Empty(await ScrapeIngestionService.PagesOfFirstMovesAsync(db, [fiveLb, vitamin], lastScrape.AddHours(6), default));
    }
}
