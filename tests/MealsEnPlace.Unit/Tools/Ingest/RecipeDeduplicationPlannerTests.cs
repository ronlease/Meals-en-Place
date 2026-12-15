// Feature: RecipeDeduplicationPlanner (MEP-075), pure grouping and survivor selection
//
// Scenario: Typicality compares exactly so equal ingredient sets tie
//   Given 6 rows with identical names
//   Then the earliest row wins and every score is equal
//
// Scenario: Typicality formula matches the worked example
//   Given 5 rows: 4 with {onion, broth} and 1 with {onion, broth, gruyere}
//   Then the kept score is 10/11 and formats as "0.909"
//
// Scenario: A recipe with no ingredient names scores 0
//   Given a group of 5 where one row has no names
//   Then that row never beats a row with names
//
// Scenario: Typicality applies only to groups of 5 or more
//   Given a group of 4
//   Then the dropped entries carry no score
//
// Scenario: Repost entries carry no score and the repost group size
//   Given 3 reposts under 3 title keys
//   Then both dropped entries are Rule Repost, GroupSize 3 and have no score
//
// Scenario: Dropped entries are ordered by dropped ordinal
//   Given title and repost drops
//   Then Dropped is sorted ascending by ordinal
//
// Scenario: TypicalityScore formats to 3 decimals half up with invariant culture
//   Given 1/1, 0/1, 2/3 and 1/8
//   Then the text is "1.000", "0.000", "0.667" and "0.125"
//
// Scenario: Rows with no title key are kept and never title-grouped
//   Given 3 records with NoTitleKey and distinct repost keys
//   Then all 3 are kept and UniqueTitleKeys is 0

using System.Globalization;
using FluentAssertions;
using MealsEnPlace.Tools.Ingest;

namespace MealsEnPlace.Unit.Tools.Ingest;

public class RecipeDeduplicationPlannerTests
{
    private static RecipeQualityRecord Record(
        int titleKeyId,
        int[] names,
        bool resolved = true,
        int steps = 2,
        bool url = false,
        ulong? repostKey = null) =>
        new(titleKeyId, names, resolved, steps, url, repostKey.HasValue, repostKey ?? 0);

    [Fact]
    public void Plan_IdenticalNames_TieExactlyAndEarliestWins()
    {
        var records = Enumerable.Range(0, 6).Select(_ => Record(0, [0, 1, 2])).ToList();

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.Kept[0].Should().BeTrue();
        plan.Kept.Count(kept => kept).Should().Be(1);
        plan.Dropped.Should().OnlyContain(drop => drop.KeptOrdinal == 0 && drop.KeptScore!.Value.Format() == "1.000");
    }

    [Fact]
    public void Plan_WorkedExample_ScoresTenElevenths()
    {
        var records = new List<RecipeQualityRecord>
        {
            Record(0, [0, 1]), Record(0, [0, 1]), Record(0, [0, 1]), Record(0, [0, 1]),
            Record(0, [0, 1, 2])
        };

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.Dropped[0].KeptScore.Should().Be(new TypicalityScore(10, 11));
        plan.Dropped[0].KeptScore!.Value.Format().Should().Be("0.909");
    }

    [Fact]
    public void Plan_RecipeWithNoNames_ScoresZeroAndLoses()
    {
        var records = new List<RecipeQualityRecord>
        {
            Record(0, []), Record(0, [0]), Record(0, [0]), Record(0, [0]), Record(0, [0])
        };

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.Kept[0].Should().BeFalse();
        plan.Kept[1].Should().BeTrue();
    }

    [Fact]
    public void Plan_GroupOfFour_CarriesNoScore()
    {
        var records = Enumerable.Range(0, 4).Select(_ => Record(0, [0])).ToList();

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.Dropped.Should().HaveCount(3).And.OnlyContain(drop => drop.KeptScore == null && drop.GroupSize == 4);
    }

    [Fact]
    public void Plan_Reposts_CarryRepostRuleAndGroupSize()
    {
        var records = new List<RecipeQualityRecord>
        {
            Record(0, [0], repostKey: 7), Record(1, [0], repostKey: 7), Record(2, [0], repostKey: 7)
        };

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.DroppedAsRepost.Should().Be(2);
        plan.DroppedAsDuplicateTitle.Should().Be(0);
        plan.UniqueTitleKeys.Should().Be(3);
        plan.Dropped.Should().OnlyContain(drop =>
            drop.Rule == DeduplicationRule.Repost && drop.GroupSize == 3 && drop.KeptScore == null && drop.KeptOrdinal == 0);
        plan.Dropped.Select(drop => drop.TitleKeyId).Should().Equal(1, 2);
    }

    [Fact]
    public void Plan_Drops_AreOrderedByDroppedOrdinal()
    {
        var records = new List<RecipeQualityRecord>
        {
            Record(0, [0], repostKey: 1),
            Record(1, [0], repostKey: 2),
            Record(0, [0], repostKey: 3),
            Record(2, [0], repostKey: 2),
            Record(1, [0], repostKey: 4)
        };

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.Dropped.Select(drop => drop.DroppedOrdinal).Should().BeInAscendingOrder().And.Contain([2, 3, 4]);
    }

    [Theory]
    [InlineData(1, 1, "1.000")]
    [InlineData(0, 1, "0.000")]
    [InlineData(2, 3, "0.667")]
    [InlineData(1, 8, "0.125")]
    public void TypicalityScore_Format_RoundsToThreeDecimalsInvariant(long numerator, long denominator, string expected)
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            new TypicalityScore(numerator, denominator).Format().Should().Be(expected);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Plan_NoTitleKey_KeepsRowsAndCountsNoKeys()
    {
        var records = new List<RecipeQualityRecord>
        {
            Record(RecipeQualityRecord.NoTitleKey, [0], repostKey: 1),
            Record(RecipeQualityRecord.NoTitleKey, [0], repostKey: 2),
            Record(RecipeQualityRecord.NoTitleKey, [0], repostKey: 3)
        };

        var plan = RecipeDeduplicationPlanner.Plan(records);

        plan.Kept.Should().OnlyContain(kept => kept);
        plan.UniqueTitleKeys.Should().Be(0);
    }
}
