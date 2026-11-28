using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.ShoppingList;

/// <summary>Problem codes of the shopping-list use cases.</summary>
public static class ShoppingListProblemCodes
{
    /// <summary>The add would take the list over its cap (<see cref="ShoppingListOptions.MaxItems"/>); nothing was added (409).</summary>
    public const string ShoppingListFull = "shopping-list-full";
}

/// <summary>
/// The <c>ShoppingList</c> configuration section. Registered as a singleton by the API (bound from configuration), with
/// these defaults when the section is missing.
/// </summary>
public sealed record ShoppingListOptions
{
    public const string SectionName = "ShoppingList";

    /// <summary>The default cap on items per list.</summary>
    public const int DefaultMaxItems = 200;

    /// <summary>How many items one user's list may hold (<c>ShoppingList:MaxItems</c>, default 200). Negative values count as 0.</summary>
    public int MaxItems { get; init; } = DefaultMaxItems;

    /// <summary>The cap the handlers apply.</summary>
    internal int Limit => Math.Max(0, MaxItems);
}

// ---------------------------------------------------------------- Contracts

/// <summary>The caller's shopping list (<c>GET /api/v1/me/shopping-list</c>).</summary>
/// <param name="Items">The items, oldest first (<c>addedAt</c>, then <c>productId</c>), names in the request language.</param>
/// <param name="TotalCount">The number of items in <c>items</c>.</param>
/// <param name="CheckedCount">How many of them are ticked off as bought.</param>
/// <param name="Limit">The most items the list may hold; adding more answers 409 <c>shopping-list-full</c>.</param>
public sealed record ShoppingListResponse(
    IReadOnlyList<ShoppingListItemDto> Items,
    int TotalCount,
    int CheckedCount,
    int Limit);

/// <summary>One product on the shopping list.</summary>
/// <param name="ProductId">The product (the id to check or remove it with).</param>
/// <param name="Name">The product name in the request language (the Bulgarian name when it has none there).</param>
/// <param name="Category">The product group (for grouping and the category dot).</param>
/// <param name="IsPantryStaple">A pantry staple (salt, oil, ...): matching counts it as available, but it can still be bought.</param>
/// <param name="IsChecked">Ticked off as bought.</param>
/// <param name="IsManual">The user added it by hand (at least once), not only from a recipe.</param>
/// <param name="AddedAt">When it was first added (UTC).</param>
/// <param name="Total">
/// The amount to buy: every source line scaled to its recipe's chosen <c>servings</c> and summed, minus <c>inFridge</c>
/// when there is one (each bound clamped at 0, so an amount of 0 means the fridge snapshot covers it now, e.g. after
/// lowering the servings). Null when the lines have no amounts or their units cannot be added up (then show each
/// source's <c>quantities</c>, and <c>inFridge</c> next to them).
/// </param>
/// <param name="InFridge">
/// What the caller had in the fridge when "add missing" put the item on the list and the fridge did not cover it fully
/// (a single amount with a unit), already subtracted from <c>total</c>; null when nothing was subtracted. A snapshot:
/// later fridge changes do not alter it; servings changes rescale the sources and <c>total</c> = scaled sum − this.
/// </param>
/// <param name="Sources">
/// The recipes it is on the list for, listed recipes first (by title in the request language), then recipes that are
/// no longer listed. Empty for an item added only by hand. Their <c>quantities</c> are each recipe's full need (the
/// fridge is subtracted only from <c>total</c>).
/// </param>
public sealed record ShoppingListItemDto(
    Guid ProductId,
    string Name,
    ProductCategory Category,
    bool IsPantryStaple,
    bool IsChecked,
    bool IsManual,
    DateTimeOffset AddedAt,
    QuantityDto? Total,
    QuantityDto? InFridge,
    IReadOnlyList<ShoppingListSourceDto> Sources);

/// <summary>A recipe a shopping-list item was added for.</summary>
/// <param name="RecipeId">The recipe id.</param>
/// <param name="Slug">
/// The recipe page slug, or null when the recipe is no longer listed (hidden or deleted since). The caller's own approved
/// recipes, Private ones included, count as listed.
/// </param>
/// <param name="Title">The recipe title in the request language, or null when the recipe is no longer listed.</param>
/// <param name="Quantities">
/// What this recipe needs of the product at <c>servings</c>: each line scaled exactly like the recipe page's
/// <c>?servings=</c> (linear, rounded per unit; "to taste" unscaled), then one amount per unit (grams and kilograms,
/// millilitres and litres are added up); empty when its lines carry no amount ("to taste").
/// </param>
/// <param name="Servings">The servings the user wants of this recipe (1–50; change it with <c>PUT .../recipes/{recipeId}/servings</c>).</param>
/// <param name="BaseServings">The servings the recipe is written for (equal to <c>servings</c> when the amounts are unscaled).</param>
/// <param name="MenuName">
/// The name of the caller's menu this recipe came with ("For Carrot bake · Mediterranean menu"), or null. Derived when the
/// list is read, not stored: the newest of the caller's visible menus (saved or custom) whose recipes are <b>all</b> on
/// the list and that includes this recipe. Its user-given name (a custom menu's name, or a renamed saved menu's); null
/// when no such menu exists or the menu is an unnamed saved menu (then <paramref name="MenuTheme"/> is set). Plain text.
/// </param>
/// <param name="MenuTheme">
/// The theme (usually a cuisine code, e.g. <c>mediterranean</c>) of that menu when it is an unnamed saved menu, so the
/// app can say "Mediterranean menu"; null otherwise.
/// </param>
public sealed record ShoppingListSourceDto(
    Guid RecipeId,
    string? Slug,
    string? Title,
    IReadOnlyList<QuantityDto> Quantities,
    int Servings,
    int BaseServings,
    string? MenuName,
    string? MenuTheme);

/// <summary>
/// The body of <c>POST /api/v1/me/shopping-list/items</c>. Three modes:
/// <list type="bullet">
/// <item><b>Missing</b> (<c>recipeIds</c> given, <c>productIds</c> omitted or null): the server adds every ingredient
/// of the recipes (required, optional and pantry staples alike) that the caller's account fridge (<c>/me/fridge</c>)
/// does not cover, quantity-aware: a product partly in the fridge goes on with the fridge amount subtracted from its
/// total (3 bananas needed, 1 in the fridge → 2).</item>
/// <item><b>Chosen</b> (<c>recipeIds</c> and <c>productIds</c>): exactly those products, each an ingredient (any line)
/// of at least one of the recipes. The fridge is not consulted.</item>
/// <item><b>Manual</b> (<c>recipeIds</c> empty, <c>productIds</c> given): active catalogue products added by hand.</item>
/// </list>
/// </summary>
/// <param name="RecipeIds">
/// The recipes (0–300, no duplicates). Each must be listed, or be the caller's own approved recipe (Public or Private);
/// anything else is 404. Empty only for a manual add (then <c>productIds</c> is required).
/// </param>
/// <param name="ProductIds">
/// Optional. Omitted (or null) with recipes: add what is missing from the caller's fridge. Given: the products to add
/// (1–500, no duplicates); with recipes each must be an ingredient of at least one of them (required or optional;
/// pantry staples are accepted), otherwise 400 on <c>productIds[i]</c>.
/// </param>
/// <param name="Servings">
/// Optional: the servings to buy for (1–50). Only with exactly one recipe in <c>recipeIds</c> (400 on <c>servings</c>
/// otherwise, also for a manual add). Given, it sets that recipe's servings on the list (also when the recipe was
/// already there); omitted, a recipe new to the list starts at its base servings and one already there keeps its value.
/// </param>
public sealed record AddShoppingListItemsRequest(IReadOnlyList<Guid> RecipeIds, IReadOnlyList<Guid>? ProductIds = null, int? Servings = null);

/// <summary>What an add did (<c>POST /api/v1/me/shopping-list/items</c>).</summary>
/// <param name="Added">Products that were not on the list and now are.</param>
/// <param name="Updated">Products already on the list that gained a recipe or the "added by you" mark; they are un-checked again.</param>
/// <param name="AlreadyOnList">Products already on the list that the add did not change.</param>
/// <param name="TotalCount">The number of items on the list now.</param>
/// <param name="Limit">The most items the list may hold.</param>
/// <param name="InFridgeCount">
/// Missing mode only: distinct ingredients of the recipes that were left out because the caller's fridge covers them
/// fully (enough of it, an amount-less fridge item, or a "to taste" ingredient that is there); 0 in the other modes.
/// <c>added + updated + alreadyOnList</c> = 0 with <c>inFridgeCount</c> &gt; 0 means "you have everything".
/// </param>
/// <param name="PartlyInFridgeCount">
/// Missing mode only: distinct ingredients that were added with the fridge amount subtracted (the fridge has some, but
/// not enough); they are also counted in <c>added</c>/<c>updated</c>. 0 in the other modes.
/// </param>
/// <param name="PantryStaplesAdded">
/// Missing mode only, optional: the pantry staples (salt, oil, ...) this call put on the list, so the app can remind the
/// user to check the pantry and offer "Remove them". Each one is either a new item (counted in <c>added</c>) or an item
/// already on the list that gained a recipe source from this call (counted in <c>updated</c>); a staple the call left
/// unchanged (<c>alreadyOnList</c>) or that the fridge covers is not listed. Ordered by name. Null (or absent) when the
/// call touched no pantry staple, and always null in chosen and manual mode (the user picked those products).
/// </param>
public sealed record AddShoppingListItemsResponse(
    int Added,
    int Updated,
    int AlreadyOnList,
    int TotalCount,
    int Limit,
    int InFridgeCount,
    int PartlyInFridgeCount,
    IReadOnlyList<PantryStapleAddedDto>? PantryStaplesAdded = null)
{
    /// <summary>Value equality, <see cref="PantryStaplesAdded"/> compared element by element (not by list reference).</summary>
    public bool Equals(AddShoppingListItemsResponse? other) =>
        other is not null
        && Added == other.Added
        && Updated == other.Updated
        && AlreadyOnList == other.AlreadyOnList
        && TotalCount == other.TotalCount
        && Limit == other.Limit
        && InFridgeCount == other.InFridgeCount
        && PartlyInFridgeCount == other.PartlyInFridgeCount
        && PantryStapleAddedDto.SameList(PantryStaplesAdded, other.PantryStaplesAdded);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(Added, Updated, AlreadyOnList, TotalCount, Limit, InFridgeCount, PartlyInFridgeCount, PantryStaplesAdded?.Count ?? -1);
}

/// <summary>A pantry staple an "add missing" put on the shopping list (new, or with a new recipe source).</summary>
/// <param name="ProductId">
/// The product, which is also the shopping-list item's id: remove it with <c>DELETE /me/shopping-list/items/{productId}</c>,
/// or several at once with <c>POST /me/shopping-list/items/remove</c>.
/// </param>
/// <param name="Name">The product name in the request language (the Bulgarian name when it has none there).</param>
public sealed record PantryStapleAddedDto(Guid ProductId, string Name)
{
    /// <summary>Both null, or the same staples in the same order (the response records' value equality).</summary>
    internal static bool SameList(IReadOnlyList<PantryStapleAddedDto>? a, IReadOnlyList<PantryStapleAddedDto>? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.SequenceEqual(b));
}

/// <summary>The query of <c>GET /api/v1/me/shopping-list/preview</c>.</summary>
/// <param name="RecipeId">The recipe (listed, or the caller's own approved recipe; 404 otherwise).</param>
/// <param name="Servings">The servings to buy for (1–50), or null for the recipe's base servings.</param>
public sealed record ShoppingListPreviewQuery(Guid RecipeId, int? Servings);

/// <summary>
/// What one recipe needs and what of it the caller's fridge covers (<c>GET /api/v1/me/shopping-list/preview</c>): the
/// recipe page's "shopping list for this recipe", computed with the same rule as "add missing", so the client does no
/// unit math.
/// </summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Servings">The servings the amounts are scaled to.</param>
/// <param name="BaseServings">The servings the recipe is written for.</param>
/// <param name="Items">One entry per product of the recipe (required, optional and pantry staples), in recipe order.</param>
/// <param name="ToBuyCount">Products with something to buy (coverage <c>missing</c>, <c>partial</c> or <c>notCompared</c>).</param>
/// <param name="PartlyInFridgeCount">Products with coverage <c>partial</c>.</param>
/// <param name="InFridgeCount">Products with coverage <c>covered</c>.</param>
public sealed record ShoppingListPreviewResponse(
    Guid RecipeId,
    int Servings,
    int BaseServings,
    IReadOnlyList<ShoppingListPreviewItemDto> Items,
    int ToBuyCount,
    int PartlyInFridgeCount,
    int InFridgeCount);

/// <summary>One product of a recipe and how much of it is left to buy.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Name">The product name in the request language (the Bulgarian name when it has none there).</param>
/// <param name="Category">The product group.</param>
/// <param name="IsPantryStaple">A pantry staple (salt, oil, ...).</param>
/// <param name="IsOptional">Every line of the recipe that names the product is optional.</param>
/// <param name="Coverage">How much of it the fridge covers.</param>
/// <param name="Need">
/// What the recipe needs at <c>servings</c>: its lines scaled like the recipe page and summed per unit (grams and
/// kilograms, millilitres and litres add up); empty when the lines carry no amount ("to taste").
/// </param>
/// <param name="InFridge">The fridge item's quantity (<c>unspecified</c> when it has none), or null when it is not in the fridge.</param>
/// <param name="ToBuy">
/// What "add missing" would put on the list for this recipe alone: empty when <c>covered</c>, <c>need − inFridge</c>
/// (one amount) when <c>partial</c>, otherwise the whole <c>need</c>.
/// </param>
public sealed record ShoppingListPreviewItemDto(
    Guid ProductId,
    string Name,
    ProductCategory Category,
    bool IsPantryStaple,
    bool IsOptional,
    FridgeCoverage Coverage,
    IReadOnlyList<QuantityDto> Need,
    QuantityDto? InFridge,
    IReadOnlyList<QuantityDto> ToBuy);

/// <summary>The body of <c>PATCH /api/v1/me/shopping-list/items/{productId}</c>.</summary>
/// <param name="IsChecked">True to tick the item off as bought, false to un-tick it.</param>
public sealed record SetShoppingListItemCheckedRequest(bool IsChecked);

/// <summary>The body of <c>POST /api/v1/me/shopping-list/items/remove</c>.</summary>
/// <param name="ProductIds">The items to remove (1–200 product ids, no duplicates). Ids that are not on the list are ignored.</param>
public sealed record RemoveShoppingListItemsRequest(IReadOnlyList<Guid> ProductIds);

/// <summary>What a bulk remove did.</summary>
/// <param name="RemovedCount">How many items were on the list and are now removed.</param>
public sealed record RemoveShoppingListItemsResponse(int RemovedCount);

/// <summary>Check or un-check an item: the route's <c>productId</c> and the body.</summary>
/// <param name="ProductId">The product id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record SetShoppingListItemCheckedCommand(Guid ProductId, SetShoppingListItemCheckedRequest Body);

/// <summary>The body of <c>PUT /api/v1/me/shopping-list/recipes/{recipeId}/servings</c>.</summary>
/// <param name="Servings">The servings to buy this recipe's products for (1–50).</param>
public sealed record SetShoppingListRecipeServingsRequest(int Servings);

/// <summary>Set a recipe's servings on the list: the route's <c>recipeId</c> and the body.</summary>
/// <param name="RecipeId">The recipe id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record SetShoppingListRecipeServingsCommand(Guid RecipeId, SetShoppingListRecipeServingsRequest Body);

/// <summary>An item to remove (<c>DELETE /api/v1/me/shopping-list/items/{productId}</c>).</summary>
/// <param name="ProductId">The product id from the route.</param>
public sealed record ShoppingListItemCommand(Guid ProductId);

// ---------------------------------------------------------------- Validators

/// <summary>
/// Rules for <see cref="AddShoppingListItemsRequest"/>: <c>recipeIds</c> present, at most <see cref="MaxRecipes"/>,
/// and not empty when <c>productIds</c> is omitted; <c>productIds</c>, when given, 1 to <see cref="MaxProducts"/>; no
/// empty ids; no duplicates; <c>servings</c>, when given, 1 to 50 and only with exactly one recipe id.
/// </summary>
public sealed class AddShoppingListItemsRequestValidator : AbstractValidator<AddShoppingListItemsRequest>
{
    /// <summary>
    /// The most recipes one add may name: a whole results page (3 recipes and 3 menus of 3), a menu (at most 12), or a
    /// cookbook of 200 recipe entries fit in one request. Only a cookbook full of menus can go over it; the client
    /// batches then.
    /// </summary>
    public const int MaxRecipes = 300;

    /// <summary>The most products one add may name (above any sensible list cap: the list's own cap is the real limit).</summary>
    public const int MaxProducts = 500;

    public AddShoppingListItemsRequestValidator()
    {
        RuleFor(r => r.RecipeIds).NotNull();
        RuleFor(r => r.RecipeIds.Count)
            .LessThanOrEqualTo(MaxRecipes)
            .When(r => r.RecipeIds is not null)
            .OverridePropertyName(nameof(AddShoppingListItemsRequest.RecipeIds));
        RuleFor(r => r.RecipeIds)
            .NotEmpty()
            .WithMessage("'{PropertyName}' must not be empty when 'productIds' is omitted.")
            .When(r => r.RecipeIds is not null && r.ProductIds is null);
        RuleForEach(r => r.RecipeIds).NotEmpty();
        RuleFor(r => r.RecipeIds).Must(ShoppingListRules.BeDistinct)
            .WithMessage(ShoppingListRules.DuplicatesMessage)
            .When(r => r.RecipeIds is not null);

        RuleFor(r => r.ProductIds)
            .NotEmpty()
            .WithMessage("'{PropertyName}' must not be empty when given; omit it to add what is missing from the fridge.")
            .When(r => r.ProductIds is not null);
        RuleFor(r => r.ProductIds!.Count)
            .LessThanOrEqualTo(MaxProducts)
            .When(r => r.ProductIds is not null)
            .OverridePropertyName(nameof(AddShoppingListItemsRequest.ProductIds));
        RuleForEach(r => r.ProductIds!).NotEmpty().When(r => r.ProductIds is not null);
        RuleFor(r => r.ProductIds!).Must(ShoppingListRules.BeDistinct)
            .WithMessage(ShoppingListRules.DuplicatesMessage)
            .When(r => r.ProductIds is not null);

        RuleFor(r => r.Servings)
            .InclusiveBetween(ServingsScaler.MinServings, ServingsScaler.MaxServings)
            .When(r => r.Servings is not null);
        RuleFor(r => r.Servings)
            .Must((request, _) => request.RecipeIds is { Count: 1 })
            .WithMessage("'{PropertyName}' can only be given with exactly one recipe id.")
            .When(r => r.Servings is not null);
    }
}

/// <summary>Rules for <see cref="ShoppingListPreviewQuery"/>: a recipe id and, when given, 1 to 50 servings.</summary>
public sealed class ShoppingListPreviewQueryValidator : AbstractValidator<ShoppingListPreviewQuery>
{
    public ShoppingListPreviewQueryValidator()
    {
        RuleFor(q => q.RecipeId).NotEmpty();
        RuleFor(q => q.Servings)
            .InclusiveBetween(ServingsScaler.MinServings, ServingsScaler.MaxServings)
            .When(q => q.Servings is not null);
    }
}

/// <summary>Rules for <see cref="SetShoppingListRecipeServingsCommand"/>: a recipe id and 1 to 50 servings.</summary>
public sealed class SetShoppingListRecipeServingsCommandValidator : AbstractValidator<SetShoppingListRecipeServingsCommand>
{
    public SetShoppingListRecipeServingsCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Servings)
            .InclusiveBetween(ServingsScaler.MinServings, ServingsScaler.MaxServings)
            .OverridePropertyName("servings")
            .When(c => c.Body is not null);
    }
}

/// <summary>Rules for <see cref="SetShoppingListItemCheckedCommand"/>.</summary>
public sealed class SetShoppingListItemCheckedCommandValidator : AbstractValidator<SetShoppingListItemCheckedCommand>
{
    public SetShoppingListItemCheckedCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>Rules for <see cref="ShoppingListItemCommand"/>.</summary>
public sealed class ShoppingListItemCommandValidator : AbstractValidator<ShoppingListItemCommand>
{
    public ShoppingListItemCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
    }
}

/// <summary>Rules for <see cref="RemoveShoppingListItemsRequest"/>: 1 to <see cref="MaxProducts"/> ids, none empty, no duplicates.</summary>
public sealed class RemoveShoppingListItemsRequestValidator : AbstractValidator<RemoveShoppingListItemsRequest>
{
    /// <summary>The most items one bulk remove may name (the default list cap).</summary>
    public const int MaxProducts = ShoppingListOptions.DefaultMaxItems;

    public RemoveShoppingListItemsRequestValidator()
    {
        RuleFor(r => r.ProductIds).NotEmpty();
        RuleFor(r => r.ProductIds.Count)
            .LessThanOrEqualTo(MaxProducts)
            .When(r => r.ProductIds is not null)
            .OverridePropertyName(nameof(RemoveShoppingListItemsRequest.ProductIds));
        RuleForEach(r => r.ProductIds).NotEmpty();
        RuleFor(r => r.ProductIds).Must(ShoppingListRules.BeDistinct)
            .WithMessage(ShoppingListRules.DuplicatesMessage)
            .When(r => r.ProductIds is not null);
    }
}

internal static class ShoppingListRules
{
    public const string DuplicatesMessage = "'{PropertyName}' must not contain duplicates.";

    public static bool BeDistinct(IReadOnlyList<Guid> ids) => ids.Distinct().Count() == ids.Count;
}

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: the caller's shopping list. Any signed-in user, whatever the level, so a downgraded account still sees
/// it. Only the list rows are read from the database; product names, categories and recipe titles and slugs come
/// live from the in-memory catalogue index, except for the caller's own approved recipes the index does not hold (a
/// Private one never is): those come from <see cref="IOwnRecipeCardReader.GetApprovedAsync"/>, one query and only when
/// such a source exists. Any other source recipe missing from the index shows without slug and title. Every source line is scaled to its recipe's chosen servings with
/// <see cref="ServingsScaler"/> (the same rule as the recipe page's <c>?servings=</c>), then summed with
/// <see cref="ShoppingQuantities"/>; an item's fridge snapshot (<see cref="ShoppingListItemRecord.FridgeQuantity"/>)
/// is then subtracted from that total (clamped at 0).
/// </summary>
public sealed class GetShoppingListHandler(
    IShoppingListStore store,
    CatalogueIndex index,
    IOwnRecipeCardReader ownRecipes,
    ICurrentUser caller,
    ShoppingListOptions options,
    ISavedItemsStore? savedItems = null,
    IKitchenMenuStore? kitchenMenus = null)
{
    public async Task<ShoppingListResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        return await ShoppingListView.BuildAsync(
            store, index, ownRecipes, options, userId, language, cancellationToken, new ShoppingListMenus(savedItems, kitchenMenus));
    }
}

/// <summary>
/// Which of the user's menus a shopping-list source recipe came with (<see cref="ShoppingListSourceDto.MenuName"/>),
/// derived when the list is read: the newest visible menu (saved or custom) whose recipes are all on the list and that
/// includes the recipe. Two reads (saved menus, custom menus), only when the list has recipe sources and the stores are
/// given; none otherwise.
/// </summary>
internal sealed class ShoppingListMenus(ISavedItemsStore? savedItems, IKitchenMenuStore? kitchenMenus)
{
    /// <summary>Recipe id → (name, theme) of its menu; recipes that came with no whole menu are absent.</summary>
    public async Task<IReadOnlyDictionary<Guid, (string? Name, string? Theme)>> ResolveAsync(
        Guid userId,
        IReadOnlySet<Guid> recipesOnList,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, (string? Name, string? Theme)>();
        if (recipesOnList.Count == 0)
        {
            return result;
        }

        var menus = new List<(DateTime At, IReadOnlyList<Guid> Recipes, string? Name, string? Theme)>();
        if (savedItems is not null)
        {
            foreach (var menu in (await savedItems.ListAsync(userId, cancellationToken)).Menus)
            {
                var name = string.IsNullOrWhiteSpace(menu.Name) ? null : menu.Name.Trim();
                var theme = name is null && !string.IsNullOrWhiteSpace(menu.Theme) ? menu.Theme.Trim() : null;
                menus.Add((menu.SavedAt, [menu.StarterId, menu.MainId, menu.DessertId], name, theme));
            }
        }

        if (kitchenMenus is not null)
        {
            foreach (var menu in (await kitchenMenus.ListAsync(userId, cancellationToken)).Menus)
            {
                menus.Add((menu.UpdatedAt, [.. menu.Items.Select(i => i.RecipeId).Distinct()], menu.Name.Trim(), null));
            }
        }

        foreach (var menu in menus.OrderByDescending(m => m.At))
        {
            if (menu.Recipes.Count == 0 || !menu.Recipes.All(recipesOnList.Contains))
            {
                continue;
            }

            foreach (var recipeId in menu.Recipes)
            {
                result.TryAdd(recipeId, (menu.Name, menu.Theme));
            }
        }

        return result;
    }
}

/// <summary>
/// Builds a user's shopping list view (see <see cref="GetShoppingListHandler"/>); shared with the company admin's
/// read-only view of a member's list. The caller has already checked who may read the list of <c>userId</c>.
/// </summary>
internal static class ShoppingListView
{
    public static async Task<ShoppingListResponse> BuildAsync(
        IShoppingListStore store,
        CatalogueIndex index,
        IOwnRecipeCardReader ownRecipes,
        ShoppingListOptions options,
        Guid userId,
        Language language,
        CancellationToken cancellationToken,
        ShoppingListMenus? menus = null)
    {
        var data = index.Current;
        var records = await store.ListAsync(userId, cancellationToken);
        IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)> servingRows = records.Count == 0
            ? []
            : await store.ListRecipeServingsAsync(userId, cancellationToken);
        var servingsByRecipe = servingRows.ToDictionary(row => row.RecipeId, row => (row.Servings, row.BaseServings));
        var titleOrder = StringComparer.Create(CultureInfo.GetCultureInfo(language.ToCode()), ignoreCase: true);

        // The owner path: the caller's own approved recipes the index does not hold (a Private one never is) still show
        // their title and slug. One query, only when some source recipe is not in the index; another user's private
        // recipe, or an own one that went back to Pending/Rejected or was deleted, reads as no longer listed.
        var unindexed = records
            .SelectMany(r => r.Lines)
            .Select(line => line.RecipeId)
            .Where(id => !data.RecipesById.ContainsKey(id))
            .Distinct()
            .ToList();
        var ownCards = unindexed.Count == 0
            ? new Dictionary<Guid, OwnRecipeCard>()
            : (await ownRecipes.GetApprovedAsync(userId, unindexed, cancellationToken)).ToDictionary(card => card.Id);
        var ownSources = new Dictionary<Guid, (string Slug, string Title)>(ownCards.Count);
        foreach (var card in ownCards.Values)
        {
            if (RecipeCards.Own(card, language) is { } dto)
            {
                ownSources[card.Id] = (dto.Slug, dto.Title);
            }
        }

        IReadOnlyDictionary<Guid, (string? Name, string? Theme)> menuOf = menus is null
            ? new Dictionary<Guid, (string? Name, string? Theme)>()
            : await menus.ResolveAsync(
                userId,
                records.SelectMany(r => r.Lines).Select(line => line.RecipeId).ToHashSet(),
                cancellationToken);

        // A recipe without a servings row (not expected: every add writes one) reads at its base servings, unscaled.
        (int Servings, int BaseServings) ServingsOf(Guid recipeId)
        {
            if (servingsByRecipe.TryGetValue(recipeId, out var row))
            {
                return row;
            }

            var baseServings = data.RecipesById.TryGetValue(recipeId, out var recipe) ? recipe.BaseServings
                : ownCards.TryGetValue(recipeId, out var own) ? own.BaseServings
                : 1;
            return (baseServings, baseServings);
        }

        Quantity Scaled(ShoppingListSourceLine line)
        {
            var (servings, baseServings) = ServingsOf(line.RecipeId);
            return ServingsScaler.Scale(line.Quantity, baseServings, servings);
        }

        var items = new List<ShoppingListItemDto>(records.Count);
        foreach (var record in records.OrderBy(r => r.AddedAt).ThenBy(r => r.ProductId))
        {
            // Defensive: the index holds every product, so an item whose product it does not know is left out.
            if (!data.Products.TryGetValue(record.ProductId, out var product))
            {
                continue;
            }

            var sources = record.Lines
                .GroupBy(line => line.RecipeId)
                .Select(lines =>
                {
                    var quantities = ShoppingQuantities.Combine(lines.Select(Scaled)).Select(QuantityDto.From).ToList();
                    var (servings, baseServings) = ServingsOf(lines.Key);
                    var (menuName, menuTheme) = menuOf.TryGetValue(lines.Key, out var menu) ? menu : (null, null);
                    if (data.RecipesById.TryGetValue(lines.Key, out var recipe))
                    {
                        return new ShoppingListSourceDto(
                            lines.Key, recipe.Slug, recipe.TitleIn(language), quantities, servings, baseServings, menuName, menuTheme);
                    }

                    return ownSources.TryGetValue(lines.Key, out var own)
                        ? new ShoppingListSourceDto(lines.Key, own.Slug, own.Title, quantities, servings, baseServings, menuName, menuTheme)
                        : new ShoppingListSourceDto(lines.Key, null, null, quantities, servings, baseServings, menuName, menuTheme);
                })
                .OrderBy(source => source.Title is null)
                .ThenBy(source => source.Title, titleOrder)
                .ThenBy(source => source.RecipeId)
                .ToList();

            // The fridge snapshot is subtracted from the summed total only (never from a source's quantities). It was
            // taken comparable with the lines; should the sum ever be in another unit family, it is left unsubtracted.
            var total = ShoppingQuantities.Total(record.Lines.Select(Scaled));
            if (total is not null && record.FridgeQuantity is { } inFridge && ShoppingQuantities.Subtract(total, inFridge) is { } rest)
            {
                total = rest;
            }

            items.Add(new ShoppingListItemDto(
                record.ProductId,
                product.NameIn(language),
                product.Category,
                product.IsPantryStaple,
                record.IsChecked,
                record.IsManual,
                Utc.From(record.AddedAt),
                total is null ? null : QuantityDto.From(total),
                record.FridgeQuantity is null ? null : QuantityDto.From(record.FridgeQuantity),
                sources));
        }

        return new ShoppingListResponse(items, items.Count, items.Count(i => i.IsChecked), options.Limit);
    }
}

/// <summary>
/// Reads the ingredient lines of recipes for the shopping list and turns them into additions. Shared by the add
/// (<see cref="AddShoppingListItemsHandler"/>), the meal plan (<c>AddMealPlanToShoppingListHandler</c>) and the recipe
/// page's preview (<see cref="PreviewShoppingListMissingHandler"/>), so all apply the same quantity-aware "missing" rule
/// (<see cref="FridgeShortfall"/>) to <b>every</b> line (required, optional and pantry staples).
/// </summary>
internal static class RecipeShoppingLines
{
    /// <summary>The most recipes per <see cref="IRecipeIngredientReader.ReadLinesAsync"/> call (the port's bound).</summary>
    private const int RecipesPerRead = 12;

    /// <summary>The most products per <see cref="IRecipeIngredientReader.ReadLinesAsync"/> call (the port's bound).</summary>
    private const int ProductsPerRead = 100;

    /// <summary>
    /// Every distinct product of the recipes (required and optional) that the index knows: an indexed recipe's from the
    /// index, an own recipe's (not in the index) from its lines.
    /// </summary>
    public static HashSet<Guid> ProductsOf(
        CatalogueData data,
        IReadOnlyDictionary<Guid, OwnRecipeIngredients> own,
        IEnumerable<Guid> recipeIds)
    {
        var products = new HashSet<Guid>();
        foreach (var recipeId in recipeIds)
        {
            if (data.RecipesById.TryGetValue(recipeId, out var recipe))
            {
                products.UnionWith(recipe.Required);
                products.UnionWith(recipe.Optional);
            }
            else if (own.TryGetValue(recipeId, out var ownRecipe))
            {
                products.UnionWith(ownRecipe.Lines.Select(line => line.ProductId));
            }
        }

        products.RemoveWhere(id => !data.Products.ContainsKey(id));
        return products;
    }

    /// <summary>
    /// The lines (optional ones included) of <paramref name="recipeIds"/> whose product is in <paramref name="products"/>.
    /// Indexed recipes are read from the database in chunks within the port's bounds (no recipe or product is ever
    /// dropped); own recipes outside the index bring their lines. Recipes in neither are ignored (the caller checked them).
    /// </summary>
    public static async Task<List<RecipeIngredientLineRow>> ReadAsync(
        IRecipeIngredientReader reader,
        CatalogueData data,
        IReadOnlyDictionary<Guid, OwnRecipeIngredients> own,
        IEnumerable<Guid> recipeIds,
        IReadOnlySet<Guid> products,
        CancellationToken cancellationToken)
    {
        var ids = recipeIds.Distinct().ToList();
        var lines = new List<RecipeIngredientLineRow>();
        foreach (var recipeId in ids)
        {
            if (!data.RecipesById.ContainsKey(recipeId) && own.TryGetValue(recipeId, out var ownRecipe))
            {
                lines.AddRange(ownRecipe.Lines.Where(row => row.RecipeId == recipeId && products.Contains(row.ProductId)));
            }
        }

        foreach (var recipeChunk in ids.Where(data.RecipesById.ContainsKey).Order().Chunk(RecipesPerRead))
        {
            var productIds = recipeChunk
                .SelectMany(id => data.RecipesById[id].Required.Concat(data.RecipesById[id].Optional))
                .Where(products.Contains)
                .Distinct()
                .Order()
                .ToList();
            var chunkRecipes = recipeChunk.ToHashSet();
            foreach (var productChunk in productIds.Chunk(ProductsPerRead))
            {
                // The reader is not trusted to stay within its arguments: a row of another recipe or product is dropped.
                var chunkProducts = productChunk.ToHashSet();
                var rows = await reader.ReadLinesAsync(recipeChunk, productChunk, cancellationToken);
                lines.AddRange(rows.Where(row => chunkRecipes.Contains(row.RecipeId) && chunkProducts.Contains(row.ProductId)));
            }
        }

        // Every mode (missing, chosen, meal plan, preview) reads through here: only the requested recipes' lines of the
        // requested products ever leave this method.
        var requestedRecipes = ids.ToHashSet();
        lines.RemoveAll(row => !requestedRecipes.Contains(row.RecipeId) || !products.Contains(row.ProductId));
        return lines;
    }

    /// <summary>One addition per product with every line that names it (distinct by recipe and position, ordered).</summary>
    public static Dictionary<Guid, List<ShoppingListSourceLine>> LinesByProduct(IEnumerable<RecipeIngredientLineRow> lines) =>
        lines
            .DistinctBy(row => (row.RecipeId, row.Position))
            .GroupBy(row => row.ProductId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(row => row.RecipeId)
                    .ThenBy(row => row.Position)
                    .Select(row => new ShoppingListSourceLine(row.RecipeId, row.Position, row.Quantity))
                    .ToList());

    /// <summary>
    /// The "add missing" decision (<see cref="FridgeShortfall"/>) for every product of <paramref name="recipeIds"/>:
    /// reads the caller's fridge, the recipes' lines (all products, chunked) and, when <paramref name="list"/> is given,
    /// the caller's shopping list with its servings.
    /// </summary>
    /// <param name="reader">The ingredient-line reader.</param>
    /// <param name="fridge">The caller's account fridge.</param>
    /// <param name="list">The shopping list to merge with, or null to ignore it (the recipe page's preview).</param>
    /// <param name="userId">The caller.</param>
    /// <param name="data">The catalogue snapshot.</param>
    /// <param name="own">The caller's own approved recipes outside the index, by id.</param>
    /// <param name="recipeIds">The recipes (each in the index or in <paramref name="own"/>).</param>
    /// <param name="servingsByRecipe">
    /// The servings the add sets per recipe, or null. A recipe without an entry is needed at the servings it already has
    /// on the list (with <paramref name="list"/>), otherwise at its base servings: exactly what the list then shows.
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<List<MissingProduct>> PlanMissingAsync(
        IRecipeIngredientReader reader,
        IUserFridgeStore fridge,
        IShoppingListStore? list,
        Guid userId,
        CatalogueData data,
        IReadOnlyDictionary<Guid, OwnRecipeIngredients> own,
        IReadOnlyCollection<Guid> recipeIds,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        CancellationToken cancellationToken)
    {
        if (recipeIds.Count == 0)
        {
            return [];
        }

        var items = await fridge.ListAsync(userId, cancellationToken);
        return await PlanMissingAsync(reader, items, list, userId, data, own, recipeIds, servingsByRecipe, cancellationToken);
    }

    /// <summary>
    /// The same "add missing" decision against <b>explicit</b> fridge items instead of the user's active fridge: the
    /// company admin's shopping-list builder picks one of the member's fridges (<c>IFridgeItemStore.ListAsync</c>), which
    /// need not be the active one.
    /// </summary>
    /// <param name="reader">The ingredient-line reader.</param>
    /// <param name="fridgeItems">The items of the fridge to compare with.</param>
    /// <param name="list">The shopping list to merge with, or null to ignore it.</param>
    /// <param name="userId">The list's owner.</param>
    /// <param name="data">The catalogue snapshot.</param>
    /// <param name="own">The owner's qualifying recipes outside the index, by id.</param>
    /// <param name="recipeIds">The recipes (each in the index or in <paramref name="own"/>).</param>
    /// <param name="servingsByRecipe">The servings per recipe, or null (see the other overload).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<List<MissingProduct>> PlanMissingAsync(
        IRecipeIngredientReader reader,
        IReadOnlyList<FridgeItemRecord> fridgeItems,
        IShoppingListStore? list,
        Guid userId,
        CatalogueData data,
        IReadOnlyDictionary<Guid, OwnRecipeIngredients> own,
        IReadOnlyCollection<Guid> recipeIds,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fridgeItems);
        if (recipeIds.Count == 0)
        {
            return [];
        }

        var inFridge = FridgeShortfall.FridgeByProduct(fridgeItems);
        var products = ProductsOf(data, own, recipeIds);
        var lines = await ReadAsync(reader, data, own, recipeIds, products, cancellationToken);

        IReadOnlyList<ShoppingListItemRecord> records = list is null ? [] : await list.ListAsync(userId, cancellationToken);
        IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)> servingRows = records.Count == 0
            ? []
            : await list!.ListRecipeServingsAsync(userId, cancellationToken);
        var onListServings = servingRows.ToDictionary(row => row.RecipeId, row => (row.Servings, row.BaseServings));

        (int Servings, int BaseServings) ServingsOf(Guid recipeId)
        {
            var onList = onListServings.TryGetValue(recipeId, out var row) ? row : ((int, int)?)null;
            var baseServings = onList?.Item2
                ?? (data.RecipesById.TryGetValue(recipeId, out var recipe) ? recipe.BaseServings
                    : own.TryGetValue(recipeId, out var ownRecipe) ? ownRecipe.BaseServings
                    : 1);
            if (servingsByRecipe is not null && servingsByRecipe.TryGetValue(recipeId, out var given))
            {
                return (given, baseServings);
            }

            return (onList?.Item1 ?? baseServings, baseServings);
        }

        return FridgeShortfall.Plan(lines, ServingsOf, inFridge, records.ToDictionary(record => record.ProductId));
    }

    /// <summary>
    /// The pantry staples a missing plan puts on the list (<see cref="AddShoppingListItemsResponse.PantryStaplesAdded"/>):
    /// every product of the plan that is a pantry staple and that the add inserts or gives a new recipe source, i.e.
    /// every outcome but <see cref="MissingOutcome.Covered"/> (left out) and <see cref="MissingOutcome.AlreadyOnList"/>
    /// (unchanged). The plan was computed against the list it merges with, applying the store's own merge rule (lines of a
    /// recipe the item already has are ignored), so no extra read is needed. Ordered by name in
    /// <paramref name="language"/>, then id; null when there is none.
    /// </summary>
    public static IReadOnlyList<PantryStapleAddedDto>? PantryStaplesTouched(
        IReadOnlyList<MissingProduct> plan,
        CatalogueData data,
        Language language)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(data);
        var nameOrder = StringComparer.Create(CultureInfo.GetCultureInfo(language.ToCode()), ignoreCase: true);
        var staples = plan
            .Where(p => p.Outcome is not (MissingOutcome.Covered or MissingOutcome.AlreadyOnList))
            .Select(p => data.Products.TryGetValue(p.ProductId, out var product) && product.IsPantryStaple
                ? new PantryStapleAddedDto(p.ProductId, product.NameIn(language))
                : null)
            .OfType<PantryStapleAddedDto>()
            .OrderBy(s => s.Name, nameOrder)
            .ThenBy(s => s.ProductId)
            .ToList();
        return staples.Count == 0 ? null : staples;
    }
}

/// <summary>
/// Use case: add products to the caller's shopping list. User level and above (401 guests, 403 below).
/// <list type="number">
/// <item>Every recipe must be listed in the catalogue index, or be the caller's own approved recipe (Origin User,
/// Public or Private, not deleted), read with <see cref="IOwnRecipeCardReader.GetIngredientsAsync"/> only for ids the
/// index does not hold (404 otherwise: another user's private recipe looks unknown).</item>
/// <item><b>Missing mode</b> (recipes, no <c>productIds</c>): the caller's account fridge is read
/// (<see cref="IUserFridgeStore.ListAsync"/>; a signed-in user's fridge always lives on the server) together with the
/// list and its servings, and the quantity-aware rule <see cref="FridgeShortfall"/> decides per product (required,
/// optional and pantry staples): need = the recipes' lines scaled to the servings the list will hold (the request's
/// <c>servings</c>, else the recipe's servings already on the list, else its base servings) and summed; fully covered
/// products are left out (<c>inFridgeCount</c>), partly covered ones go on with the fridge amount as the item's
/// snapshot (<c>partlyInFridgeCount</c>), the rest go on in full. Nothing missing: no write.</item>
/// <item><b>Chosen mode</b> (recipes and <c>productIds</c>): every product must be in the index (404 otherwise) and be
/// an ingredient line (required or optional) of at least one of the recipes (400 on <c>productIds[i]</c> otherwise);
/// the fridge is not consulted.</item>
/// <item><b>Manual mode</b> (no recipes): every product must be an active product of the index (404 otherwise).</item>
/// <item>Lines are read from the database at write time, in chunks (nothing is ever trimmed), and stored with their
/// base-servings quantities (unscaled; the list is scaled when read). The item gets the lines of every given recipe
/// that names it.</item>
/// <item>The optional <c>servings</c> (validated: one recipe only) is passed to the store for that recipe; without it a
/// recipe new to the list starts at its base servings and one already there keeps its value.</item>
/// <item>The store merges with the list atomically; going over <see cref="ShoppingListOptions.MaxItems"/> answers 409
/// <c>shopping-list-full</c> and adds nothing. That is the only refusal for size.</item>
/// </list>
/// The owner is the caller, never an id from the request.
/// </summary>
public sealed class AddShoppingListItemsHandler(
    IShoppingListStore store,
    IRecipeIngredientReader ingredients,
    IOwnRecipeCardReader ownRecipes,
    IUserFridgeStore fridge,
    CatalogueIndex index,
    ICurrentUser caller,
    ShoppingListOptions options)
{
    /// <summary>The add, with <see cref="AddShoppingListItemsResponse.PantryStaplesAdded"/> names in Bulgarian (the source language).</summary>
    public Task<AddShoppingListItemsResponse> HandleAsync(AddShoppingListItemsRequest request, CancellationToken cancellationToken) =>
        HandleAsync(request, Language.Bg, cancellationToken);

    /// <summary>The add, with <see cref="AddShoppingListItemsResponse.PantryStaplesAdded"/> names in <paramref name="language"/>.</summary>
    public async Task<AddShoppingListItemsResponse> HandleAsync(
        AddShoppingListItemsRequest request,
        Language language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireLevel(RoleLevel.User);
        var data = index.Current;

        // The owner path: a recipe the index does not hold is accepted only when it is the caller's own approved recipe
        // (Public or Private). One query, only when such ids exist; another user's private recipe is 404 like an unknown id.
        var unindexed = request.RecipeIds.Where(id => !data.RecipesById.ContainsKey(id)).Distinct().ToList();
        var own = unindexed.Count == 0
            ? new Dictionary<Guid, OwnRecipeIngredients>()
            : (await ownRecipes.GetIngredientsAsync(userId, unindexed, cancellationToken)).ToDictionary(r => r.Id);
        foreach (var recipeId in unindexed)
        {
            if (!own.ContainsKey(recipeId))
            {
                throw new EntityNotFoundException("Recipe", recipeId.ToString());
            }
        }

        var isManual = request.RecipeIds.Count == 0;
        if (request.ProductIds is { } requested)
        {
            foreach (var productId in requested)
            {
                if (!data.Products.TryGetValue(productId, out var product) || (isManual && product.Status != ProductStatus.Active))
                {
                    throw new EntityNotFoundException("Product", productId.ToString());
                }
            }
        }

        // The validator allows servings with exactly one recipe only; re-checked here so a bypassed validator cannot
        // set the servings of an arbitrary recipe.
        Dictionary<Guid, int>? servingsByRecipe = request.Servings is { } servings && request.RecipeIds.Count == 1
            ? new Dictionary<Guid, int> { [request.RecipeIds[0]] = servings }
            : null;

        int inFridgeCount = 0, partlyInFridgeCount = 0;
        IReadOnlyList<PantryStapleAddedDto>? pantryStaples = null;
        List<ShoppingListAddition> additions;
        if (request.ProductIds is null)
        {
            // The validator requires recipes here; re-checked so a bypassed validator cannot reach the store with nothing.
            if (isManual)
            {
                throw new ValidationException(
                    [new ValidationFailure("recipeIds", "'recipeIds' must not be empty when 'productIds' is omitted.")]);
            }

            var plan = await RecipeShoppingLines.PlanMissingAsync(
                ingredients, fridge, store, userId, data, own, request.RecipeIds, servingsByRecipe, cancellationToken);
            (additions, inFridgeCount, partlyInFridgeCount) = FridgeShortfall.Additions(plan);
            pantryStaples = RecipeShoppingLines.PantryStaplesTouched(plan, data, language);
        }
        else if (isManual)
        {
            additions = [.. request.ProductIds.Distinct().Select(productId => new ShoppingListAddition(productId, IsManual: true, []))];
        }
        else
        {
            additions = await ChosenAsync(request.RecipeIds, request.ProductIds, data, own, cancellationToken);
        }

        // Also with no additions (everything is in the fridge): the store then writes nothing and reports the list's size.
        var outcome = await store.AddAsync(userId, additions, options.Limit, servingsByRecipe, cancellationToken);
        if (outcome.LimitReached)
        {
            throw new StateConflictException(ShoppingListProblemCodes.ShoppingListFull, "The shopping list is full.");
        }

        return new AddShoppingListItemsResponse(
            outcome.Added,
            outcome.Updated,
            outcome.Unchanged,
            outcome.TotalCount,
            options.Limit,
            inFridgeCount,
            partlyInFridgeCount,
            pantryStaples);
    }

    /// <summary>Exactly the chosen products, each with every line (required or optional) of the recipes that names it.</summary>
    private async Task<List<ShoppingListAddition>> ChosenAsync(
        IReadOnlyList<Guid> recipeIds,
        IReadOnlyList<Guid> productIds,
        CatalogueData data,
        IReadOnlyDictionary<Guid, OwnRecipeIngredients> own,
        CancellationToken cancellationToken)
    {
        var chosen = productIds.ToHashSet();
        var lines = await RecipeShoppingLines.ReadAsync(ingredients, data, own, recipeIds, chosen, cancellationToken);
        var byProduct = RecipeShoppingLines.LinesByProduct(lines);

        var failures = new List<ValidationFailure>();
        for (var i = 0; i < productIds.Count; i++)
        {
            if (!byProduct.ContainsKey(productIds[i]))
            {
                failures.Add(new ValidationFailure(
                    $"productIds[{i}]",
                    "This product is not an ingredient of any of the given recipes.",
                    productIds[i]));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        return [.. productIds.Distinct().Select(productId => new ShoppingListAddition(productId, IsManual: false, byProduct[productId]))];
    }
}

/// <summary>
/// Use case: the recipe page's "shopping list for this recipe": what one recipe needs at the chosen servings and how
/// much of it the caller's account fridge covers, with the same rule (<see cref="FridgeShortfall"/>) as "add missing",
/// so the client does no unit math. The shopping list itself is ignored (it shows the recipe alone; the add may differ
/// for a product already on the list whose fridge amount was already subtracted there). Read-only. User level and
/// above, like the add it previews; the recipe must be listed or the caller's own approved recipe (404 otherwise).
/// </summary>
public sealed class PreviewShoppingListMissingHandler(
    IRecipeIngredientReader ingredients,
    IOwnRecipeCardReader ownRecipes,
    IUserFridgeStore fridge,
    CatalogueIndex index,
    ICurrentUser caller)
{
    public async Task<ShoppingListPreviewResponse> HandleAsync(
        ShoppingListPreviewQuery query,
        Language language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var userId = caller.RequireLevel(RoleLevel.User);
        var data = index.Current;

        int baseServings;
        var own = new Dictionary<Guid, OwnRecipeIngredients>();
        if (data.RecipesById.TryGetValue(query.RecipeId, out var recipe))
        {
            baseServings = recipe.BaseServings;
        }
        else
        {
            var mine = (await ownRecipes.GetIngredientsAsync(userId, [query.RecipeId], cancellationToken))
                .FirstOrDefault(r => r.Id == query.RecipeId)
                ?? throw new EntityNotFoundException("Recipe", query.RecipeId.ToString());
            own[mine.Id] = mine;
            baseServings = mine.BaseServings;
        }

        var servings = query.Servings is { } wanted
            ? Math.Clamp(wanted, ServingsScaler.MinServings, ServingsScaler.MaxServings)
            : baseServings;
        var plan = await RecipeShoppingLines.PlanMissingAsync(
            ingredients,
            fridge,
            list: null,
            userId,
            data,
            own,
            [query.RecipeId],
            new Dictionary<Guid, int> { [query.RecipeId] = servings },
            cancellationToken);

        // Recipe order: by the first line that names the product. Optional only when every line naming it is.
        var linesByProduct = plan.ToDictionary(p => p.ProductId, p => p.Lines);
        var optionalByProduct = OptionalProducts(data, own, query.RecipeId);
        var items = new List<ShoppingListPreviewItemDto>(plan.Count);
        foreach (var product in plan.OrderBy(p => linesByProduct[p.ProductId].Min(line => line.Position)).ThenBy(p => p.ProductId))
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
            items.Add(new ShoppingListPreviewItemDto(
                product.ProductId,
                catalogueProduct.NameIn(language),
                catalogueProduct.Category,
                catalogueProduct.IsPantryStaple,
                optionalByProduct.Contains(product.ProductId),
                coverage,
                [.. product.Need.Select(QuantityDto.From)],
                product.Fridge is null ? null : QuantityDto.From(product.Fridge),
                [.. product.ToBuy.Select(QuantityDto.From)]));
        }

        return new ShoppingListPreviewResponse(
            query.RecipeId,
            servings,
            baseServings,
            items,
            items.Count(i => i.Coverage != FridgeCoverage.Covered),
            items.Count(i => i.Coverage == FridgeCoverage.Partial),
            items.Count(i => i.Coverage == FridgeCoverage.Covered));
    }

    // Products named only by optional lines: from the index for a catalogue recipe (Optional minus Required), from the
    // lines for an own recipe.
    private static HashSet<Guid> OptionalProducts(
        CatalogueData data,
        IReadOnlyDictionary<Guid, OwnRecipeIngredients> own,
        Guid recipeId)
    {
        if (data.RecipesById.TryGetValue(recipeId, out var recipe))
        {
            var optional = recipe.Optional.ToHashSet();
            optional.ExceptWith(recipe.Required);
            return optional;
        }

        return own[recipeId].Lines
            .GroupBy(line => line.ProductId)
            .Where(group => group.All(line => line.IsOptional))
            .Select(group => group.Key)
            .ToHashSet();
    }
}

/// <summary>
/// Use case: tick an item off as bought, or un-tick it. Any signed-in user. 404 when the product is not on the
/// caller's own list (another user's item is never touched).
/// </summary>
public sealed class SetShoppingListItemCheckedHandler(IShoppingListStore store, ICurrentUser caller)
{
    public async Task HandleAsync(SetShoppingListItemCheckedCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        if (!await store.SetCheckedAsync(userId, command.ProductId, command.Body.IsChecked, cancellationToken))
        {
            throw new EntityNotFoundException("ShoppingListItem", command.ProductId.ToString());
        }
    }
}

/// <summary>
/// Use case: set the servings the caller wants of a recipe on the list; the list's amounts for that recipe are scaled
/// to it when read. Any signed-in user (like checking an item). 404 when the recipe is not on the caller's own list
/// (another user's list is never touched). The owner is the caller from the token, never an id from the request.
/// </summary>
public sealed class SetShoppingListRecipeServingsHandler(IShoppingListStore store, ICurrentUser caller)
{
    public async Task HandleAsync(SetShoppingListRecipeServingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        if (!await store.SetServingsAsync(userId, command.RecipeId, command.Body.Servings, cancellationToken))
        {
            throw new EntityNotFoundException("ShoppingListRecipe", command.RecipeId.ToString());
        }
    }
}

/// <summary>Use case: remove one item (idempotent). Any signed-in user, so a downgraded account can always clean up.</summary>
public sealed class RemoveShoppingListItemHandler(IShoppingListStore store, ICurrentUser caller)
{
    public async Task HandleAsync(ShoppingListItemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        await store.RemoveAsync(userId, command.ProductId, cancellationToken);
    }
}

/// <summary>
/// Use case: remove several items at once ("Clear bought", "Move to my fridge"): exactly the ids the user saw.
/// Idempotent; ids that are not on the caller's list are ignored. Any signed-in user.
/// </summary>
public sealed class RemoveShoppingListItemsHandler(IShoppingListStore store, ICurrentUser caller)
{
    public async Task<RemoveShoppingListItemsResponse> HandleAsync(RemoveShoppingListItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        var removed = await store.RemoveManyAsync(userId, [.. request.ProductIds.Distinct()], cancellationToken);
        return new RemoveShoppingListItemsResponse(removed);
    }
}

/// <summary>Use case: delete the caller's whole list (idempotent). Any signed-in user.</summary>
public sealed class DeleteShoppingListHandler(IShoppingListStore store, ICurrentUser caller)
{
    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        await store.ClearAsync(userId, cancellationToken);
    }
}
