using FridgeFork.Api.Http;
using FridgeFork.Application.MyFridge;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The signed-in user's <b>active</b> server fridge (<c>/me/fridge</c>): one item per product. Which fridge is active is
/// managed under <c>/me/fridges</c> (<see cref="FridgesEndpoints"/>). Mapped on the <c>/me</c> group, so it
/// inherits its rules: signed-in users only (guests 401), <c>no-store</c>, tag <c>Me</c>, not behind the launch switch.
/// The owner is always the caller from the access token; a product id in the URL or body only names an item in the
/// caller's own fridge. Item-level writes, so two devices never overwrite each other's whole fridge.
/// </summary>
internal static class FridgeEndpoints
{
    public static RouteGroupBuilder MapFridge(this RouteGroupBuilder me)
    {
        ArgumentNullException.ThrowIfNull(me);
        var fridge = me.MapGroup("/fridge");

        fridge.MapGet(string.Empty, async (GetFridgeHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetMyFridge")
            .WithSummary("My active fridge")
            .WithDescription(
                "The items of the active fridge (see `GET /me/fridges`; after a downgrade the main fridge is active again), " +
                "oldest first, with the product name and category in the request language, whether it is a " +
                "pantry staple, its `quantity` (null when none was given), `expiresOn` (`yyyy-MM-dd` or null), `source` " +
                "(`manual`, `scan`, `shoppingList`, `guestMerge`) and `addedAt`. `maxItems` is the cap (default 100). " +
                "Any signed-in account.");

        fridge.MapPost("/items", async Task<Results<Ok<AddFridgeItemsResponse>, ValidationProblem>> (
                AddFridgeItemsRequest body,
                AddFridgeItemsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddFridgeItemsRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AddMyFridgeItems")
            .WithSummary("Add products to my active fridge")
            .WithDescription(
                "Adds to the active fridge. User level and above. `items`: 1–100, no duplicate `productId`; each must be an active catalogue " +
                "product (400 on `items[i].productId` otherwise). Optional `quantity` (validated like every quantity) and " +
                "`expiresOn` (2000-01-01 to 10 years ahead). A product not in the fridge yet is added (`added`). For a " +
                "product already there, a given `quantity` or `expiresOn` replaces the stored one and a missing one keeps " +
                "it (`updated` when something changed, `unchanged` otherwise). With `guestMerge` = true (the browser's " +
                "guest fridge after sign-in) products already there are left untouched and new ones are marked " +
                "`guestMerge`. Nothing is ever removed or lowered by an add. When the new products would take the fridge " +
                "over its cap (`maxItems`, default 100) the answer is 409 with `code` = `fridge-full` and nothing is " +
                "added.");

        fridge.MapPatch("/items/{productId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid productId,
                UpdateFridgeItemRequest body,
                UpdateFridgeItemHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UpdateFridgeItemCommand(productId, body);
                if (await ValidationFilter<UpdateFridgeItemCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UpdateMyFridgeItem")
            .WithSummary("Set or clear an item's quantity or expiry")
            .WithDescription(
                "Quantity and expiry change independently: `quantity` sets it, `clearQuantity` = true removes it; " +
                "`expiresOn` sets it (2000-01-01 to 10 years ahead), `clearExpiresOn` = true removes it. Fields left out " +
                "stay as they are; at least one change is required and a value cannot be combined with its clear flag " +
                "(400). 204 on success, also when nothing changed; 404 when the product is not in the caller's active fridge. " +
                "Any signed-in account.");

        fridge.MapDelete("/items/{productId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid productId,
                RemoveFridgeItemHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new FridgeItemCommand(productId);
                if (await ValidationFilter<FridgeItemCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("RemoveMyFridgeItem")
            .WithSummary("Remove an item from my active fridge")
            .WithDescription("Removes it from the active fridge. Idempotent (204 even when the product was not in the fridge). Any signed-in account.");

        fridge.MapDelete(string.Empty, async (ClearFridgeHandler handler, CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("ClearMyFridge")
            .WithSummary("Empty my active fridge")
            .WithDescription("Removes every item of the active fridge (the fridge itself stays). Idempotent (204 also when the fridge is empty). Any signed-in account.");

        // SnapMyFridge: /me/fridge/scans.
        fridge.MapFridgeScans();

        return me;
    }
}
