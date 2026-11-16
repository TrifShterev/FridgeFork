using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Saved;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Kitchen;

/// <summary>Shared pieces of the meal-plan use cases.</summary>
internal static class MealPlanViews
{
    public static async Task<KitchenViews> LoadAsync(
        KitchenViewLoader views,
        Guid userId,
        IReadOnlyCollection<MealPlanEntryRecord> entries,
        Language language,
        CancellationToken cancellationToken) =>
        await views.LoadAsync(
            userId,
            language,
            entries.Any(e => e.Kind == KitchenItemKind.SavedMenu),
            entries.Any(e => e.Kind == KitchenItemKind.KitchenMenu),
            cancellationToken);

    public static MealPlanEntryDto Dto(KitchenViews view, MealPlanEntryRecord entry) => new(
        entry.Id,
        entry.Date,
        entry.Slot,
        entry.Position,
        entry.Servings,
        view.Target(entry.Kind, entry.TargetId),
        Utc.From(entry.CreatedAt));

    /// <summary>409 <c>planner-horizon-exceeded</c> when <paramref name="date"/> is after the plan's last plannable day.</summary>
    public static void RequireWithinHorizon(PlanTierLimits tier, DateOnly date, DateTimeOffset now)
    {
        if (tier.PlannerDaysAhead is { } days && MealPlanRules.LastPlannableDate(days, now) is { } last && date > last)
        {
            throw new PlannerHorizonExceededException(days, last);
        }
    }

    public static StateConflictException DayFull() =>
        new(KitchenProblemCodes.MealPlanDayFull, $"A day holds at most {MealPlanRules.MaxEntriesPerDay} planned items.");
}

/// <summary>
/// Use case: the caller's meal plan for a range (at most 100 days), entries resolved like cookbook entries, with the
/// plan's horizon. Needs the planner in the plan (403 <c>feature-requires-pro</c> otherwise: entries kept from a higher
/// plan stay stored, the planner is locked).
/// </summary>
public sealed class GetMealPlanHandler(
    IMealPlanStore store,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits,
    TimeProvider timeProvider)
{
    public async Task<MealPlanResponse> HandleAsync(MealPlanRange range, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(range);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequirePlanner(tier);

        var entries = await store.ListAsync(userId, range.From, range.To, cancellationToken);
        var view = await MealPlanViews.LoadAsync(views, userId, entries, language, cancellationToken);
        return new MealPlanResponse(
            range.From,
            range.To,
            [.. entries.Select(e => MealPlanViews.Dto(view, e))],
            tier.PlannerDaysAhead,
            MealPlanRules.LastPlannableDate(tier.PlannerDaysAhead, timeProvider.GetUtcNow()));
    }
}

/// <summary>
/// Use case: plan a recipe or menu on a day and slot. Needs the planner in the plan (403). The day may be in the past;
/// after the plan's last plannable day: 409 <c>planner-horizon-exceeded</c>. The target must be the caller's (a listed
/// recipe they saved or wrote, a saved menu, or a visible custom menu; 404 otherwise). A full day (20 entries): 409
/// <c>meal-plan-day-full</c>.
/// </summary>
public sealed class AddMealPlanEntryHandler(
    IMealPlanStore store,
    IKitchenTargetReader targetReader,
    CatalogueIndex index,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits,
    TimeProvider timeProvider)
{
    public async Task<MealPlanEntryDto> HandleAsync(AddMealPlanEntryRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequirePlanner(tier);
        MealPlanViews.RequireWithinHorizon(tier, request.Date, timeProvider.GetUtcNow());

        var kind = request.Target.Kind.ToItemKind();
        var targets = await targetReader.ReadAsync(userId, cancellationToken);
        KitchenAccess.RequireOwned(targets, kind, request.Target.Id);
        if (kind == KitchenItemKind.Recipe)
        {
            KitchenAccess.RequireListed(index.Current, request.Target.Id);
        }

        var write = new MealPlanEntryWrite(
            Guid.CreateVersion7(), request.Date, request.Slot, request.Position, kind, request.Target.Id, request.Servings);
        if (await store.AddAsync(userId, write, MealPlanRules.MaxEntriesPerDay, cancellationToken) == KitchenWriteOutcome.LimitReached)
        {
            throw MealPlanViews.DayFull();
        }

        var created = await store.GetAsync(userId, write.Id, cancellationToken)
            ?? throw new EntityNotFoundException("MealPlanEntry", write.Id.ToString());
        var view = await MealPlanViews.LoadAsync(views, userId, [created], language, cancellationToken);
        return MealPlanViews.Dto(view, created);
    }
}

/// <summary>
/// Use case: move or edit a planned entry (date, slot, position, servings; the target never changes). Needs the planner
/// in the plan (403). 404 when the caller has no entry with that id. Moving to another day after the last plannable day:
/// 409 <c>planner-horizon-exceeded</c> (an entry left beyond the horizon by a downgrade can still be edited on its own
/// day). Moving into a full day: 409 <c>meal-plan-day-full</c>.
/// </summary>
public sealed class UpdateMealPlanEntryHandler(
    IMealPlanStore store,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits,
    TimeProvider timeProvider)
{
    public async Task<MealPlanEntryDto> HandleAsync(UpdateMealPlanEntryCommand command, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequirePlanner(tier);

        var current = await store.GetAsync(userId, command.EntryId, cancellationToken)
            ?? throw new EntityNotFoundException("MealPlanEntry", command.EntryId.ToString());
        if (command.Body.Date != current.Date)
        {
            MealPlanViews.RequireWithinHorizon(tier, command.Body.Date, timeProvider.GetUtcNow());
        }

        var change = new MealPlanEntryChange(command.Body.Date, command.Body.Slot, command.Body.Position, command.Body.Servings);
        switch (await store.UpdateAsync(userId, command.EntryId, change, MealPlanRules.MaxEntriesPerDay, cancellationToken))
        {
            case KitchenWriteOutcome.LimitReached:
                throw MealPlanViews.DayFull();
            case KitchenWriteOutcome.NotFound:
                throw new EntityNotFoundException("MealPlanEntry", command.EntryId.ToString());
        }

        var updated = await store.GetAsync(userId, command.EntryId, cancellationToken)
            ?? throw new EntityNotFoundException("MealPlanEntry", command.EntryId.ToString());
        var view = await MealPlanViews.LoadAsync(views, userId, [updated], language, cancellationToken);
        return MealPlanViews.Dto(view, updated);
    }
}

/// <summary>Use case: remove a planned entry. Idempotent; every signed-in user (a locked planner can still be cleared).</summary>
public sealed class DeleteMealPlanEntryHandler(IMealPlanStore store, SavedItemsPlanSync planSync)
{
    public async Task HandleAsync(MealPlanEntryIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        await store.DeleteAsync(userId, command.EntryId, cancellationToken);
    }
}

/// <summary>
/// Use case: put everything planned in a range (at most 100 days) on the shopping list, through the shopping list's own
/// port (<see cref="IShoppingListStore.AddAsync"/>), in one atomic add. Needs the planner in the plan (403) and the
/// shopping list (<c>canUseShoppingList</c>).
/// <list type="number">
/// <item>Each entry stands for its recipe, or for every recipe of its saved or custom menu. Entries whose target is no
/// longer available (a recipe no longer listed, a menu removed or hidden) are skipped and counted in
/// <c>skippedCount</c>.</item>
/// <item>Servings per recipe: the entry's <c>servings</c>, or the recipe's base servings; a recipe planned more than once
/// in the range adds up its servings (capped at 50, the list's maximum). This sets the recipe's servings on the list.</item>
/// <item>Products: every required (not optional) ingredient of each recipe, pantry staples left out (they count as
/// always at hand), with the recipe's lines exactly like the recipe page's "Add to shopping list".</item>
/// <item>Over the list's cap: 409 <c>shopping-list-full</c> and nothing is added.</item>
/// </list>
/// </summary>
public sealed class AddMealPlanToShoppingListHandler(
    IMealPlanStore store,
    IShoppingListStore shoppingList,
    IRecipeIngredientReader ingredients,
    CatalogueIndex index,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits,
    ShoppingListOptions shoppingListOptions)
{
    /// <summary>The most recipes per ingredient read (<see cref="IRecipeIngredientReader.ReadLinesAsync"/>).</summary>
    private const int RecipesPerRead = 12;

    /// <summary>The most products per ingredient read.</summary>
    private const int ProductsPerRead = 100;

    public async Task<MealPlanShoppingListResponse> HandleAsync(MealPlanRange range, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(range);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        KitchenAccess.RequirePlanner(limits.For(level));
        if (!Capabilities.For(level, limits).CanUseShoppingList)
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        var entries = await store.ListAsync(userId, range.From, range.To, cancellationToken);
        var view = await MealPlanViews.LoadAsync(views, userId, entries, Language.Bg, cancellationToken);
        var data = index.Current;

        var servingsByRecipe = new Dictionary<Guid, int>();
        var skipped = 0;
        foreach (var entry in entries)
        {
            var recipeIds = view.RecipesOf(entry.Kind, entry.TargetId);
            var listed = recipeIds?.Where(data.RecipesById.ContainsKey).ToList();
            if (listed is null || listed.Count == 0)
            {
                skipped++;
                continue;
            }

            foreach (var recipeId in listed)
            {
                var servings = entry.Servings ?? data.RecipesById[recipeId].BaseServings;
                servingsByRecipe[recipeId] = Math.Min(
                    ServingsScaler.MaxServings,
                    servingsByRecipe.GetValueOrDefault(recipeId) + Math.Max(1, servings));
            }
        }

        var additions = await AdditionsAsync(data, servingsByRecipe.Keys, cancellationToken);
        if (additions.Count == 0)
        {
            return new MealPlanShoppingListResponse(0, skipped, 0, 0, 0, 0, shoppingListOptions.Limit);
        }

        var recipesUsed = additions.SelectMany(a => a.Lines).Select(l => l.RecipeId).ToHashSet();
        var servingsUsed = servingsByRecipe.Where(kv => recipesUsed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var outcome = await shoppingList.AddAsync(userId, additions, shoppingListOptions.Limit, servingsUsed, cancellationToken);
        if (outcome.LimitReached)
        {
            throw new StateConflictException(ShoppingListProblemCodes.ShoppingListFull, "The shopping list is full.");
        }

        return new MealPlanShoppingListResponse(
            recipesUsed.Count,
            skipped,
            outcome.Added,
            outcome.Updated,
            outcome.Unchanged,
            outcome.TotalCount,
            shoppingListOptions.Limit);
    }

    /// <summary>One addition per product: the required lines of every recipe that needs it (pantry staples left out).</summary>
    private async Task<List<ShoppingListAddition>> AdditionsAsync(
        CatalogueData data,
        IEnumerable<Guid> recipeIds,
        CancellationToken cancellationToken)
    {
        var lines = new List<RecipeIngredientLineRow>();
        foreach (var recipeChunk in recipeIds.Order().Chunk(RecipesPerRead))
        {
            var productIds = recipeChunk
                .SelectMany(id => data.RecipesById[id].Required)
                .Where(id => data.Products.TryGetValue(id, out var product) && !product.IsPantryStaple)
                .Distinct()
                .Order()
                .ToList();
            foreach (var productChunk in productIds.Chunk(ProductsPerRead))
            {
                lines.AddRange(await ingredients.ReadLinesAsync(recipeChunk, productChunk, cancellationToken));
            }
        }

        return
        [
            .. lines
                .Where(row => !row.IsOptional)
                .DistinctBy(row => (row.RecipeId, row.Position))
                .GroupBy(row => row.ProductId)
                .OrderBy(group => group.Key)
                .Select(group => new ShoppingListAddition(
                    group.Key,
                    IsManual: false,
                    [.. group
                        .OrderBy(row => row.RecipeId)
                        .ThenBy(row => row.Position)
                        .Select(row => new ShoppingListSourceLine(row.RecipeId, row.Position, row.Quantity))])),
        ];
    }
}
