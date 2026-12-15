// Feature: Deduplication report CSV (MEP-075)
//
// Scenario: The report lists every dropped recipe
//   Given 3 rows titled "Pound Cake", "Nana's Pound Cake" and "Best Pound Cake"
//   When the report is written
//   Then it has a header and 2 data rows with the columns Rule, TitleKey, GroupSize,
//        KeptTitle, KeptSourceUrl, KeptTypicalityScore, DroppedTitle, DroppedSourceUrl
//   And Rule is "Title", GroupSize is "3" and KeptTypicalityScore is empty on both rows
//
// Scenario: Titles with commas and quotes are quoted per RFC 4180
//   Given a dropped title containing a comma and a quote
//   Then the field is wrapped in quotes with the quote doubled
//
// Scenario: A repost row carries the dropped row's title key and an empty score
//   Given a repost drop
//   Then Rule is "Repost", TitleKey is the dropped row's key and the score is empty

using FluentAssertions;
using MealsEnPlace.Tools.Ingest;
using static MealsEnPlace.Unit.Tools.Ingest.DeduplicationTestSupport;

namespace MealsEnPlace.Unit.Tools.Ingest;

public class DeduplicationReportWriterTests : IAsyncLifetime
{
    private static readonly string[] Pound = ["butter", "sugar", "eggs", "flour"];
    private DeduplicationTestSupport _support = null!;

    public async Task InitializeAsync() => _support = await CreateAsync();

    public Task DisposeAsync()
    {
        _support.Dispose();
        return Task.CompletedTask;
    }

    private async Task<string[]> WriteReportAsync(IReadOnlyList<KaggleRow> rows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"dedup-report-{Guid.NewGuid():N}.csv");
        try
        {
            DeduplicationReportWriter.Write(path, _support.RunPassOne(rows, captureReportDetails: true));
            return await File.ReadAllLinesAsync(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Write_TitleDrops_ProducesHeaderAndOneRowPerDrop()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound),
            Row("Nana's Pound Cake", Pound),
            Row("Best Pound Cake", Pound)
        };

        var lines = await WriteReportAsync(rows);

        lines[0].Should().Be("Rule,TitleKey,GroupSize,KeptTitle,KeptSourceUrl,KeptTypicalityScore,DroppedTitle,DroppedSourceUrl");
        lines.Should().HaveCount(3);
        lines[1].Should().Be("Title,pound cake,3,Pound Cake,,,Nana's Pound Cake,");
        lines[2].Should().Be("Title,pound cake,3,Pound Cake,,,Best Pound Cake,");
    }

    [Fact]
    public async Task Write_TitleWithCommaAndQuote_IsQuoted()
    {
        var rows = new[]
        {
            Row("Pound Cake", Pound, link: "www.example.com/a"),
            Row("Mom's \"Famous\", Pound Cake", Pound)
        };

        var lines = await WriteReportAsync(rows);

        lines[1].Should().EndWith(",\"Mom's \"\"Famous\"\", Pound Cake\",");
        lines[1].Should().Contain(",www.example.com/a,");
    }

    [Fact]
    public async Task Write_RepostDrop_CarriesDroppedTitleKeyAndNoScore()
    {
        var rows = new[]
        {
            Row("Million Dollar Pound Cake", Pound),
            Row("Cream Cheese Loaf", Pound)
        };

        var lines = await WriteReportAsync(rows);

        lines.Should().HaveCount(2);
        lines[1].Should().Be("Repost,cream cheese loaf,2,Million Dollar Pound Cake,,,Cream Cheese Loaf,");
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData("", "")]
    public void Quote_FollowsRfc4180(string value, string expected) =>
        DeduplicationReportWriter.Quote(value).Should().Be(expected);
}
