using System.Globalization;
using System.Text;
using IndirimTakip.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IndirimTakip.Infrastructure.Deals;

/// <summary>One category of a month. The index is chained from the base month; null when the chain is broken.</summary>
public sealed record PriceIndexCategory(
    string Category,
    decimal? Index,
    decimal ChangePercent,
    int ProductCount,
    int BrandCount,
    decimal RisenPercent,
    decimal FallenPercent,
    int ExcludedSizeCount);

/// <summary>One brand of a month. <paramref name="EffectPoints"/>: its part of the change over all categories.</summary>
public sealed record PriceIndexBrand(
    string BrandName, decimal ChangePercent, decimal EffectPoints, int ProductCount, int RisenCount, int FallenCount);

public sealed record PriceIndexPeriod(
    DateOnly Month,
    bool Provisional,
    DateTimeOffset ComputedAt,
    IReadOnlyList<PriceIndexCategory> Categories,
    IReadOnlyList<PriceIndexBrand> Brands);

/// <summary>Months from newest to oldest.</summary>
public sealed record PriceIndex(DateOnly BaseMonth, IReadOnlyList<PriceIndexPeriod> Months);

/// <summary>What the query returns: one category of one brand.</summary>
internal sealed record PriceIndexCell(
    string Category, int BrandId, double SumLog, long Products, long Risen, long Fallen, long ExcludedSizes);

/// <summary>
/// Monthly supplement price index (/price-index): how much the usual price of the same products changed from one month
/// to the next. September 2026 = 100, months are chained.
/// </summary>
/// <remarks>
/// The Turkish site's method (FiyatEndeksiServisi, 2026-10-21), measured again on both of these catalogs on 2026-12-25:
/// - A size's daily price is the lowest one seen that day, its monthly price the median of those days: a one-day deal
///   doesn't set the month, a sale that runs for weeks does.
/// - A size counts when it was seen on at least <see cref="MinDays"/> days of both months, so stores joining or leaving
///   the catalog don't move the number.
/// - <b>One vote per product page, not per size.</b> Here every size is a row; without this a whey in 23 sizes would
///   count 23 times.
/// - A category's change is the geometric mean of its products. The median would stick to zero, because most prices
///   don't change in a month.
/// - <b>A brand never holds more than half of a category.</b> Quest had 65 of the 129 US protein snacks in October;
///   above half, the category's number is that brand's number.
/// - Brand rows say who moved the index. They are NOT a list of brands that raised prices: the end of a sale is a rise
///   here (Nutrex -28% in November, +41% in December, both Black Friday), and the page says so.
/// - Base September: tracking began on 13 (US) and 19 (UK) September 2026.
/// </remarks>
public sealed class PriceIndexService(AppDbContext db, SiteMarket market, ILogger<PriceIndexService> logger)
{
    public static readonly DateOnly BaseMonth = new(2026, 9, 1);
    public const int MinDays = 7;
    public const int MinProducts = 30;
    public const int MinBrands = 5;
    public const int MinBrandProducts = 5;
    public const int BrandsShown = 10;
    public const double LowestRatio = 1.0 / 3;
    public const double HighestRatio = 3;

    // Smaller than this in the log is rounding, not a price change.
    private const double Unchanged = 0.001;

    // Column aliases match the record's property names; SqlQueryRaw binds by name.
    private const string Query = """
        WITH daily AS (
            SELECT ph."ProductId", (ph."ScrapedAt" AT TIME ZONE @timeZone)::date AS day, MIN(ph."Price") AS price
            FROM "PriceHistories" ph
            WHERE ph."ScrapedAt" >= @from AND ph."ScrapedAt" < @to AND ph."Price" > 0
            GROUP BY 1, 2
        ),
        monthly AS (
            SELECT "ProductId", date_trunc('month', day)::date AS month, COUNT(*) AS days,
                   percentile_cont(0.5) WITHIN GROUP (ORDER BY price) AS price
            FROM daily
            GROUP BY 1, 2
        ),
        sizes AS (
            SELECT COALESCE(p."PageProductId", p."Id") AS page, p."BrandId" AS brand, p."Category" AS category,
                   b.price / a.price AS ratio
            FROM monthly a
            JOIN monthly b ON b."ProductId" = a."ProductId"
            JOIN "Products" p ON p."Id" = a."ProductId"
            WHERE a.month = @previousMonth AND b.month = @month AND a.days >= @minDays AND b.days >= @minDays
              AND p."IsActive" AND p."Category" IS NOT NULL
        ),
        products AS (
            SELECT page, brand, mode() WITHIN GROUP (ORDER BY category) AS category,
                   AVG(LN(ratio)) FILTER (WHERE ratio BETWEEN @lowest AND @highest) AS log_ratio,
                   COUNT(*) FILTER (WHERE ratio NOT BETWEEN @lowest AND @highest) AS excluded
            FROM sizes
            GROUP BY page, brand
        )
        SELECT category AS "Category", brand AS "BrandId",
               COALESCE(SUM(log_ratio), 0) AS "SumLog",
               COUNT(log_ratio) AS "Products",
               COUNT(*) FILTER (WHERE log_ratio > @unchanged) AS "Risen",
               COUNT(*) FILTER (WHERE log_ratio < -@unchanged) AS "Fallen",
               SUM(excluded)::bigint AS "ExcludedSizes"
        FROM products
        GROUP BY category, brand
        """;

    /// <summary>Computes and stores the months that aren't final: a finished month once, the current one every time.</summary>
    public async Task<int> RefreshAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var currentMonth = MonthOf(now, market);
        var final = await db.PriceIndexMonths.Where(p => !p.IsProvisional)
            .Select(p => p.Month).Distinct().ToListAsync(cancellationToken);
        var written = 0;

        for (var month = BaseMonth.AddMonths(1); month <= currentMonth; month = month.AddMonths(1))
        {
            if (final.Contains(month))
                continue;

            var rows = Rows(month, month == currentMonth, now.ToUniversalTime(), await CellsAsync(month, cancellationToken));
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.PriceIndexMonths.Where(p => p.Month == month).ExecuteDeleteAsync(cancellationToken);
            db.PriceIndexMonths.AddRange(rows);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            written += rows.Count;
        }

        logger.LogInformation("Price index refreshed: {Rows} rows.", written);
        return written;
    }

    public async Task<PriceIndex> ReadAsync(CancellationToken cancellationToken = default) =>
        Build(await db.PriceIndexMonths.AsNoTracking().Include(p => p.Brand).ToListAsync(cancellationToken));

    private async Task<List<PriceIndexCell>> CellsAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var previousMonth = month.AddMonths(-1);
        return await db.Database.SqlQueryRaw<PriceIndexCell>(
                Query,
                new NpgsqlParameter("timeZone", market.TimeZoneId),
                new NpgsqlParameter("from", MonthStart(previousMonth, market)),
                new NpgsqlParameter("to", MonthStart(month.AddMonths(1), market)),
                new NpgsqlParameter("previousMonth", previousMonth),
                new NpgsqlParameter("month", month),
                new NpgsqlParameter("minDays", MinDays),
                new NpgsqlParameter("lowest", LowestRatio),
                new NpgsqlParameter("highest", HighestRatio),
                new NpgsqlParameter("unchanged", Unchanged))
            .ToListAsync(cancellationToken);
    }

    internal static List<PriceIndexMonth> Rows(
        DateOnly month, bool provisional, DateTimeOffset computedAt, IReadOnlyCollection<PriceIndexCell> cells)
    {
        PriceIndexMonth Row(string category, int? brandId, IReadOnlyCollection<PriceIndexCell> part) => new()
        {
            Month = month,
            Category = category,
            BrandId = brandId,
            Ratio = (decimal)Math.Exp(MeanLog(part)),
            ProductCount = (int)part.Sum(c => c.Products),
            BrandCount = BrandCount(part),
            RisenCount = (int)part.Sum(c => c.Risen),
            FallenCount = (int)part.Sum(c => c.Fallen),
            ExcludedSizeCount = (int)part.Sum(c => c.ExcludedSizes),
            IsProvisional = provisional,
            ComputedAt = computedAt,
        };

        var categories = cells.GroupBy(c => c.Category)
            .Select(g => (Category: g.Key, Cells: g.ToList()))
            .Append((Category: PriceIndexMonth.AllCategories, Cells: cells.ToList()))
            .Where(g => g.Cells.Sum(c => c.Products) >= MinProducts && BrandCount(g.Cells) >= MinBrands)
            .Select(g => Row(g.Category, null, g.Cells));
        var brands = cells.GroupBy(c => c.BrandId)
            .Where(g => g.Sum(c => c.Products) >= MinBrandProducts)
            .Select(g => Row(PriceIndexMonth.AllCategories, g.Key, g.ToList()));
        return [.. categories, .. brands];
    }

    private static int BrandCount(IEnumerable<PriceIndexCell> part) =>
        part.Where(c => c.Products > 0).Select(c => c.BrandId).Distinct().Count();

    /// <summary>Mean of the products' logs, with a brand above half of them held to half of the weight.</summary>
    private static double MeanLog(IReadOnlyCollection<PriceIndexCell> part)
    {
        var sum = part.Sum(c => c.SumLog);
        var products = part.Sum(c => c.Products);
        var largest = part.GroupBy(c => c.BrandId)
            .Select(g => (Sum: g.Sum(c => c.SumLog), Products: g.Sum(c => c.Products)))
            .MaxBy(b => b.Products);
        var others = products - largest.Products;
        return others == 0 || largest.Products <= others
            ? sum / products
            : (largest.Sum / largest.Products + (sum - largest.Sum) / others) / 2;
    }

    /// <summary>
    /// The rows as the page reads them. A category has an index when every month since the base was computed; with a month
    /// missing the chain is broken and the index is null, not guessed (the monthly change still shows).
    /// </summary>
    internal static PriceIndex Build(IEnumerable<PriceIndexMonth> rows)
    {
        var chain = new Dictionary<string, (DateOnly Month, decimal Index)>();
        var months = new List<PriceIndexPeriod>();

        foreach (var group in rows.GroupBy(r => r.Month).OrderBy(g => g.Key))
        {
            var previousMonth = group.Key.AddMonths(-1);
            var categories = new List<PriceIndexCategory>();
            foreach (var row in group.Where(r => r.BrandId is null)
                         .OrderByDescending(r => r.Category == PriceIndexMonth.AllCategories)
                         .ThenByDescending(r => r.ProductCount))
            {
                decimal? index = previousMonth == BaseMonth
                    ? 100m * row.Ratio
                    : chain.TryGetValue(row.Category, out var last) && last.Month == previousMonth
                        ? last.Index * row.Ratio
                        : null;
                if (index is { } value)
                    chain[row.Category] = (group.Key, value);

                categories.Add(new PriceIndexCategory(
                    row.Category,
                    index is { } i ? Math.Round(i, 1) : null,
                    ChangePercent(row),
                    row.ProductCount,
                    row.BrandCount,
                    Share(row.RisenCount, row.ProductCount),
                    Share(row.FallenCount, row.ProductCount),
                    row.ExcludedSizeCount));
            }

            var all = categories.FirstOrDefault(c => c.Category == PriceIndexMonth.AllCategories);
            var brands = group.Where(r => r is { BrandId: not null, Brand: not null })
                .Select(r => new PriceIndexBrand(
                    r.Brand!.Name,
                    ChangePercent(r),
                    all is null ? 0 : Math.Round((decimal)Math.Log((double)r.Ratio) * 100 * r.ProductCount / all.ProductCount, 2),
                    r.ProductCount,
                    r.RisenCount,
                    r.FallenCount))
                .Where(b => b.EffectPoints != 0)
                .OrderByDescending(b => Math.Abs(b.EffectPoints))
                .ThenBy(b => b.BrandName, StringComparer.Ordinal)
                .Take(BrandsShown)
                .ToList();

            months.Add(new PriceIndexPeriod(
                group.Key, group.Any(r => r.IsProvisional), group.Max(r => r.ComputedAt), categories, brands));
        }

        months.Reverse();
        return new PriceIndex(BaseMonth, months);
    }

    /// <summary>The download (CC BY 4.0): one line per month and category, oldest month first.</summary>
    public static string Csv(PriceIndex index)
    {
        var csv = new StringBuilder(
            "month,category,index_sep_2026_100,monthly_change_percent,products,brands,risen_percent,fallen_percent,excluded_sizes,provisional\n");
        foreach (var month in index.Months.Reverse())
        {
            foreach (var c in month.Categories)
            {
                csv.Append(CultureInfo.InvariantCulture, $"{month.Month:yyyy-MM},{c.Category},{c.Index?.ToString("0.0", CultureInfo.InvariantCulture)},");
                csv.Append(CultureInfo.InvariantCulture, $"{c.ChangePercent:0.00},{c.ProductCount},{c.BrandCount},{c.RisenPercent:0.0},{c.FallenPercent:0.0},{c.ExcludedSizeCount},{(month.Provisional ? "yes" : "no")}\n");
            }
        }
        return csv.ToString();
    }

    private static decimal ChangePercent(PriceIndexMonth row) => Math.Round((row.Ratio - 1) * 100, 2);

    private static decimal Share(int count, int total) => total > 0 ? Math.Round(100m * count / total, 1) : 0m;

    /// <summary>The month a moment falls in, by the shoppers' clock: 1 October 03:30 UTC is still September in New York.</summary>
    internal static DateOnly MonthOf(DateTimeOffset moment, SiteMarket market)
    {
        var local = TimeZoneInfo.ConvertTime(moment, TimeZoneInfo.FindSystemTimeZoneById(market.TimeZoneId));
        return new DateOnly(local.Year, local.Month, 1);
    }

    private static DateTimeOffset MonthStart(DateOnly month, SiteMarket market) =>
        new(TimeZoneInfo.ConvertTimeToUtc(month.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById(market.TimeZoneId)));
}
