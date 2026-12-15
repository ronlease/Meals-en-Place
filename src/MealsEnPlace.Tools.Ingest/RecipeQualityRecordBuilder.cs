using System.Security.Cryptography;
using System.Text;
using MealsEnPlace.Tools.Common;

namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Pass 1 row measurer (MEP-075). Turns each <see cref="KaggleRow"/> into a compact
/// <see cref="RecipeQualityRecord"/> with no side effects: no database access, no
/// <c>CanonicalIngredient</c> creation, no summary tallies and no queued tokens.
/// Interns title keys and ingredient names so a record stays a few dozen bytes.
/// </summary>
internal sealed class RecipeQualityRecordBuilder
{
    /// <summary>Minimum non-empty ingredient lines for a row to carry a repost key.</summary>
    public const int RepostMinimumLineCount = 3;

    private readonly Dictionary<string, int> _nameIdByCleanedToken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ingredientNameIds = new(StringComparer.Ordinal);
    private readonly InMemoryUnitOfMeasureResolver _resolver;
    private readonly List<string> _sourceUrls = [];
    private readonly Dictionary<string, int> _titleKeyIds = new(StringComparer.Ordinal);
    private readonly List<string> _titleKeys = [];
    private readonly List<string> _titles = [];

    /// <param name="resolver">Resolver whose non-queueing path classifies lines.</param>
    /// <param name="captureReportDetails">Keep each row's title and link for the report.</param>
    public RecipeQualityRecordBuilder(InMemoryUnitOfMeasureResolver resolver, bool captureReportDetails)
    {
        _resolver = resolver;
        CaptureReportDetails = captureReportDetails;
    }

    /// <summary>True when titles and links are kept, one entry per built row.</summary>
    public bool CaptureReportDetails { get; }

    /// <summary>The raw link per built row. Empty unless <see cref="CaptureReportDetails"/>.</summary>
    public IReadOnlyList<string> SourceUrls => _sourceUrls;

    /// <summary>Title key strings indexed by <see cref="RecipeQualityRecord.TitleKeyId"/>.</summary>
    public IReadOnlyList<string> TitleKeys => _titleKeys;

    /// <summary>The raw title per built row. Empty unless <see cref="CaptureReportDetails"/>.</summary>
    public IReadOnlyList<string> Titles => _titles;

    /// <summary>Measures one row.</summary>
    public RecipeQualityRecord Build(KaggleRow row)
    {
        if (CaptureReportDetails)
        {
            _titles.Add(row.Title);
            _sourceUrls.Add(row.Link);
        }

        var cleanedNerTokens = IngestRowRules.CleanNerTokens(row.Ner, out _, out _);
        var (hasRepostKey, repostKey) = ComputeRepostKey(row.Ingredients);

        return new RecipeQualityRecord(
            InternTitleKey(RecipeTitleKeyNormalizer.Compute(row.Title)),
            InternIngredientNames(cleanedNerTokens),
            IsFullyResolved(row.Ingredients, cleanedNerTokens),
            IngestRowRules.CountRetainedSteps(row.Directions),
            IngestRowRules.UsableSourceUrl(row.Link) is not null,
            hasRepostKey,
            repostKey);
    }

    private static (bool HasKey, UInt128 Key) ComputeRepostKey(IReadOnlyList<string> ingredientLines)
    {
        var lines = new List<string>(ingredientLines.Count);
        foreach (var line in ingredientLines)
        {
            var normalized = NormalizeLine(line);
            if (normalized.Length > 0)
            {
                lines.Add(normalized);
            }
        }

        if (lines.Count < RepostMinimumLineCount)
        {
            return (false, default);
        }

        lines.Sort(StringComparer.Ordinal);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return (true, new UInt128(BitConverter.ToUInt64(hash, 8), BitConverter.ToUInt64(hash, 0)));
    }

    private int InternTitleKey(string titleKey)
    {
        if (titleKey.Length == 0)
        {
            return RecipeQualityRecord.NoTitleKey;
        }

        if (!_titleKeyIds.TryGetValue(titleKey, out var id))
        {
            id = _titleKeys.Count;
            _titleKeys.Add(titleKey);
            _titleKeyIds[titleKey] = id;
        }

        return id;
    }

    private int[] InternIngredientNames(IReadOnlyList<string> cleanedNerTokens)
    {
        var ids = new SortedSet<int>();
        foreach (var token in cleanedNerTokens)
        {
            // Memoized: about 146k distinct tokens across millions of rows.
            if (!_nameIdByCleanedToken.TryGetValue(token, out var id))
            {
                var name = CanonicalNameNormalizer.Default.Normalize(token);
                id = -1;
                if (name.Length > 0 && !_ingredientNameIds.TryGetValue(name, out id))
                {
                    id = _ingredientNameIds.Count;
                    _ingredientNameIds[name] = id;
                }

                _nameIdByCleanedToken[token] = id;
            }

            if (id < 0)
            {
                continue;
            }

            ids.Add(id);
        }

        return [.. ids];
    }

    private bool IsFullyResolved(IReadOnlyList<string> ingredientLines, IReadOnlyList<string> cleanedNerTokens)
    {
        foreach (var line in ingredientLines)
        {
            var classification = IngredientLineClassifier.Classify(line, cleanedNerTokens, _resolver);
            if (IngredientLineClassifier.BlocksResolution(classification.Kind))
            {
                return false;
            }
        }

        return true;
    }

    // Lowercase, collapse whitespace runs to one space, trim.
    private static string NormalizeLine(string line)
    {
        var builder = new StringBuilder(line.Length);
        var pendingSpace = false;
        foreach (var character in line.ToLowerInvariant())
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }
}
