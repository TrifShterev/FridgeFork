using FridgeFork.Api.Http;
using FridgeFork.Application.ShoppingBasket;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Smart Shopping Basket (<c>/me/shopping-basket</c>, docs/smart-shopping-basket-plan.md): the caller's shopping list
/// prepared for a retailer's own site, with search links. Mapped on the <c>/me</c> group, so signed-in users only (guests
/// 401), <c>no-store</c>, tag <c>Me</c>. Every handler checks the level itself: Pro and above (403 <c>feature-requires-pro</c>
/// below; 403 <c>feature-disabled</c> while <c>ShoppingBasket:Enabled</c> is off). A retailer that is not visible to the
/// caller (disabled, restricted without a grant, or unknown) answers 404 the same way. The server never contacts a retailer.
/// </summary>
internal static class ShoppingBasketEndpoints
{
    public static RouteGroupBuilder MapShoppingBasket(this RouteGroupBuilder me)
    {
        ArgumentNullException.ThrowIfNull(me);
        var basket = me.MapGroup("/shopping-basket")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        basket.MapGet("/retailers", async Task<Results<Ok<ShopRetailersResponse>, ValidationProblem>> (
                [FromQuery(Name = "country")] string? country,
                ListShopRetailersHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new ListShopRetailersQuery(country, context.GetExplicitRequestLanguage());
                if (await ValidationFilter<ListShopRetailersQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListShopRetailers")
            .WithSummary("Countries and retailers I can shop at (Pro+)")
            .WithDescription(
                "Pro and above (403 `feature-requires-pro` below, `feature-disabled` when the feature is off). `countries`: " +
                "the ISO codes of countries with at least one retailer visible to the caller (enabled, and public or " +
                "granted to the caller or the caller's active organization). `country`: `?country=` (two letters) when " +
                "given, even if it has no retailers (then `retailers` is empty); otherwise the first of the account's " +
                "country, the organization's country and the UI language (`fi` → FI, `bg` → BG) that is in `countries`; " +
                "otherwise null. `retailers`: the visible retailers of `country`, in the admin's order (restricted ones " +
                "look like any other). `preferredRetailerCode`: the shop remembered for `country`, when still visible.");

        basket.MapGet(string.Empty, async Task<Results<Ok<ShoppingBasketResponse>, ValidationProblem>> (
                [FromQuery(Name = "retailer")] string? retailer,
                GetShoppingBasketHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new GetShoppingBasketQuery(retailer ?? string.Empty);
                if (await ValidationFilter<GetShoppingBasketQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetShoppingBasket")
            .WithSummary("My shopping list prepared for a retailer (Pro+)")
            .WithDescription(
                "Read-only: nothing is ticked, removed or added to the fridge. `retailer` (required): a retailer code " +
                "visible to the caller; anything else (unknown, disabled, restricted without a grant) answers 404. `items`: " +
                "the **unchecked** shopping-list items in list order; `skippedChecked`: how many checked items were left out. " +
                "Per item: `name` (request language), `toBuy` (exactly the list page's `total`), `sourceCount`, " +
                "`searchTerm` in the retailer's `searchLanguage` (the Admin-reviewed term, else the product name in that " +
                "language, else English; `searchTermReviewed` = false on a fallback), `packEstimate` (only from a reviewed " +
                "typical pack in a unit comparable with `toBuy`: `packs` = ceil(max(toBuy) / pack), `buys` = packs × pack; " +
                "null = check the pack size) and `links.search` (https on the retailer's host, the term URL-escaped; null " +
                "when the retailer's URL is unusable). `links.product` is always null in this phase.");

        basket.MapPut("/preference", async Task<Results<NoContent, ValidationProblem>> (
                SetShoppingPreferenceRequest body,
                SetShoppingPreferenceHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<SetShoppingPreferenceRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(body, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetShoppingPreference")
            .WithSummary("Remember my shop for its country (Pro+)")
            .WithDescription(
                "`retailerCode` must be visible to the caller (404 otherwise). Its country is the key: one remembered shop " +
                "per country, returned as `preferredRetailerCode` by `GET /me/shopping-basket/retailers`. 204.");

        return me;
    }
}
