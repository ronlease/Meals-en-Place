namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Compact pass 1 measurement of one CSV row (MEP-075). It holds no entity graph.
/// The row's ordinal is its index in the list of records.
/// </summary>
/// <param name="TitleKeyId">Interned MEP-074 title key id, or <see cref="NoTitleKey"/> for a blank key.</param>
/// <param name="IngredientNameIds">Sorted, distinct interned ids of the row's normalized ingredient names.</param>
/// <param name="IsFullyResolved">No container line and no deferred unit.</param>
/// <param name="RetainedStepCount">Instruction steps kept by <c>InstructionProseFilter</c>.</param>
/// <param name="HasUsableSourceUrl">The source link is non-blank and fits the column.</param>
/// <param name="HasRepostKey">The row has enough ingredient lines to be compared as a repost.</param>
/// <param name="RepostKey">128-bit hash of the sorted, normalized ingredient lines.</param>
internal readonly record struct RecipeQualityRecord(
    int TitleKeyId,
    int[] IngredientNameIds,
    bool IsFullyResolved,
    int RetainedStepCount,
    bool HasUsableSourceUrl,
    bool HasRepostKey,
    UInt128 RepostKey)
{
    /// <summary>Title key id of a row whose title key is blank. Such rows are never title-grouped.</summary>
    public const int NoTitleKey = -1;
}
