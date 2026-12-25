using IndirimTakip.Infrastructure.Deals;

namespace IndirimTakip.Infrastructure.Tests;

// One card per product in the lists (2026-12-25): which of its sizes the card shows, and the order of the cards.
public class ProductCardsTests
{
    private static ListedSize Size(
        int id, int page, decimal price, decimal? usual = null, decimal? was = null, bool? inStock = true,
        string? size = null, decimal? servingGrams = null, int? servings = null, int relevance = 0, int nameLength = 0,
        string? category = null, string? name = null) =>
        new(id, page, price, usual ?? price, was, inStock, size, servingGrams, servings, relevance, nameLength, category, name);

    private static int[] Shown(ListOrder order, params ListedSize[] sizesByName) =>
        [.. ProductCards.Fold(sizesByName, order).Select(s => s.Id)];

    [Fact]
    public void A_product_gets_one_card_with_the_size_the_list_ranks_by()
    {
        ListedSize[] sizes =
        [
            Size(1, page: 1, price: 55, usual: 60, was: 110),
            Size(2, page: 1, price: 30, usual: 40, was: 32),
            Size(3, page: 1, price: 100),
            Size(4, page: 4, price: 45, usual: 50),
        ];

        Assert.Equal([2, 4], Shown(ListOrder.RealDiscount, sizes));
        Assert.Equal([1, 4], Shown(ListOrder.StoreDiscount, sizes));
        Assert.Equal([2, 4], Shown(ListOrder.PriceAscending, sizes));
        Assert.Equal([3, 4], Shown(ListOrder.PriceDescending, sizes));
    }

    [Fact]
    public void A_size_that_can_be_bought_is_shown_before_a_better_one_that_cannot()
    {
        var soldOut = Size(1, page: 1, price: 50, usual: 100, inStock: false);
        Assert.Equal([2], Shown(ListOrder.RealDiscount, soldOut, Size(2, page: 1, price: 30)));
        // Not every store tells.
        Assert.Equal([2], Shown(ListOrder.RealDiscount, soldOut, Size(2, page: 1, price: 30, inStock: null)));
        Assert.Equal([1], Shown(ListOrder.RealDiscount, soldOut, Size(2, page: 1, price: 30, inStock: false)));
    }

    // The front end opens a product page on the same size (sizeToShow in product-sizes.ts).
    [Fact]
    public void Without_a_favorite_the_card_shows_the_size_the_page_opens_with()
    {
        ListedSize box = Size(5, page: 5, price: 29.99m), bar = Size(6, page: 5, price: 2.75m), twoBoxes = Size(7, page: 5, price: 55);

        Assert.Equal([5], Shown(ListOrder.NameAscending, box, bar, twoBoxes));
        Assert.Equal([5], Shown(ListOrder.RealDiscount, box, bar, twoBoxes));
        // It is sold out, or a filter left it out: the cheapest.
        Assert.Equal([6], Shown(ListOrder.NameAscending, box with { InStock = false }, bar, twoBoxes));
        Assert.Equal([6], Shown(ListOrder.NameAscending, twoBoxes, bar));
    }

    [Fact]
    public void Cards_follow_the_name_or_the_first_day_of_the_product()
    {
        // In the order of the names. Product 1 got a new flavor later, which doesn't make it new.
        ListedSize[] sizes = [Size(7, page: 7, price: 9), Size(1, page: 1, price: 9), Size(9, page: 1, price: 9), Size(4, page: 4, price: 9)];

        Assert.Equal([7, 1, 4], Shown(ListOrder.NameAscending, sizes));
        Assert.Equal([4, 1, 7], Shown(ListOrder.NameDescending, sizes));
        Assert.Equal([7, 4, 1], Shown(ListOrder.Newest, sizes));
        Assert.Equal([1, 4, 7], Shown(ListOrder.Oldest, sizes));
        // Equal in the list's order: by name, so the pages of a list never overlap.
        Assert.Equal([7, 1, 4], Shown(ListOrder.PriceAscending, sizes));
    }

    [Fact]
    public void The_best_match_of_a_search_comes_first_then_the_shorter_name()
    {
        Assert.Equal([3, 1, 2], Shown(ListOrder.RealDiscount,
            Size(1, page: 1, price: 9, relevance: 1, nameLength: 12),
            Size(2, page: 2, price: 5, usual: 10, relevance: 1, nameLength: 30),
            Size(3, page: 3, price: 9, relevance: 0, nameLength: 9)));
        // One size whose own name matches is enough.
        Assert.Equal([4, 6], Shown(ListOrder.RealDiscount,
            Size(4, page: 4, price: 9, relevance: 3), Size(5, page: 4, price: 10, relevance: 2), Size(6, page: 6, price: 5, relevance: 3)));
    }

    [Fact]
    public void What_is_sold_out_comes_last_unless_the_shopper_chose_the_order()
    {
        ListedSize[] sizes =
        [
            Size(1, page: 1, price: 5, usual: 10, inStock: false, size: "500 g", servings: 20),
            Size(2, page: 2, price: 8, usual: 10, size: "500 g", servings: 20),
            Size(3, page: 3, price: 9, usual: 10, inStock: null, size: "500 g", servings: 20),
        ];

        foreach (var ours in new[] { ListOrder.RealDiscount, ListOrder.PricePerServing, ListOrder.PricePerGram })
            Assert.Equal([2, 3, 1], Shown(ours, sizes));
        foreach (var chosen in new[] { ListOrder.PriceAscending, ListOrder.NameAscending, ListOrder.Oldest })
            Assert.Equal([1, 2, 3], Shown(chosen, sizes));
        // A search still opens with the best match.
        Assert.Equal([1, 2], Shown(ListOrder.RealDiscount, sizes[0], sizes[1] with { Relevance = 1 }));
    }

    [Fact]
    public void A_value_ranking_takes_the_best_size_and_leaves_out_what_it_cannot_measure()
    {
        ListedSize[] sizes =
        [
            // 1 kg in servings of 25 g is 40 servings, but the brand says 30, and the brand knows.
            Size(1, page: 1, price: 30, size: "1 kg", servingGrams: 25, servings: 30),
            Size(2, page: 1, price: 50, size: "2 kg", servingGrams: 25),
            Size(3, page: 3, price: 5, size: "500 g"),
            Size(4, page: 4, price: 5, size: "120 Capsules"),
            // Half a serving in the package: inconsistent data.
            Size(5, page: 5, price: 1, size: "10 g", servingGrams: 20),
            // No weight of its own: 50 servings of 5 g, $0.024 a gram.
            Size(6, page: 6, price: 6, size: "50 servings", servingGrams: 5, servings: 50),
        ];

        Assert.Equal([6, 2], Shown(ListOrder.PricePerServing, sizes));
        Assert.Equal([3, 6, 2, 5], Shown(ListOrder.PricePerGram, sizes));
    }

    // The top of the US table on 2026-12-25, once every size was ranked.
    [Fact]
    public void The_price_per_serving_ranks_only_what_the_category_says_it_is()
    {
        ListedSize[] sizes =
        [
            Size(1, page: 1, price: 163.97m, size: "5 kg", servingGrams: 2.5m,
                category: "protein-powder", name: "Porcine Collagen Powder - 5 Kilograms (11 lbs)"),
            Size(2, page: 2, price: 21.99m, size: "2 lb", servingGrams: 12,
                category: "protein-powder", name: "Powdered Peanut Butter | Naked PB - 2LB"),
            Size(3, page: 3, price: 57.99m, size: "5 lb", servingGrams: 44,
                category: "protein-powder", name: "Chocolate Peanut Butter Pea Protein Powder | Naked Pea - 5LB"),
            Size(4, page: 4, price: 34.99m, servings: 60,
                category: "vitamins", name: "Collagen with Vitamin C - 60 Servings"),
        ];

        Assert.Equal([4, 3], Shown(ListOrder.PricePerServing, sizes));
        // A shopper's own list keeps them.
        Assert.Equal([2, 4, 3, 1], Shown(ListOrder.PriceAscending, sizes));
    }

    // REGRESSION (2026-12-25): the creatine table counted every gram of a whey with creatine as creatine.
    [Fact]
    public void The_price_per_gram_ranks_what_the_category_says_and_a_box_with_all_its_pieces()
    {
        ListedSize[] sizes =
        [
            Size(1, page: 1, price: 21.99m, size: "500 g",
                category: "creatine", name: "Warrior Whey Protein Plus Creatine | 500g Tubs | 20 Servings"),
            Size(2, page: 2, price: 13.99m, size: "30 x 5.7 g",
                category: "creatine", name: "Impact Creatine Sachets - 30 x 5.7g"),
            Size(3, page: 3, price: 22.99m, size: "250 g",
                category: "creatine", name: "Creatine HCL - 250g"),
        ];

        Assert.Equal([2, 3], Shown(ListOrder.PricePerGram, sizes));
    }

    [Fact]
    public void A_list_without_a_chosen_order_shows_the_biggest_drop_first()
    {
        Assert.Equal(ListOrder.RealDiscount, ProductCards.Order(null, storeDiscounts: false));
        Assert.Equal(ListOrder.StoreDiscount, ProductCards.Order("not-an-order", storeDiscounts: true));
        Assert.Equal(ListOrder.PriceAscending, ProductCards.Order("price_asc", storeDiscounts: true));
        Assert.Equal(ListOrder.PricePerServing, ProductCards.Order(ProductCards.PerServing, storeDiscounts: false));
    }
}
