# MealsEnPlace.Tools.Ingest

Offline console tool that imports recipes from the Kaggle "Recipe Dataset (over 2M)" CSV into the local Meals en Place database. Built for the MEP-026 bulk-ingest story.

## Usage

```bash
MealsEnPlace.Tools.Ingest --csv <path> [--dry-run] [--max-rows N] [--no-dedup | --dedup-report <path>]
```

### Arguments

- `--csv <path>` — Path to `recipes_data.csv` on the local machine. The dataset must be downloaded from Kaggle by the user under the dataset's CC BY-NC-SA 4.0 terms; it is never committed to this repository.
- `--dry-run` — Read and count rows but do not write to the database. Useful for validating a CSV and estimating a full ingest before committing to it.
- `--max-rows N` — Cap the number of ingested rows (excluding skipped Recipes1M rows). Useful for smoke-testing. Pass 1 still reads every row; the cap counts recipes saved in pass 2, and rows pass 1 dropped never count.
- `--no-dedup` — Skip the deduplication pass (MEP-075) and ingest every row. The summary omits the Deduplication block.
- `--dedup-report <path>` — Write a CSV listing every dropped recipe. Fails with `--dedup-report requires a path argument` when no path follows, and cannot be combined with `--no-dedup`.

### Dataset acquisition

Each user obtains their own copy of the dataset from Kaggle:

> https://www.kaggle.com/datasets/wilmerarltstrmberg/recipe-dataset-over-2m

Download the archive, extract `recipes_data.csv`, and pass its path to the tool via `--csv`.

The tool automatically skips rows whose `source` column equals `Recipes1M`, per the MEP-025 decision to respect MIT's access restriction on the underlying Recipe1M+ subset. Expect ~26% of rows (≈588k of 2.23M) to be filtered out on this basis.

## Behavior

- **Streams the CSV** row-by-row using CsvHelper. The full 2.31 GB file is never loaded into memory.
- **Scrubs NUL bytes** from every string as it leaves the reader so Postgres text columns never see `\0` (MEP-026 hotfix; Kaggle rows deep in the dump carry embedded NULs).
- **Parses ingredient / directions / NER arrays** as JSON. Malformed rows are counted and skipped, not fatal.
- **Detects container references** (can, jar, box, etc.) via `ContainerReferenceDetector` and persists them as unresolved `RecipeIngredient` rows with the original text in `Notes`.
- **Resolves units of measure deterministically** through `InMemoryUnitOfMeasureResolver` — the tool preloads `UnitOfMeasure` and `UnitOfMeasureAlias` into memory so per-ingredient resolution is O(1). Unresolved tokens go to the `UnresolvedUnitOfMeasureToken` review queue instead of invoking Claude, preserving quota.
- **Extracts the unit from the leading word(s) of the measure remainder** (MEP-063) via `UnitOfMeasureTokenParser.ParseWithIngredientContext`. The parser yields ordered unit-token candidates (e.g. "heaping tablespoons sugar" tries "heaping tablespoons", then "tablespoons") that are looked up against units and aliases; the whole rest of the line is no longer treated as the unit.
- **Applies the count-noun rule**: a quantity falls back to `ea` only when the remaining text is the ingredient noun itself (e.g. "2 eggs" for ingredient "egg"). Anything else with no unit match is deferred to the review queue under the parser's deferral token rather than silently stored as a count.
- **Parses ranges and mixed numbers** (MEP-067): "1-1/2 cups" is 1.5 cup, and a range such as "2-3 tbsp" keeps the lower bound (2 tbsp). Range fragments such as "-1/2" no longer reach the review queue as unit tokens.
- **Drops junk lines** (MEP-067): a line that is only "None", "-", "to" or "or" is not an ingredient quantity. No `RecipeIngredient` row is written, nothing is queued, and the summary counts it under "Junk lines dropped".
- **Skips size descriptors** (MEP-067): "large", "small" and "medium" are skipped before the unit word, so "2 large cloves garlic" is 2 `ea` and "1 large can tomatoes" is still caught as a container. The count fallback is lenient: "2 large handfuls spinach" also resolves to 2 `ea` because a size descriptor was skipped.
- **Stores to-taste lines** (MEP-067): "salt", "salt and pepper", "salt to taste" and similar are stored as a resolved `RecipeIngredient` with quantity 0 in `ea` and the original line in `Notes`. They count under "To-taste" in the summary, not as deterministic resolutions, and never reach the queue.
- **Resolves quantity-less pinch and dash lines** (MEP-067): "pinch of salt" and "dash of salt" are 1 `pinch`; "dash of pepper", "dash of black pepper" and "pinch of red pepper" are 1 `dash` (pepper wins). Explicit quantities ("2 dash hot sauce") are unchanged and these tokens never reach the queue.
- **Resolves gallons** (MEP-067): "gal.", "gal", "gals" and "gallon(s)" resolve to the seeded `gal` unit (3785.41 ml).
- **Converts butter and margarine sticks to grams** (MEP-067): "2 sticks butter" is 226 g (113 g per US stick) before unit and alias lookup; "1 stick cinnamon" stays 1 `ea`.
- **Recognizes more container words** (MEP-067), including "pkg.", "package" and "packages", before unit parsing. Known false positive, tracked as a follow-up: "prepared according to pkg. directions" is flagged as a container reference although it names no package quantity.
- **Measures recipe-stated container sizes (diagnostic only)** (MEP-067): `ContainerStatedSizeDetector` checks whether a container-flagged line states its own net size right next to the container word ("1 (14.5 oz) can", "1 8-oz. pkg", "1 can (15 oz.)"; ranges count, lower bound noted). The Recipes block of the summary prints how many container rows state a size (overall and per keyword) and, hypothetically, how many recipes blocked only by containers would be fully resolved if stated sizes counted as declared. It changes no ingest or resolution behavior; whether to treat a recipe-stated size as declared is a separate decision.
- **Reports resolution detail in the summary**: a "Resolved by unit of measure type" block (Count / Volume / Weight, with percentages; Arbitrary is shown too) and a "Top 25 deferred unit tokens" list ranked by count. Both tallies are computed in `--dry-run` as well, so the distribution can be checked before any database write. The summary also prints the estimated fully-resolved recipe share (recipes with no deferred and no container-flagged ingredient, out of all ingested) and the MEP-067 re-ingest gate line.
- **Normalizes NER tokens** via `NerTokenNormalizer` before any canonical lookup or creation. Rules (applied in order): trim; strip leading/trailing non-[letter/digit/apostrophe] characters; collapse internal whitespace; repeatedly strip trailing stopwords (a, an, the, and, or, of, for, with, to, add, plus); reject if empty; reject if no letter; reject if all words are stopwords. Tokens that differ from their original after normalization are counted as "NER tokens normalized"; tokens rejected by any rule are counted as "NER tokens rejected" and produce no `CanonicalIngredient` row.
- **Upserts canonical ingredients** from the NER column via `CanonicalIngredientRegistry`. Each unique NER token becomes a `CanonicalIngredient` row; raw ingredient strings link to the longest NER token they contain.
- **Truncates over-length strings** at the EF-configured column caps before writing (recipe title, source URL, ingredient notes, unresolved-token sample columns). Over-length source URLs are dropped to null rather than truncated, since a truncated URL is worse than none.
- **Applies `InstructionProseFilter`** to directions. Steps with first-person pronouns or >40 words after parenthetical stripping are dropped.
- **Batches writes** in groups of 100 recipes (`IngestConstants.RecipeBatchSize`) with explicit `ChangeTracker.Clear()` between flushes so the EF working set stays bounded. Pass 1 separately holds one compact record per eligible row (interned ids, a 128-bit hash and a few flags) for the whole run.
- **Backfills `RecipeReferenceCount`** at end-of-run via a single `UPDATE … FROM (SELECT … GROUP BY …)` statement so the denormalized autocomplete ranking column reflects the full ingested dataset without per-row overhead during the batch loop.

## Resetting and re-ingesting

> **WARNING: this is a destructive, irreversible operation.** `docker compose down -v` deletes
> the `pgdata` volume and **all data** — inventory items, user-created ingredients, recipes,
> meal plans, and everything else. It cannot be undone.
>
> **Do not run the ingest tool twice against the same database without a reset first.** The tool
> does not detect previously imported recipes: running it twice duplicates every recipe in the
> catalog and doubles every ingredient reference count. Canonical ingredients themselves are
> deduplicated by name, so the duplicates are invisible until you notice every recipe twice.

Reasons to reset and re-ingest include a change to the ingest pipeline that alters stored rows. MEP-063 (unit-of-measure parsing fix: the old resolver stored `ea` for any leftover text, producing wrong units such as "2 tablespoons" as count) is one: rows ingested before it carry incorrect `UnitOfMeasureId` values and must be rebuilt. MEP-067 (count and measure aliases, pinch and dash units, junk and to-taste handling, range parsing, butter sticks, more container words) is another: it changes how roughly a fifth of ingredient rows are stored, so it requires a reset and re-ingest, which wipes inventory items, user-created ingredients and meal plans. Batch it with any other pending ingest-altering stories.

**MEP-067 gate:** the summary ends its deferred-token block with `Re-ingest gate (MEP-067): PASS` or `FAIL: <tokens>`. It fails when any of stick, sticks, slices, cloves, pinch, bunch, dash, to, or, None, "-", "-1/2", "-2", "-3", large, small or medium appears (case-insensitive) in the top 25 deferred tokens. Do not start the full re-ingest on a FAIL. The exit code is unchanged; the line is advisory output you must read.

**Dry-run gate:** always run step 3 first and review the "Resolved by unit of measure type" and "Top 25 deferred unit tokens" blocks. Count should no longer dominate, and common units (cup, tbsp, tsp, oz, lb, g) should appear under Volume / Weight. Do not run the live ingest until the dry-run distribution looks right.

**Success query (MEP-067):** after the live re-ingest, measure the fully-resolved recipe share. A recipe is fully resolved when none of its ingredient rows has a NULL `UnitOfMeasureId` (deferred or container-flagged). The target is at least 60 percent. The dry-run summary prints the same estimate under "Recipes", together with a blocker breakdown: the recipes that are not fully resolved are split into mutually exclusive buckets (blocked only by container-flagged ingredients, only by deferred ingredients, or by both; the four buckets sum to the ingested total), followed by the top 15 container keywords, counted once per recipe for recipes blocked only by containers and once per ingredient row across all container-flagged rows.

```sql
SELECT
  COUNT(*) FILTER (WHERE NOT EXISTS (
    SELECT 1 FROM "RecipeIngredients" ri
    WHERE ri."RecipeId" = r."Id" AND ri."UnitOfMeasureId" IS NULL)) AS fully_resolved,
  COUNT(*) AS total,
  ROUND(100.0 * COUNT(*) FILTER (WHERE NOT EXISTS (
    SELECT 1 FROM "RecipeIngredients" ri
    WHERE ri."RecipeId" = r."Id" AND ri."UnitOfMeasureId" IS NULL)) / COUNT(*), 1) AS percent_resolved
FROM "Recipes" r;
```

Run the following commands from the repository root:

```bash
# 1. Drop and recreate the database
docker compose down -v && docker compose up -d

# 2. Apply migrations
dotnet ef database update --project src/MealsEnPlace.Api

# 3. Dry-run first to confirm the ingest looks correct
dotnet run --project src/MealsEnPlace.Tools.Ingest -- --csv src/MealsEnPlace.Tools.Ingest/data/recipes_data.csv --dry-run

# 4. Run the full ingest (takes ~40 minutes on a mid-range desktop)
dotnet run --project src/MealsEnPlace.Tools.Ingest -- --csv src/MealsEnPlace.Tools.Ingest/data/recipes_data.csv

# 5. Fold morphological duplicates (dry-run first, then apply).
#    The ingest creates one CanonicalIngredient per distinct NER token; the
#    dedup pass folds plural and prep-modifier variants into a single survivor
#    so "onion", "chopped onion", and "diced onions" map to one canonical (MEP-038).
#    Both tools recompute RecipeReferenceCount at the end so the autocomplete
#    search ranking is correct after each step.
dotnet run --project src/MealsEnPlace.Tools.Dedup -- --dry-run
dotnet run --project src/MealsEnPlace.Tools.Dedup
```

After the live ingest, verify the distribution in the database:

```sql
SELECT u."UnitOfMeasureType", COUNT(*) AS ingredient_count
FROM "RecipeIngredients" ri
LEFT JOIN "UnitsOfMeasure" u ON u."Id" = ri."UnitOfMeasureId"
GROUP BY u."UnitOfMeasureType"
ORDER BY ingredient_count DESC;
```

`NULL` rows are container-flagged or deferred ingredients awaiting resolution.

`dotnet ef database update` applies all migrations so seed data (units of measure, seasonality
windows, etc.) lands before the ingest begins. The ingest tool is only run **once** per clean
database.

## Deduplication (MEP-075)

The ingest runs in two passes. Pass 1 reads every eligible row (Recipes1M and malformed rows are skipped as before) and writes nothing. Pass 2 is the ingest loop and skips every row pass 1 dropped. A row is identified by its ordinal among the rows `KaggleRowReader` yields, which both passes reproduce. Pass 1 holds one compact record per row (interned title key and ingredient names, a 128-bit repost hash, a few flags), not an entity graph. Pass 1 progress prints every 100,000 rows.

Pass 1 has no side effects: no `CanonicalIngredient` rows, no queued unit tokens and no summary tallies for NER, prose filtering or resolution. Those stay pass 2 only, so they describe the recipes that were kept and the review queue sees each kept recipe once. `IngredientLineClassifier` decides each ingredient line for both passes, so "fully resolved" in pass 1 means exactly "no container line and no deferred unit" in pass 2.

### Rules

1. Keep the best row for each non-empty title key (`RecipeTitleKeyNormalizer`). Rows with a blank key are never title-grouped.
2. Among the title-step survivors, rows with the same repost key keep only the best. The repost key is the 128-bit SHA-256 prefix of the row's ingredient lines, lowercased, whitespace collapsed and trimmed, sorted and joined with newlines. A row needs at least 3 non-empty lines to have one.

Quality order inside a title group, best first:

1. Fully resolved (no container or deferred-unit ingredient).
2. Higher typicality score, only in groups of 5 or more rows.
3. More instruction steps kept by `InstructionProseFilter`.
4. Usable source URL (non-blank and within the column cap).
5. Earlier CSV row.

Inside a repost group the order is: fully resolved, larger title-key group (so the recipe survives under its most common name), more kept steps, usable URL, earlier row. It skips typicality, because scores from different title groups are not comparable.

Rows with a blank title key are never grouped, in either step, so they are always kept.

### Typicality

Ingredient names are the row's NER tokens after `NerTokenNormalizer`, then `CanonicalNameNormalizer`, deduplicated, so "onions" and "chopped onion" are one name. Every row in the group votes, resolved or not. With `c_i` the rows in the group that contain name `i`, `N` the group size, `T` the sum of every row's name count and `S` the sum of `c_i` over the recipe's names `R`:

`score(R) = S / (N * |R| + T - S)`

This equals the MEP-075 share formula multiplied through by `N`. The score is kept as an integer fraction and compared by cross-multiplication, so equal ingredient sets tie exactly. A recipe with no names scores 0. The report prints 3 decimals, and leaves the column empty for groups under 5 and for reposts.

### Report columns

`--dedup-report` writes one RFC 4180 row per dropped recipe, ordered by the dropped row's position in the CSV: `Rule`, `TitleKey`, `GroupSize`, `KeptTitle`, `KeptSourceUrl`, `KeptTypicalityScore`, `DroppedTitle`, `DroppedSourceUrl`. `Rule` is `Title` or `Repost`. For `Repost` rows, `TitleKey` is the dropped row's title key and `GroupSize` is the repost group size. For `Title` rows, `KeptTitle` and `KeptSourceUrl` always name a row that is saved: when a title survivor itself loses the repost step, they follow it to the final survivor and `KeptTypicalityScore` is left empty. The file is UTF-8 with a byte order mark so Excel shows accented titles, and the path is checked before pass 1 starts (a bad path exits 1). Titles and links are held in memory only when the option is set.

### Workflow

1. Dry run with a report: `dotnet run --project src/MealsEnPlace.Tools.Ingest -- --csv <path> --dry-run --dedup-report dedup-report.csv`.
2. Review the report and the three Deduplication counts in the summary (`Unique title keys`, `Dropped as duplicate title`, `Dropped as repost`).
3. Delete the imported recipes (see "Resetting and re-ingesting"). The ingest does not check incoming rows against recipes already in the database.
4. Run live: the same command without `--dry-run` and `--dedup-report`.

Ingredient synonyms (shortening and margarine, cake flour and flour) still split the typicality vote. MEP-057 and MEP-058 address that.

## Recipe title key

`RecipeTitleKeyNormalizer.Compute(title)` returns a grouping key for a recipe title (MEP-074). It lowercases, normalizes punctuation, drops a trailing `recipe`, strips leading filler words (`best`, `easy`, `grandma`, `old fashioned`) and unprotected possessives (`Nana's`), then singularizes the last token only. Protected possessives such as `devil's` and `shepherd's` stay. The key is never displayed. The deduplication pass groups rows by it (see Deduplication).

## Performance

A full ingest reads the 2.23M-row CSV twice (filtering out the 588k Recipes1M rows, ~1.64M eligible rows). Pass 1 measures every eligible row and writes nothing. Pass 2 saves only the kept recipes, about 775k after deduplication, so it writes roughly half of what the pre-MEP-075 ingest did. A full dry run with `--dedup-report` (both passes, no database writes) takes about 8 minutes and keeps 775,401 recipes from 776,247 unique title keys. See the dry-run summary for exact counts. The live-ingest numbers below predate deduplication (~1.64M recipes, ~14M recipe ingredients, ~146k canonical ingredients in roughly 40 minutes against local Postgres 16). In pass 2 the dominant cost is `SaveChangesAsync` batching; CSV parsing and in-memory resolution are not the bottleneck.

## Connection string

The tool reads `ConnectionStrings:DefaultConnection` from `appsettings.json`, with `ConnectionStrings__DefaultConnection` as the environment-variable override. The committed default targets the local Docker Compose Postgres on port 5433.

## Files

- `Program.cs` — orchestration entry point (top-level statements, batch loop, flush logic)
- `IngestOptions.cs` — CLI argument parsing
- `IngestConstants.cs` — batch size, progress interval, column caps, default FK values
- `KaggleRow.cs` / `KaggleRowReader.cs` — streaming CSV reader + row DTO (NUL scrubbing lives here)
- `IngestSummary.cs` — running counters and final summary formatter
- `CanonicalIngredientRegistry.cs` — in-memory dedup + upsert for `CanonicalIngredient` rows from NER tokens, plus longest-substring NER-to-ingredient linker
- `InMemoryUnitOfMeasureResolver.cs` — pre-loaded unit-of-measure / alias lookup with deferred-queue upsert on miss
- `IngestUnitOfMeasureResolution.cs` — result DTO for the resolver
- `RecipeTitleKeyNormalizer.cs` — recipe title grouping key for dedup (MEP-074)
- `RecipeDeduplicationPass.cs` — pass 1 driver: streams rows, builds records, plans
- `RecipeQualityRecord.cs` / `RecipeQualityRecordBuilder.cs` — compact per-row pass 1 measurement and its side-effect-free builder
- `RecipeDeduplicationPlanner.cs` — pure grouping, typicality and survivor selection; `TypicalityScore` fraction
- `IngredientLineClassifier.cs` — the per-line decision both passes share
- `IngestRowRules.cs` — NER cleaning, retained-step count and usable-URL rule shared by both passes
- `KeptRowSelector.cs` — pass 2 row filter and `--max-rows` cap
- `DeduplicationReportWriter.cs` — `--dedup-report` CSV

`CanonicalNameNormalizer` comes from `MealsEnPlace.Tools.Common`.

`ContainerReferenceDetector` and `InstructionProseFilter` are reused from `MealsEnPlace.Api.Common` rather than duplicated here.
