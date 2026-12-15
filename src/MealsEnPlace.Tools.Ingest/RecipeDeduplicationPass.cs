namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Pass 1 of the ingest (MEP-075): streams every eligible row, measures it with
/// <see cref="RecipeQualityRecordBuilder"/> and plans which rows pass 2 keeps. It
/// writes nothing to the database. Row identity is the ordinal among the rows
/// <see cref="KaggleRowReader"/> yields, which pass 2 reproduces by reading the
/// same CSV the same way.
/// </summary>
internal static class RecipeDeduplicationPass
{
    /// <summary>
    /// Reads <paramref name="rows"/> and returns the plan plus the builder that
    /// holds title keys, titles and links for the report.
    /// </summary>
    /// <param name="rows">Eligible rows in CSV order.</param>
    /// <param name="resolver">Resolver used only through its non-queueing path.</param>
    /// <param name="captureReportDetails">Keep titles and links for the report.</param>
    /// <param name="onProgress">Called with the row count at each progress interval.</param>
    public static RecipeDeduplicationPassResult Run(
        IEnumerable<KaggleRow> rows,
        InMemoryUnitOfMeasureResolver resolver,
        bool captureReportDetails,
        Action<int>? onProgress = null)
    {
        var builder = new RecipeQualityRecordBuilder(resolver, captureReportDetails);
        var records = new List<RecipeQualityRecord>();

        foreach (var row in rows)
        {
            records.Add(builder.Build(row));
            if (onProgress is not null && records.Count % IngestConstants.DeduplicationProgressIntervalRows == 0)
            {
                onProgress(records.Count);
            }
        }

        return new RecipeDeduplicationPassResult(RecipeDeduplicationPlanner.Plan(records), builder, records.Count);
    }
}

/// <summary>The output of pass 1.</summary>
/// <param name="Plan">The kept set, dropped list and counts.</param>
/// <param name="Builder">Holds title keys, titles and links for the report.</param>
/// <param name="RowCount">Rows measured.</param>
internal sealed record RecipeDeduplicationPassResult(
    DeduplicationPlan Plan,
    RecipeQualityRecordBuilder Builder,
    int RowCount);
