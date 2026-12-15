namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// CLI-parsed options for an ingest run. Hand-rolled rather than pulling in a
/// CLI-parsing library because the surface is small and stable.
/// </summary>
internal sealed class IngestOptions
{
    /// <summary>Path to the downloaded Kaggle recipes_data.csv file.</summary>
    public required string CsvPath { get; init; }

    /// <summary>
    /// When false (<c>--no-dedup</c>), pass 1 is skipped and every eligible row is
    /// ingested (MEP-075). Default true.
    /// </summary>
    public bool Deduplicate { get; init; } = true;

    /// <summary>Optional path for the CSV listing every dropped recipe (<c>--dedup-report</c>).</summary>
    public string? DeduplicationReportPath { get; init; }

    /// <summary>
    /// When true, rows are read and measured but no database writes happen.
    /// Summary stats still print. Default false.
    /// </summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Optional cap on the number of rows processed (excluding skipped
    /// Recipes1M rows). Null means ingest every eligible row.
    /// </summary>
    public int? MaxRows { get; init; }

    /// <summary>
    /// Parses options from a raw argv array. Throws <see cref="ArgumentException"/>
    /// on unrecognized flags or missing required arguments. Returns null if
    /// --help was passed (caller should print usage and exit).
    /// </summary>
    public static IngestOptions? Parse(string[] args)
    {
        string? csvPath = null;
        var dryRun = false;
        int? maxRows = null;
        string? dedupReportPath = null;
        var deduplicate = true;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    return null;

                case "--csv":
                    if (i + 1 >= args.Length)
                    {
                        throw new ArgumentException("--csv requires a path argument");
                    }
                    csvPath = args[++i];
                    break;

                case "--dedup-report":
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException("--dedup-report requires a path argument");
                    }
                    dedupReportPath = args[++i];
                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "--no-dedup":
                    deduplicate = false;
                    break;

                case "--max-rows":
                    if (i + 1 >= args.Length)
                    {
                        throw new ArgumentException("--max-rows requires an integer argument");
                    }
                    if (!int.TryParse(args[++i], out var parsed) || parsed <= 0)
                    {
                        throw new ArgumentException($"--max-rows must be a positive integer, got '{args[i]}'");
                    }
                    maxRows = parsed;
                    break;

                default:
                    throw new ArgumentException($"Unrecognized argument: '{arg}'");
            }
        }

        if (string.IsNullOrWhiteSpace(csvPath))
        {
            throw new ArgumentException("--csv <path> is required");
        }

        if (!deduplicate && dedupReportPath is not null)
        {
            throw new ArgumentException("--dedup-report cannot be combined with --no-dedup");
        }

        return new IngestOptions
        {
            CsvPath = csvPath,
            DeduplicationReportPath = dedupReportPath,
            Deduplicate = deduplicate,
            DryRun = dryRun,
            MaxRows = maxRows
        };
    }

    public static string UsageText =>
        """
        MealsEnPlace.Tools.Ingest

        Ingests recipes from the Kaggle "Recipe Dataset (over 2M)" CSV into the
        local MealsEnPlace database. Rows with source='Recipes1M' are skipped
        automatically per the MEP-025 spike decision. A first pass keeps one
        recipe per title key and drops reposts (MEP-075) unless --no-dedup is set.

        USAGE
          MealsEnPlace.Tools.Ingest --csv <path> [--dry-run] [--max-rows N]
              [--no-dedup | --dedup-report <path>]

        OPTIONS
          --csv <path>       Path to recipes_data.csv on the local machine.
                             The dataset must be downloaded from Kaggle by the
                             user; it is never committed to this repository.
          --dry-run          Read and count rows but do not write to the database.
                             Useful for validating a CSV before committing to a
                             full ingest run.
          --max-rows N       Cap the number of ingested rows (excluding skipped
                             Recipes1M rows). Useful for smoke-testing. Pass 1
                             still reads every row; the cap counts saved recipes.
          --no-dedup         Skip the deduplication pass and ingest every row.
          --dedup-report <path>
                             Write a CSV listing every recipe dropped by the
                             deduplication pass. Cannot be combined with --no-dedup.
          --help, -h         Print this usage text.

        EXIT CODES
          0   Ingest completed, summary printed.
          1   Invalid arguments or CSV file not found.
          2   Ingest aborted due to a fatal error (connection failure, etc.).
        """;
}
