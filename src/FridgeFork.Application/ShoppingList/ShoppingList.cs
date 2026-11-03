using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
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
/// The amount to buy, summed over every source line scaled to its recipe's chosen <c>servings</c>, or null when the
/// lines have no amounts or their units cannot be added up (then show each source's <c>quantities</c>).
/// </param>
/// <param name="Sources">
/// The recipes it is on the list for, listed recipes first (by title in the request language), then recipes that are
/// no longer listed. Empty for an item added only by hand.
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
    IReadOnlyList<ShoppingListSourceDto> Sources);

/// <summary>A recipe a shopping-list item was added for.</summary>
/// <param name="RecipeId">The recipe id.</param>
/// <param name="Slug">The recipe page slug, or null when the recipe is no longer listed (hidden or deleted since).</param>
/// <param name="Title">The recipe title in the request language, or null when the recipe is no longer listed.</param>
/// <param name="Quantities">
/// What this recipe needs of the product at <c>servings</c>: each line scaled exactly like the recipe page's
/// <c>?servings=</c> (linear, rounded per unit; "to taste" unscaled), then one amount per unit (grams and kilograms,
/// millilitres and litres are added up); empty when its lines carry no amount ("to taste").
/// </param>
/// <param name="Servings">The servings the user wants of this recipe (1–50; change it with <c>PUT .../recipes/{recipeId}/servings</c>).</param>
/// <param name="BaseServings">The servings the recipe is written for (equal to <c>servings</c> when the amounts are unscaled).</param>
public sealed record ShoppingListSourceDto(
    Guid RecipeId,
    string? Slug,
    string? Title,
    IReadOnlyList<QuantityDto> Quantities,
    int Servings,
    int BaseServings);

/// <summary>The body of <c>POST /api/v1/me/shopping-list/items</c>.</summary>
/// <param name="RecipeIds">
/// The recipes the products are missing from (0–12, no duplicates). Each must be listed. Empty for a manual add: then
/// every product must be an active catalogue product.
/// </param>
/// <param name="ProductIds">
/// The products to add (1–100, no duplicates). With recipes, each must be a required (not optional) ingredient of at
/// least one of them; pantry staples are accepted.
/// </param>
/// <param name="Servings">
/// Optional: the servings to buy for (1–50). Only with exactly one recipe in <c>recipeIds</c> (400 on <c>servings</c>
/// otherwise, also for a manual add). Given, it sets that recipe's servings on the list (also when the recipe was
/// already there); omitted, a recipe new to the list starts at its base servings and one already there keeps its value.
/// </param>
public sealed record AddShoppingListItemsRequest(IReadOnlyList<Guid> RecipeIds, IReadOnlyList<Guid> ProductIds, int? Servings = null);

/// <summary>What an add did (<c>POST /api/v1/me/shopping-list/items</c>).</summary>
/// <param name="Added">Products that were not on the list and now are.</param>
/// <param name="Updated">Products already on the list that gained a recipe or the "added by you" mark; they are un-checked again.</param>
/// <param name="AlreadyOnList">Products already on the list that the add did not change.</param>
/// <param name="TotalCount">The number of items on the list now.</param>
/// <param name="Limit">The most items the list may hold.</param>
public sealed record AddShoppingListItemsResponse(int Added, int Updated, int AlreadyOnList, int TotalCount, int Limit);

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
/// Rules for <see cref="AddShoppingListItemsRequest"/>: both lists present; at most <see cref="MaxRecipes"/> recipe ids
/// and 1 to <see cref="MaxProducts"/> product ids; no empty ids; no duplicates; <c>servings</c>, when given, 1 to 50
/// and only with exactly one recipe id.
/// </summary>
public sealed class AddShoppingListItemsRequestValidator : AbstractValidator<AddShoppingListItemsRequest>
{
    /// <summary>The most recipes one add may name (a results page shows up to 6 recipes and 3 menus of 3).</summary>
    public const int MaxRecipes = 12;

    /// <summary>The most products one add may name.</summary>
    public const int MaxProducts = 100;

    public AddShoppingListItemsRequestValidator()
    {
        RuleFor(r => r.RecipeIds).NotNull();
        RuleFor(r => r.RecipeIds.Count)
            .LessThanOrEqualTo(MaxRecipes)
            .When(r => r.RecipeIds is not null)
            .OverridePropertyName(nameof(AddShoppingListItemsRequest.RecipeIds));
        RuleForEach(r => r.RecipeIds).NotEmpty();
        RuleFor(r => r.RecipeIds).Must(ShoppingListRules.BeDistinct)
            .WithMessage(ShoppingListRules.DuplicatesMessage)
            .When(r => r.RecipeIds is not null);

        RuleFor(r => r.ProductIds).NotEmpty();
        RuleFor(r => r.ProductIds.Count)
            .LessThanOrEqualTo(MaxProducts)
            .When(r => r.ProductIds is not null)
            .OverridePropertyName(nameof(AddShoppingListItemsRequest.ProductIds));
        RuleForEach(r => r.ProductIds).NotEmpty();
        RuleFor(r => r.ProductIds).Must(ShoppingListRules.BeDistinct)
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
/// live from the in-memory catalogue index. Every source line is scaled to its recipe's chosen servings with
/// <see cref="ServingsScaler"/> (the same rule as the recipe page's <c>?servings=</c>), then summed with
/// <see cref="ShoppingQuantities"/>.
/// </summary>
public sealed class GetShoppingListHandler(
    IShoppingListStore store,
    CatalogueIndex index,
    ICurrentUser caller,
    ShoppingListOptions options)
{
    public async Task<ShoppingListResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var data = index.Current;
        var records = await store.ListAsync(userId, cancellationToken);
        IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)> servingRows = records.Count == 0
            ? []
            : await store.ListRecipeServingsAsync(userId, cancellationToken);
        var servingsByRecipe = servingRows.ToDictionary(row => row.RecipeId, row => (row.Servings, row.BaseServings));
        var titleOrder = StringComparer.Create(CultureInfo.GetCultureInfo(language.ToCode()), ignoreCase: true);

        // A recipe without a servings row (not expected: every add writes one) reads at its base servings, unscaled.
        (int Servings, int BaseServings) ServingsOf(Guid recipeId)
        {
            if (servingsByRecipe.TryGetValue(recipeId, out var row))
            {
                return row;
            }

            var baseServings = data.RecipesById.TryGetValue(recipeId, out var recipe) ? recipe.BaseServings : 1;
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
                    return data.RecipesById.TryGetValue(lines.Key, out var recipe)
                        ? new ShoppingListSourceDto(lines.Key, recipe.Slug, recipe.TitleIn(language), quantities, servings, baseServings)
                        : new ShoppingListSourceDto(lines.Key, null, null, quantities, servings, baseServings);
                })
                .OrderBy(source => source.Title is null)
                .ThenBy(source => source.Title, titleOrder)
                .ThenBy(source => source.RecipeId)
                .ToList();

            var total = ShoppingQuantities.Total(record.Lines.Select(Scaled));
            items.Add(new ShoppingListItemDto(
                record.ProductId,
                product.NameIn(language),
                product.Category,
                product.IsPantryStaple,
                record.IsChecked,
                record.IsManual,
                Utc.From(record.AddedAt),
                total is null ? null : QuantityDto.From(total),
                sources));
        }

        return new ShoppingListResponse(items, items.Count, items.Count(i => i.IsChecked), options.Limit);
    }
}

/// <summary>
/// Use case: add products to the caller's shopping list. User level and above (401 guests, 403 below).
/// <list type="number">
/// <item>Every recipe must be listed in the catalogue index (404 otherwise).</item>
/// <item>Every product must be in the index (404 otherwise); a manual add (no recipes) needs active products.</item>
/// <item>With recipes, each product must be a required (not optional) line of at least one of them, read from the
/// database at write time (400 on <c>productIds[i]</c> otherwise). Pantry staples are accepted. The item gets the
/// lines of every given recipe that requires it, with their base-servings quantities (stored unscaled; the list is
/// scaled when read).</item>
/// <item>The optional <c>servings</c> (validated: one recipe only) is passed to the store for that recipe; without it a
/// recipe new to the list starts at its base servings and one already there keeps its value.</item>
/// <item>The store merges with the list atomically; going over <see cref="ShoppingListOptions.MaxItems"/> answers 409
/// <c>shopping-list-full</c> and adds nothing.</item>
/// </list>
/// The owner is the caller, never an id from the request.
/// </summary>
public sealed class AddShoppingListItemsHandler(
    IShoppingListStore store,
    IRecipeIngredientReader ingredients,
    CatalogueIndex index,
    ICurrentUser caller,
    ShoppingListOptions options)
{
    public async Task<AddShoppingListItemsResponse> HandleAsync(AddShoppingListItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireLevel(RoleLevel.User);
        var data = index.Current;

        foreach (var recipeId in request.RecipeIds)
        {
            if (!data.RecipesById.ContainsKey(recipeId))
            {
                throw new EntityNotFoundException("Recipe", recipeId.ToString());
            }
        }

        var isManual = request.RecipeIds.Count == 0;
        foreach (var productId in request.ProductIds)
        {
            if (!data.Products.TryGetValue(productId, out var product) || (isManual && product.Status != ProductStatus.Active))
            {
                throw new EntityNotFoundException("Product", productId.ToString());
            }
        }

        List<ShoppingListAddition> additions = isManual
            ? [.. request.ProductIds.Distinct().Select(productId => new ShoppingListAddition(productId, IsManual: true, []))]
            : await FromRecipesAsync(request, cancellationToken);

        // The validator allows servings with exactly one recipe only; re-checked here so a bypassed validator cannot
        // set the servings of an arbitrary recipe.
        Dictionary<Guid, int>? servingsByRecipe = request.Servings is { } servings && request.RecipeIds.Count == 1
            ? new Dictionary<Guid, int> { [request.RecipeIds[0]] = servings }
            : null;

        var outcome = await store.AddAsync(userId, additions, options.Limit, servingsByRecipe, cancellationToken);
        if (outcome.LimitReached)
        {
            throw new StateConflictException(ShoppingListProblemCodes.ShoppingListFull, "The shopping list is full.");
        }

        return new AddShoppingListItemsResponse(outcome.Added, outcome.Updated, outcome.Unchanged, outcome.TotalCount, options.Limit);
    }

    private async Task<List<ShoppingListAddition>> FromRecipesAsync(AddShoppingListItemsRequest request, CancellationToken cancellationToken)
    {
        var recipeIds = request.RecipeIds.ToHashSet();
        var productIds = request.ProductIds.ToHashSet();
        var rows = await ingredients.ReadLinesAsync(recipeIds, productIds, cancellationToken);

        // Required lines only: a product that is only optional in every given recipe has none.
        var required = rows
            .Where(row => !row.IsOptional && recipeIds.Contains(row.RecipeId) && productIds.Contains(row.ProductId))
            .DistinctBy(row => (row.RecipeId, row.Position))
            .GroupBy(row => row.ProductId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(row => row.RecipeId)
                    .ThenBy(row => row.Position)
                    .Select(row => new ShoppingListSourceLine(row.RecipeId, row.Position, row.Quantity))
                    .ToList());

        var failures = new List<ValidationFailure>();
        for (var i = 0; i < request.ProductIds.Count; i++)
        {
            if (!required.ContainsKey(request.ProductIds[i]))
            {
                failures.Add(new ValidationFailure(
                    $"productIds[{i}]",
                    "This product is not a required ingredient of any of the given recipes.",
                    request.ProductIds[i]));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        return [.. request.ProductIds.Distinct().Select(productId => new ShoppingListAddition(productId, IsManual: false, required[productId]))];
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
