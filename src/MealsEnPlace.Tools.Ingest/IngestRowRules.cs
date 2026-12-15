namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Row-level rules that both ingest passes apply identically (MEP-075).
/// </summary>
internal static class IngestRowRules
{
    /// <summary>
    /// Cleans raw NER tokens with <see cref="NerTokenNormalizer"/>, dropping rejected ones.
    /// </summary>
    /// <param name="rawTokens">The row's raw NER tokens.</param>
    /// <param name="normalizedCount">Tokens whose value changed.</param>
    /// <param name="rejectedCount">Tokens dropped.</param>
    public static List<string> CleanNerTokens(
        IReadOnlyList<string> rawTokens,
        out int normalizedCount,
        out int rejectedCount)
    {
        var cleaned = new List<string>(rawTokens.Count);
        normalizedCount = 0;
        rejectedCount = 0;

        foreach (var rawToken in rawTokens)
        {
            var result = NerTokenNormalizer.Normalize(rawToken);
            if (result.IsRejected)
            {
                rejectedCount++;
                continue;
            }

            if (result.NormalizedValue != rawToken)
            {
                normalizedCount++;
            }

            cleaned.Add(result.NormalizedValue!);
        }

        return cleaned;
    }

    /// <summary>Counts the steps <c>InstructionProseFilter</c> keeps.</summary>
    public static int CountRetainedSteps(IReadOnlyList<string> directions)
    {
        var retained = 0;
        foreach (var step in directions)
        {
            if (Api.Common.InstructionProseFilter.Evaluate(step).Retained)
            {
                retained++;
            }
        }

        return retained;
    }

    /// <summary>
    /// A truncated URL is unusable (broken anchor, wrong host). Prefer dropping
    /// the link to storing a corrupted one the user might click.
    /// </summary>
    public static string? NullIfBlankOrOverLength(string value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) || value.Length > maxLength
            ? null
            : value;

    /// <summary>The link as stored, or null when unusable.</summary>
    public static string? UsableSourceUrl(string link) =>
        NullIfBlankOrOverLength(link, IngestConstants.RecipeSourceUrlMaxLength);
}
