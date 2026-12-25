using IndirimTakip.Infrastructure.Scraping;

namespace IndirimTakip.Infrastructure.Tests;

// The strings are real US store names and variant labels collected on
// 2026-09-11, not invented examples.
public class UsSizeCategoryParserTests
{
    [Theory]
    [InlineData("Nutricost Whey Protein Concentrate Powder - 5 lbs", "5 lb")]
    [InlineData("Nutricost Whey Protein Concentrate Powder - 1.5 lb", "1.5 lb")]
    [InlineData("Double Chocolate Whey Protein Powder 2LB | Naked Whey - 2LB", "2 lb")]
    [InlineData("Nutritional Yeast Flakes - Flakes / 250 Grams (8.8 oz)", "250 g")]
    [InlineData("Hydrolyzed Keratin Powder - Powder / 1 Kilogram (2.2 lbs)", "1 kg")]
    [InlineData("Micronised Creatine Powder - 634 g (186 servings)", "634 g")]
    [InlineData("Pre Workout Supplement | Naked Energy - 240g", "240 g")]
    [InlineData("Nutricost Organic Turmeric Powder - 8 OZ", "8 oz")]
    [InlineData("Bulk Pre-Workout - 30 Servings", "30 servings")]
    [InlineData("Zinc Orotate Capsules - Capsule / 240 Capsules", "240 capsules")]
    [InlineData("Horse Chestnut Extract Capsules - Capsule / 240 Veg Capsules", "240 capsules")]
    [InlineData("Magnesium Glycinate 400 mg 120 Capsules", "120 capsules")]
    [InlineData("Xtend Original BCAA 90 Serv Mango Madness", "90 servings")]
    [InlineData("Nightly Sleep 30-Pack", "30 pack")]
    public void Extracts_package_size_from_us_names(string name, string expected)
    {
        Assert.Equal(expected, ProductAttributeParser.ExtractSize(name));
    }

    // REGRESSION (2026-12-25): a box had the size of one piece, so 30 creatine sachets came to 2.45 pounds a gram.
    [Theory]
    [InlineData("Impact Creatine Sachets - 30 x 5.7g", "30 x 5.7 g")]
    [InlineData("Cadence Sachets Core Orange - Carton (5g x 30) - UK", "30 x 5 g")]
    [InlineData("Protein Bar - 15g high protein - 18 bars x 50 g", "18 x 50 g")]
    [InlineData("Chocolate Berry Crunch Protein Bars – 12 per Box, 18 g Protein per Bar - 12x Bars (55 g each)", "12 x 55 g")]
    [InlineData("Gold Standard 100% Whey Protein Powder – 2 × 5 lb", "2 x 5 lb")]
    [InlineData("2x GOLD STANDARD 100% WHEY™ Protein (2 lbs)", "2 x 2 lb")]
    [InlineData("2x Gold Standard Pre-Workout (30 serv)", "2 x 30 servings")]
    [InlineData("Pizza Tortilla Style Protein Chips - 8-pack (8 x 1.1 oz. bag)", "8 x 1.1 oz")]
    [InlineData("Brownie a la Mode Stacks Bars - 36-Pack (3 x 12 ct. Box)", "3 x 12 count")]
    [InlineData("NEW MaxShake 330ml x 12", "12 x 330 ml")]
    // A can's ounces are fluid: as a weight they would put a drink among the cheapest powders.
    [InlineData("C4 Ultimate Energy® x Godzilla - 12 pack - 16oz", "12 x 16 fl oz")]
    [InlineData("Clear Protein Soda: Cherry Lime - 16 Oz. | 4 Pack", "4 x 16 fl oz")]
    [InlineData("Chocolate 45g Protein Milkshake - 4-pack (4 x 14 fl. oz. Bottle)", "4 x 14 fl oz")]
    [InlineData("My Cookie Dealer Protein Rolls 1.87oz 12pk", "12 x 1.87 oz")]
    // One piece, and a store that writes the weight of all its packs.
    [InlineData("Protein Bar - 15g high protein - 1 bar x 50 g", "50 g")]
    [InlineData("Premium Protein Powder - 3 Packs - 1746g", "1746 g")]
    public void Reads_a_box_with_all_its_pieces(string name, string expected)
    {
        Assert.Equal(expected, ProductAttributeParser.ExtractSize(name));
    }

    // REGRESSION (2026-12-25): "20G" is the protein in one bag, not the package.
    [Theory]
    [InlineData("Protein Bites - 20G Protein - 140 Calories - 6 Pack", "6 pack")]
    [InlineData("Protein Bites - 20G - Churro - 12 Pack", "12 pack")]
    [InlineData("30g Protein Shake - Vanilla Bean - 12 Shakes", "12 shakes")]
    [InlineData("30g Protein + Creatine Powder - Vanilla - 28.16 oz", "28.16 oz")]
    [InlineData("40g Protein Shake", null)]
    [InlineData("Impact Whey - 500g Protein Powder", "500 g")]
    public void The_protein_in_a_serving_is_not_a_size(string name, string? expected)
    {
        Assert.Equal(expected, ProductAttributeParser.ExtractSize(name));
    }

    // Exact avoirdupois definitions: a wrong factor here would skew every
    // per-gram price without any visible error.
    [Theory]
    [InlineData("5 lb", "2267.96185")]
    [InlineData("1.5 lb", "680.388555")]
    [InlineData("8 oz", "226.796185")]
    [InlineData("1 kg", "1000")]
    [InlineData("250 g", "250")]
    [InlineData("30 x 5.7 g", "171")]
    [InlineData("2 x 5 lb", "4535.9237")]
    public void Converts_weights_to_grams(string size, string grams)
    {
        Assert.Equal(decimal.Parse(grams, System.Globalization.CultureInfo.InvariantCulture), ProductAttributeParser.ToGrams(size));
    }

    [Fact]
    public void One_piece_of_a_box_has_its_own_weight()
    {
        Assert.Equal(5.7m, ProductAttributeParser.PieceGrams("30 x 5.7 g"));
        Assert.Equal(250m, ProductAttributeParser.PieceGrams("250 g"));
        Assert.Null(ProductAttributeParser.PieceGrams("12 pack"));
    }

    [Theory]
    [InlineData("30 servings")]
    [InlineData("240 capsules")]
    [InlineData("12 x 16 fl oz")]
    [InlineData("2 x 30 servings")]
    [InlineData("")]
    [InlineData(null)]
    public void Counts_have_no_weight(string? size)
    {
        Assert.Null(ProductAttributeParser.ToGrams(size));
    }

    [Theory]
    [InlineData("30 Servings", 30)]
    [InlineData("634 g (186 servings)", 186)]
    [InlineData("Powder / 60 Servings", 60)]
    [InlineData("Dymatize ISO 100 Hydrolyzed Protein Powder 75 Serv Vanilla", 75)]
    [InlineData("OxyGreens - Daily Super Greens Powder (15 Serves)", 15)]
    [InlineData("Nutrex Creatine Monohydrate - 200serv", 200)]
    [InlineData("2x Gold Standard Pre-Workout (30 serv)", 60)]
    public void Reads_declared_servings(string text, int expected)
    {
        Assert.Equal(expected, ProductAttributeParser.ExtractServings(text));
    }

    [Theory]
    [InlineData("Grass-Fed Whey Isolate Protein Powder")]
    [InlineData(null)]
    public void Invents_no_servings(string? text)
    {
        Assert.Null(ProductAttributeParser.ExtractServings(text));
    }

    [Theory]
    [InlineData("Bulk Pre-Workout", "pre-workout")]
    [InlineData("Pre Workout with Creatine", "pre-workout")]
    [InlineData("Creatine HMB", "creatine")]
    [InlineData("BCAA Glutamine", "amino-acids")]
    [InlineData("Nutricost Electrolytes", "hydration")]
    [InlineData("Carbs + Electrolytes Shot", "hydration")]
    [InlineData("L-Carnitine Liquid", "fat-burners")]
    [InlineData("Double Chocolate Mass Gainer Protein Supplement", "mass-gainers")]
    [InlineData("Elev8 Creamy Rice Georgia Peach Carb Powders", "mass-gainers")]
    [InlineData("Grass-Fed Whey Isolate Protein Powder", "protein-powder")]
    [InlineData("Chocolate Chip Protein Bar", "protein-snacks")]
    [InlineData("Moringa Extract Capsules", "vitamins")]
    [InlineData("Greens", "vitamins")]
    public void Infers_english_category(string name, string expected)
    {
        Assert.Equal(expected, ProductAttributeParser.InferCategory(name));
    }

    // Snack words that are only flavor names, from the first local crawl.
    [Theory]
    [InlineData("Cookies & Cream Protein Powder - 1.6 lb. Canister", "protein-powder")]
    [InlineData("Protein Powder: Brownie Batter (10 Serving Bag)", "protein-powder")]
    [InlineData("GHOST® WHEY | CHOCOLATE CHIP COOKIES - 2lb", "protein-powder")]
    [InlineData("Basic Supplements Basic Isolate 5lb, Peanut Butter Cookie", "protein-powder")]
    [InlineData("Protein Cookie - 12 count", "protein-snacks")]
    [InlineData("Protein Chips - Nacho Cheese", "protein-snacks")]
    public void Flavor_names_do_not_turn_powders_into_snacks(string name, string expected)
    {
        Assert.Equal(expected, ProductAttributeParser.InferCategory(name));
    }

    // Real product seen in the survey (Ascent). A substring match on "pump"
    // made it a pre-workout.
    [Fact]
    public void Pumpkin_is_not_a_pump()
    {
        Assert.Equal("protein-powder", ProductAttributeParser.InferCategory("Pumpkin Spice Iced Coffee with Protein"));
    }

    [Fact]
    public void Grass_is_not_mass()
    {
        Assert.Equal("protein-powder", ProductAttributeParser.InferCategory("Grass-Fed Whey Protein"));
    }

    // "bulk" would have turned every BulkSupplements product into a gainer.
    [Fact]
    public void Bulk_is_not_a_category_word()
    {
        Assert.Null(ProductAttributeParser.InferCategory("BulkSupplements Nutritional Yeast Flakes"));
    }
}
