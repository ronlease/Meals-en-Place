// Feature: KeptRowSelector, pass 2 row filter (MEP-075)
//
// Scenario: Rows pass 1 dropped are skipped by ordinal
// Scenario: Skipped rows do not count toward the cap
// Scenario: StoppedByCap is set only when more rows remain after the cap
// Scenario: A null kept set keeps every row
// Scenario: More rows than pass 1 saw throws
// Scenario: Fewer rows than pass 1 saw throws

using FluentAssertions;
using MealsEnPlace.Tools.Ingest;
using static MealsEnPlace.Unit.Tools.Ingest.DeduplicationTestSupport;

namespace MealsEnPlace.Unit.Tools.Ingest;

public class KeptRowSelectorTests
{
    private static List<KaggleRow> Rows(int count) =>
        Enumerable.Range(0, count).Select(index => Row($"Title {index}", ["sugar"])).ToList();

    [Fact]
    public void Select_SkipsRowsNotKept()
    {
        var rows = Rows(4);

        var selected = new KeptRowSelector([true, false, true, false], null).Select(rows).ToList();

        selected.Should().Equal(rows[0], rows[2]);
    }

    [Fact]
    public void Select_SkippedRowsDoNotCountTowardCap()
    {
        var rows = Rows(5);

        var selector = new KeptRowSelector([false, false, true, false, true], 2);
        var selected = selector.Select(rows).ToList();

        selected.Should().Equal(rows[2], rows[4]);
        selector.StoppedByCap.Should().BeFalse();
    }

    [Fact]
    public void Select_CapReachedWithRowsRemaining_SetsStoppedByCap()
    {
        var selector = new KeptRowSelector(null, 2);

        selector.Select(Rows(5)).Count().Should().Be(2);
        selector.StoppedByCap.Should().BeTrue();
    }

    [Fact]
    public void Select_NullKeptSet_KeepsEveryRow() =>
        new KeptRowSelector(null, null).Select(Rows(3)).Count().Should().Be(3);

    [Fact]
    public void Select_MoreRowsThanPassOne_Throws()
    {
        var act = () => new KeptRowSelector([true, true], null).Select(Rows(3)).ToList();

        act.Should().Throw<InvalidOperationException>().WithMessage("*changed between pass 1 and pass 2*");
    }

    [Fact]
    public void Select_FewerRowsThanPassOne_Throws()
    {
        var act = () => new KeptRowSelector([true, true, true], null).Select(Rows(2)).ToList();

        act.Should().Throw<InvalidOperationException>().WithMessage("*changed between pass 1 and pass 2*");
    }

    [Fact]
    public void Select_CapStopsEarly_DoesNotThrowForUnreadRows()
    {
        var act = () => new KeptRowSelector([true, true, true], 1).Select(Rows(3)).ToList();

        act.Should().NotThrow();
    }
}
