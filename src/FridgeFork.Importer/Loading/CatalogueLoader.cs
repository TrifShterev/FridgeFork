using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Mapping;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Loading;

/// <summary>Counts from one load run. A second run over the same source reports only Unchanged.</summary>
public sealed record LoadResult(
    int ProductsInserted,
    int ProductsUpdated,
    int ProductsUnchanged,
    int RecipesInserted,
    int RecipesUpdated,
    int RecipesFrozen,
    int RecipesUnchanged);

/// <summary>
/// Upserts mapped products and recipes into a FridgeFork database, keyed by <c>ExternalId</c>
/// (products: the normalised BG name; recipes: <c>(Origin = Catalogue, source id)</c>). Safe to re-run:
/// <list type="bullet">
/// <item>New rows are inserted with BG as <c>Source</c>. EN/FI rows are never written here.</item>
/// <item>A recipe whose <c>SourceHash</c> matches is skipped.</item>
/// <item>A changed recipe with no EN/FI translation yet is replaced (BG title, ingredients, steps).</item>
/// <item>A changed recipe that already has EN/FI translations is "frozen": only language-neutral fields
/// (times, servings, source category and URL, a non-confirmed course) are updated, so no translation is lost.</item>
/// <item>Nothing is deleted. Recipes outside the current filter stay as they are.</item>
/// </list>
/// </summary>
public sealed class CatalogueLoader(FridgeForkDbContext db, TextWriter log)
{
    public const int ChunkSize = 250;

    public async Task<LoadResult> LoadAsync(
        IReadOnlyList<MappedProduct> products,
        IReadOnlyList<MappedRecipe> recipes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(recipes);

        var neededKeys = recipes.SelectMany(r => r.Ingredients).Select(i => i.ProductKey).ToHashSet(StringComparer.Ordinal);
        var neededProducts = products.Where(p => neededKeys.Contains(p.Key)).ToList();
        var (productIds, productsInserted, productsUpdated, productsUnchanged) = await UpsertProductsAsync(neededProducts, cancellationToken);

        var slugs = (await db.Recipes.AsNoTracking().Select(r => r.Slug).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

        int inserted = 0, updated = 0, frozen = 0, unchanged = 0;
        for (var offset = 0; offset < recipes.Count; offset += ChunkSize)
        {
            var chunk = recipes.Skip(offset).Take(ChunkSize).ToList();
            var ids = chunk.Select(r => r.ExternalId).ToList();

            var existing = await db.Recipes
                .Where(r => r.Origin == Origin.Catalogue && r.ExternalId != null && ids.Contains(r.ExternalId))
                .Include(r => r.Translations)
                .Include(r => r.Ingredients).ThenInclude(i => i.Translations)
                .Include(r => r.Steps).ThenInclude(s => s.Translations)
                .AsSplitQuery()
                .ToDictionaryAsync(r => r.ExternalId!, StringComparer.Ordinal, cancellationToken);

            var now = DateTime.UtcNow;
            foreach (var mapped in chunk)
            {
                if (!existing.TryGetValue(mapped.ExternalId, out var recipe))
                {
                    var slug = mapped.Slug;
                    if (!slugs.Add(slug))
                    {
                        slug = Slug.WithSuffix(mapped.Slug, "c" + mapped.ExternalId);
                        slugs.Add(slug);
                    }

                    db.Recipes.Add(NewRecipe(mapped, slug, productIds, now));
                    inserted++;
                }
                else if (recipe.SourceHash == mapped.SourceHash)
                {
                    unchanged++;
                }
                else if (recipe.Translations.Any(t => t.Lang != Language.Bg))
                {
                    UpdateNeutralFields(recipe, mapped, now);
                    frozen++;
                }
                else
                {
                    UpdateNeutralFields(recipe, mapped, now);
                    ReplaceBulgarianContent(recipe, mapped, productIds, now);
                    recipe.SourceHash = mapped.SourceHash;
                    updated++;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();

            await log.WriteLineAsync($"  recipes {Math.Min(offset + ChunkSize, recipes.Count),6:N0} / {recipes.Count:N0}");
        }

        return new LoadResult(productsInserted, productsUpdated, productsUnchanged, inserted, updated, frozen, unchanged);
    }

    private async Task<(Dictionary<string, Guid> Ids, int Inserted, int Updated, int Unchanged)> UpsertProductsAsync(
        List<MappedProduct> products,
        CancellationToken cancellationToken)
    {
        var existing = await db.Products
            .Where(p => p.ExternalId != null)
            .Include(p => p.Translations.Where(t => t.Lang == Language.Bg))
            .ToDictionaryAsync(p => p.ExternalId!, StringComparer.Ordinal, cancellationToken);

        int inserted = 0, updated = 0, unchanged = 0;
        var now = DateTime.UtcNow;

        foreach (var mapped in products)
        {
            if (!existing.TryGetValue(mapped.Key, out var product))
            {
                product = new Product
                {
                    ExternalId = mapped.Key,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Translations =
                    [
                        new ProductTranslation
                        {
                            Lang = Language.Bg,
                            Name = mapped.Key,
                            Synonyms = [.. mapped.SynonymsBg],
                            Status = TranslationStatus.Source,
                            UpdatedAt = now,
                        },
                    ],
                };
                db.Products.Add(product);
                existing[mapped.Key] = product;
                inserted++;
                continue;
            }

            var bulgarian = product.Translations.FirstOrDefault();
            if (bulgarian is null)
            {
                product.Translations.Add(new ProductTranslation
                {
                    Lang = Language.Bg,
                    Name = mapped.Key,
                    Synonyms = [.. mapped.SynonymsBg],
                    Status = TranslationStatus.Source,
                    UpdatedAt = now,
                });
                updated++;
                continue;
            }

            // Union: synonyms an admin added are kept.
            var merged = bulgarian.Synonyms.Union(mapped.SynonymsBg, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (merged.SequenceEqual(bulgarian.Synonyms.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                unchanged++;
                continue;
            }

            bulgarian.Synonyms = merged;
            bulgarian.UpdatedAt = now;
            updated++;
        }

        await db.SaveChangesAsync(cancellationToken);
        var ids = existing.ToDictionary(p => p.Key, p => p.Value.Id, StringComparer.Ordinal);
        db.ChangeTracker.Clear();

        await log.WriteLineAsync($"  products: {inserted:N0} inserted, {updated:N0} updated, {unchanged:N0} unchanged");
        return (ids, inserted, updated, unchanged);
    }

    private static Recipe NewRecipe(MappedRecipe mapped, string slug, Dictionary<string, Guid> productIds, DateTime now)
    {
        var recipe = new Recipe
        {
            Slug = slug,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            ExternalId = mapped.ExternalId,
            SourceHash = mapped.SourceHash,
            CreatedAt = now,
            Translations =
            [
                new RecipeTranslation { Lang = Language.Bg, Title = mapped.TitleBg, Status = TranslationStatus.Source, UpdatedAt = now },
            ],
        };

        UpdateNeutralFields(recipe, mapped, now);
        AddIngredientsAndSteps(recipe, mapped, productIds);
        return recipe;
    }

    private static void UpdateNeutralFields(Recipe recipe, MappedRecipe mapped, DateTime now)
    {
        recipe.Minutes = mapped.Minutes;
        recipe.PrepMinutes = mapped.PrepMinutes;
        recipe.CookMinutes = mapped.CookMinutes;
        recipe.BaseServings = mapped.BaseServings;
        recipe.SourceCategory = mapped.SourceCategory;
        recipe.SourceUrl = mapped.SourceUrl;

        // A course from the category may refresh an earlier one from the category, never an AI or admin choice.
        if (recipe.ClassificationStatus is ClassificationStatus.Unclassified or ClassificationStatus.Source)
        {
            recipe.Course = mapped.Course;
            recipe.ClassificationStatus = mapped.Course is null ? ClassificationStatus.Unclassified : ClassificationStatus.Source;
        }

        recipe.UpdatedAt = now;
    }

    private static void ReplaceBulgarianContent(Recipe recipe, MappedRecipe mapped, Dictionary<string, Guid> productIds, DateTime now)
    {
        var title = recipe.Translations.FirstOrDefault(t => t.Lang == Language.Bg);
        if (title is null)
        {
            recipe.Translations.Add(new RecipeTranslation
            {
                Lang = Language.Bg, Title = mapped.TitleBg, Status = TranslationStatus.Source, UpdatedAt = now,
            });
        }
        else if (title.Title != mapped.TitleBg)
        {
            title.Title = mapped.TitleBg;
            title.UpdatedAt = now;
        }

        // Required relationships: removed children are deleted (with their BG notes and step texts).
        recipe.Ingredients.Clear();
        recipe.Steps.Clear();
        AddIngredientsAndSteps(recipe, mapped, productIds);
    }

    private static void AddIngredientsAndSteps(Recipe recipe, MappedRecipe mapped, Dictionary<string, Guid> productIds)
    {
        foreach (var ingredient in mapped.Ingredients)
        {
            var line = new RecipeIngredient
            {
                Position = ingredient.Position,
                ProductId = productIds[ingredient.ProductKey],
                Quantity = ingredient.Quantity,
                IsOptional = ingredient.IsOptional,
            };

            if (ingredient.NoteBg is not null)
            {
                line.Translations.Add(new RecipeIngredientTranslation { Lang = Language.Bg, Note = ingredient.NoteBg });
            }

            recipe.Ingredients.Add(line);
        }

        var order = 1;
        foreach (var text in mapped.StepsBg)
        {
            recipe.Steps.Add(new RecipeStep
            {
                Order = order++,
                Translations = [new RecipeStepTranslation { Lang = Language.Bg, Text = text }],
            });
        }
    }
}
