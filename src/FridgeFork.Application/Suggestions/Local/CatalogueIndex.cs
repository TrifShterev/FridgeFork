using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// The in-memory catalogue (AGENTS.md rule 6): loaded once at start-up, updated in-process after approvals and user
/// recipe changes, fully reloaded after an import. No database query runs per search.
/// <para>
/// Singleton. Each version is an immutable <see cref="CatalogueData"/>; writers build a new version under a lock
/// and swap the reference, so readers never block and never see a partial update. In-process updates assume one
/// API replica (the cost cap's maximum).
/// </para>
/// </summary>
public sealed class CatalogueIndex(TimeProvider timeProvider)
{
    private readonly Lock _writeLock = new();
    private volatile CatalogueData? _data;

    /// <summary>True once the first full load has finished.</summary>
    public bool IsReady => _data is not null;

    /// <summary>The current version, or null before the first load.</summary>
    public CatalogueData? Snapshot => _data;

    /// <summary>The current version. Throws <see cref="CatalogueNotReadyException"/> before the first load.</summary>
    public CatalogueData Current => _data ?? throw new CatalogueNotReadyException();

    /// <summary>Replaces the whole index with <paramref name="snapshot"/>.</summary>
    public void Load(CatalogueSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var recipes = new Dictionary<Guid, CatalogueRecipeRow>();
        foreach (var recipe in snapshot.Recipes)
        {
            recipes[recipe.Id] = recipe;
        }

        var products = new Dictionary<Guid, CatalogueProductRow>();
        foreach (var product in snapshot.Products)
        {
            products[product.Id] = product;
        }

        var data = new CatalogueData(recipes, products, timeProvider.GetUtcNow());
        lock (_writeLock)
        {
            _data = data;
        }
    }

    /// <summary>
    /// Applies a partial read: every id in <paramref name="refreshedRecipeIds"/> is first removed, then the recipes
    /// in <paramref name="changes"/> are (re-)added, so recipes that became hidden or were deleted disappear.
    /// Products in <paramref name="changes"/> replace their previous versions. Ignored before the first full load
    /// (that load will include the changes).
    /// </summary>
    public void Apply(CatalogueSnapshot changes, IReadOnlyCollection<Guid> refreshedRecipeIds)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(refreshedRecipeIds);
        lock (_writeLock)
        {
            var current = _data;
            if (current is null)
            {
                return;
            }

            var recipes = new Dictionary<Guid, CatalogueRecipeRow>(current.RecipeRows);
            foreach (var id in refreshedRecipeIds)
            {
                recipes.Remove(id);
            }

            foreach (var recipe in changes.Recipes)
            {
                recipes[recipe.Id] = recipe;
            }

            var products = new Dictionary<Guid, CatalogueProductRow>(current.ProductRows);
            foreach (var product in changes.Products)
            {
                products[product.Id] = product;
            }

            _data = new CatalogueData(recipes, products, timeProvider.GetUtcNow());
        }
    }

    /// <summary>
    /// Replaces the names of one product (after an admin edit; <paramref name="names"/> is every translation row of the
    /// product as stored). Everything else about the product and every recipe stay as they are, so no database read is
    /// needed. Ignored before the first full load and for a product the index does not hold (the next load picks it up).
    /// </summary>
    public void ApplyProductNames(Guid productId, IReadOnlyList<CatalogueProductNameRow> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_writeLock)
        {
            var current = _data;
            if (current is null || !current.ProductRows.TryGetValue(productId, out var row))
            {
                return;
            }

            var products = new Dictionary<Guid, CatalogueProductRow>(current.ProductRows)
            {
                [productId] = row with { Names = [.. names] },
            };
            _data = new CatalogueData(new Dictionary<Guid, CatalogueRecipeRow>(current.RecipeRows), products, timeProvider.GetUtcNow());
        }
    }

    /// <summary>
    /// Replaces the allergens of one product after an admin review, without a database read (like
    /// <see cref="ApplyProductNames"/>). <paramref name="allergens"/> is kept only when <paramref name="isConfirmed"/>;
    /// otherwise the product holds none. Ignored before the first full load and for a product the index does not hold.
    /// </summary>
    public void ApplyProductAllergens(Guid productId, FridgeFork.Domain.Catalogue.Allergen allergens, bool isConfirmed)
    {
        lock (_writeLock)
        {
            var current = _data;
            if (current is null || !current.ProductRows.TryGetValue(productId, out var row))
            {
                return;
            }

            var products = new Dictionary<Guid, CatalogueProductRow>(current.ProductRows)
            {
                [productId] = row with
                {
                    Allergens = isConfirmed ? allergens : FridgeFork.Domain.Catalogue.Allergen.None,
                    IsAllergenConfirmed = isConfirmed,
                },
            };
            _data = new CatalogueData(new Dictionary<Guid, CatalogueRecipeRow>(current.RecipeRows), products, timeProvider.GetUtcNow());
        }
    }

    /// <summary>
    /// Applies stored nutrition recalculations in place (nutrition plan section 5.5: "patches <c>CatalogueIndex</c> in
    /// memory"): no database read and no rebuild of the index version, only the recipe's row and its
    /// <see cref="IndexedRecipe.Nutrition"/> are swapped. The Admin hide and the Admin acceptance already held for a
    /// recipe are kept, and <c>NeedsReview</c> is worked out from that acceptance (<see cref="RecipeReviewPolicy"/>),
    /// so this and <see cref="ApplyNutritionReview"/> give the same result in either order. Recipes the index
    /// does not hold are ignored (not public, or no load yet: the next load reads the stored values). Returns how many
    /// recipes were patched.
    /// </summary>
    public int ApplyNutrition(IReadOnlyCollection<RecipeNutritionPatch> patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        if (patches.Count == 0)
        {
            return 0;
        }

        var patched = 0;
        lock (_writeLock)
        {
            var current = _data;
            if (current is null)
            {
                return 0;
            }

            foreach (var patch in patches)
            {
                if (!current.RecipeRows.TryGetValue(patch.RecipeId, out var row))
                {
                    continue;
                }

                var nutrition = patch.ToRow(row.Nutrition?.HiddenByAdmin ?? false, row.Nutrition?.ReviewAcceptance);
                current.ReplaceRecipeRow(row with { Nutrition = nutrition });
                if (current.RecipesById.TryGetValue(patch.RecipeId, out var indexed))
                {
                    indexed.Nutrition = RecipeCardNutrition.From(nutrition);
                    patched++;
                }
            }
        }

        return patched;
    }

    /// <summary>
    /// Sets or clears the Admin hide of one recipe's nutrition in place (after <c>PUT /admin/nutrition/recipes/{id}/hidden</c>),
    /// keeping its values. Ignored when the index does not hold the recipe (the next load reads the stored flag). Returns true
    /// when a listed recipe was patched.
    /// </summary>
    public bool ApplyNutritionHidden(Guid recipeId, bool hidden)
    {
        lock (_writeLock)
        {
            var current = _data;
            if (current is null || !current.RecipeRows.TryGetValue(recipeId, out var row))
            {
                return false;
            }

            // No card row means Unavailable (or not calculated): a hide still has to be remembered, so a later
            // recalculation patch to High or Medium does not show what the Admin hid.
            var nutrition = row.Nutrition
                ?? (hidden
                    ? new CatalogueNutritionRow(Domain.Nutrition.NutritionStatus.Unavailable, null, null, null, null, row.BaseServings, false, false)
                    : null);
            if (nutrition is null || nutrition.HiddenByAdmin == hidden)
            {
                return false;
            }

            var changed = nutrition with { HiddenByAdmin = hidden };
            current.ReplaceRecipeRow(row with { Nutrition = changed });
            if (current.RecipesById.TryGetValue(recipeId, out var indexed))
            {
                indexed.Nutrition = RecipeCardNutrition.From(changed);
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Sets (or, with null, clears) the Admin acceptance of one recipe's flagged nutrition in place (after
    /// <c>PUT /admin/nutrition/recipes/{id}/review</c>) and works out <c>NeedsReview</c> again from the values held. The
    /// acceptance is kept through later <see cref="ApplyNutrition"/> patches. Ignored when the index does not hold the recipe
    /// (the next load reads the stored columns). Returns true when a listed recipe was patched.
    /// </summary>
    public bool ApplyNutritionReview(Guid recipeId, RecipeReviewAcceptance? acceptance)
    {
        lock (_writeLock)
        {
            var current = _data;
            if (current is null || !current.RecipeRows.TryGetValue(recipeId, out var row))
            {
                return false;
            }

            // Like the hide: an acceptance has to be remembered also while there is no card value.
            var nutrition = row.Nutrition
                ?? (acceptance is not null
                    ? new CatalogueNutritionRow(Domain.Nutrition.NutritionStatus.Unavailable, null, null, null, null, row.BaseServings, false, false)
                    : null);
            if (nutrition is null || nutrition.ReviewAcceptance == acceptance)
            {
                return false;
            }

            // A row flagged without stored rules (calculated before they were stored) stays flagged until its recalculation.
            var changed = nutrition with
            {
                ReviewAcceptance = acceptance,
                NeedsReview = nutrition.ReviewRules == Domain.Nutrition.RecipeReviewRules.None
                    ? nutrition.NeedsReview
                    : RecipeReviewPolicy.NeedsReview(
                        nutrition.ReviewRules, RecipeReviewPolicy.KcalPerServing(nutrition.EnergyKcal, nutrition.BaseServings), acceptance),
            };
            current.ReplaceRecipeRow(row with { Nutrition = changed });
            if (current.RecipesById.TryGetValue(recipeId, out var indexed))
            {
                indexed.Nutrition = RecipeCardNutrition.From(changed);
                return true;
            }

            return false;
        }
    }
}

/// <summary>
/// Loads the <see cref="CatalogueIndex"/> through <see cref="ICatalogueReader"/>. Scoped (the reader is scoped).
/// Used by the start-up hosted service, by <c>POST /admin/catalogue/reload</c> and by approval handlers.
/// </summary>
public sealed class CatalogueIndexRefresher(ICatalogueReader reader, CatalogueIndex index)
{
    /// <summary>Full reload. Returns the number of listed recipes.</summary>
    public async Task<int> ReloadAsync(CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAllAsync(cancellationToken);
        index.Load(snapshot);
        return index.Current.Recipes.Count;
    }

    /// <summary>Re-reads the given recipes (and their products) and applies them in-process.</summary>
    public async Task RefreshRecipesAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return;
        }

        var changes = await reader.ReadRecipesAsync(recipeIds, cancellationToken);
        index.Apply(changes, recipeIds);
    }
}
