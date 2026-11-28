using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Parsing;

namespace FridgeFork.Importer.Mapping;

/// <summary>A product derived from one or more source ingredient names.</summary>
/// <param name="Key">The normalised Bulgarian name: the product's BG name and its <c>ExternalId</c>.</param>
/// <param name="SynonymsBg">Other cleaned source spellings that map to this product.</param>
/// <param name="SourceIngredientIds">The source <c>Ingredients.Id</c> values merged into it.</param>
/// <param name="LineCount">How many source ingredient lines use it.</param>
public sealed record MappedProduct(string Key, IReadOnlyList<string> SynonymsBg, IReadOnlyList<int> SourceIngredientIds, int LineCount);

/// <summary>One ingredient line of a mapped recipe.</summary>
public sealed record MappedIngredient(
    int Position,
    string ProductKey,
    Quantity Quantity,
    bool IsOptional,
    string? NoteBg,
    QuantityParseKind ParseKind);

/// <summary>A source recipe mapped to FridgeFork's shape, in Bulgarian.</summary>
public sealed record MappedRecipe
{
    /// <summary>The source <c>Recipes.Id</c> as text: the recipe's <c>ExternalId</c>.</summary>
    public required string ExternalId { get; init; }

    public required int SourceId { get; init; }

    /// <summary>Where the recipe comes from. The Bulgarian source catalogue (gotvach.bg) is the default; the CSV import sets Kaggle.</summary>
    public ContentSource ContentSource { get; init; } = ContentSource.Gotvach;

    public required string TitleBg { get; init; }

    public required string Slug { get; set; }

    public required int Minutes { get; init; }

    public int? PrepMinutes { get; init; }

    public int? CookMinutes { get; init; }

    public required int BaseServings { get; init; }

    /// <summary>The source portion count, before defaults were applied.</summary>
    public required int SourcePortions { get; init; }

    public Course? Course { get; init; }

    public required CategoryKind CategoryKind { get; init; }

    public string? SourceCategory { get; init; }

    public string? SourceUrl { get; init; }

    public required IReadOnlyList<string> StepsBg { get; init; }

    public required IReadOnlyList<MappedIngredient> Ingredients { get; init; }

    /// <summary>Length of the source instructions text.</summary>
    public required int InstructionLength { get; init; }

    /// <summary>Source lines dropped because their ingredient name could not become a product.</summary>
    public required int UnmappedIngredientLines { get; init; }

    /// <summary>Hex SHA-256 of the mapped content; unchanged recipes are skipped on re-runs.</summary>
    public required string SourceHash { get; init; }

    public int UnparsedQuantityLines => Ingredients.Count(i => i.ParseKind == QuantityParseKind.Unparsed);

    /// <summary>Characters an AI translation of this recipe sends: title, steps and ingredient notes.</summary>
    public int TranslatableCharacters =>
        TitleBg.Length + StepsBg.Sum(s => s.Length) + Ingredients.Sum(i => i.NoteBg?.Length ?? 0);
}

/// <summary>A source ingredient name that cannot become a product.</summary>
public sealed record RejectedIngredientName(int SourceIngredientId, string Cleaned, string Reason, int LineCount);

/// <summary>The whole source, mapped in memory.</summary>
public sealed record MappedCatalogue(
    IReadOnlyList<MappedProduct> Products,
    IReadOnlyList<MappedRecipe> Recipes,
    IReadOnlyList<RejectedIngredientName> RejectedNames,
    IReadOnlyDictionary<string, (CategoryMapping Mapping, int Recipes)> Categories,
    IReadOnlyDictionary<string, int> UnparsedQuantities);
