using MealsEnPlace.Api.Infrastructure.Data;
using MealsEnPlace.Api.Infrastructure.Data.Configurations;
using MealsEnPlace.Api.Models.Entities;
using MealsEnPlace.Tools.Ingest;
using Microsoft.EntityFrameworkCore;

namespace MealsEnPlace.Unit.Tools.Ingest;

/// <summary>
/// Builds a real <see cref="InMemoryUnitOfMeasureResolver"/> over a minimal seeded
/// in-memory database, and builds rows for the MEP-075 scenarios.
/// </summary>
internal sealed class DeduplicationTestSupport : IDisposable
{
    private DeduplicationTestSupport(MealsEnPlaceDbContext dbContext, InMemoryUnitOfMeasureResolver resolver)
    {
        DbContext = dbContext;
        Resolver = resolver;
    }

    public MealsEnPlaceDbContext DbContext { get; }

    public InMemoryUnitOfMeasureResolver Resolver { get; }

    public static async Task<DeduplicationTestSupport> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<MealsEnPlaceDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var dbContext = new MealsEnPlaceDbContext(options);

        dbContext.UnitsOfMeasure.AddRange(
            new UnitOfMeasure
            {
                Abbreviation = "ea",
                ConversionFactor = 1.0m,
                Id = UnitOfMeasureConfiguration.EachId,
                Name = "Each",
                UnitOfMeasureType = UnitOfMeasureType.Count
            },
            new UnitOfMeasure
            {
                Abbreviation = "cup",
                BaseUnitOfMeasureId = UnitOfMeasureConfiguration.MlId,
                ConversionFactor = 236.588m,
                Id = UnitOfMeasureConfiguration.CupId,
                Name = "Cup",
                UnitOfMeasureType = UnitOfMeasureType.Volume
            },
            new UnitOfMeasure
            {
                Abbreviation = "g",
                ConversionFactor = 1.0m,
                Id = UnitOfMeasureConfiguration.GramId,
                Name = "Gram",
                UnitOfMeasureType = UnitOfMeasureType.Weight
            },
            new UnitOfMeasure
            {
                Abbreviation = "ml",
                ConversionFactor = 1.0m,
                Id = UnitOfMeasureConfiguration.MlId,
                Name = "Milliliter",
                UnitOfMeasureType = UnitOfMeasureType.Volume
            });
        dbContext.UnitOfMeasureAliases.Add(new UnitOfMeasureAlias
        {
            Alias = "c.",
            CreatedAt = DateTime.UtcNow,
            Id = Guid.NewGuid(),
            UnitOfMeasureId = UnitOfMeasureConfiguration.CupId
        });
        await dbContext.SaveChangesAsync();

        var resolver = await InMemoryUnitOfMeasureResolver.LoadAsync(dbContext);
        return new DeduplicationTestSupport(dbContext, resolver);
    }

    /// <summary>
    /// A row whose ingredient lines are "1 c. {name}" per NER token, so every line resolves.
    /// </summary>
    public static KaggleRow Row(
        string title,
        string[] ner,
        int stepCount = 2,
        string link = "",
        string[]? ingredients = null) =>
        new()
        {
            Directions = Enumerable.Range(1, stepCount).Select(index => $"Mix the batter well, step {index}.").ToList(),
            Ingredients = ingredients ?? [.. ner.Select(name => $"1 c. {name}")],
            Link = link,
            Ner = ner,
            Site = "www.example.com",
            Source = "Gathered",
            Title = title
        };

    /// <summary>Runs pass 1 and returns the number of recipes pass 2 would save.</summary>
    public RecipeDeduplicationPassResult RunPassOne(IReadOnlyList<KaggleRow> rows, bool captureReportDetails = false) =>
        RecipeDeduplicationPass.Run(rows, Resolver, captureReportDetails);

    public static int CountSaved(IReadOnlyList<KaggleRow> rows, RecipeDeduplicationPassResult result, int? maxRows = null) =>
        new KeptRowSelector(result.Plan.Kept, maxRows).Select(rows).Count();

    public void Dispose() => DbContext.Dispose();
}
