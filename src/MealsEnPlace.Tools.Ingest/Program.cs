using MealsEnPlace.Api.Common;
using MealsEnPlace.Api.Infrastructure.Data;
using MealsEnPlace.Api.Models.Entities;
using MealsEnPlace.Tools.Ingest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// ── CLI parsing ───────────────────────────────────────────────────────────
IngestOptions? options;
try
{
    options = IngestOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    Console.Error.WriteLine();
    Console.Error.WriteLine(IngestOptions.UsageText);
    return IngestConstants.ExitCodeInvalidArguments;
}

if (options is null)
{
    Console.WriteLine(IngestOptions.UsageText);
    return IngestConstants.ExitCodeSuccess;
}

if (!File.Exists(options.CsvPath))
{
    Console.Error.WriteLine($"ERROR: CSV file not found: {options.CsvPath}");
    return IngestConstants.ExitCodeInvalidArguments;
}

if (options.DeduplicationReportPath is { } reportCheckPath
    && DeduplicationReportWriter.TryPrepare(reportCheckPath) is { } reportError)
{
    Console.Error.WriteLine($"ERROR: {reportError}");
    return IngestConstants.ExitCodeInvalidArguments;
}

// ── DI + config ───────────────────────────────────────────────────────────
var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddEnvironmentVariables()
    .Build();

var connectionString = configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine(
        "ERROR: ConnectionStrings:DefaultConnection is not configured. " +
        "Set it in appsettings.json or via the ConnectionStrings__DefaultConnection environment variable.");
    return IngestConstants.ExitCodeFatalError;
}

var services = new ServiceCollection();
services.AddDbContext<MealsEnPlaceDbContext>(opts => opts.UseNpgsql(connectionString));
await using var serviceProvider = services.BuildServiceProvider();

// ── Ingest run ────────────────────────────────────────────────────────────
Console.WriteLine(options.DryRun
    ? "Starting DRY RUN -- no database writes will occur."
    : "Starting LIVE ingest -- database writes enabled.");
Console.WriteLine($"Input: {options.CsvPath}");
if (options.MaxRows is { } max)
{
    Console.WriteLine($"Max rows cap: {max:N0}");
}
Console.WriteLine();

var summary = new IngestSummary();

using var scope = serviceProvider.CreateScope();
var dbContext = scope.ServiceProvider.GetRequiredService<MealsEnPlaceDbContext>();

// Ingest-mode EF tuning: we manage batching and change tracking manually,
// so let the context skip per-change detection overhead.
dbContext.ChangeTracker.AutoDetectChangesEnabled = false;

var unitOfMeasureResolver = await InMemoryUnitOfMeasureResolver.LoadAsync(dbContext);
var canonicalRegistry = await CanonicalIngredientRegistry.LoadAsync(dbContext);

// ── Pass 1: deduplication (MEP-075) ───────────────────────────────────────
// Reads every eligible row, writes nothing, and decides which rows pass 2 keeps.
bool[]? keptOrdinals = null;
if (options.Deduplicate)
{
    Console.WriteLine("Pass 1: measuring rows for deduplication...");
    var passResult = RecipeDeduplicationPass.Run(
        KaggleRowReader.Stream(options.CsvPath).Rows,
        unitOfMeasureResolver,
        captureReportDetails: options.DeduplicationReportPath is not null,
        onProgress: rowCount => Console.Write($"\rPass 1: read {rowCount:N0} rows..."));
    Console.WriteLine($"\rPass 1: read {passResult.RowCount:N0} rows. Dropping {passResult.Plan.Dropped.Count:N0}.");

    keptOrdinals = passResult.Plan.Kept;
    summary.DeduplicationRan = true;
    summary.DroppedAsDuplicateTitle = passResult.Plan.DroppedAsDuplicateTitle;
    summary.DroppedAsRepost = passResult.Plan.DroppedAsRepost;
    summary.UniqueTitleKeys = passResult.Plan.UniqueTitleKeys;

    if (options.DeduplicationReportPath is { } reportPath)
    {
        DeduplicationReportWriter.Write(reportPath, passResult);
        Console.WriteLine($"Deduplication report: {reportPath}");
    }

    Console.WriteLine("Pass 2: ingesting kept recipes...");
}

// Pass 2 re-streams the CSV; the selector skips rows pass 1 dropped and applies --max-rows.
var streamResult = KaggleRowReader.Stream(options.CsvPath);
var rowSelector = new KeptRowSelector(keptOrdinals, options.MaxRows);

var lastProgressAt = 0;
var batchRecipeCount = 0;

foreach (var row in rowSelector.Select(streamResult.Rows))
{
    // ── Canonical ingredients from NER ────────────────────────────────────
    // Upsert a canonical row per unique NER token. Order matters for later
    // "longest match wins" linkage.
    var cleanedNerTokens = IngestRowRules.CleanNerTokens(row.Ner, out var normalizedCount, out var rejectedCount);
    summary.NerTokensNormalized += normalizedCount;
    summary.NerTokensRejected += rejectedCount;

    foreach (var nerToken in cleanedNerTokens)
    {
        _ = canonicalRegistry.GetOrCreate(nerToken);
    }

    // ── Build the Recipe entity ───────────────────────────────────────────
    var retainedSteps = new List<string>();
    foreach (var step in row.Directions)
    {
        var proseResult = InstructionProseFilter.Evaluate(step);
        summary.RecordProseFilter(proseResult);
        if (proseResult.Retained)
        {
            retainedSteps.Add(step);
        }
    }

    var recipe = new Recipe
    {
        CuisineType = IngestConstants.DefaultCuisineType,
        Id = Guid.NewGuid(),
        Instructions = string.Join(IngestConstants.InstructionStepSeparator, retainedSteps),
        ServingCount = IngestConstants.DefaultServingCount,
        SourceUrl = IngestRowRules.UsableSourceUrl(row.Link),
        Title = Truncate(row.Title, IngestConstants.RecipeTitleMaxLength)
    };

    // ── RecipeIngredients per raw ingredient ──────────────────────────────
    var recipeContainerKeywords = new List<string>();
    var recipeContainerStatedSizes = new List<bool>();
    var recipeDeferredCount = 0;
    foreach (var rawIngredient in row.Ingredients)
    {
        summary.TotalIngredientsProcessed++;

        var classification = IngredientLineClassifier.Classify(rawIngredient, cleanedNerTokens, unitOfMeasureResolver);
        if (classification.Kind == IngredientLineKind.NoNerMatch)
        {
            summary.IngredientsWithoutNerMatch++;
            // No canonical linkage, no RecipeIngredient. The recipe still
            // imports; the ingredient is simply unrepresented in the
            // structured ingredient list.
            continue;
        }

        var canonicalId = canonicalRegistry.GetOrCreate(classification.BestNerToken!);

        if (classification.Kind == IngredientLineKind.Container)
        {
            summary.ContainerFlaggedIngredients++;
            recipeContainerKeywords.Add(classification.Container!.DetectedKeyword!);
            recipeContainerStatedSizes.Add(ContainerStatedSizeDetector.Detect(rawIngredient).HasStatedSize);
            recipe.RecipeIngredients.Add(new RecipeIngredient
            {
                CanonicalIngredientId = canonicalId,
                Id = Guid.NewGuid(),
                IsContainerResolved = false,
                Notes = Truncate(rawIngredient, IngestConstants.RecipeIngredientNotesMaxLength),
                Quantity = 0m,
                RecipeId = recipe.Id,
                UnitOfMeasureId = null
            });
            continue;
        }

        var resolution = classification.Resolution!;
        if (classification.Kind == IngredientLineKind.Junk)
        {
            // MEP-067: junk lines ("None", "-", "to", "or") carry no ingredient; drop them.
            summary.JunkIngredientLinesDropped++;
            continue;
        }

        if (classification.Kind == IngredientLineKind.ToTaste)
        {
            // MEP-067: to-taste seasoning is stored resolved with quantity 0 in "ea".
            summary.ToTasteIngredients++;
            recipe.RecipeIngredients.Add(new RecipeIngredient
            {
                CanonicalIngredientId = canonicalId,
                Id = Guid.NewGuid(),
                IsContainerResolved = true,
                Notes = Truncate(rawIngredient, IngestConstants.RecipeIngredientNotesMaxLength),
                Quantity = 0m,
                RecipeId = recipe.Id,
                UnitOfMeasureId = resolution.UnitOfMeasureId
            });
            continue;
        }

        if (classification.Kind == IngredientLineKind.Deferred)
        {
            // Pass 2 only: queue the unit token so the review queue sees each kept recipe once.
            unitOfMeasureResolver.RecordDeferral(rawIngredient, classification.BestNerToken!, resolution);
            summary.UnitOfMeasureDeferredToQueue++;
            recipeDeferredCount++;
            summary.RecordDeferredUnitToken(resolution.DeferredUnitToken);
            recipe.RecipeIngredients.Add(new RecipeIngredient
            {
                CanonicalIngredientId = canonicalId,
                Id = Guid.NewGuid(),
                IsContainerResolved = false,
                Notes = Truncate(rawIngredient, IngestConstants.RecipeIngredientNotesMaxLength),
                Quantity = resolution.Quantity,
                RecipeId = recipe.Id,
                UnitOfMeasureId = null
            });
        }
        else
        {
            summary.DeterministicallyResolvedIngredients++;
            summary.RecordResolvedUnitOfMeasureType(resolution.UnitOfMeasureType!.Value);
            recipe.RecipeIngredients.Add(new RecipeIngredient
            {
                CanonicalIngredientId = canonicalId,
                Id = Guid.NewGuid(),
                IsContainerResolved = true,
                Notes = null,
                Quantity = resolution.Quantity,
                RecipeId = recipe.Id,
                UnitOfMeasureId = resolution.UnitOfMeasureId
            });
        }
    }

    summary.RecordRecipeResolution(recipeContainerKeywords, recipeDeferredCount, recipeContainerStatedSizes);

    if (!options.DryRun)
    {
        dbContext.Recipes.Add(recipe);
    }

    summary.RecipesIngested++;
    batchRecipeCount++;

    // ── Batch flush ───────────────────────────────────────────────────────
    if (batchRecipeCount >= IngestConstants.RecipeBatchSize)
    {
        await FlushBatchAsync(dbContext, unitOfMeasureResolver, summary, options.DryRun);
        batchRecipeCount = 0;
    }

    if (summary.RecipesIngested - lastProgressAt >= IngestConstants.ProgressLoggingIntervalRecipes)
    {
        Console.Write($"\rProcessed {summary.RecipesIngested:N0} recipes...");
        lastProgressAt = summary.RecipesIngested;
    }
}

// Flush any trailing partial batch.
if (batchRecipeCount > 0)
{
    await FlushBatchAsync(dbContext, unitOfMeasureResolver, summary, options.DryRun);
}

// Backfill RecipeReferenceCount for all CanonicalIngredients in one UPDATE so the
// stored count is accurate after a bulk ingest.  The same SQL runs in the migration
// for any database that predates this column, and in CanonicalIngredientDedupRunner
// (MealsEnPlace.Tools.Dedup) after a fold pass.  If the SQL changes, update all three
// copies.  Skipped in dry-run mode because no RecipeIngredient rows were written.
if (!options.DryRun)
{
    await dbContext.Database.ExecuteSqlRawAsync(
        """
        UPDATE "CanonicalIngredients" c
        SET "RecipeReferenceCount" = s.cnt
        FROM (
            SELECT "CanonicalIngredientId", COUNT(*)::integer AS cnt
            FROM "RecipeIngredients"
            GROUP BY "CanonicalIngredientId"
        ) s
        WHERE s."CanonicalIngredientId" = c."Id"
        """);
    summary.RecipeReferenceCountBackfilled = true;
}

summary.StreamTerminatedByMaxRowsCap = rowSelector.StoppedByCap;
summary.CanonicalIngredientsCreated = canonicalRegistry.NewRowsCreated;
summary.StopTimer();

Console.WriteLine();
Console.WriteLine(summary.Format(options, streamResult.Counters));

if (options.DryRun)
{
    Console.WriteLine("NOTE: dry-run output. No Recipe, RecipeIngredient, or UnresolvedUnitOfMeasureToken rows were persisted.");
}

return IngestConstants.ExitCodeSuccess;

// ── Local functions ─────────────────────────────────────────────────────────

static string Truncate(string value, int maxLength) =>
    value.Length <= maxLength ? value : value[..maxLength];

static async Task FlushBatchAsync(
    MealsEnPlaceDbContext dbContext,
    InMemoryUnitOfMeasureResolver resolver,
    IngestSummary summary,
    bool dryRun)
{
    if (!dryRun)
    {
        dbContext.ChangeTracker.DetectChanges();
        await dbContext.SaveChangesAsync();
    }

    // Clear the tracker regardless of dry-run so memory does not grow across
    // batches. In dry-run mode this simply drops the in-memory entity graph.
    dbContext.ChangeTracker.Clear();
    resolver.ResetPerBatchState();
    summary.BatchesFlushed++;
}
