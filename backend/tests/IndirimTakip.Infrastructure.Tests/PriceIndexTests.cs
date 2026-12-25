using System.Globalization;
using IndirimTakip.Core.Entities;
using IndirimTakip.Infrastructure.Deals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace IndirimTakip.Infrastructure.Tests;

// The parts of the monthly price index that need no database: chaining, the half cap, the order of the brands, the
// month boundary and the CSV. The query itself is in the database test below.
public class PriceIndexTests
{
    private static PriceIndexMonth Row(
        int month, string category, decimal ratio, bool provisional = false, string? brand = null, int products = 100) => new()
    {
        Month = new DateOnly(2026, month, 1),
        Category = category,
        BrandId = brand is null ? null : 1,
        Brand = brand is null ? null : new Brand { Name = brand, BaseUrl = "https://index.example" },
        Ratio = ratio,
        ProductCount = products,
        BrandCount = 10,
        RisenCount = 25,
        FallenCount = 5,
        IsProvisional = provisional,
        ComputedAt = new DateTimeOffset(2026, month, 15, 0, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void Index_is_chained_from_the_base_month_newest_month_first()
    {
        var index = PriceIndexService.Build([
            Row(10, "protein-powder", 1.05m),
            Row(11, "protein-powder", 0.98m, provisional: true),
        ]);

        Assert.Equal([new DateOnly(2026, 11, 1), new DateOnly(2026, 10, 1)], index.Months.Select(m => m.Month));
        Assert.Equal(105.0m, index.Months[1].Categories[0].Index);
        // 100 × 1.05 × 0.98 = 102.9
        Assert.Equal(102.9m, index.Months[0].Categories[0].Index);
        Assert.Equal(-2.00m, index.Months[0].Categories[0].ChangePercent);
        Assert.True(index.Months[0].Provisional);
        Assert.False(index.Months[1].Provisional);
    }

    // A category that missed a month has nothing to chain to: no made-up index, only the monthly change.
    [Fact]
    public void A_category_with_a_month_missing_has_a_change_but_no_index()
    {
        var index = PriceIndexService.Build([
            Row(10, PriceIndexMonth.AllCategories, 1.01m),
            Row(11, PriceIndexMonth.AllCategories, 1.02m),
            Row(11, "creatine", 1.03m),
        ]);

        var november = index.Months[0].Categories;
        Assert.Equal(PriceIndexMonth.AllCategories, november[0].Category);
        Assert.Equal(103.0m, november[0].Index); // 100 × 1.01 × 1.02 = 103.02
        var creatine = Assert.Single(november, c => c.Category == "creatine");
        Assert.Null(creatine.Index);
        Assert.Equal(3.00m, creatine.ChangePercent);
    }

    // Quest had 65 of the 129 US protein snacks in October 2026 and nobody else moved: uncapped, the category's number
    // is that one brand's number.
    [Fact]
    public void A_brand_above_half_of_a_category_counts_for_half_of_it()
    {
        static PriceIndexCell Cell(int brand, long products, double ratio) =>
            new("protein-snacks", brand, products * Math.Log(ratio), products, ratio > 1 ? products : 0, 0, 0);

        static decimal Change(long largest)
        {
            var rows = PriceIndexService.Rows(new DateOnly(2026, 10, 1), true, DateTimeOffset.UnixEpoch,
                [Cell(1, largest, 1.21), Cell(2, 10, 1), Cell(3, 10, 1), Cell(4, 10, 1), Cell(5, 10, 1)]);
            return rows.Single(r => r is { Category: "protein-snacks", BrandId: null }).Ratio;
        }

        // 90 products against 40: half of the weight, √1.21 = 1.1. At 30 of 70 nothing is capped.
        Assert.Equal(1.1, (double)Change(90), 6);
        Assert.Equal(Math.Pow(1.21, 30.0 / 70), (double)Change(30), 6);
    }

    // The brand list answers "who moved the number", so a small brand with a big sale doesn't lead it.
    [Fact]
    public void Brands_come_in_the_order_of_their_effect_and_unmoved_ones_are_left_out()
    {
        var index = PriceIndexService.Build([
            Row(10, PriceIndexMonth.AllCategories, 1.01m, products: 1000),
            Row(10, PriceIndexMonth.AllCategories, 0.80m, brand: "Small", products: 5),
            Row(10, PriceIndexMonth.AllCategories, 1.08m, brand: "Largest", products: 80),
            Row(10, PriceIndexMonth.AllCategories, 1.00m, brand: "Unmoved", products: 200),
        ]);

        var month = Assert.Single(index.Months);
        Assert.Single(month.Categories);
        Assert.Equal(["Largest", "Small"], month.Brands.Select(b => b.BrandName));
        // ln(1.08) × 80 / 1000 = 0.62 points of the change over all categories; ln(0.80) × 5 / 1000 = -0.11.
        Assert.Equal([0.62m, -0.11m], month.Brands.Select(b => b.EffectPoints));
        Assert.Equal(8.00m, month.Brands[0].ChangePercent);
    }

    [Theory]
    [InlineData("US", "2026-10-01T03:30:00Z", 9)] // 23:30 on 30 September in New York
    [InlineData("US", "2026-10-01T04:30:00Z", 10)]
    [InlineData("UK", "2026-09-30T23:30:00Z", 10)] // 00:30 on 1 October in London, summer time
    [InlineData("UK", "2026-11-30T23:30:00Z", 11)] // winter time: still 30 November
    public void A_month_starts_by_the_shoppers_clock(string market, string moment, int month)
    {
        var site = market == "UK" ? SiteMarket.Uk : SiteMarket.Us;
        Assert.Equal(new DateOnly(2026, month, 1), PriceIndexService.MonthOf(DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture), site));
    }

    [Fact]
    public void Csv_runs_from_the_oldest_month_with_invariant_numbers()
    {
        var csv = PriceIndexService.Csv(PriceIndexService.Build([
            Row(10, "protein-powder", 1.0141m),
            Row(11, "protein-powder", 1.02m, provisional: true),
        ])).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("month,category,index_sep_2026_100,monthly_change_percent", csv[0]);
        Assert.Equal("2026-10,protein-powder,101.4,1.41,100,10,25.0,5.0,0,no", csv[1]);
        // 100 × 1.0141 × 1.02 = 103.44
        Assert.Equal("2026-11,protein-powder,103.4,2.00,100,10,25.0,5.0,0,yes", csv[2]);
    }
}

/// <summary>
/// Its own database (TEST_DB's name + "_index"), for the reason given at <see cref="CampaignDatabase"/>. The dates are
/// fixed (September and October 2026), nothing depends on today.
/// </summary>
public sealed class PriceIndexDatabase : IAsyncLifetime
{
    public string? ConnectionString { get; } = Derive(Environment.GetEnvironmentVariable("TEST_DB"));

    private static string? Derive(string? testDb)
    {
        if (string.IsNullOrEmpty(testDb))
            return null;
        var builder = new NpgsqlConnectionStringBuilder(testDb);
        builder.Database += "_index";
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

        var brands = Enumerable.Range(1, 5).Select(i => new Brand { Name = $"Index Brand {i}", BaseUrl = $"https://i{i}.example" }).ToList();
        db.Brands.AddRange(brands);
        var n = 0;

        // One price a day from the 5th of each month, at 12:00 UTC: far from the month boundary in both markets.
        void Add(Brand brand, string? category, decimal[] september, decimal[] october, string? url = null, bool active = true)
        {
            n++;
            var product = new Product
            {
                Brand = brand,
                Name = $"Index Product {n}",
                Url = url ?? $"https://index.example/{n}",
                Category = category,
                IsActive = active,
            };
            for (var i = 0; i < september.Length; i++)
                product.PriceHistories.Add(new PriceHistory { Price = september[i], ScrapedAt = new DateTimeOffset(2026, 9, 5 + i, 12, 0, 0, TimeSpan.Zero) });
            for (var i = 0; i < october.Length; i++)
                product.PriceHistories.Add(new PriceHistory { Price = october[i], ScrapedAt = new DateTimeOffset(2026, 10, 5 + i, 12, 0, 0, TimeSpan.Zero) });
            db.Products.Add(product);
        }

        static decimal[] Ten(decimal price) => [.. Enumerable.Repeat(price, 10)];

        // Protein powder: 30 products of five brands, 15 of them 10% dearer.
        for (var i = 0; i < 30; i++)
            Add(brands[i % 5], "protein-powder", Ten(100m), Ten(i < 15 ? 110m : 100m));
        // A one-day price (50) doesn't set the month: the median of the days is 100, so this one is unchanged.
        Add(brands[0], "protein-powder", [.. Ten(100m), 50m], Ten(100m));
        // Three sizes on one page, all 10% dearer: one product, one vote.
        for (var size = 1; size <= 3; size++)
            Add(brands[1], "protein-powder", Ten(100m), Ten(110m), $"https://index.example/whey?variant={size}");
        // Four times the price: left out and counted.
        Add(brands[1], "protein-powder", Ten(100m), Ten(400m));
        // Seen on only five days of October: no pair.
        Add(brands[2], "protein-powder", Ten(100m), [100m, 100m, 100m, 100m, 100m]);
        // No category, or hidden: in no row.
        Add(brands[3], null, Ten(100m), Ten(200m));
        Add(brands[3], "protein-powder", Ten(100m), Ten(200m), active: false);
        // Creatine: 10 products of two brands, below the threshold: no row of its own, but part of "all".
        for (var i = 0; i < 10; i++)
            Add(brands[i % 2], "creatine", Ten(50m), Ten(50m));

        await db.SaveChangesAsync();
        await new ProductPageRefresher(db, NullLogger<ProductPageRefresher>.Instance).RefreshAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

public class PriceIndexDatabaseTests(PriceIndexDatabase data) : IClassFixture<PriceIndexDatabase>
{
    [DatabaseFact]
    public async Task Provisional_during_the_month_final_after_it_and_never_written_again()
    {
        await using var db = data.Context();
        var service = new PriceIndexService(db, SiteMarket.Us, NullLogger<PriceIndexService>.Instance);

        await service.RefreshAsync(new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero));
        var during = await db.PriceIndexMonths.AsNoTracking().Where(p => p.BrandId == null).ToListAsync();
        Assert.All(during, r => Assert.True(r.IsProvisional));
        Assert.Equal([PriceIndexMonth.AllCategories, "protein-powder"], during.Select(r => r.Category).Order());

        // 2 November: October is final, November has no prices yet.
        await service.RefreshAsync(new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero));
        var final = await db.PriceIndexMonths.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        Assert.All(final, r => Assert.False(r.IsProvisional));
        await service.RefreshAsync(new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal(final.Select(r => r.Id), await db.PriceIndexMonths.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync());

        // 32 products (30, the one with the one-day price, the page with three sizes), 16 of them × 1.1.
        var protein = final.Single(r => r is { Category: "protein-powder", BrandId: null });
        Assert.Equal((32, 5, 16, 0, 1), (protein.ProductCount, protein.BrandCount, protein.RisenCount, protein.FallenCount, protein.ExcludedSizeCount));
        Assert.Equal(Math.Pow(1.1, 16.0 / 32), (double)protein.Ratio, 6);

        // Everything together: + 10 creatines at the same price.
        var all = final.Single(r => r is { Category: PriceIndexMonth.AllCategories, BrandId: null });
        Assert.Equal((42, 5, 16, 1), (all.ProductCount, all.BrandCount, all.RisenCount, all.ExcludedSizeCount));
        Assert.Equal(Math.Pow(1.1, 16.0 / 42), (double)all.Ratio, 6);

        // Five brands with at least five products each; the products of the brand rows add up to the whole.
        var brands = final.Where(r => r.BrandId != null).ToList();
        Assert.Equal(5, brands.Count);
        Assert.Equal(42, brands.Sum(r => r.ProductCount));

        // The second brand moved most: four risen products (three and the page with three sizes), the others three.
        var october = Assert.Single((await service.ReadAsync()).Months);
        Assert.Equal(Math.Round(100m * protein.Ratio, 1), october.Categories.Single(c => c.Category == "protein-powder").Index);
        Assert.Equal("Index Brand 2", october.Brands[0].BrandName);
        Assert.Equal(4, october.Brands[0].RisenCount);
    }
}
