namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Pass 2 row filter (MEP-075). Yields only the rows pass 1 kept, identifying a row
/// by its ordinal among the rows the reader yields, and stops once
/// <c>--max-rows</c> recipes have been yielded. Skipped rows never count toward the cap.
/// Throws <see cref="InvalidOperationException"/> when the CSV yields more or fewer rows than pass 1 saw.
/// </summary>
internal sealed class KeptRowSelector
{
    private readonly bool[]? _kept;
    private readonly int? _maxRecipes;

    /// <param name="kept">Kept flags by ordinal; null keeps every row (<c>--no-dedup</c>).</param>
    /// <param name="maxRecipes">Cap on yielded rows; null for none.</param>
    public KeptRowSelector(bool[]? kept, int? maxRecipes)
    {
        _kept = kept;
        _maxRecipes = maxRecipes;
    }

    /// <summary>True once enumeration stopped early because the cap was reached.</summary>
    public bool StoppedByCap { get; private set; }

    /// <summary>Filters <paramref name="rows"/>.</summary>
    public IEnumerable<KaggleRow> Select(IEnumerable<KaggleRow> rows)
    {
        var ordinal = 0;
        var yielded = 0;
        foreach (var row in rows)
        {
            if (_maxRecipes is { } cap && yielded >= cap)
            {
                StoppedByCap = true;
                yield break;
            }

            if (_kept is not null && ordinal >= _kept.Length)
            {
                throw ChangedBetweenPasses();
            }

            var isKept = _kept is null || _kept[ordinal];
            ordinal++;
            if (!isKept)
            {
                continue;
            }

            yielded++;
            yield return row;
        }

        if (_kept is not null && ordinal < _kept.Length)
        {
            throw ChangedBetweenPasses();
        }
    }

    private static InvalidOperationException ChangedBetweenPasses() =>
        new("The CSV changed between pass 1 and pass 2: the row counts differ. Re-run the ingest.");
}
