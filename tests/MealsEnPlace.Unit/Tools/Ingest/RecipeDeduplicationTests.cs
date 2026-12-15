// Feature: Recipe deduplication at ingest (MEP-075)
// Background: an empty recipe catalog; every CSV row has source "Gathered".
// These tests run the real pass 1 (row measurement and planning) and the pass 2
// row selector over in-memory rows. "Saved" means a row pass 2 would ingest.
//
// Scenario: Recipes with the same title key keep only one survivor
//   Given 3 rows titled "Pound Cake", "Nana's Pound Cake" and "Best Pound Cake"
//   Then 1 recipe is saved and 2 are dropped as duplicate title
//
// Scenario: Different flavors are different recipes
//   Given rows titled "Lemon Pound Cake" and "Orange Pound Cake"
//   Then 2 recipes are saved and 0 are dropped as duplicate title
//
// Scenario: A fully resolved recipe beats an unresolved one
//   Given row 1 has "1 can evaporated milk" and row 2 resolves fully
//   Then the saved recipe is row 2
//
// Scenario: In a group of 5 or more, the most typical recipe wins over one with more steps
//   Given 5 fully resolved rows, rows 1 to 4 with butter, sugar, eggs, flour and row 5 with 3 extra names
//   And rows 1, 3 and 4 keep 2 steps, row 2 keeps 3 and row 5 keeps 8
//   Then the saved recipe is row 2
//
// Scenario: A cake-mix shortcut loses to the consensus recipe
//   Given 4 rows with butter, sugar, eggs, flour, vanilla and a first row with lemon cake mix, lemon pudding
//   Then the saved recipe is not the first row
//
// Scenario: A group of 4 or fewer skips typicality
//   Given 3 rows with 2 steps and a cake-mix row with 6 steps
//   Then the saved recipe is the cake-mix row
//
// Scenario: Prep words and plurals do not split the typicality vote
//   Given 5 "onion soup" rows with onions, chopped onion and onion variants
//   Then the kept typicality score is 0.909
//
// Scenario: A source URL breaks a tie on typicality and instruction steps
//   Given two tied rows where only row 2 has a link
//   Then the saved recipe is row 2
//
// Scenario: The earlier row wins a full tie
//   Given two rows that match on every quality measure
//   Then the saved recipe is the first row
//
// Scenario: The same recipe posted under different titles is dropped
//   Given two titles with the same 4 ingredient lines in any order, case and spacing
//   Then 1 recipe is saved and 1 is dropped as repost
//
// Scenario: Short ingredient lists are never treated as reposts
//   Given two different title keys with the same 2 ingredient lines
//   Then 2 recipes are saved
//
// Scenario: Rows with a blank title are never grouped
//   Given two blank-title rows with different ingredient lines
//   Then 2 recipes are saved
//
// Scenario: Deduplication can be turned off
//   Given 3 same-key rows and no kept set (--no-dedup)
//   Then 3 recipes are saved
//
// Scenario: --max-rows caps the recipes kept, not the rows read
//   Given 5 "Pound Cake" rows and 3 distinct title keys, with a cap of 2
//   Then 2 recipes are saved
//
// Decisions beyond the scenarios
//
// Scenario: Pass 1 has no side effects
//   Given a row whose unit token would be deferred
//   Then no UnresolvedUnitOfMeasureToken row is queued
//
// Scenario: Blank-title rows leave the repost step too
//   Given a blank-title row and a titled row with the same 3 ingredient lines
//   Then both are saved
//
// Scenario: The repost step ignores typicality
//   Given two reposts from title groups of 5 with equal sizes, the more typical one with fewer steps
//   Then the one with more steps wins
//
// Scenario: The repost step prefers the larger title group over more steps
//   Given a repost between a title group of 5 and a single-row group with more steps
//   Then the group of 5's survivor wins
//
// Scenario: Report kept rows are always saved rows
//   Given a title survivor that loses the repost step
//   Then its title drops point at the final survivor with an empty score

using FluentAssertions;
using MealsEnPlace.Tools.Ingest;
using static MealsEnPlace.Unit.Tools.Ingest.DeduplicationTestSupport;

namespace MealsEnPlace.Unit.Tools.Ingest;

public class RecipeDeduplicationTests : IAsyncLifetime
{
    private static readonly string[] Pound = ["butter", "sugar", "eggs", "flour"];
    private DeduplicationTestSupport _support = null!;

    public async Task InitializeAsync() => _support = await CreateAsync();

    public Task DisposeAsync()
    {
        _support.Dispose();
        return Task.CompletedTask;
    }

    private static int[] KeptOrdinals(RecipeDeduplicationPassResult result) =>
        result.Plan.Kept.Select((kept, ordinal) => (kept, ordinal)).Where(pair => pair.kept).Select(pair => pair.ordinal).ToArray();

    [Fact]
    public void Plan_SameTitleKey_KeepsOneSurvivor()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound),
            Row("Nana's Pound Cake", Pound),
            Row("Best Pound Cake", Pound)
        };

        var result = _support.RunPassOne(rows);

        CountSaved(rows, result).Should().Be(1);
        result.Plan.DroppedAsDuplicateTitle.Should().Be(2);
        result.Plan.UniqueTitleKeys.Should().Be(1);
    }

    [Fact]
    public void Plan_DifferentFlavors_KeepsBoth()
    {
        var rows = new[] { Row("Lemon Pound Cake", [.. Pound, "lemon"]), Row("Orange Pound Cake", [.. Pound, "orange"]) };

        var result = _support.RunPassOne(rows);

        CountSaved(rows, result).Should().Be(2);
        result.Plan.DroppedAsDuplicateTitle.Should().Be(0);
    }

    [Fact]
    public void Plan_FullyResolvedBeatsContainerRow()
    {
        var rows = new[]
        {
            Row("Pound Cake", ["evaporated milk", "sugar"], stepCount: 9, ingredients: ["1 can evaporated milk", "1 c. sugar"]),
            Row("Pound Cake", ["milk", "sugar"], stepCount: 1)
        };

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().Equal(1);
    }

    [Fact]
    public void Plan_GroupOfFive_TypicalityBeatsMoreSteps()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound, stepCount: 2),
            Row("Pound Cake", Pound, stepCount: 3),
            Row("Pound Cake", Pound, stepCount: 2),
            Row("Pound Cake", Pound, stepCount: 2),
            Row("Pound Cake", [.. Pound, "mace", "almond extract", "lemon zest"], stepCount: 8)
        };

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().Equal(1);
    }

    [Fact]
    public void Plan_CakeMixShortcutFirstInCsv_LosesToConsensus()
    {
        string[] classic = [.. Pound, "vanilla"];
        var rows = new[]
        {
            Row("Pound Cake", ["lemon cake mix", "lemon pudding"]),
            Row("Pound Cake", classic),
            Row("Pound Cake", classic),
            Row("Pound Cake", classic),
            Row("Pound Cake", classic)
        };

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().NotContain(0);
        KeptOrdinals(result).Should().Equal(1);
    }

    [Fact]
    public void Plan_GroupOfFour_SkipsTypicality()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound, stepCount: 2),
            Row("Pound Cake", Pound, stepCount: 2),
            Row("Pound Cake", Pound, stepCount: 2),
            Row("Pound Cake", ["cake mix", "pudding"], stepCount: 6)
        };

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().Equal(3);
    }

    [Fact]
    public async Task Plan_PrepWordsAndPlurals_ShareOneVoteAndReportScore()
    {
        var rows = new[]
        {
            Row("Onion Soup", ["onions", "beef broth"]),
            Row("Onion Soup", ["onions", "beef broth"]),
            Row("Onion Soup", ["chopped onion", "beef broth"]),
            Row("Onion Soup", ["chopped onion", "beef broth"]),
            Row("Onion Soup", ["onion", "beef broth", "gruyere"])
        };
        var path = Path.Combine(Path.GetTempPath(), $"dedup-report-{Guid.NewGuid():N}.csv");

        try
        {
            var result = _support.RunPassOne(rows, captureReportDetails: true);
            DeduplicationReportWriter.Write(path, result);
            var lines = await File.ReadAllLinesAsync(path);

            lines.Should().HaveCount(5);
            lines.Skip(1).Should().OnlyContain(line => line.Split(',')[5] == "0.909");
            result.Plan.Dropped.Should().OnlyContain(drop => drop.KeptScore!.Value.Format() == "0.909");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Plan_SourceUrlBreaksTie()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound),
            Row("Pound Cake", Pound, link: "www.example.com/pound-cake")
        };

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().Equal(1);
    }

    [Fact]
    public void Plan_FullTie_KeepsEarlierRow()
    {
        var rows = new[] { Row("Pound Cake", Pound), Row("Pound Cake", Pound) };

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().Equal(0);
    }

    [Fact]
    public void Plan_SameIngredientLinesUnderDifferentTitles_DropsRepost()
    {
        var rows = new[]
        {
            Row("Million Dollar Pound Cake", Pound, ingredients: ["1 lb. butter", "3 c. sugar", "6 eggs", "4 c. flour"]),
            Row("Pound Cake", Pound, ingredients: ["4 C.  FLOUR", " 6 Eggs", "3 c. sugar ", "1 LB. butter"])
        };

        var result = _support.RunPassOne(rows);

        CountSaved(rows, result).Should().Be(1);
        result.Plan.DroppedAsRepost.Should().Be(1);
        result.Plan.DroppedAsDuplicateTitle.Should().Be(0);
    }

    [Fact]
    public void Plan_ShortIngredientLists_NeverReposts()
    {
        var rows = new[]
        {
            Row("Simple Syrup", ["sugar", "water"], ingredients: ["1 c. sugar", "1 c. water"]),
            Row("Sugar Water", ["sugar", "water"], ingredients: ["1 c. sugar", "1 c. water"])
        };

        var result = _support.RunPassOne(rows);

        CountSaved(rows, result).Should().Be(2);
        result.Plan.DroppedAsRepost.Should().Be(0);
    }

    [Fact]
    public void Plan_BlankTitles_AreNeverGrouped()
    {
        var rows = new[]
        {
            Row("", ["sugar", "water"], ingredients: ["1 c. sugar", "1 c. water"]),
            Row("   ", ["flour", "eggs"], ingredients: ["2 c. flour", "3 eggs"])
        };

        var result = _support.RunPassOne(rows);

        CountSaved(rows, result).Should().Be(2);
        result.Plan.UniqueTitleKeys.Should().Be(0);
    }

    [Fact]
    public void Plan_BlankTitleWithSameIngredientLines_BothSaved()
    {
        var rows = new[]
        {
            Row("", Pound),
            Row("Pound Cake", Pound)
        };

        var result = _support.RunPassOne(rows);

        CountSaved(rows, result).Should().Be(2);
        result.Plan.DroppedAsRepost.Should().Be(0);
    }

    [Fact]
    public void Plan_RepostStep_SkipsTypicality()
    {
        // Two title groups of 5 (equal sizes). Row 0 scores 1.000 in its group but has 1 step.
        // Row 5 scores 0.909 in its group but has 7 steps. Both carry the same ingredient lines.
        // Typicality is not comparable across groups, so steps decide and row 5 wins.
        string[] shared = ["9 c. rice", "8 c. beans", "7 c. corn"];
        string[] riceBeans = ["rice", "beans"];
        var rows = new List<KaggleRow> { Row("Pound Cake", Pound, stepCount: 1, ingredients: shared) };
        for (var index = 0; index < 4; index++)
        {
            rows.Add(Row("Pound Cake", Pound, stepCount: 1));
        }

        rows.Add(Row("Cream Cake", riceBeans, stepCount: 7, ingredients: shared));
        rows.Add(Row("Cream Cake", riceBeans, stepCount: 1));
        rows.Add(Row("Cream Cake", riceBeans, stepCount: 1));
        rows.Add(Row("Cream Cake", riceBeans, stepCount: 1));
        rows.Add(Row("Cream Cake", [.. riceBeans, "corn"], stepCount: 1));

        var result = _support.RunPassOne(rows);

        result.Plan.DroppedAsRepost.Should().Be(1);
        KeptOrdinals(result).Should().Equal(5);
    }

    [Fact]
    public void Plan_RepostStep_PrefersLargerTitleGroupOverMoreSteps()
    {
        string[] shared = ["9 c. rice", "8 c. beans", "7 c. corn"];
        var rows = new List<KaggleRow> { Row("Ambrosia", Pound, stepCount: 1, ingredients: shared) };
        for (var index = 0; index < 4; index++)
        {
            rows.Add(Row("Ambrosia", Pound, stepCount: 1));
        }

        rows.Add(Row("Easy Ambrosia Salad", Pound, stepCount: 7, ingredients: shared));

        var result = _support.RunPassOne(rows);

        result.Plan.DroppedAsRepost.Should().Be(1);
        KeptOrdinals(result).Should().Equal(0);
    }

    [Fact]
    public void Plan_TitleSurvivorLosingRepost_RemapsReportKeptRowToFinalSurvivor()
    {
        string[] shared = ["9 c. rice", "8 c. beans", "7 c. corn"];
        var rows = new List<KaggleRow>
        {
            Row("Pound Cake", Pound, ingredients: shared),
            Row("Pound Cake", Pound, stepCount: 1)
        };
        for (var index = 0; index < 5; index++)
        {
            rows.Add(Row("Cream Cake", Pound, ingredients: index == 0 ? shared : null));
        }

        var result = _support.RunPassOne(rows, captureReportDetails: true);

        result.Plan.Dropped.Should().NotBeEmpty();
        result.Plan.Dropped.Should().OnlyContain(drop => result.Plan.Kept[drop.KeptOrdinal] && !result.Plan.Kept[drop.DroppedOrdinal]);
        var remapped = result.Plan.Dropped.Single(drop => drop.DroppedOrdinal == 1);
        remapped.KeptOrdinal.Should().Be(2);
        remapped.KeptScore.Should().BeNull();
        remapped.GroupSize.Should().Be(2);
    }

    [Fact]
    public void NoDedup_KeptSetIsNull_SavesEveryRow()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound),
            Row("Nana's Pound Cake", Pound),
            Row("Best Pound Cake", Pound)
        };

        new KeptRowSelector(kept: null, maxRecipes: null).Select(rows).Count().Should().Be(3);
    }

    [Fact]
    public void MaxRows_CapsKeptRecipesNotRowsRead()
    {
        var rows = new List<KaggleRow>();
        for (var index = 0; index < 5; index++)
        {
            rows.Add(Row("Pound Cake", Pound));
        }

        rows.Add(Row("Banana Bread", ["banana", "flour"]));
        rows.Add(Row("Apple Pie", ["apple", "flour"]));
        rows.Add(Row("Beef Stew", ["beef", "carrot"]));

        var result = _support.RunPassOne(rows);

        result.RowCount.Should().Be(8);
        CountSaved(rows, result).Should().Be(4);
        CountSaved(rows, result, maxRows: 2).Should().Be(2);
    }

    [Fact]
    public void PassOne_DeferredUnit_QueuesNothing()
    {
        var rows = new[]
        {
            Row("Pound Cake", ["thyme"], stepCount: 9, ingredients: ["2 sprigs thyme"]),
            Row("Pound Cake", ["thyme"], stepCount: 1, ingredients: ["2 c. thyme"])
        };

        IngredientLineClassifier.Classify(rows[0].Ingredients[0], ["thyme"], _support.Resolver)
            .Kind.Should().Be(IngredientLineKind.Deferred);

        var result = _support.RunPassOne(rows);

        KeptOrdinals(result).Should().Equal(1);
        _support.DbContext.UnresolvedUnitOfMeasureTokens.Local.Should().BeEmpty();
        _support.DbContext.ChangeTracker.HasChanges().Should().BeFalse();
    }
}
