using System.Globalization;

namespace MealsEnPlace.Tools.Ingest;

/// <summary>Which grouping step dropped a recipe.</summary>
internal enum DeduplicationRule
{
    /// <summary>Same title key as a better recipe.</summary>
    Title,

    /// <summary>Same ingredient lines as a better recipe under another title.</summary>
    Repost
}

/// <summary>
/// An exact typicality score kept as a fraction so equal ingredient sets tie exactly.
/// </summary>
internal readonly record struct TypicalityScore(long Numerator, long Denominator) : IComparable<TypicalityScore>
{
    /// <summary>The score of a recipe with no ingredient names.</summary>
    public static TypicalityScore Zero => new(0, 1);

    /// <summary>Compares by cross-multiplication.</summary>
    public int CompareTo(TypicalityScore other) =>
        (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);

    /// <summary>Formats to 3 decimals, half up, invariant culture.</summary>
    public string Format()
    {
        var thousandths = (2 * Numerator * 1000 + Denominator) / (2 * Denominator);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{thousandths / 1000}.{thousandths % 1000:D3}");
    }
}

/// <summary>One recipe the plan drops.</summary>
/// <param name="Rule">The grouping step that dropped it.</param>
/// <param name="DroppedOrdinal">Row ordinal of the dropped recipe.</param>
/// <param name="KeptOrdinal">Row ordinal of the group's survivor.</param>
/// <param name="TitleKeyId">Title key id of the dropped recipe.</param>
/// <param name="GroupSize">Rows in the group the step compared.</param>
/// <param name="KeptScore">The survivor's typicality score; null when the group was too small or for reposts.</param>
internal sealed record DroppedRecipe(
    DeduplicationRule Rule,
    int DroppedOrdinal,
    int KeptOrdinal,
    int TitleKeyId,
    int GroupSize,
    TypicalityScore? KeptScore);

/// <summary>The outcome of planning.</summary>
/// <param name="Kept">Indexed by row ordinal; true for rows pass 2 should save.</param>
/// <param name="Dropped">Every dropped recipe, ordered by dropped ordinal.</param>
/// <param name="UniqueTitleKeys">Distinct non-empty title keys.</param>
/// <param name="DroppedAsDuplicateTitle">Rows dropped by the title step.</param>
/// <param name="DroppedAsRepost">Rows dropped by the repost step.</param>
internal sealed record DeduplicationPlan(
    bool[] Kept,
    IReadOnlyList<DroppedRecipe> Dropped,
    int UniqueTitleKeys,
    int DroppedAsDuplicateTitle,
    int DroppedAsRepost);

/// <summary>
/// Pure grouping and survivor selection for MEP-075. Step 1 keeps the best row per
/// title key; step 2 keeps the best row per repost key among the survivors and the
/// blank-title rows.
/// <para>
/// Title step quality order, best first: fully resolved; higher typicality (groups
/// of <see cref="TypicalityMinimumGroupSize"/> or more); more retained steps; usable
/// source URL; earlier row. Repost step order: fully resolved; larger title-key group
/// (so the recipe survives under its most common name); more retained steps; usable
/// source URL; earlier row. It skips typicality because scores from different title
/// groups are not comparable. Rows with a blank title key are never grouped in either step.
/// </para>
/// <para>
/// Typicality: with <c>c_i</c> the rows in a group containing name i, <c>N</c> the group
/// size, <c>T</c> the sum of every row's name count and <c>S</c> the sum of <c>c_i</c> over
/// the recipe's names R, <c>score = S / (N * |R| + T - S)</c>. That equals the share-based
/// definition in MEP-075 multiplied through by N.
/// </para>
/// </summary>
internal static class RecipeDeduplicationPlanner
{
    /// <summary>Title groups at least this large use typicality.</summary>
    public const int TypicalityMinimumGroupSize = 5;

    /// <summary>Plans the kept set for the records, whose index is the row ordinal.</summary>
    public static DeduplicationPlan Plan(IReadOnlyList<RecipeQualityRecord> records)
    {
        var kept = new bool[records.Count];
        var dropped = new List<DroppedRecipe>();

        var groupSizes = new int[records.Count];
        var uniqueTitleKeys = PlanTitleStep(records, kept, dropped, groupSizes);
        var droppedAsTitle = dropped.Count;

        PlanRepostStep(records, kept, dropped, groupSizes);
        var droppedAsRepost = dropped.Count - droppedAsTitle;
        RemapKeptOrdinals(dropped, droppedAsTitle);

        dropped.Sort((left, right) => left.DroppedOrdinal.CompareTo(right.DroppedOrdinal));
        return new DeduplicationPlan(kept, dropped, uniqueTitleKeys, droppedAsTitle, droppedAsRepost);
    }

    private static int PlanTitleStep(
        IReadOnlyList<RecipeQualityRecord> records,
        bool[] kept,
        List<DroppedRecipe> dropped,
        int[] groupSizes)
    {
        var keyed = new List<long>(records.Count);
        for (var ordinal = 0; ordinal < records.Count; ordinal++)
        {
            if (records[ordinal].TitleKeyId == RecipeQualityRecord.NoTitleKey)
            {
                // Blank title keys are never grouped, in either step.
                kept[ordinal] = true;
                continue;
            }

            keyed.Add(((long)records[ordinal].TitleKeyId << 32) | (uint)ordinal);
        }

        var sorted = keyed.ToArray();
        Array.Sort(sorted);

        var uniqueTitleKeys = 0;
        var start = 0;
        while (start < sorted.Length)
        {
            var titleKeyId = (int)(sorted[start] >> 32);
            var end = start;
            while (end < sorted.Length && (int)(sorted[end] >> 32) == titleKeyId)
            {
                end++;
            }

            var ordinals = new int[end - start];
            for (var index = start; index < end; index++)
            {
                ordinals[index - start] = (int)(sorted[index] & uint.MaxValue);
            }

            uniqueTitleKeys++;
            foreach (var ordinal in ordinals)
            {
                groupSizes[ordinal] = ordinals.Length;
            }

            ResolveTitleGroup(records, ordinals, titleKeyId, kept, dropped);
            start = end;
        }

        return uniqueTitleKeys;
    }

    private static void ResolveTitleGroup(
        IReadOnlyList<RecipeQualityRecord> records,
        int[] ordinals,
        int titleKeyId,
        bool[] kept,
        List<DroppedRecipe> dropped)
    {
        if (ordinals.Length == 1)
        {
            kept[ordinals[0]] = true;
            return;
        }

        TypicalityScore[]? scores = ordinals.Length >= TypicalityMinimumGroupSize
            ? ScoreGroup(records, ordinals)
            : null;

        var best = 0;
        for (var index = 1; index < ordinals.Length; index++)
        {
            if (IsBetter(records, ordinals[index], scores?[index], ordinals[best], scores?[best]))
            {
                best = index;
            }
        }

        kept[ordinals[best]] = true;
        TypicalityScore? keptScore = scores?[best];
        for (var index = 0; index < ordinals.Length; index++)
        {
            if (index != best)
            {
                dropped.Add(new DroppedRecipe(
                    DeduplicationRule.Title, ordinals[index], ordinals[best], titleKeyId, ordinals.Length, keptScore));
            }
        }
    }

    private static TypicalityScore[] ScoreGroup(IReadOnlyList<RecipeQualityRecord> records, int[] ordinals)
    {
        var rowsContaining = new Dictionary<int, long>();
        long totalNames = 0;
        foreach (var ordinal in ordinals)
        {
            var nameIds = records[ordinal].IngredientNameIds;
            totalNames += nameIds.Length;
            foreach (var nameId in nameIds)
            {
                rowsContaining[nameId] = rowsContaining.GetValueOrDefault(nameId) + 1;
            }
        }

        var groupSize = (long)ordinals.Length;
        var scores = new TypicalityScore[ordinals.Length];
        for (var index = 0; index < ordinals.Length; index++)
        {
            var nameIds = records[ordinals[index]].IngredientNameIds;
            if (nameIds.Length == 0)
            {
                scores[index] = TypicalityScore.Zero;
                continue;
            }

            long votes = 0;
            foreach (var nameId in nameIds)
            {
                votes += rowsContaining[nameId];
            }

            scores[index] = new TypicalityScore(votes, groupSize * nameIds.Length + totalNames - votes);
        }

        return scores;
    }

    private static void PlanRepostStep(
        IReadOnlyList<RecipeQualityRecord> records,
        bool[] kept,
        List<DroppedRecipe> dropped,
        int[] groupSizes)
    {
        var candidates = new List<(UInt128 Key, int Ordinal)>();
        for (var ordinal = 0; ordinal < records.Count; ordinal++)
        {
            if (kept[ordinal] && records[ordinal].HasRepostKey && records[ordinal].TitleKeyId != RecipeQualityRecord.NoTitleKey)
            {
                candidates.Add((records[ordinal].RepostKey, ordinal));
            }
        }

        candidates.Sort((left, right) =>
        {
            var byKey = left.Key.CompareTo(right.Key);
            return byKey != 0 ? byKey : left.Ordinal.CompareTo(right.Ordinal);
        });

        var start = 0;
        while (start < candidates.Count)
        {
            var end = start;
            while (end < candidates.Count && candidates[end].Key == candidates[start].Key)
            {
                end++;
            }

            if (end - start > 1)
            {
                ResolveRepostGroup(records, candidates, start, end, kept, dropped, groupSizes);
            }

            start = end;
        }
    }

    // A title survivor can lose the repost step. Point its title drops at the row that
    // finally survives, and clear the score, which belonged to the old survivor's group.
    private static void RemapKeptOrdinals(List<DroppedRecipe> dropped, int titleDropCount)
    {
        var repostWinnerByOrdinal = new Dictionary<int, int>();
        for (var index = titleDropCount; index < dropped.Count; index++)
        {
            repostWinnerByOrdinal[dropped[index].DroppedOrdinal] = dropped[index].KeptOrdinal;
        }

        if (repostWinnerByOrdinal.Count == 0)
        {
            return;
        }

        for (var index = 0; index < titleDropCount; index++)
        {
            if (repostWinnerByOrdinal.TryGetValue(dropped[index].KeptOrdinal, out var winner))
            {
                dropped[index] = dropped[index] with { KeptOrdinal = winner, KeptScore = null };
            }
        }
    }

    private static void ResolveRepostGroup(
        IReadOnlyList<RecipeQualityRecord> records,
        List<(UInt128 Key, int Ordinal)> candidates,
        int start,
        int end,
        bool[] kept,
        List<DroppedRecipe> dropped,
        int[] groupSizes)
    {
        var best = start;
        for (var index = start + 1; index < end; index++)
        {
            if (IsBetter(
                records,
                candidates[index].Ordinal,
                null,
                candidates[best].Ordinal,
                null,
                groupSizes[candidates[index].Ordinal],
                groupSizes[candidates[best].Ordinal]))
            {
                best = index;
            }
        }

        for (var index = start; index < end; index++)
        {
            if (index == best)
            {
                continue;
            }

            var ordinal = candidates[index].Ordinal;
            kept[ordinal] = false;
            dropped.Add(new DroppedRecipe(
                DeduplicationRule.Repost, ordinal, candidates[best].Ordinal, records[ordinal].TitleKeyId, end - start, null));
        }
    }

    // True when the candidate beats the current best. Ordinals ascend through every
    // scan, so an exact tie never replaces the earlier row.
    private static bool IsBetter(
        IReadOnlyList<RecipeQualityRecord> records,
        int candidate,
        TypicalityScore? candidateScore,
        int best,
        TypicalityScore? bestScore,
        int candidateGroupSize = 0,
        int bestGroupSize = 0)
    {
        var left = records[candidate];
        var right = records[best];

        if (left.IsFullyResolved != right.IsFullyResolved)
        {
            return left.IsFullyResolved;
        }

        // Equal in the title step; the repost step prefers the more common name.
        if (candidateGroupSize != bestGroupSize)
        {
            return candidateGroupSize > bestGroupSize;
        }

        if (candidateScore is { } leftScore && bestScore is { } rightScore)
        {
            var byScore = leftScore.CompareTo(rightScore);
            if (byScore != 0)
            {
                return byScore > 0;
            }
        }

        if (left.RetainedStepCount != right.RetainedStepCount)
        {
            return left.RetainedStepCount > right.RetainedStepCount;
        }

        if (left.HasUsableSourceUrl != right.HasUsableSourceUrl)
        {
            return left.HasUsableSourceUrl;
        }

        return candidate < best;
    }
}
