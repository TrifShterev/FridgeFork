using System.Globalization;
using FridgeFork.Domain.Common;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Parsing;

namespace FridgeFork.Importer.Tests.Support;

/// <summary>Builders for in-memory mapped recipes. The texts are fake markers, never real source text.</summary>
public static class Make
{
    public static MappedRecipe Recipe(
        int id,
        IReadOnlyList<string>? products = null,
        IReadOnlyList<string>? steps = null,
        IReadOnlyList<string?>? notes = null,
        string? title = null,
        string? hash = null,
        CategoryKind kind = CategoryKind.Dish)
    {
        products ??= ["ориз", "лук"];
        steps ??= [$"ORIGINAL-STEP-{id}-A", $"ORIGINAL-STEP-{id}-B"];
        var ingredients = products
            .Select((p, i) => new MappedIngredient(
                i + 1,
                p,
                Quantity.Of(100, Unit.Gram),
                IsOptional: false,
                notes is not null && i < notes.Count ? notes[i] : null,
                QuantityParseKind.Measured))
            .ToList();

        return new MappedRecipe
        {
            ExternalId = id.ToString(CultureInfo.InvariantCulture),
            SourceId = id,
            TitleBg = title ?? $"ORIGINAL-TITLE-{id}",
            Slug = $"original-{id}",
            Minutes = 30,
            BaseServings = 4,
            SourcePortions = 4,
            CategoryKind = kind,
            StepsBg = steps,
            Ingredients = ingredients,
            InstructionLength = steps.Sum(s => s.Length),
            UnmappedIngredientLines = 0,
            SourceHash = hash ?? $"hash-{id}",
        };
    }

    public static MappedCatalogue Catalogue(params MappedRecipe[] recipes) =>
        new(
            recipes.SelectMany(r => r.Ingredients).Select(i => i.ProductKey).Distinct()
                .Select(k => new MappedProduct(k, [], [], 1)).ToList(),
            recipes,
            [],
            new Dictionary<string, (CategoryMapping Mapping, int Recipes)>(),
            new Dictionary<string, int>());
}
