namespace IndirimTakip.Infrastructure.Deals;

public sealed record ValuePickDto(
    int ProductId,
    string ProductName,
    string BrandName,
    string? ImageUrl,
    string? Size,
    // The store selling the product; null means the brand's own store.
    string? Seller,
    decimal CurrentPrice,
    decimal PricePerKg,
    // The usual price (see PriceSummaryRefresher); the discount is measured against it.
    decimal ReferencePrice,
    // Discount from our own price history (same calculation as DealDto); 0 if none.
    decimal DiscountPercent,
    bool IsAtThirtyDayLow,
    // Same as DealDto.LowestSince: the "lowest since …" badge (see TrackedLow).
    DateTimeOffset? LowestSince,
    // Out-of-stock products never make the list; null = the store doesn't report stock.
    bool? InStock,
    // Store URL with the affiliate code applied (see DealDto.StoreUrl).
    string StoreUrl,
    // The page of this size (see DealDto.PageProductId).
    int PageProductId,
    string? PageName);

/// <param name="EligibleCount">Products with a computable price per kg that passed the guards (before one per brand is taken).</param>
public sealed record ValuePicksDto(IReadOnlyList<ValuePickDto> Items, int EligibleCount);
