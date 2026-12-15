// Feature: IngredientLineClassifier, the per-line decision both ingest passes share (MEP-075)
//
// Scenario: A line with no NER token match is NoNerMatch
// Scenario: A container line is Container and never reaches unit resolution
// Scenario: A resolvable line is Resolved
// Scenario: A line with an unknown unit is Deferred and is not queued
// Scenario: Only Container and Deferred block resolution
// Scenario: InMemoryUnitOfMeasureResolver.Classify never touches the DbContext
// Scenario: RecordDeferral queues exactly the token Classify reported

using FluentAssertions;
using MealsEnPlace.Tools.Ingest;

namespace MealsEnPlace.Unit.Tools.Ingest;

public class IngredientLineClassifierTests : IAsyncLifetime
{
    private DeduplicationTestSupport _support = null!;

    public async Task InitializeAsync() => _support = await DeduplicationTestSupport.CreateAsync();

    public Task DisposeAsync()
    {
        _support.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public void Classify_NoNerTokenInLine_IsNoNerMatch() =>
        IngredientLineClassifier.Classify("1 c. sugar", ["flour"], _support.Resolver)
            .Kind.Should().Be(IngredientLineKind.NoNerMatch);

    [Fact]
    public void Classify_ContainerLine_IsContainer()
    {
        var result = IngredientLineClassifier.Classify("1 can evaporated milk", ["evaporated milk"], _support.Resolver);

        result.Kind.Should().Be(IngredientLineKind.Container);
        result.Container!.DetectedKeyword.Should().Be("can");
        result.BestNerToken.Should().Be("evaporated milk");
        result.Resolution.Should().BeNull();
    }

    [Fact]
    public void Classify_KnownUnit_IsResolved()
    {
        var result = IngredientLineClassifier.Classify("2 c. flour", ["flour"], _support.Resolver);

        result.Kind.Should().Be(IngredientLineKind.Resolved);
        result.Resolution!.Quantity.Should().Be(2m);
    }

    [Fact]
    public void Classify_UnknownUnit_IsDeferredAndNotQueued()
    {
        var result = IngredientLineClassifier.Classify("2 sprigs thyme", ["thyme"], _support.Resolver);

        result.Kind.Should().Be(IngredientLineKind.Deferred);
        result.Resolution!.DeferredUnitToken.Should().Be("sprigs");
        _support.DbContext.UnresolvedUnitOfMeasureTokens.Local.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Container", true)]
    [InlineData("Deferred", true)]
    [InlineData("Resolved", false)]
    [InlineData("ToTaste", false)]
    [InlineData("Junk", false)]
    [InlineData("NoNerMatch", false)]
    public void BlocksResolution_OnlyContainerAndDeferred(string kindName, bool expected) =>
        IngredientLineClassifier.BlocksResolution(Enum.Parse<IngredientLineKind>(kindName)).Should().Be(expected);

    [Fact]
    public void RecordDeferral_AfterClassify_QueuesTheReportedToken()
    {
        var resolution = _support.Resolver.Classify("2 sprigs thyme", "thyme");

        _support.Resolver.RecordDeferral("2 sprigs thyme", "thyme", resolution);

        _support.DbContext.UnresolvedUnitOfMeasureTokens.Local.Should().ContainSingle(token => token.UnitToken == "sprigs");
    }
}
