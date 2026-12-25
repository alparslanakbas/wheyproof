using IndirimTakip.Infrastructure.Scraping;

namespace IndirimTakip.Infrastructure.Deals;

/// <summary>What a list has to know of a size to put the sizes of a product on one card and to order the cards.</summary>
/// <param name="PageId">The product: sizes with the same page are one product (see <see cref="ProductPageRefresher"/>).</param>
/// <param name="Relevance">How the product's name matches the search, best first; 0 without a search.</param>
/// <param name="NameLength">The shorter of two names that match equally well is the more specific; 0 without a search.</param>
/// <param name="Category">Only for the prices per serving and per gram, with the name (see <see cref="ValuePickRanker.IsOtherProduct"/>).</param>
internal sealed record ListedSize(
    int Id,
    int PageId,
    decimal Price,
    decimal ReferencePrice,
    decimal? StoreOldPrice,
    bool? InStock,
    string? Size,
    decimal? ServingSizeGrams,
    int? ServingsPerPackage,
    int Relevance = 0,
    int NameLength = 0,
    string? Category = null,
    string? Name = null);

internal enum ListOrder
{
    RealDiscount,
    StoreDiscount,
    PriceAscending,
    PriceDescending,
    NameAscending,
    NameDescending,
    Newest,
    Oldest,
    PricePerServing,
    PricePerGram,
}

/// <summary>Turns the sizes that match a list into its cards: one per product, showing one of its sizes.</summary>
/// <remarks>
/// <b>WHY (2026-12-25).</b> Every size is a row, because every size has its own price, and the lists showed every row:
/// 5,804 cards for 4,029 products on the US site, 1,984 for 1,151 on the UK one, with up to 99 cards in a row for one
/// product. The product pages were merged the same day (<see cref="ProductPageRefresher"/>).
///
/// <b>The folding comes after the filters</b>, so they still look at sizes: a search for "whey 5 lb" or a price range
/// finds the product by the size that fits, and that size is on the card.
///
/// <b>Which size the card shows:</b> one that can be bought, then the best one by the list's own order (the biggest
/// drop, the lowest price...). When the order has no favourite, it is the size the product page opens with (sizeToShow
/// in the front end). The cheapest was tried and is a poor stand-in: on the UK site it put a single bar at £2.75 where
/// the store sells boxes at £29.99.
///
/// <b>In memory, not in SQL.</b> The rule needs a "first of each group" by a computed key. EF turns that into nested
/// window queries over the list query, the part of this code that has taken the site down before by not translating. A
/// whole catalog of these small rows takes milliseconds, and the answers are cached.
/// </remarks>
internal static class ProductCards
{
    public const string PerServing = "per_serving";

    public static ListOrder Order(string? sortBy, bool storeDiscounts) => sortBy switch
    {
        "name_asc" => ListOrder.NameAscending,
        "name_desc" => ListOrder.NameDescending,
        "price_asc" => ListOrder.PriceAscending,
        "price_desc" => ListOrder.PriceDescending,
        "newest" => ListOrder.Newest,
        "oldest" => ListOrder.Oldest,
        PerServing => ListOrder.PricePerServing,
        "per_gram" => ListOrder.PricePerGram,
        // No choice: the store's declared discount in the store promotions view, our verified one everywhere else.
        _ => storeDiscounts ? ListOrder.StoreDiscount : ListOrder.RealDiscount,
    };

    /// <summary>
    /// The shopper chose no order: only then does a search put the best match first. Behind the relevance, the length of
    /// the name already tells nearly all products apart, and a chosen order ("price: low to high") did nothing in a
    /// search (2026-12-25).
    /// </summary>
    public static bool IsDefault(ListOrder order) => order is ListOrder.RealDiscount or ListOrder.StoreDiscount;

    // Where the order is ours it is a recommendation, and nobody can buy what is sold out: two of the first ten cards on
    // the UK home page. An order the shopper chose is kept as it is.
    private static bool SoldOutLast(ListOrder order) =>
        IsDefault(order) || order is ListOrder.PricePerServing or ListOrder.PricePerGram;

    /// <param name="sizesByName">
    /// In the database's alphabetical order of the product names (then by id): its collation isn't known here, so the
    /// position in this list stands for the name.
    /// </param>
    public static List<ListedSize> Fold(IReadOnlyList<ListedSize> sizesByName, ListOrder order) =>
        sizesByName
            .Select((size, position) => (Size: size, Position: position, Key: Key(size, order)))
            .Where(s => s.Key is not null)
            .GroupBy(s => s.Size.PageId)
            .Select(product => (
                Shown: product
                    .OrderBy(s => s.Size.InStock == false)
                    .ThenBy(s => s.Key)
                    .ThenBy(s => s.Size.Id != product.Key)
                    .ThenBy(s => s.Size.Price)
                    .ThenBy(s => s.Size.Id)
                    .First(),
                Relevance: product.Min(s => s.Size.Relevance),
                NamePosition: product.Min(s => s.Position)))
            .OrderBy(card => card.Relevance)
            .ThenBy(card => SoldOutLast(order) && card.Shown.Size.InStock == false)
            .ThenBy(card => card.Shown.Size.NameLength)
            .ThenBy(card => order switch
            {
                ListOrder.NameAscending => card.NamePosition,
                ListOrder.NameDescending => -card.NamePosition,
                // The page id is the id of the product's first size. Ids only grow, so it says when tracking started,
                // and a new flavor doesn't make an old product new.
                ListOrder.Newest => -card.Shown.Size.PageId,
                ListOrder.Oldest => card.Shown.Size.PageId,
                _ => card.Shown.Key!.Value,
            })
            // No two products share a position, so the order never depends on the database's mood: with ties left open
            // a product can show on two pages, or on none.
            .ThenBy(card => card.NamePosition)
            .Select(card => card.Shown.Size)
            .ToList();

    // What the order looks at, lowest first. Null: the size has no place in this list.
    private static decimal? Key(ListedSize size, ListOrder order) => order switch
    {
        ListOrder.RealDiscount => -Drop(size.ReferencePrice, size.Price),
        ListOrder.StoreDiscount => -Drop(size.StoreOldPrice ?? 0m, size.Price),
        ListOrder.PriceAscending => size.Price,
        ListOrder.PriceDescending => -size.Price,
        // Ranked as a recommendation, so only what the category says it is: with every size in the ranking, the table of
        // protein powders opened with a collagen (2.5 g servings) and two peanut butter powders, and a whey with some
        // creatine in it stood among the creatines as if all of it were creatine.
        ListOrder.PricePerServing or ListOrder.PricePerGram when size.Name is not null && ValuePickRanker.IsOtherProduct(size.Category, size.Name) => null,
        // Less than one serving per package means inconsistent data.
        ListOrder.PricePerServing => Servings(size) is >= 1 and var servings ? size.Price / servings : null,
        ListOrder.PricePerGram => Grams(size) is > 0 and var grams ? size.Price / grams : null,
        _ => 0m,
    };

    // The price before can be 0 (a store listing a product at 0); such a product never counts as discounted.
    private static decimal Drop(decimal before, decimal now) => before == 0m ? 0m : (before - now) / before;

    /// <summary>
    /// Servings per package. Two sources, in order of priority: (1) the count the brand declares DIRECTLY, not derived
    /// and so the most reliable; (2) package weight ÷ serving size. Null with neither: a serving was never assumed in
    /// this project ("30 g = 1 serving"). Counts such as capsules have no weight.
    /// </summary>
    private static decimal? Servings(ListedSize size)
    {
        if (size.ServingsPerPackage is > 0)
            return size.ServingsPerPackage.Value;

        return ProductAttributeParser.ToGrams(size.Size) is > 0 and var grams && size.ServingSizeGrams is > 0 and var serving
            ? grams / serving
            : null;
    }

    // The weight of the package, as the dosage pages of the front end work it out: the size, or else the servings the
    // brand states times its serving size. Nothing for a count of capsules.
    private static decimal? Grams(ListedSize size) =>
        ProductAttributeParser.ToGrams(size.Size) ?? (decimal?)size.ServingsPerPackage * size.ServingSizeGrams;
}
