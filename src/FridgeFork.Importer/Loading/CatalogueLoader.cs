using System.Security.Cryptography;
using System.Text;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Mapping;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Loading;

/// <summary>The text of a recipe in one language. The source language holds the original text; the other two are AI drafts of it.</summary>
/// <remarks>Notes: ingredient notes in ingredient order, for the ingredients that have a note.</remarks>
public sealed record RecipeContent(string Title, string? Description, IReadOnlyList<string> Steps, IReadOnlyList<string> Notes);

/// <summary>A product name and its synonyms in one language.</summary>
public sealed record ProductNames(string Name, IReadOnlyList<string> Synonyms);

/// <summary>
/// A recipe ready to load: language-neutral facts from the mapped source (ingredients, quantities, times, servings,
/// source URL and id) plus the original text (Bulgarian by default) and the drafts in the other languages. The loader
/// never reads the mapped title or steps itself. <c>Mapped</c>'s <c>NoteBg</c> is the note in the SOURCE language.
/// </summary>
public sealed record LoadableRecipe(
    MappedRecipe Mapped,
    RecipeContent Bg,
    RecipeContent En,
    RecipeContent Fi,
    Course Course,
    string Cuisine,
    Difficulty Difficulty)
{
    /// <summary>The content in <paramref name="language"/> (the source language holds the original text).</summary>
    public RecipeContent ContentOf(Language language) => language switch
    {
        Language.Bg => Bg,
        Language.En => En,
        Language.Fi => Fi,
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };
}

/// <summary>
/// A product to upsert, with classification and translation drafts when known. By default (the Bulgarian source) the
/// <c>Key</c> is the BG name and <c>SynonymsBg</c> its synonyms. For another source language (the English CSV import) set
/// <c>SourceLanguage</c>, <c>SourceName</c> (the name in that language; <c>SynonymsBg</c> then holds the SOURCE-language
/// synonyms, whatever the property is called) and the drafts of the other languages (<c>Bg</c>/<c>En</c>/<c>Fi</c>;
/// the one for the source language is ignored).
/// </summary>
public sealed record LoadableProduct(
    string Key,
    IReadOnlyList<string> SynonymsBg,
    ProductCategory Category,
    bool IsPantryStaple,
    ProductNames? En,
    ProductNames? Fi,
    Language SourceLanguage = Language.Bg,
    string? SourceName = null,
    ProductNames? Bg = null);

/// <summary>Counts from one load run. A second run over the same staging reports only Unchanged.</summary>
public sealed record LoadResult(
    int ProductsInserted,
    int ProductsUpdated,
    int ProductsUnchanged,
    int RecipesInserted,
    int RecipesUpdated,
    int RecipesFrozen,
    int RecipesUnchanged);

/// <summary>
/// Upserts recipes and their products into a FridgeFork database, keyed by <c>ExternalId</c>
/// (products: the normalised BG name, or "en:name" for English-origin products; recipes: <c>(Origin = Catalogue, source id)</c>).
/// Safe to re-run:
/// <list type="bullet">
/// <item>New recipes are inserted with the source language (BG by default; the constructor parameter) as <c>Source</c>
/// (the original source text, with <c>SourceUrl</c>) and the other two as <c>Draft</c>. No photos.</item>
/// <item>A recipe whose content stamp (<c>SourceHash</c> = "r1:" + hash of everything loaded, source text included) matches is skipped.
/// So source text that differs from the original (e.g. the fake-rewritten "[rw] " text) changes the stamp and is replaced.</item>
/// <item>A changed recipe with no Reviewed translation is replaced; one with a Reviewed translation is "frozen":
/// language-neutral facts and the Source text are refreshed, the draft text is kept, so reviewer work is never lost.</item>
/// <item>A soft-deleted or admin-edited recipe (<c>DeletedAt</c> / <c>AdminEditedAt</c> set) is skipped entirely and counted as unchanged.</item>
/// <item>Nothing is deleted.</item>
/// </list>
/// </summary>
public sealed class CatalogueLoader(FridgeForkDbContext db, TextWriter log, Language sourceLanguage = Language.Bg)
{
    public const int ChunkSize = 100;

    /// <summary>Marks the content stamp written by this loader.</summary>
    public const string StampPrefix = "r1:";

    public static string Stamp(LoadableRecipe recipe)
    {
        var builder = new StringBuilder();
        builder.Append(recipe.Mapped.SourceHash).Append('\u001f').Append(recipe.Course).Append('\u001f').Append(recipe.Cuisine).Append('\u001f').Append(recipe.Difficulty);
        foreach (var content in new[] { recipe.Bg, recipe.En, recipe.Fi })
        {
            builder.Append('\u001e').Append(content.Title).Append('\u001f').Append(content.Description);
            foreach (var step in content.Steps)
            {
                builder.Append('\u001f').Append(step);
            }

            builder.Append('\u001d');
            foreach (var note in content.Notes)
            {
                builder.Append('\u001f').Append(note);
            }
        }

        return StampPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..48].ToLowerInvariant();
    }

    /// <summary><c>knownProductIds</c>: product keys the caller already bound to existing rows (for example products matched by name); recipes may use them as <c>ProductKey</c>.</summary>
    public async Task<LoadResult> LoadAsync(
        IReadOnlyList<LoadableProduct> products,
        IReadOnlyList<LoadableRecipe> recipes,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, Guid>? knownProductIds = null)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(recipes);

        var neededKeys = recipes.SelectMany(r => r.Mapped.Ingredients).Select(i => i.ProductKey).ToHashSet(StringComparer.Ordinal);
        var neededProducts = products.Where(p => neededKeys.Contains(p.Key)).ToList();
        var (productIds, productsInserted, productsUpdated, productsUnchanged) = await UpsertProductsAsync(neededProducts, cancellationToken);
        foreach (var (key, id) in knownProductIds ?? new Dictionary<string, Guid>())
        {
            productIds[key] = id;
        }

        var slugs = (await db.Recipes.AsNoTracking().Select(r => r.Slug).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

        int inserted = 0, updated = 0, frozen = 0, unchanged = 0;
        for (var offset = 0; offset < recipes.Count; offset += ChunkSize)
        {
            var chunk = recipes.Skip(offset).Take(ChunkSize).ToList();
            var ids = chunk.Select(r => r.Mapped.ExternalId).ToList();

            var existing = await db.Recipes
                .Where(r => r.Origin == Origin.Catalogue && r.ExternalId != null && ids.Contains(r.ExternalId))
                .Include(r => r.Translations)
                .Include(r => r.Ingredients).ThenInclude(i => i.Translations)
                .Include(r => r.Steps).ThenInclude(s => s.Translations)
                .AsSplitQuery()
                .ToDictionaryAsync(r => r.ExternalId!, StringComparer.Ordinal, cancellationToken);

            var now = DateTime.UtcNow;
            foreach (var item in chunk)
            {
                var stamp = Stamp(item);
                if (!existing.TryGetValue(item.Mapped.ExternalId, out var recipe))
                {
                    var slug = Slug.FromTitle(item.ContentOf(sourceLanguage).Title);
                    if (!slugs.Add(slug))
                    {
                        slug = Slug.WithSuffix(slug, "c" + item.Mapped.ExternalId);
                        slugs.Add(slug);
                    }

                    db.Recipes.Add(NewRecipe(item, slug, stamp, productIds, now, sourceLanguage));
                    inserted++;
                }
                else if (recipe.DeletedAt is not null || recipe.AdminEditedAt is not null)
                {
                    // Soft-deleted or admin-edited: never resurrected, never overwritten.
                    unchanged++;
                }
                else if (recipe.SourceHash == stamp)
                {
                    unchanged++;
                }
                else if (recipe.Translations.Any(t => t.Status == TranslationStatus.Reviewed))
                {
                    UpdateNeutralFields(recipe, item, now);
                    RefreshSourceText(recipe, item, now, sourceLanguage);
                    frozen++;
                }
                else
                {
                    UpdateNeutralFields(recipe, item, now);
                    ReplaceContent(recipe, item, productIds, now, sourceLanguage);
                    recipe.SourceHash = stamp;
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
        List<LoadableProduct> products,
        CancellationToken cancellationToken)
    {
        var existing = await db.Products
            .Where(p => p.ExternalId != null)
            .Include(p => p.Translations)
            .ToDictionaryAsync(p => p.ExternalId!, StringComparer.Ordinal, cancellationToken);

        int inserted = 0, updated = 0, unchanged = 0;
        var now = DateTime.UtcNow;

        foreach (var loadable in products)
        {
            if (!existing.TryGetValue(loadable.Key, out var product))
            {
                product = new Product
                {
                    ExternalId = loadable.Key,
                    Category = loadable.Category,
                    IsPantryStaple = loadable.IsPantryStaple,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Translations = [],
                };
                db.Products.Add(product);
                existing[loadable.Key] = product;
                SetTranslations(product, loadable, now);
                inserted++;
                continue;
            }

            var changed = false;
            if (product.Category == ProductCategory.Unclassified && loadable.Category != ProductCategory.Unclassified)
            {
                product.Category = loadable.Category;
                product.IsPantryStaple = loadable.IsPantryStaple;
                changed = true;
            }

            changed |= SetTranslations(product, loadable, now);
            if (changed)
            {
                product.UpdatedAt = now;
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        var ids = existing.ToDictionary(p => p.Key, p => p.Value.Id, StringComparer.Ordinal);
        db.ChangeTracker.Clear();

        await log.WriteLineAsync($"  products: {inserted:N0} inserted, {updated:N0} updated, {unchanged:N0} unchanged");
        return (ids, inserted, updated, unchanged);
    }

    /// <summary>The source language is the Source (names and synonyms are facts); the others are Draft and never overwrite a Reviewed row.</summary>
    private static bool SetTranslations(Product product, LoadableProduct loadable, DateTime now)
    {
        var changed = false;
        var source = loadable.SourceLanguage;
        changed |= Upsert(product, source, loadable.SourceName ?? loadable.Key, loadable.SynonymsBg, TranslationStatus.Source, merge: true, now);
        foreach (var (lang, names) in new[] { (Language.Bg, loadable.Bg), (Language.En, loadable.En), (Language.Fi, loadable.Fi) })
        {
            if (lang != source && names is not null)
            {
                changed |= Upsert(product, lang, names.Name, names.Synonyms, TranslationStatus.Draft, merge: false, now);
            }
        }

        return changed;
    }

    private static bool Upsert(Product product, Language lang, string name, IReadOnlyList<string> synonyms, TranslationStatus status, bool merge, DateTime now)
    {
        var row = product.Translations.FirstOrDefault(t => t.Lang == lang);
        if (row is null)
        {
            product.Translations.Add(new ProductTranslation { Lang = lang, Name = name, Synonyms = [.. synonyms], Status = status, UpdatedAt = now });
            return true;
        }

        if (!merge && row.Status != TranslationStatus.Draft)
        {
            return false;
        }

        // Source synonyms are unioned (synonyms an admin added are kept); drafts are replaced.
        var wanted = merge
            ? row.Synonyms.Union(synonyms, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
            : synonyms.ToList();
        var sameSynonyms = merge
            ? wanted.SequenceEqual(row.Synonyms.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            : wanted.SequenceEqual(row.Synonyms, StringComparer.Ordinal);
        if (sameSynonyms && (merge || row.Name == name))
        {
            return false;
        }

        if (!merge)
        {
            row.Name = name;
        }

        row.Synonyms = wanted;
        row.UpdatedAt = now;
        return true;
    }

    private static Recipe NewRecipe(LoadableRecipe item, string slug, string stamp, Dictionary<string, Guid> productIds, DateTime now, Language source)
    {
        var recipe = new Recipe
        {
            Slug = slug,
            Origin = Origin.Catalogue,
            ContentSource = item.Mapped.ContentSource,
            ServingsSource = item.Mapped.ContentSource == ContentSource.Kaggle ? ServingsSource.AiEstimated : ServingsSource.Source,
            Visibility = Visibility.Public,
            ExternalId = item.Mapped.ExternalId,
            SourceHash = stamp,
            CreatedAt = now,
            Translations = [],
        };

        UpdateNeutralFields(recipe, item, now);
        SetTranslations(recipe, item, now, source);
        AddIngredientsAndSteps(recipe, item, productIds, source);
        return recipe;
    }

    private static void UpdateNeutralFields(Recipe recipe, LoadableRecipe item, DateTime now)
    {
        var mapped = item.Mapped;
        recipe.Minutes = mapped.Minutes;
        recipe.PrepMinutes = mapped.PrepMinutes;
        recipe.CookMinutes = mapped.CookMinutes;
        // A verified, corrected or admin-set serving count is never overwritten by a re-import (nutrition plan 5.6).
        if (!ServingsGuard.IsProtected(recipe.ServingsSource))
        {
            recipe.BaseServings = mapped.BaseServings;
        }

        recipe.SourceCategory = mapped.SourceCategory;
        recipe.SourceUrl = mapped.SourceUrl;
        recipe.ContentSource = mapped.ContentSource;

        // The AI suggestion never overrides an admin's confirmed classification.
        if (recipe.ClassificationStatus != ClassificationStatus.Confirmed)
        {
            recipe.Course = item.Course;
            recipe.Cuisine = item.Cuisine;
            recipe.Difficulty = item.Difficulty;
            recipe.ClassificationStatus = ClassificationStatus.Suggested;
        }

        recipe.UpdatedAt = now;
    }

    private static void SetTranslations(Recipe recipe, LoadableRecipe item, DateTime now, Language source)
    {
        foreach (var lang in new[] { Language.Bg, Language.En, Language.Fi })
        {
            Upsert(recipe, lang, item.ContentOf(lang), lang == source ? TranslationStatus.Source : TranslationStatus.Draft, now);
        }
    }

    private static void Upsert(Recipe recipe, Language lang, RecipeContent content, TranslationStatus status, DateTime now)
    {
        var row = recipe.Translations.FirstOrDefault(t => t.Lang == lang);
        if (row is null)
        {
            recipe.Translations.Add(new RecipeTranslation { Lang = lang, Title = content.Title, Description = content.Description, Status = status, UpdatedAt = now });
            return;
        }

        row.Title = content.Title;
        row.Description = content.Description;
        row.Status = status;
        row.UpdatedAt = now;
    }

    /// <summary>
    /// Frozen (reviewed) recipes keep their structure and draft text, but the Source text always equals the source
    /// original: it is never reviewed, so any difference (e.g. text from an older load) is replaced. Step and note
    /// texts are only touched when the stored shape matches the original; each write happens only if the text differs.
    /// </summary>
    private static void RefreshSourceText(Recipe recipe, LoadableRecipe item, DateTime now, Language source)
    {
        var content = item.ContentOf(source);
        var row = recipe.Translations.FirstOrDefault(t => t.Lang == source);
        if (row is not null && (row.Title != content.Title || row.Description != content.Description || row.Status != TranslationStatus.Source))
        {
            row.Title = content.Title;
            row.Description = content.Description;
            row.Status = TranslationStatus.Source;
            row.UpdatedAt = now;
        }

        var steps = recipe.Steps.OrderBy(s => s.Order).ToList();
        if (steps.Count == content.Steps.Count)
        {
            for (var i = 0; i < steps.Count; i++)
            {
                var stepRow = steps[i].Translations.FirstOrDefault(t => t.Lang == source);
                if (stepRow is not null && stepRow.Text != content.Steps[i])
                {
                    stepRow.Text = content.Steps[i];
                }
            }
        }

        var noted = recipe.Ingredients.OrderBy(i => i.Position)
            .Select(i => i.Translations.FirstOrDefault(t => t.Lang == source))
            .Where(t => t is not null)
            .ToList();
        if (noted.Count == content.Notes.Count)
        {
            for (var i = 0; i < noted.Count; i++)
            {
                if (noted[i]!.Note != content.Notes[i])
                {
                    noted[i]!.Note = content.Notes[i];
                }
            }
        }
    }

    private static void ReplaceContent(Recipe recipe, LoadableRecipe item, Dictionary<string, Guid> productIds, DateTime now, Language source)
    {
        SetTranslations(recipe, item, now, source);

        // Required relationships: removed children are deleted (with their notes and step texts).
        recipe.Ingredients.Clear();
        recipe.Steps.Clear();
        AddIngredientsAndSteps(recipe, item, productIds, source);
    }

    private static void AddIngredientsAndSteps(Recipe recipe, LoadableRecipe item, Dictionary<string, Guid> productIds, Language source)
    {
        var noteIndex = 0;
        foreach (var ingredient in item.Mapped.Ingredients)
        {
            var line = new RecipeIngredient
            {
                Position = ingredient.Position,
                ProductId = productIds[ingredient.ProductKey],
                Quantity = ingredient.Quantity,
                IsOptional = ingredient.IsOptional,
            };

            // NoteBg is the note in the SOURCE language (whatever it is); each content list holds one note per such ingredient.
            if (!string.IsNullOrWhiteSpace(ingredient.NoteBg))
            {
                foreach (var lang in new[] { Language.Bg, Language.En, Language.Fi })
                {
                    line.Translations.Add(new RecipeIngredientTranslation { Lang = lang, Note = item.ContentOf(lang).Notes[noteIndex] });
                }

                noteIndex++;
            }

            recipe.Ingredients.Add(line);
        }

        var stepCount = item.ContentOf(source).Steps.Count;
        for (var i = 0; i < stepCount; i++)
        {
            recipe.Steps.Add(new RecipeStep
            {
                Order = i + 1,
                Translations =
                [
                    new RecipeStepTranslation { Lang = Language.Bg, Text = item.Bg.Steps[i] },
                    new RecipeStepTranslation { Lang = Language.En, Text = item.En.Steps[i] },
                    new RecipeStepTranslation { Lang = Language.Fi, Text = item.Fi.Steps[i] },
                ],
            });
        }
    }
}
