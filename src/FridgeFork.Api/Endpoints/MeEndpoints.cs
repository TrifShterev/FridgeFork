using FridgeFork.Api.Http;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The signed-in user's saved recipes, saved menus, dashboard, shopping list and fridge (<c>/me/*</c>; the shopping list
/// is in <see cref="ShoppingListEndpoints"/>, the fridge in <see cref="FridgeEndpoints"/> and <see cref="FridgesEndpoints"/>). Guests get 401. The owner is always
/// the caller from the access token; ids in the URL only name the recipe or menu. Every response is <c>no-store</c>.
/// Not behind the launch switch (like <c>GET /me</c>).
/// </summary>
internal static class MeEndpoints
{
    public static RouteGroupBuilder MapMe(this RouteGroupBuilder v1)
    {
        var me = v1.MapGroup("/me")
            .WithTags(AuthEndpoints.MeTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        me.MapPut("/saved-recipes/{recipeId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid recipeId,
                SaveRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SavedRecipeCommand(recipeId);
                if (await ValidationFilter<SavedRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SaveRecipe")
            .WithSummary("Save a recipe")
            .WithDescription(
                "Idempotent: saving a recipe that is already saved changes nothing and is never refused. The recipe must " +
                "be listed, or be the caller's own approved recipe (public or private; another user's private recipe is " +
                "404). The caller's own recipes are never capped and never counted. Otherwise every plan keeps at most " +
                "`capabilities.savedRecipeLimit` visible saved recipes " +
                "(the numbers per plan are in `GET /plans`; null = no cap): at the cap a new save answers 409 with " +
                "`code` = `saved-limit-reached`, `kind` = `recipe` and `limit`. Saving a recipe that was hidden by a " +
                "downgrade makes it visible again, within the cap. 204 on success.");

        me.MapDelete("/saved-recipes/{recipeId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid recipeId,
                RemoveSavedRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SavedRecipeCommand(recipeId);
                if (await ValidationFilter<SavedRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("RemoveSavedRecipe")
            .WithSummary("Remove a saved recipe")
            .WithDescription(
                "Idempotent (204 even when it was not saved). Works for every signed-in account, also after a downgrade " +
                "(hidden saves included), and for recipes that are no longer listed (`unavailableRecipeIds` on the dashboard). " +
                "Removing one of the caller's own recipes only takes it out of My Kitchen: it stays in My Recipes " +
                "(`inKitchen` = false there) and can be added back.");

        me.MapPut("/saved-menus/{menuId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid menuId,
                SaveMenuRequest body,
                SaveMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SaveMenuCommand(menuId, body);
                if (await ValidationFilter<SaveMenuCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SaveMenu")
            .WithSummary("Save a menu")
            .WithDescription(
                "Every signed-in account. Send the menu card's `menuId` in the URL and its starter, main and dessert " +
                "recipe ids (and its `cuisine` as `theme`) in the body; `menuId` must be the id of exactly those three " +
                "recipes (400 otherwise). The three recipes must be listed (404 otherwise). Idempotent: saving it again " +
                "changes nothing and is never refused. Every plan keeps at most `capabilities.savedMenuLimit` visible saved " +
                "menus (the numbers per plan are in `GET /plans`; null = no cap): at the cap a new save answers 409 with `code` = " +
                "`saved-limit-reached`, `kind` = `menu` and `limit`. 204 on success.");

        me.MapDelete("/saved-menus/{menuId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid menuId,
                RemoveSavedMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RemoveSavedMenuCommand(menuId);
                if (await ValidationFilter<RemoveSavedMenuCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("RemoveSavedMenu")
            .WithSummary("Remove a saved menu")
            .WithDescription(
                "Idempotent (204 even when it was not saved). Any signed-in account, so saved menus (hidden ones included) " +
                "can always be removed after a downgrade.");

        me.MapPatch("/saved-menus/{menuId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid menuId,
                RenameSavedMenuRequest body,
                RenameSavedMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RenameSavedMenuCommand(menuId, body);
                if (await ValidationFilter<RenameSavedMenuCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RenameSavedMenu")
            .WithSummary("Rename a saved menu")
            .WithDescription(
                "Any signed-in account. `name`: 1–80 characters of one-line plain text (trimmed), or null to clear it (the " +
                "app then shows the theme). The menu must be saved by the caller and visible: 404 otherwise (not saved, " +
                "hidden by a downgrade, or another user's). 204 on success.");

        me.MapPut("/recipe-ratings/{recipeId:guid}", async Task<Results<Ok<RecipeRatingDto>, ValidationProblem>> (
                Guid recipeId,
                RateRecipeRequest body,
                RateRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RateRecipeCommand(recipeId, body.Stars);
                if (await ValidationFilter<RateRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RateRecipe")
            .WithSummary("Rate a recipe (Fork-o-meter)")
            .WithDescription(
                "Every signed-in account (`capabilities.canRateRecipes`). Body `{ \"stars\": 1..5 }` (400 otherwise). One vote " +
                "per user and recipe: voting again replaces the earlier vote. Only public, listed recipes can be rated " +
                "(404 for private, pending, rejected or unknown ones); the author of a user recipe gets 409 with `code` = " +
                "`rating-own-recipe`. Returns the recipe's new rating (`average` rounded to one decimal, `count`, and " +
                "`myStars`): put it straight into the recipe page's `rating`.");

        me.MapDelete("/recipe-ratings/{recipeId:guid}", async Task<Results<Ok<RecipeRatingDto>, ValidationProblem>> (
                Guid recipeId,
                RemoveRecipeRatingHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RemoveRecipeRatingCommand(recipeId);
                if (await ValidationFilter<RemoveRecipeRatingCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("RemoveRecipeRating")
            .WithSummary("Take back my vote")
            .WithDescription(
                "Removes the caller's vote on a recipe. Idempotent: 200 also when there was none. Returns the recipe's " +
                "rating without the caller's vote (`myStars` null; an empty rating when the recipe is no longer listed).");

        me.MapGet("/dashboard",async (GetDashboardHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetDashboard")
            .WithSummary("Everything the user saved")
            .WithDescription(
                "Visible saved recipes (cards in the request language, newest first; the caller's own approved recipes, " +
                "private ones included, have `isMine` = true: they are added automatically when an admin approves them), " +
                "visible saved recipes that can no longer be shown " +
                "(`unavailableRecipeIds`: offer to remove them), visible saved menus (a course that is no " +
                "longer listed is null and `isComplete` is false), the counts and caps (`savedRecipeCount` / " +
                "`savedRecipeLimit`, `savedMenuCount` / `savedMenuLimit`; null = no cap) and `hiddenCount` (`recipes`, " +
                "`menus`, `total`): saves hidden by a downgrade (never the caller's own recipes, which also never count in " +
                "`savedRecipeCount`), kept and restored when the account is back on at least the " +
                "plan it had when they were hidden.");

        me.MapGet("/spins/quota", async (GetSpinQuotaHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetSpinQuota")
            .WithSummary("My spin quota")
            .WithDescription(
                "The caller's \"Spin the fork!\" usage in the rolling 24-hour window, for recipes and for menus: `limit` " +
                "(null = unlimited), `used`, `remaining` (null when unlimited) and `resetsAt` (when the oldest counted spin " +
                "leaves the window and one more spin is free; null when nothing is counted). The limits per plan are in " +
                "`GET /plans`. The first set of fridge results never counts, and a round already counted for the same " +
                "fridge search is not counted again (see `POST /suggestions`).");

        me.MapPut("/preferences", async Task<Results<Ok<CurrentUserDto>, ValidationProblem>> (
                UpdatePreferencesRequest body,
                UpdatePreferencesHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UpdatePreferencesRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .WithName("UpdateMyPreferences")
            .WithSummary("Change my preferences")
            .WithDescription(
                "A partial update of the caller's own preferences: a field left out or null stays as it is (at least one is " +
                "required; today `commentEmails` is the only one). `commentEmails`: e-mail me when someone replies to my " +
                "comment or comments on my recipe. Returns the signed-in user, as `GET /me`.");

        me.MapShoppingList();
        me.MapFridge();
        me.MapFridges();
        me.MapKitchen();
        me.MapShoppingBasket();

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
