using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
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
        CancellationToken cancellationToken,
        bool matchFridge = true) =>
        await views.LoadAsync(
            userId,
            language,
            entries.Select(e => (e.Kind, e.TargetId)),
            cancellationToken,
            matchFridge);

    public static MealPlanEntryDto Dto(KitchenViews view, MealPlanEntryRecord entry) => new(
        entry.Id,
        entry.Date,
        entry.Slot,
        entry.Position,
        entry.Servings,
        view.Target(entry.Kind, entry.TargetId),
        Utc.From(entry.CreatedAt),
        entry.Time);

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
/// Use case: plan a recipe or menu on a day and slot, optionally at a time of day. Needs the planner in the plan (403).
/// The day may be in the past; after the plan's last plannable day: 409 <c>planner-horizon-exceeded</c>. A recipe needs
/// no save: it must be listed in the catalogue index or be the caller's own approved recipe (public or private; 404
/// otherwise, so another user's private recipe looks unknown). A menu must be the caller's (a saved menu or a visible
/// custom menu; 404 otherwise). A full day (20 entries): 409 <c>meal-plan-day-full</c>.
/// </summary>
public sealed class AddMealPlanEntryHandler(
    IMealPlanStore store,
    IKitchenTargetReader targetReader,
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
        if (kind == KitchenItemKind.Recipe)
        {
            // Planning a recipe needs no save: listed, or the caller's own approved recipe.
            await views.RequireAvailableAsync(userId, [request.Target.Id], cancellationToken);
        }
        else
        {
            var targets = await targetReader.ReadAsync(userId, cancellationToken);
            KitchenAccess.RequireOwned(targets, kind, request.Target.Id);
        }

        var write = new MealPlanEntryWrite(
            Guid.CreateVersion7(), request.Date, request.Slot, request.Position, kind, request.Target.Id, request.Servings, request.Time);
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
/// Use case: move or edit a planned entry (date, slot, position, servings, time of day: every field is written, so a
/// null time clears it; the target never changes). Needs the planner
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

        var change = new MealPlanEntryChange(
            command.Body.Date, command.Body.Slot, command.Body.Position, command.Body.Servings, command.Body.Time);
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
/// <c>skippedCount</c>. The caller's own approved recipes (Public or Private, read with
/// <see cref="IOwnRecipeCardReader.GetIngredientsAsync"/> only for ids the index does not hold) count as listed; another
/// user's private recipe, or an own one back in Pending/Rejected or deleted, is skipped like an unlisted one.</item>
/// <item>Servings per recipe: the entry's <c>servings</c>, or the recipe's base servings; a recipe planned more than once
/// in the range adds up its servings (capped at 50, the list's maximum). This sets the recipe's servings on the list.</item>
/// <item>Products: the shopping list's "missing" rule, exactly like <c>POST /me/shopping-list/items</c> without
/// <c>productIds</c>, quantity-aware (<see cref="FridgeShortfall"/>): every product of the recipes (required, optional
/// and pantry staples) is needed at the planned servings, summed over the recipes, and compared once with the caller's
/// account fridge (<see cref="IUserFridgeStore.ListAsync"/>); fully covered products are left out
/// (<c>inFridgeCount</c>), partly covered ones go on with the fridge amount subtracted (<c>partlyInFridgeCount</c>).
/// Lines are read in chunks; nothing is trimmed.</item>
/// <item>Over the list's cap: 409 <c>shopping-list-full</c> and nothing is added (the only refusal for size).</item>
/// </list>
/// </summary>
public sealed class AddMealPlanToShoppingListHandler(
    IMealPlanStore store,
    IShoppingListStore shoppingList,
    IRecipeIngredientReader ingredients,
    IOwnRecipeCardReader ownRecipes,
    IUserFridgeStore fridge,
    CatalogueIndex index,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits,
    ShoppingListOptions shoppingListOptions)
{
    /// <summary>The push, with <see cref="MealPlanShoppingListResponse.PantryStaplesAdded"/> names in Bulgarian (the source language).</summary>
    public Task<MealPlanShoppingListResponse> HandleAsync(MealPlanRange range, CancellationToken cancellationToken) =>
        HandleAsync(range, Language.Bg, cancellationToken);

    /// <summary>The push, with <see cref="MealPlanShoppingListResponse.PantryStaplesAdded"/> names in <paramref name="language"/>.</summary>
    public async Task<MealPlanShoppingListResponse> HandleAsync(MealPlanRange range, Language language, CancellationToken cancellationToken)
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
        var planned = await PlannedRecipes.CollectAsync(
            ownRecipes, view, data, userId, [.. entries.Select(e => new PlannedTarget(e.Kind, e.TargetId, e.Servings))], cancellationToken);

        // The quantity-aware "missing" rule of the shopping list (FridgeShortfall): every line (required, optional,
        // pantry staples), needed at the planned servings (which the add sets on the list), minus the caller's fridge.
        var plan = await RecipeShoppingLines.PlanMissingAsync(
            ingredients, fridge, shoppingList, userId, data, planned.Own, planned.ServingsByRecipe.Keys, planned.ServingsByRecipe, cancellationToken);
        var (additions, inFridgeCount, partlyInFridgeCount, recipesUsed, servingsUsed) = PlannedRecipes.Additions(plan, planned.ServingsByRecipe);

        // Also with no additions (nothing missing): the store then writes nothing and reports the list's size.
        var outcome = await shoppingList.AddAsync(userId, additions, shoppingListOptions.Limit, servingsUsed, cancellationToken);
        if (outcome.LimitReached)
        {
            throw new StateConflictException(ShoppingListProblemCodes.ShoppingListFull, "The shopping list is full.");
        }

        return new MealPlanShoppingListResponse(
            recipesUsed.Count,
            planned.Skipped,
            outcome.Added,
            outcome.Updated,
            outcome.Unchanged,
            outcome.TotalCount,
            shoppingListOptions.Limit,
            inFridgeCount,
            partlyInFridgeCount,
            RecipeShoppingLines.PantryStaplesTouched(plan, data, language));
    }
}

/// <summary>A planned or picked kitchen target (a recipe, a saved menu or a custom menu) and its servings, or null for the recipes' own.</summary>
/// <param name="Kind">The target kind.</param>
/// <param name="TargetId">The recipe or menu id.</param>
/// <param name="Servings">The servings to cook each recipe at, or null for its base servings.</param>
internal sealed record PlannedTarget(KitchenItemKind Kind, Guid TargetId, int? Servings);

/// <summary>The recipes a set of kitchen targets stands for.</summary>
/// <param name="ServingsByRecipe">Every available recipe and the servings it is needed at (summed, capped at 50).</param>
/// <param name="Own">The user's own approved (or company-shared) recipes outside the index, by id.</param>
/// <param name="Skipped">Targets left out because they are no longer available.</param>
internal sealed record PlannedRecipeSet(
    Dictionary<Guid, int> ServingsByRecipe,
    Dictionary<Guid, OwnRecipeIngredients> Own,
    int Skipped);

/// <summary>
/// The menu and servings aggregation of the meal plan's "add to shopping list", shared with the company admin's
/// shopping-list builder (<c>Companies</c>): targets → recipes (menus expanded) with summed servings, and a missing plan →
/// the additions, counts and servings the add uses.
/// </summary>
internal static class PlannedRecipes
{
    /// <summary>
    /// Expands <paramref name="targets"/> (resolved through <paramref name="view"/>, loaded for <paramref name="userId"/>)
    /// into recipes. A target that is not available (a recipe no longer listed, a menu removed or hidden) is skipped and
    /// counted. Recipes the index does not hold count as listed when they are the user's own approved recipes (or shared
    /// with them in their company), read with <see cref="IOwnRecipeCardReader.GetIngredientsAsync"/> in one query.
    /// Servings per recipe: the target's, or the recipe's base servings; a recipe met more than once adds up (capped at
    /// <see cref="ServingsScaler.MaxServings"/>).
    /// </summary>
    public static async Task<PlannedRecipeSet> CollectAsync(
        IOwnRecipeCardReader ownRecipes,
        KitchenViews view,
        CatalogueData data,
        Guid userId,
        IReadOnlyList<PlannedTarget> targets,
        CancellationToken cancellationToken)
    {
        var recipesByTarget = targets.Select(target => view.RecipesOf(target.Kind, target.TargetId)).ToList();

        // The owner path: the user's own approved recipes the index does not hold (a Private one never is) count as
        // listed. One query, only when such ids exist; another user's private recipe is skipped like an unlisted one.
        var unindexed = recipesByTarget
            .Where(ids => ids is not null)
            .SelectMany(ids => ids!)
            .Where(id => !data.RecipesById.ContainsKey(id))
            .Distinct()
            .ToList();
        var own = unindexed.Count == 0
            ? new Dictionary<Guid, OwnRecipeIngredients>()
            : (await ownRecipes.GetIngredientsAsync(userId, unindexed, cancellationToken)).ToDictionary(r => r.Id);

        var servingsByRecipe = new Dictionary<Guid, int>();
        var skipped = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var listed = recipesByTarget[i]?.Where(id => data.RecipesById.ContainsKey(id) || own.ContainsKey(id)).ToList();
            if (listed is null || listed.Count == 0)
            {
                skipped++;
                continue;
            }

            foreach (var recipeId in listed)
            {
                var servings = target.Servings
                    ?? (data.RecipesById.TryGetValue(recipeId, out var recipe) ? recipe.BaseServings : own[recipeId].BaseServings);
                servingsByRecipe[recipeId] = Math.Min(
                    ServingsScaler.MaxServings,
                    servingsByRecipe.GetValueOrDefault(recipeId) + Math.Max(1, servings));
            }
        }

        return new PlannedRecipeSet(servingsByRecipe, own, skipped);
    }

    /// <summary>
    /// The additions of a missing plan (<see cref="FridgeShortfall.Additions"/>), the recipes they come from and the
    /// servings the add sets on the list (only for those recipes).
    /// </summary>
    public static (List<ShoppingListAddition> Additions, int InFridgeCount, int PartlyInFridgeCount, HashSet<Guid> RecipesUsed, Dictionary<Guid, int> ServingsUsed) Additions(
        IReadOnlyList<MissingProduct> plan,
        IReadOnlyDictionary<Guid, int> servingsByRecipe)
    {
        var (additions, inFridgeCount, partlyInFridgeCount) = FridgeShortfall.Additions(plan);
        var recipesUsed = additions.SelectMany(a => a.Lines).Select(l => l.RecipeId).ToHashSet();
        var servingsUsed = servingsByRecipe.Where(kv => recipesUsed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        return (additions, inFridgeCount, partlyInFridgeCount, recipesUsed, servingsUsed);
    }
}
