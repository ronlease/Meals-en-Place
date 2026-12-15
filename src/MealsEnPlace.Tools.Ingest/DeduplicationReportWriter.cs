using System.Text;

namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Writes the <c>--dedup-report</c> CSV (MEP-075): one RFC 4180 row per dropped recipe.
/// </summary>
internal static class DeduplicationReportWriter
{
    /// <summary>The header row.</summary>
    public const string Header =
        "Rule,TitleKey,GroupSize,KeptTitle,KeptSourceUrl,KeptTypicalityScore,DroppedTitle,DroppedSourceUrl";

    /// <summary>Writes the report to <paramref name="path"/>.</summary>
    /// <param name="path">Output file; overwritten.</param>
    /// <param name="result">Pass 1 output; the builder must have captured report details.</param>
    public static void Write(string path, RecipeDeduplicationPassResult result)
    {
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.NewLine = "\r\n";
        writer.WriteLine(Header);

        var builder = result.Builder;
        foreach (var drop in result.Plan.Dropped)
        {
            writer.WriteLine(string.Join(',',
                drop.Rule.ToString(),
                drop.TitleKeyId == RecipeQualityRecord.NoTitleKey ? string.Empty : Quote(builder.TitleKeys[drop.TitleKeyId]),
                drop.GroupSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Quote(builder.Titles[drop.KeptOrdinal]),
                Quote(builder.SourceUrls[drop.KeptOrdinal]),
                drop.KeptScore?.Format() ?? string.Empty,
                Quote(builder.Titles[drop.DroppedOrdinal]),
                Quote(builder.SourceUrls[drop.DroppedOrdinal])));
        }
    }

    /// <summary>
    /// Creates (or truncates) the report file so a bad path fails before pass 1.
    /// Returns an error message, or null on success.
    /// </summary>
    public static string? TryPrepare(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"cannot write --dedup-report file '{path}': {ex.Message}";
        }
    }

    /// <summary>Quotes a field when it holds a comma, quote or line break.</summary>
    public static string Quote(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) < 0
            ? value
            : $"\"{value.Replace("\"", "\"\"")}\"";
}
