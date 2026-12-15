using MealsEnPlace.Api.Common;

namespace MealsEnPlace.Tools.Ingest;

/// <summary>How the ingest treats one raw ingredient line.</summary>
internal enum IngredientLineKind
{
    /// <summary>No cleaned NER token appears in the line; the line is skipped.</summary>
    NoNerMatch,

    /// <summary>The line names a container; stored unresolved.</summary>
    Container,

    /// <summary>The line is junk ("None", "-"); dropped.</summary>
    Junk,

    /// <summary>The line is to-taste seasoning; stored resolved with quantity 0.</summary>
    ToTaste,

    /// <summary>The unit token needs review; stored unresolved.</summary>
    Deferred,

    /// <summary>The unit resolved deterministically.</summary>
    Resolved
}

/// <summary>
/// The decision for one ingredient line plus the pieces that produced it.
/// </summary>
/// <param name="Kind">The outcome.</param>
/// <param name="BestNerToken">The matched NER token; null for <see cref="IngredientLineKind.NoNerMatch"/>.</param>
/// <param name="Container">The container detection; null unless <see cref="IngredientLineKind.Container"/>.</param>
/// <param name="Resolution">The unit resolution; null for no NER match and container lines.</param>
internal sealed record IngredientLineClassification(
    IngredientLineKind Kind,
    string? BestNerToken,
    ContainerReferenceDetectionResult? Container,
    IngestUnitOfMeasureResolution? Resolution);

/// <summary>
/// The single per-line decision shared by both ingest passes (MEP-075). Pass 1
/// uses it to decide whether a recipe is fully resolved, and pass 2 uses it to
/// build the recipe, so the two cannot disagree. It never queues a deferred token.
/// </summary>
internal static class IngredientLineClassifier
{
    /// <summary>
    /// Classifies one raw ingredient line against the recipe's cleaned NER tokens.
    /// </summary>
    /// <param name="rawIngredient">The raw ingredient line.</param>
    /// <param name="cleanedNerTokens">The recipe's NER tokens after <see cref="NerTokenNormalizer"/>.</param>
    /// <param name="resolver">The unit of measure resolver. Only its non-queueing path is called.</param>
    public static IngredientLineClassification Classify(
        string rawIngredient,
        IReadOnlyList<string> cleanedNerTokens,
        InMemoryUnitOfMeasureResolver resolver)
    {
        var bestNer = CanonicalIngredientRegistry.PickBestNerMatch(rawIngredient, cleanedNerTokens);
        if (bestNer is null)
        {
            return new IngredientLineClassification(IngredientLineKind.NoNerMatch, null, null, null);
        }

        var container = ContainerReferenceDetector.Detect(rawIngredient);
        if (container.IsContainerReference)
        {
            return new IngredientLineClassification(IngredientLineKind.Container, bestNer, container, null);
        }

        var resolution = resolver.Classify(rawIngredient, bestNer);
        var kind = resolution switch
        {
            { IsJunkLine: true } => IngredientLineKind.Junk,
            { IsToTaste: true } => IngredientLineKind.ToTaste,
            { WasDeferred: true } => IngredientLineKind.Deferred,
            _ => IngredientLineKind.Resolved
        };

        return new IngredientLineClassification(kind, bestNer, null, resolution);
    }

    /// <summary>
    /// True when the line blocks a recipe from being fully resolved: a container
    /// line or a deferred unit.
    /// </summary>
    public static bool BlocksResolution(IngredientLineKind kind) =>
        kind is IngredientLineKind.Container or IngredientLineKind.Deferred;
}
