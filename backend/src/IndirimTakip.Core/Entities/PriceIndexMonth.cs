namespace IndirimTakip.Core.Entities;

/// <summary>
/// One row of the monthly price index: how the usual price of the same products compares with the month before, for a
/// category or for one brand.
/// </summary>
/// <remarks>
/// DERIVED from PriceHistories (PriceIndexService). A finished month is written once and never computed again; the
/// current month is provisional and rewritten after every scrape. So each run reads two months of prices, not the whole
/// history, which would get slower every month.
/// </remarks>
public class PriceIndexMonth
{
    /// <summary><see cref="Category"/> of the rows that cover every category together.</summary>
    public const string AllCategories = "all";

    public int Id { get; set; }

    /// <summary>First day of the month, in the market's own calendar.</summary>
    public DateOnly Month { get; set; }

    /// <summary>A category slug, or <see cref="AllCategories"/>.</summary>
    public required string Category { get; set; }

    /// <summary>Set on the rows of one brand (always over all categories), null on the category rows.</summary>
    public int? BrandId { get; set; }

    public Brand? Brand { get; set; }

    /// <summary>Geometric mean of the products' (this month / month before) price ratios (Jevons).</summary>
    public decimal Ratio { get; set; }

    public int ProductCount { get; set; }
    public int BrandCount { get; set; }
    public int RisenCount { get; set; }
    public int FallenCount { get; set; }

    /// <summary>Sizes left out because their price changed more than threefold (most likely another pack or a misread).</summary>
    public int ExcludedSizeCount { get; set; }

    /// <summary>Computed before the month ended; written again, for good, once it has.</summary>
    public bool IsProvisional { get; set; }

    public DateTimeOffset ComputedAt { get; set; }
}
