using FluentAssertions;
using MealsEnPlace.Tools.Ingest;

// Feature: Recipe title key
//
// Scenario Outline: Noise words and possessives are stripped from the front of the title
//   When the title key is computed for "<title>"
//   Then the key is "<key>"
//   (Pound Cake, Nana's Pound Cake, Best Pound Cake, The Best Pound Cake, Aunt Dorothy'S Pound Cake,
//    Grandma Bella's Best Pound Cake, Bet's Best Pound Cake, Mom's Easy Lemon Pound Cake,
//    Old Fashioned Pound Cake, Clo's Pound Cake with a curly apostrophe)
//
// Scenario Outline: Words that change the dish are kept
//   (Lemon, Orange, Sour Cream Pound Cake, Simple Syrup, Quick Bread, Brandy Old Fashioned)
//
// Scenario Outline: Possessives that are part of the dish name are kept
//   (Devil'S Food Pound Cake, Shepherd's Pie, General Tso's Chicken, Tso's Chicken,
//    Hunter's Stew, Valentine's Day Cookies)
//
// Scenario Outline: Case, punctuation, spacing and a trailing plural are normalized
//
// Scenario Outline: A title that is only noise keeps its normalized form
//
// Scenario: A blank title has no key
//   When the title key is computed for "   "
//   Then the key is empty
namespace MealsEnPlace.Unit.Tools.Ingest;

public class RecipeTitleKeyNormalizerTests
{
    [Theory]
    [InlineData("Pound Cake", "pound cake")]
    [InlineData("Nana's Pound Cake", "pound cake")]
    [InlineData("Best Pound Cake", "pound cake")]
    [InlineData("The Best Pound Cake", "pound cake")]
    [InlineData("Aunt Dorothy'S Pound Cake", "pound cake")]
    [InlineData("Grandma Bella's Best Pound Cake", "pound cake")]
    [InlineData("Bet's Best Pound Cake", "pound cake")]
    [InlineData("Mom's Easy Lemon Pound Cake", "lemon pound cake")]
    [InlineData("Old Fashioned Pound Cake", "pound cake")]
    [InlineData("Clo’s Pound Cake", "pound cake")]
    public void Compute_NoiseWordsAndPossessivesAtFront_StripsThem(string title, string expected)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(expected);
    }

    [Theory]
    [InlineData("Lemon Pound Cake", "lemon pound cake")]
    [InlineData("Orange Pound Cake", "orange pound cake")]
    [InlineData("Sour Cream Pound Cake", "sour cream pound cake")]
    [InlineData("Simple Syrup", "simple syrup")]
    [InlineData("Quick Bread", "quick bread")]
    [InlineData("Brandy Old Fashioned", "brandy old fashioned")]
    public void Compute_WordsThatChangeTheDish_KeepsThem(string title, string expected)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(expected);
    }

    [Theory]
    [InlineData("Devil'S Food Pound Cake", "devil's food pound cake")]
    [InlineData("Shepherd's Pie", "shepherd's pie")]
    [InlineData("General Tso's Chicken", "general tso's chicken")]
    [InlineData("Tso's Chicken", "tso's chicken")]
    [InlineData("Hunter's Stew", "hunter's stew")]
    [InlineData("Valentine's Day Cookies", "valentine's day cookie")]
    public void Compute_ProtectedPossessive_KeepsIt(string title, string expected)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(expected);
    }

    [Theory]
    [InlineData("  POUND   cake!! ", "pound cake")]
    [InlineData("Lemon-Buttermilk Pound Cake", "lemon buttermilk pound cake")]
    [InlineData("Easy Mac & Cheese", "mac and cheese")]
    [InlineData("Pound Cakes", "pound cake")]
    [InlineData("Chocolate Chip Cookies", "chocolate chip cookie")]
    [InlineData("Scalloped Potatoes", "scalloped potato")]
    [InlineData("Pound Cake Recipe", "pound cake")]
    [InlineData("Hummus", "hummus")]
    [InlineData("Swiss Steak", "swiss steak")]
    public void Compute_CasePunctuationSpacingAndPlural_AreNormalized(string title, string expected)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(expected);
    }

    [Theory]
    [InlineData("Old Fashioned", "old fashioned")]
    [InlineData("Grandma's Best", "grandma's best")]
    public void Compute_TitleThatIsOnlyNoise_KeepsNormalizedForm(string title, string expected)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    public void Compute_BlankOrSymbolOnlyTitle_ReturnsEmpty(string? title)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Recipe")]
    [InlineData("Best Recipe")]
    public void Compute_OnlyRecipeWord_ReturnsEmptyOrNoiseForm(string title)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(title == "Recipe" ? string.Empty : "best");
    }

    [Theory]
    [InlineData("Grass", "grass")]
    [InlineData("Asparagus", "asparagus")]
    [InlineData("Gas", "gas")]
    [InlineData("Tomatoes", "tomato")]
    [InlineData("Wild Berries", "wild berrie")]
    public void Compute_LastTokenSingularizeEdgeCases_FollowRules(string title, string expected)
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute(title);

        // Assert
        key.Should().Be(expected);
    }

    [Fact]
    public void Compute_PluralInMiddleOfTitle_OnlyLastTokenSingularized()
    {
        // Arrange / Act
        var key = RecipeTitleKeyNormalizer.Compute("Pancakes With Berries");

        // Assert
        key.Should().Be("pancakes with berrie");
    }
}
