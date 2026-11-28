using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Companies;

/// <summary>
/// Use case: a member's menus, saved (generated) and custom together, newest first, with the counts and caps of the
/// <b>member's</b> plan (read-only).
/// </summary>
public sealed class ListCompanyUserMenusHandler(
    CompanyMemberResolver members,
    ISavedItemsStore savedItems,
    IKitchenMenuStore kitchenMenus,
    KitchenViewLoader views)
{
    public async Task<KitchenMenuListResponse> HandleAsync(CompanyMemberQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var member = await members.ResolveAsync(query.UserId, forWrite: false, cancellationToken);
        var saved = await savedItems.ListAsync(member.UserId, cancellationToken);
        var custom = await kitchenMenus.ListAsync(member.UserId, cancellationToken);
        var view = await views.WithAsync(member.UserId, language, saved.Menus, custom.Menus, null, cancellationToken, matchFridge: false);
        return new KitchenMenuListResponse(
            view.AllMenus(),
            saved.Menus.Count,
            member.Tier.SavedMenus,
            custom.Menus.Count,
            member.Tier.CustomMenus,
            custom.HiddenCount);
    }
}

/// <summary>
/// Use case: a member's meal plan for a range (at most 100 days), read-only, with the horizon of the <b>member's</b>
/// plan. 403 <c>feature-requires-pro</c> when the member's plan has no planner.
/// </summary>
public sealed class GetCompanyUserMealPlanHandler(
    CompanyMemberResolver members,
    IMealPlanStore store,
    KitchenViewLoader views,
    TimeProvider timeProvider)
{
    public async Task<MealPlanResponse> HandleAsync(CompanyMealPlanQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var member = await members.ResolveAsync(query.UserId, forWrite: false, cancellationToken);
        KitchenAccess.RequirePlanner(member.Tier);

        var entries = await store.ListAsync(member.UserId, query.From, query.To, cancellationToken);
        var view = await MealPlanViews.LoadAsync(views, member.UserId, entries, language, cancellationToken, matchFridge: false);
        return new MealPlanResponse(
            query.From,
            query.To,
            [.. entries.Select(e => MealPlanViews.Dto(view, e))],
            member.Tier.PlannerDaysAhead,
            MealPlanRules.LastPlannableDate(member.Tier.PlannerDaysAhead, timeProvider.GetUtcNow()));
    }
}

/// <summary>Use case: a member's shopping list, read-only (the same view as <c>GET /me/shopping-list</c>).</summary>
public sealed class GetCompanyUserShoppingListHandler(
    CompanyMemberResolver members,
    IShoppingListStore store,
    CatalogueIndex index,
    IOwnRecipeCardReader ownRecipes,
    ShoppingListOptions options,
    ISavedItemsStore? savedItems = null,
    IKitchenMenuStore? kitchenMenus = null)
{
    public async Task<ShoppingListResponse> HandleAsync(CompanyMemberQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var member = await members.ResolveAsync(query.UserId, forWrite: false, cancellationToken);
        return await ShoppingListView.BuildAsync(
            store, index, ownRecipes, options, member.UserId, language, cancellationToken, new ShoppingListMenus(savedItems, kitchenMenus));
    }
}

/// <summary>What a company shopping-list build would add to a member's list (shared by the preview and the build).</summary>
/// <param name="Member">The member.</param>
/// <param name="Plan">The "missing" decision per product.</param>
/// <param name="Planned">The recipes picked, with servings.</param>
/// <param name="Records">The member's list now.</param>
internal sealed record CompanyShoppingPlan(
    CompanyMember Member,
    IReadOnlyList<MissingProduct> Plan,
    PlannedRecipeSet Planned,
    IReadOnlyList<ShoppingListItemRecord> Records);

/// <summary>
/// Plans a company shopping-list build for a member: the picked custom menus, saved menus and/or meal-plan range,
/// expanded into recipes with their servings (the meal plan's aggregation, <see cref="PlannedRecipes"/>), compared with
/// the <b>chosen</b> fridge (any visible fridge of the member; <see cref="IFridgeItemStore"/>) and the member's list with
/// the quantity-aware "missing" rule (<see cref="FridgeShortfall"/>).
/// <list type="bullet">
/// <item>The write guards apply (<see cref="CompanyAccess.EnsureCanWrite"/>), also for the preview.</item>
/// <item>The fridge must be a visible fridge of the member (404). Every picked custom or saved menu must be one of the
/// member's visible menus (404). Planned entries that are no longer available are skipped and counted.</item>
/// <item>A meal-plan range needs the planner in the member's plan (403 <c>feature-requires-pro</c>).</item>
/// <item>Recipes outside the index count when they are the member's own approved recipes or shared in the company.</item>
/// </list>
/// </summary>
public sealed class CompanyShoppingListPlanner(
    CompanyMemberResolver members,
    IFridgeItemStore fridgeItems,
    IMealPlanStore mealPlan,
    IShoppingListStore shoppingList,
    IRecipeIngredientReader ingredients,
    IOwnRecipeCardReader ownRecipes,
    CatalogueIndex index,
    KitchenViewLoader views)
{
    internal async Task<CompanyShoppingPlan> PlanAsync(CompanyShoppingListCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var body = command.Body;
        var member = await members.ResolveAsync(command.UserId, forWrite: true, cancellationToken);
        if (body.MealPlan is not null)
        {
            KitchenAccess.RequirePlanner(member.Tier);
        }

        var items = await fridgeItems.ListAsync(member.UserId, body.FridgeId, cancellationToken)
            ?? throw new EntityNotFoundException("Fridge", body.FridgeId.ToString());

        var targets = new List<PlannedTarget>();
        targets.AddRange((body.CustomMenuIds ?? []).Distinct().Select(id => new PlannedTarget(KitchenItemKind.KitchenMenu, id, null)));
        targets.AddRange((body.SavedMenuIds ?? []).Distinct().Select(id => new PlannedTarget(KitchenItemKind.SavedMenu, id, null)));
        if (body.MealPlan is { } range)
        {
            var entries = await mealPlan.ListAsync(member.UserId, range.From, range.To, cancellationToken);
            targets.AddRange(entries.Select(e => new PlannedTarget(e.Kind, e.TargetId, e.Servings)));
        }

        var view = await views.LoadAsync(member.UserId, Language.Bg, targets.Select(t => (t.Kind, t.TargetId)), cancellationToken, matchFridge: false);
        foreach (var id in body.CustomMenuIds ?? [])
        {
            if (!view.CustomById.ContainsKey(id))
            {
                throw new EntityNotFoundException("KitchenMenu", id.ToString());
            }
        }

        foreach (var id in body.SavedMenuIds ?? [])
        {
            if (!view.SavedById.ContainsKey(id))
            {
                throw new EntityNotFoundException("SavedMenu", id.ToString());
            }
        }

        var data = index.Current;
        var planned = await PlannedRecipes.CollectAsync(ownRecipes, view, data, member.UserId, targets, cancellationToken);
        var plan = await RecipeShoppingLines.PlanMissingAsync(
            ingredients,
            items,
            shoppingList,
            member.UserId,
            data,
            planned.Own,
            planned.ServingsByRecipe.Keys,
            planned.ServingsByRecipe,
            cancellationToken);
        var records = await shoppingList.ListAsync(member.UserId, cancellationToken);
        return new CompanyShoppingPlan(member, plan, planned, records);
    }
}

/// <summary>
/// Use case: what a shopping-list build would put on a member's list, per product (need, what the chosen fridge holds,
/// what is left to buy), with <c>projectedTotal</c> and the list's <c>limit</c>. Nothing is written. See
/// <see cref="CompanyShoppingListPlanner"/> for the rules.
/// </summary>
public sealed class PreviewCompanyShoppingListHandler(CompanyShoppingListPlanner planner, CatalogueIndex index, ShoppingListOptions options)
{
    public async Task<CompanyShoppingListPreviewResponse> HandleAsync(
        CompanyShoppingListCommand command,
        Language language,
        CancellationToken cancellationToken)
    {
        var planned = await planner.PlanAsync(command, cancellationToken);
        var data = index.Current;
        var onList = planned.Records.Select(r => r.ProductId).ToHashSet();
        var (additions, inFridgeCount, partlyInFridgeCount, _, _) = PlannedRecipes.Additions(planned.Plan, planned.Planned.ServingsByRecipe);

        var items = new List<CompanyShoppingListPreviewItemDto>(planned.Plan.Count);
        foreach (var product in planned.Plan)
        {
            if (!data.Products.TryGetValue(product.ProductId, out var catalogueProduct))
            {
                continue;
            }

            var coverage = product.Outcome switch
            {
                MissingOutcome.Partial => FridgeCoverage.Partial,
                MissingOutcome.Covered => FridgeCoverage.Covered,
                MissingOutcome.NotCompared => FridgeCoverage.NotCompared,
                _ => FridgeCoverage.Missing,
            };
            items.Add(new CompanyShoppingListPreviewItemDto(
                product.ProductId,
                catalogueProduct.NameIn(language),
                catalogueProduct.Category,
                catalogueProduct.IsPantryStaple,
                coverage,
                [.. product.Need.Select(QuantityDto.From)],
                product.Fridge is null ? null : QuantityDto.From(product.Fridge),
                [.. product.ToBuy.Select(QuantityDto.From)],
                onList.Contains(product.ProductId)));
        }

        var projected = planned.Records.Count + additions.Count(a => !onList.Contains(a.ProductId));
        return new CompanyShoppingListPreviewResponse(
            [.. items.OrderBy(i => i.Category).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ProductId)],
            planned.Planned.ServingsByRecipe.Count,
            planned.Planned.Skipped,
            planned.Plan.Count(p => p.Outcome is not (MissingOutcome.Covered or MissingOutcome.AlreadyOnList)),
            inFridgeCount,
            partlyInFridgeCount,
            planned.Records.Count,
            projected,
            options.Limit);
    }
}

/// <summary>
/// Use case: a company admin puts the missing products of the picked menus and/or meal-plan range on the <b>member's</b>
/// shopping list, compared with the chosen fridge (see <see cref="CompanyShoppingListPlanner"/>), in one atomic add
/// (<see cref="IShoppingListStore.AddAsync"/>): over the cap 409 <c>shopping-list-full</c> and nothing is added. The
/// recipes' servings are set on the list. Audited (<c>company.shopping-list.build</c>).
/// </summary>
public sealed class BuildCompanyShoppingListHandler(
    CompanyShoppingListPlanner planner,
    IShoppingListStore shoppingList,
    IAuditLogWriter audit,
    ShoppingListOptions options)
{
    public async Task<CompanyShoppingListBuildResponse> HandleAsync(CompanyShoppingListCommand command, CancellationToken cancellationToken)
    {
        var planned = await planner.PlanAsync(command, cancellationToken);
        var member = planned.Member;
        var (additions, inFridgeCount, partlyInFridgeCount, recipesUsed, servingsUsed) =
            PlannedRecipes.Additions(planned.Plan, planned.Planned.ServingsByRecipe);

        // Also with no additions (nothing missing): the store then writes nothing and reports the list's size.
        var outcome = await shoppingList.AddAsync(member.UserId, additions, options.Limit, servingsUsed, cancellationToken);
        if (outcome.LimitReached)
        {
            throw new StateConflictException(ShoppingListProblemCodes.ShoppingListFull, "The shopping list is full.");
        }

        await audit.WriteAsync(
            new AuditEntry(
                member.Actor.ActorId,
                AuditActions.CompanyShoppingListBuild,
                "User",
                member.UserId.ToString(),
                member.Actor.Ip,
                member.Actor.Details(new(StringComparer.Ordinal)
                {
                    ["fridgeId"] = command.Body.FridgeId,
                    ["customMenus"] = command.Body.CustomMenuIds?.Count ?? 0,
                    ["savedMenus"] = command.Body.SavedMenuIds?.Count ?? 0,
                    ["mealPlanFrom"] = command.Body.MealPlan?.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ["mealPlanTo"] = command.Body.MealPlan?.To.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ["recipes"] = recipesUsed.Count,
                    ["added"] = outcome.Added,
                    ["updated"] = outcome.Updated,
                    ["skipped"] = planned.Planned.Skipped,
                })),
            cancellationToken);

        return new CompanyShoppingListBuildResponse(
            recipesUsed.Count,
            planned.Planned.Skipped,
            outcome.Added,
            outcome.Updated,
            outcome.Unchanged,
            outcome.TotalCount,
            options.Limit,
            inFridgeCount,
            partlyInFridgeCount);
    }
}
