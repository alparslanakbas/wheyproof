using System.Text.RegularExpressions;

namespace IndirimTakip.Infrastructure.Scraping;

// Food and bottled drinks with "protein" in the name. The other category rules are in ProductAttributeParser.cs.
public static partial class ProductAttributeParser
{
    private const string SnacksAndDrinks = "protein-snacks";

    /// <summary>
    /// The category a scrape writes: food or a bottled drink if the name says so, then the store's own category,
    /// then the ingredients in the name.
    /// </summary>
    /// <remarks>
    /// The name goes before the store's category because the store scrapers infer that one from the name AND the
    /// store's product type, and stores file oats and bottled shakes under "Protein Powder". The rule sits here and
    /// not in <see cref="InferCategory"/>: some stores are scraped for a few categories only, and a different answer
    /// there would drop products from the catalog or let new ones in.
    /// </remarks>
    public static string? ChooseCategory(string? fromStore, string productName, string? brandName) =>
        IsFoodOrBottledDrink(StripBrandName(productName, brandName).ToLowerInvariant())
            ? SnacksAndDrinks
            : fromStore ?? InferCategory(productName, brandName);

    /// <summary>
    /// "protein" in "Protein Pancake Mix", "Protein Oats" or "Protein Shake (8 Pack) 330ml" put them all in protein
    /// powder; crackers, muffins and nut butters had no category at all. Measured on the 7,781 live names of both
    /// editions on 2026-12-26: 181 products leave protein powder (75 foods, 106 drinks) and 48 get their first
    /// category. The cheapest-per-kg list of the UK edition had oats in sixth place.
    ///
    /// Foods and drinks are also flavors, so a powder keeps its place: "Plant Protein Sticky Toffee Pudding",
    /// "Chocolate Cereal Milk - 2lb", "Impact Whey Protein Milkshake - 30servings".
    /// </summary>
    private static bool IsFoodOrBottledDrink(string name) =>
        // Pancake mix is counted in servings too: "Protein Pancakes - 1.2kg (16 servings)".
        name.TrimStart().StartsWith("protein pancake", StringComparison.Ordinal)
        || (FoodFormRegex().IsMatch(name) && !DosedFormRegex().IsMatch(name))
        || (BottledDrinkRegex().IsMatch(name) && !DrinkPowderRegex().IsMatch(name));

    [GeneratedRegex(
        @"\bprotein\s+(?:oats|oatmeal|porridge|granola|pancakes?|cereal(?!\s*milk)|spreads?|mousse|balls?|(?:moon\s+)?pies?|(?:do|dough)nuts?|rolls?"
        + @"|(?:banana\s+)?bread|snacks?|pasta|noodles?|popcorn|crackers|ice\s+cream)\b"
        + @"|\b(?:overnight|naked)\s+oats\b|\bpancake\s+mix\b|\bloaded\s+pancakes\b|\bflapjacks?\b|\boatbakes?\b|\brice\s+cakes\b|\bmug\s+cake\b|\bcheese\s+crackers\b"
        + @"|\bmuffins\b|\bbiltong\b|\bjerky\b|\bcereal\s+bundle\b|\bsnack\s+box\b|\b(?:nut|offbeat)\s+butter\b|\bpowdered\s+peanut\s+butter\b"
        + @"|^\s*(?:(?:crunchy|smooth|creamy)\s+)?peanut\s+butter\s+(?:-|cups\b)")]
    private static partial Regex FoodFormRegex();

    [GeneratedRegex(@"\b(?:whey|isolate|casein|scoops?|canisters?|tubs?|stacks?|gainer|creatine|bcaas?|eaas?|amino|pre-?\s?workout|collagen|capsules?|tablets?|gummies"
        + @"|samples?|sampler|meal\s+replacement|powders?)\b|(?<![a-z])servings?\b")]
    private static partial Regex DosedFormRegex();

    // Named as a drink, or a shake counted in bottles: "30g Protein Shake", "Protein Shakes - 4 Count Box", "MaxShake 330ml x 12".
    [GeneratedRegex(
        @"\bprotein\s+(?:sodas?|water|smoothies?|milkshakes)\b|\bsparkling\s+protein\b|\brtd\b.*\bprotein\b|\bprotein\b.*\brtd\b"
        + @"|\b\d{2}g\b.{0,40}\bprotein\s+(?:milk)?shakes?\b"
        + @"|\b(?:milk|max)?shakes?\b.*(?:\bvariety\s+pack\b|\b\d+\s*(?:x\s*)?(?:\d+\s*)?-?\s?(?:pack|ct|count|bottles?|cartons?|shakes|ml|fl\.?\s?oz)\b)"
        + @"|\bprotein\b.*\bmilk\b.*\bcartons?\b")]
    private static partial Regex BottledDrinkRegex();

    [GeneratedRegex(@"\b(?:scoops?|canisters?|tubs?|packets?|sachets?|mix|powders?|\d+(?:\.\d+)?\s?(?:lbs?|kg))\b|(?<![a-z])servings?\b")]
    private static partial Regex DrinkPowderRegex();
}
