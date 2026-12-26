using IndirimTakip.Infrastructure.Scraping;

namespace IndirimTakip.Infrastructure.Tests;

/// <summary>
/// Food and bottled drinks sat in protein powder because their name says "protein" (2026-12-26). The names are real
/// catalog rows; <c>fromStore</c> is what the store scraper had inferred.
/// </summary>
public class FoodCategoryTests
{
    [Theory]
    [InlineData("Protein Oats - 1kg", "Myprotein")]
    [InlineData("Blueberry Cobbler Protein Oats | Naked Oats", "Naked Nutrition")]
    [InlineData("Strawberry & Coconut Complete Overnight Oats", "Veloforte")]
    [InlineData("Protein Porridge - 1 month (3.2kg)", "Protein World")]
    [InlineData("Vegan Protein Pancake Mix - 500g", "Bulk")]
    [InlineData("Loaded Pancakes", "RYSE")]
    [InlineData("ENHANCED PROTEIN PANCAKE (Pack of 10)", "Enhanced Labs")]
    [InlineData("GHOST® PROTEIN CEREAL x TRIX™ | TRIX™ - 1 Box", "Ghost")]
    [InlineData("Oat Protein Flapjack - 12Bars", "Myprotein")]
    [InlineData("Protein Oatbakes", "Myprotein")]
    [InlineData("Protein Pancakes - 1.2kg (16 servings)", "PER4M")]
    [InlineData("Redefine Foods Protein Donuts 8pk", "Redefine Foods")]
    [InlineData("Dark Chocolate Rice Cakes Twin Packs - Box of 12", "PER4M")]
    [InlineData("Milk Chocolate Protein Spread", "Grenade")]
    [InlineData("Organic Powdered Peanut Butter | Organic Naked PB - 1.5LB", "Naked Nutrition")]
    public void Food_is_not_protein_powder(string name, string brand)
    {
        Assert.Equal("protein-snacks", ProductAttributeParser.ChooseCategory("protein-powder", name, brand));
    }

    [Theory]
    [InlineData("Zesty Ranch Cheese Crackers - 4 ct. Box", "Quest Nutrition")]
    [InlineData("Bake Shop Blueberry Muffins - 8 Count Box", "Quest Nutrition")]
    [InlineData("Peanut Butter Cups - 12 Count Box", "Quest Nutrition")]
    [InlineData("Nut Butter: Salted Caramel - 28 Oz.", "Clean Simple Eats")]
    [InlineData("Organic Nutrition Shake - Iced Cafe Mocha - 12 Shakes", "Orgain")]
    [InlineData("Müller x Myprotein Shake - 8 x 385ml", "Myprotein")]
    public void Food_without_a_category_gets_one(string name, string brand)
    {
        Assert.Equal("protein-snacks", ProductAttributeParser.ChooseCategory(null, name, brand));
    }

    [Theory]
    [InlineData("Chocolate 45g Protein Milkshake - 4-pack (4 x 14 fl. oz. Bottle)", "Quest Nutrition")]
    [InlineData("Salted Caramel Protein Shakes - 12 x 4ct. Box", "Quest Nutrition")]
    [InlineData("Protein Shake Variety Pack - 6-item set", "Quest Nutrition")]
    [InlineData("30g Protein Shake - Caramel - 12 Shakes", "Orgain")]
    [InlineData("Organic Protein™ Almond Milk - Unsweetened Vanilla - 6 Cartons", "Orgain")]
    [InlineData("Fudge Brownie Protein Shake (8 Pack) 330ml", "Grenade")]
    [InlineData("Clear Protein Soda: Cherry Lime - 16 Oz. | 12 Pack", "Clean Simple Eats")]
    [InlineData("Clear Whey Protein Water - 12 X 500ml", "Myprotein")]
    [InlineData("C4® Sparkling Protein - 12 Pack / 16oz", "Cellucor")]
    [InlineData("NEW MaxShake 330ml x 12", "MaxiNutrition")]
    [InlineData("Loaded Protein Shake RTD", "RYSE")]
    [InlineData("COMBAT READY PROTEIN SHAKE 12 PACK", "MusclePharm")]
    public void Bottled_drink_is_not_protein_powder(string name, string brand)
    {
        Assert.Equal("protein-snacks", ProductAttributeParser.ChooseCategory("protein-powder", name, brand));
    }

    /// <summary>A food or a drink is also a flavor, and a shake is also a powder you mix.</summary>
    [Theory]
    [InlineData("Plant Protein Sticky Toffee Pudding - 900G", "PER4M")]
    [InlineData("GHOST® VEGAN V2 | CHOCOLATE CEREAL MILK® - 2lb", "Ghost")]
    [InlineData("GHOST® WHEY | COFFEE ICE CREAM - 2lb", "Ghost")]
    [InlineData("Impact Whey Protein Milkshake - 930G - 30servings", "Myprotein")]
    [InlineData("Impact Whey Isolate Milkshake - 120servings", "Myprotein")]
    [InlineData("Warrior Serious Protein - 4.5kg - Chocolate Milkshake", "Warrior")]
    [InlineData("Blueberry Muffin Protein Shake | Naked Shake - 30 Servings", "Naked Nutrition")]
    [InlineData("Labrada Lean Body Protein Shake 2.47lbs", "Labrada Nutrition")]
    [InlineData("Diet Protein Shake - 2.5kg", "Bulk")]
    [InlineData("Kids Protein Nutrition Shake Mix - Vanilla Bean Ice Cream - 15.9 oz Canister", "Orgain")]
    [InlineData("Chocolate Peanut Butter Protein Iced Coffee - Bags", "Chike")]
    [InlineData("Chocolate Peanut Butter Pea Protein Powder | Naked Pea - 5LB", "Naked Nutrition")]
    public void Powder_stays_where_it_is(string name, string brand)
    {
        Assert.Equal("protein-powder", ProductAttributeParser.ChooseCategory("protein-powder", name, brand));
    }

    /// <summary>Canned pre-workout and meal replacements are other shelves, with or without a category.</summary>
    [Theory]
    [InlineData("pre-workout", "Thavage Pre-Workout RTD - 12 Pack", "RAW Nutrition")]
    [InlineData(null, "Elite Meal Replacement - 30 Shakes - Save 15%", "33Fuel")]
    [InlineData(null, "Meal Replacement Red Velvet Cake - 900G", "PER4M")]
    [InlineData("vitamins", "Collagen Gummies - 60 Gummies", "Bulk")]
    public void Other_shelves_are_left_alone(string? fromStore, string name, string brand)
    {
        Assert.Equal(fromStore, ProductAttributeParser.ChooseCategory(fromStore, name, brand));
    }
}
