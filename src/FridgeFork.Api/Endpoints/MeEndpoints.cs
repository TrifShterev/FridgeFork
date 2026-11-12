using FridgeFork.Api.Http;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The signed-in user's saved recipes, saved menus, dashboard, shopping list and fridge (<c>/me/*</c>; the shopping list
/// is in <see cref="ShoppingListEndpoints"/>, the fridge in <see cref="FridgeEndpoints"/>). Guests get 401. The owner is always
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
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SaveRecipe")
            .WithSummary("Save a recipe")
            .WithDescription(
                "Idempotent: saving a recipe that is already saved changes nothing and is never refused. The recipe must " +
                "be listed (404 otherwise). Free accounts (`user`) keep at most `capabilities.savedRecipeLimit` recipes " +
                "(default 10): at the cap a new save answers 409 with `code` = `saved-limit-reached`. Pro and above have " +
                "no cap. 204 on success.");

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
                "Idempotent (204 even when it was not saved). Works for every signed-in account, also after losing Pro, " +
                "and for recipes that are no longer listed (`unavailableRecipeIds` on the dashboard).");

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
            .RequireAuthorization(AuthPolicies.Pro)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SaveMenu")
            .WithSummary("Save a menu (Pro)")
            .WithDescription(
                "Pro and above (403 below). Send the menu card's `menuId` in the URL and its starter, main and dessert " +
                "recipe ids (and its `cuisine` as `theme`) in the body; `menuId` must be the id of exactly those three " +
                "recipes (400 otherwise). The three recipes must be listed (404 otherwise). Idempotent: saving it again " +
                "changes nothing. 204 on success.");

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
                "Idempotent (204 even when it was not saved). Any signed-in account, so menus saved while Pro can still " +
                "be removed after a downgrade.");

        me.MapGet("/dashboard", async (GetDashboardHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetDashboard")
            .WithSummary("Everything the user saved")
            .WithDescription(
                "Saved recipes (cards in the request language, newest first), saved recipes that are no longer listed " +
                "(`unavailableRecipeIds`: offer to remove them), saved menus (a course that is no longer listed is null and " +
                "`isComplete` is false), the number of saved recipes (what the cap counts) and the cap (`savedRecipeLimit`, " +
                "null for Pro and above). Menus saved while Pro stay after a downgrade.");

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

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
