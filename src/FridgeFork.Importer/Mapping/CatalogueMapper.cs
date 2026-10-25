using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FridgeFork.Importer.Parsing;
using FridgeFork.Importer.Source;

namespace FridgeFork.Importer.Mapping;

/// <summary>
/// Maps the whole source into memory: products from normalised ingredient names, recipes with parsed
/// quantities, split steps, a course from the category, and stable slugs. Deterministic: the same source
/// always gives the same output, which keeps the load idempotent.
/// </summary>
public sealed partial class CatalogueMapper(
    BulgarianQuantityParser quantityParser,
    InstructionSplitter instructionSplitter,
    IngredientNameNormaliser nameNormaliser,
    CategoryCourseMap categoryMap)
{
    /// <summary>Servings used when the source has none or an implausible number.</summary>
    public const int DefaultServings = 4;

    public const int MaxServings = 100;

    public const int MaxTitleLength = 200;

    public CatalogueMapper()
        : this(new BulgarianQuantityParser(), new InstructionSplitter(), new IngredientNameNormaliser(), new CategoryCourseMap())
    {
    }

    public MappedCatalogue Map(SourceCatalogue source)
    {
        ArgumentNullException.ThrowIfNull(source);

        // ------------------------------------------------------------ products
        var lineCounts = source.RecipeIngredients.GroupBy(ri => ri.IngredientId).ToDictionary(g => g.Key, g => g.Count());
        var names = source.Ingredients.ToDictionary(i => i.Id, i => nameNormaliser.Normalise(i.Name));

        var rejected = names
            .Where(n => !n.Value.IsUsable)
            .Select(n => new RejectedIngredientName(n.Key, n.Value.Cleaned, n.Value.RejectReason!, lineCounts.GetValueOrDefault(n.Key)))
            .OrderByDescending(r => r.LineCount)
            .ToList();

        var products = names
            .Where(n => n.Value.IsUsable)
            .GroupBy(n => n.Value.Key, StringComparer.Ordinal)
            .Select(g => new MappedProduct(
                g.Key,
                [.. g.Select(n => n.Value.Cleaned).Where(c => c != g.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                [.. g.Select(n => n.Key).Order()],
                g.Sum(n => lineCounts.GetValueOrDefault(n.Key))))
            .Where(p => p.LineCount > 0)
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToList();

        // ------------------------------------------------------------ categories
        var categoryNames = source.Categories.ToDictionary(c => c.Id, c => Clean(c.Name));
        var categoryMappings = source.Categories.ToDictionary(c => c.Id, c => categoryMap.Map(c.Name));

        // ------------------------------------------------------------ recipes
        var linesByRecipe = source.RecipeIngredients.ToLookup(ri => ri.RecipeId);
        var unparsed = new Dictionary<string, int>(StringComparer.Ordinal);
        var recipes = new List<MappedRecipe>(source.Recipes.Count);

        foreach (var recipe in source.Recipes)
        {
            var ingredients = new List<MappedIngredient>();
            var unmapped = 0;

            foreach (var line in linesByRecipe[recipe.Id].OrderBy(l => l.Id))
            {
                if (!names.TryGetValue(line.IngredientId, out var name) || !name.IsUsable)
                {
                    unmapped++;
                    continue;
                }

                var parsed = quantityParser.Parse(line.Quantity);
                if (parsed.Kind == QuantityParseKind.Unparsed && line.Quantity is not null)
                {
                    var sample = line.Quantity.Trim();
                    unparsed[sample] = unparsed.GetValueOrDefault(sample) + 1;
                }

                ingredients.Add(new MappedIngredient(
                    ingredients.Count + 1, name.Key, parsed.Quantity, parsed.IsOptional, parsed.Note, parsed.Kind));
            }

            var category = categoryMappings.GetValueOrDefault(recipe.CategoryId) ?? new CategoryMapping(null, CategoryKind.UnknownDish);
            var prep = (int)Math.Round(recipe.PreparationTime.TotalMinutes);
            var cook = (int)Math.Round(recipe.CookingTime.TotalMinutes);
            var servings = recipe.PortionsCount is >= 1 and <= MaxServings ? recipe.PortionsCount : DefaultServings;
            var title = Clean(recipe.Name);
            if (title.Length > MaxTitleLength)
            {
                title = title[..MaxTitleLength].TrimEnd();
            }

            var steps = instructionSplitter.Split(recipe.Instructions);
            var mapped = new MappedRecipe
            {
                ExternalId = recipe.Id.ToString(CultureInfo.InvariantCulture),
                SourceId = recipe.Id,
                TitleBg = title,
                Slug = string.Empty,
                Minutes = prep + cook,
                PrepMinutes = prep > 0 ? prep : null,
                CookMinutes = cook > 0 ? cook : null,
                BaseServings = servings,
                SourcePortions = recipe.PortionsCount,
                Course = category.Course,
                CategoryKind = category.Kind,
                SourceCategory = categoryNames.GetValueOrDefault(recipe.CategoryId),
                SourceUrl = string.IsNullOrWhiteSpace(recipe.OriginalUrl) ? null : recipe.OriginalUrl.Trim(),
                StepsBg = steps,
                Ingredients = ingredients,
                InstructionLength = recipe.Instructions?.Length ?? 0,
                UnmappedIngredientLines = unmapped,
                SourceHash = string.Empty,
            };

            recipes.Add(mapped with { SourceHash = Hash(mapped) });
        }

        AssignSlugs(recipes);

        var recipesPerCategory = source.Recipes.GroupBy(r => r.CategoryId).ToDictionary(g => g.Key, g => g.Count());
        var categories = source.Categories
            .GroupBy(c => categoryNames[c.Id], StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (categoryMappings[g.First().Id], g.Sum(c => recipesPerCategory.GetValueOrDefault(c.Id))),
                StringComparer.Ordinal);

        return new MappedCatalogue(products, recipes, rejected, categories, unparsed);
    }

    /// <summary>
    /// Unique slugs from the Bulgarian title. Recipes sharing a title: the lowest source id gets the plain
    /// slug, the others get "-{source id}". Computed over the whole source, so filters never change a slug.
    /// </summary>
    public static void AssignSlugs(IList<MappedRecipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in recipes.GroupBy(r => Domain.Recipes.Slug.FromTitle(r.TitleBg)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = true;
            foreach (var recipe in group.OrderBy(r => r.SourceId))
            {
                var slug = first ? group.Key : Domain.Recipes.Slug.WithSuffix(group.Key, recipe.ExternalId);
                if (!used.Add(slug))
                {
                    slug = Domain.Recipes.Slug.WithSuffix(group.Key, "r" + recipe.ExternalId);
                    used.Add(slug);
                }

                recipe.Slug = slug;
                first = false;
            }
        }
    }

    private static string Hash(MappedRecipe recipe)
    {
        var inv = CultureInfo.InvariantCulture;
        var builder = new StringBuilder();
        builder.Append(inv, $"{recipe.TitleBg}\u001f{recipe.Minutes}\u001f{recipe.PrepMinutes}\u001f{recipe.CookMinutes}\u001f");
        builder.Append(inv, $"{recipe.BaseServings}\u001f{recipe.Course}\u001f{recipe.SourceCategory}\u001f{recipe.SourceUrl}\u001e");
        foreach (var step in recipe.StepsBg)
        {
            builder.Append(step).Append('\u001f');
        }

        builder.Append('\u001e');
        foreach (var i in recipe.Ingredients)
        {
            builder.Append(inv, $"{i.Position}|{i.ProductKey}|{i.Quantity.Amount}|{i.Quantity.AmountMax}|{i.Quantity.Unit}|{i.IsOptional}|{i.NoteBg}\u001f");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static string Clean(string? text) =>
        text is null ? string.Empty : Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
