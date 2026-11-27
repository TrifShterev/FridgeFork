using FridgeFork.Api.Http;
using FridgeFork.Application.ShoppingList;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The signed-in user's shopping list (<c>/me/shopping-list</c>): one combined list, one item per product. Mapped on
/// the <c>/me</c> group, so it inherits its rules: signed-in users only (guests 401), <c>no-store</c>, tag <c>Me</c>,
/// not behind the launch switch. The owner is always the caller from the access token; a product id in the URL or
/// body only names an item on the caller's own list.
/// </summary>
internal static class ShoppingListEndpoints
{
    public static RouteGroupBuilder MapShoppingList(this RouteGroupBuilder me)
    {
        ArgumentNullException.ThrowIfNull(me);
        var list = me.MapGroup("/shopping-list");

        list.MapGet(string.Empty, async (GetShoppingListHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetShoppingList")
            .WithSummary("The shopping list")
            .WithDescription(
                "Every item, oldest first, with the product name and category in the request language, whether it is " +
                "checked or was added by hand, and the recipes it is for (`sources`; `slug` and `title` are null when a " +
                "recipe is no longer listed). Each source carries the `servings` the user wants of that recipe and its " +
                "`baseServings`; its amounts are scaled from base to chosen servings exactly like the recipe page's " +
                "`?servings=` (linear, rounded per unit, \"to taste\" unscaled). `total` is the sum of the scaled amounts " +
                "when the units add up (grams and kilograms, millilitres and litres; 1000 g or more reads in kg), minus " +
                "`inFridge` (the fridge amount snapshot taken by \"add missing\", clamped at 0), otherwise null, and each " +
                "source's `quantities` lists that recipe's full scaled amounts. `totalCount`, " +
                "`checkedCount` and `limit` (the cap, default 200) come along. Any signed-in account.");

        list.MapPost("/items", async Task<Results<Ok<AddShoppingListItemsResponse>, ValidationProblem>> (
                AddShoppingListItemsRequest body,
                AddShoppingListItemsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddShoppingListItemsRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AddShoppingListItems")
            .WithSummary("Add products to the shopping list")
            .WithDescription(
                "User level and above (403 below). `recipeIds`: 0–300 recipes, each listed or the caller's own approved " +
                "recipe (404 otherwise). Three modes. **Missing** (`recipeIds` given, `productIds` omitted): the server " +
                "adds every ingredient of the recipes, required, optional and pantry staples alike, that the caller's " +
                "fridge (`/me/fridge`) does not cover, quantity-aware: per product the need (lines scaled to the " +
                "servings the list will hold, summed over the recipes) is compared once with the fridge amount (grams " +
                "with kilograms, millilitres with litres, other units only with themselves). Enough in the fridge, a " +
                "fridge item without an amount, or a \"to taste\" ingredient that is there: left out (`inFridgeCount`). " +
                "Less than needed: added with the fridge amount stored as the item's `inFridge`, so its `total` reads " +
                "need − fridge, e.g. 3 bananas needed, 1 in the fridge → 2 (`partlyInFridgeCount`). Amounts that cannot " +
                "be compared (pieces vs grams): added in full. A product already on the list whose fridge amount was " +
                "already subtracted gets the new recipes in full (the fridge counts once). " +
                "**Chosen** (`recipeIds` and `productIds`, 1–500, no duplicates): exactly those products, each an " +
                "ingredient (required or optional) of at least one of the recipes (400 on `productIds[i]` otherwise); " +
                "the fridge is not consulted. **Manual** (`recipeIds` empty, `productIds` required): active catalogue " +
                "products (404 otherwise). With recipes each item remembers every given recipe that uses it, with its " +
                "amount. Optional `servings` (1–50) is allowed only with exactly one recipe (400 on `servings` " +
                "otherwise) and sets that recipe's servings on the list, also when it was already there; without it a " +
                "recipe new to the list starts at its base servings and one already there keeps its servings. Products " +
                "already on the list are merged: a new recipe or the manual mark un-checks them (`updated`); anything " +
                "else changes nothing (`alreadyOnList`). Nothing is ever trimmed: when the new products would take the " +
                "list over its cap (`limit`, default 200) the answer is 409 with `code` = `shopping-list-full` and " +
                "nothing is added. Missing mode also returns `pantryStaplesAdded` (names in the request language, " +
                "`?lang=` or `Accept-Language`): the pantry staples this call added or gave a new recipe source, for " +
                "the \"check your pantry\" reminder; remove them with `POST /me/shopping-list/items/remove`. Null when " +
                "there are none, and in the other modes.");

        list.MapGet("/preview", async Task<Results<Ok<ShoppingListPreviewResponse>, ValidationProblem>> (
                [FromQuery] Guid recipeId,
                [FromQuery] int? servings,
                PreviewShoppingListMissingHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new ShoppingListPreviewQuery(recipeId, servings);
                if (await ValidationFilter<ShoppingListPreviewQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("PreviewShoppingListMissing")
            .WithSummary("What one recipe needs beyond the fridge")
            .WithDescription(
                "The recipe page's \"shopping list for this recipe\". `recipeId` (listed, or the caller's own approved " +
                "recipe; 404 otherwise) and optional `servings` (1–50, default the recipe's base servings). One item per " +
                "product of the recipe (required, optional and pantry staples) in recipe order, with `need` (the lines " +
                "scaled to `servings` and summed per unit), `inFridge` (the caller's fridge item, null when absent), " +
                "`coverage` and `toBuy`, computed with exactly the rule of `POST /me/shopping-list/items` without " +
                "`productIds`: `missing` (buy all), `partial` (buy need − fridge, one amount), `covered` (enough, a " +
                "fridge item without an amount, or a \"to taste\" ingredient that is there: nothing to buy), " +
                "`notCompared` (units of different families: buy all). The shopping list itself is ignored. Read-only; " +
                "User level and above (403 below).");

        list.MapPatch("/items/{productId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid productId,
                SetShoppingListItemCheckedRequest body,
                SetShoppingListItemCheckedHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetShoppingListItemCheckedCommand(productId, body);
                if (await ValidationFilter<SetShoppingListItemCheckedCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetShoppingListItemChecked")
            .WithSummary("Check or un-check an item")
            .WithDescription(
                "Ticks the product off as bought (`isChecked` = true) or un-ticks it. 204 on success, also when it " +
                "already had that state; 404 when the product is not on the caller's list.");

        list.MapPut("/recipes/{recipeId:guid}/servings", async Task<Results<NoContent, ValidationProblem>> (
                Guid recipeId,
                SetShoppingListRecipeServingsRequest body,
                SetShoppingListRecipeServingsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetShoppingListRecipeServingsCommand(recipeId, body);
                if (await ValidationFilter<SetShoppingListRecipeServingsCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetShoppingListRecipeServings")
            .WithSummary("Set a recipe's servings on the list")
            .WithDescription(
                "Sets how many servings (`servings`, 1–50; 400 otherwise) the caller is buying a recipe's products for. " +
                "The list's amounts for that recipe (its source `quantities` and the items' `total`) are then scaled " +
                "from the recipe's base servings when the list is read; nothing else changes (checked items stay " +
                "checked). 204 on success, also when it already had that value; 404 when the recipe is not on the " +
                "caller's list. Any signed-in account.");

        list.MapDelete("/items/{productId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid productId,
                RemoveShoppingListItemHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ShoppingListItemCommand(productId);
                if (await ValidationFilter<ShoppingListItemCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("RemoveShoppingListItem")
            .WithSummary("Remove an item")
            .WithDescription("Idempotent (204 even when the product was not on the list). Any signed-in account.");

        list.MapPost("/items/remove", async Task<Results<Ok<RemoveShoppingListItemsResponse>, ValidationProblem>> (
                RemoveShoppingListItemsRequest body,
                RemoveShoppingListItemsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<RemoveShoppingListItemsRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .WithName("RemoveShoppingListItems")
            .WithSummary("Remove several items")
            .WithDescription(
                "Removes exactly the given products (1–200 ids, no duplicates), e.g. the checked items the user saw for " +
                "\"Clear bought\" or \"Move to my fridge\". Ids that are not on the list are ignored; `removedCount` " +
                "says how many were. Any signed-in account.");

        list.MapDelete(string.Empty, async (DeleteShoppingListHandler handler, CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteShoppingList")
            .WithSummary("Delete the shopping list")
            .WithDescription("Removes every item. Idempotent (204 also when the list is empty). Any signed-in account.");

        return me;
    }
}
