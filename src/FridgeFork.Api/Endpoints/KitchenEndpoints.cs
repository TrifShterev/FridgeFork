using FridgeFork.Api.Http;
using FridgeFork.Application.Kitchen;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// My Kitchen (<c>/me/kitchen/search</c>, <c>/me/menus</c>, <c>/me/cookbooks</c>, <c>/me/meal-plan</c>). Mapped on the
/// <c>/me</c> group, so it inherits its rules: signed-in users only (guests 401), <c>no-store</c>, tag <c>Me</c>. The
/// owner is always the caller from the access token: an id in the URL or body that is not the caller's answers 404,
/// like an unknown one. Custom menus, cookbooks and the planner need the plan (403 <c>feature-requires-pro</c>
/// otherwise: <c>capabilities.canBuildMenus</c> / <c>canUseCookbooks</c> / <c>canUsePlanner</c>); deleting never does.
/// </summary>
internal static class KitchenEndpoints
{
    private const string MenusPath = ApiV1Endpoints.Prefix + "/me/menus";
    private const string CookbooksPath = ApiV1Endpoints.Prefix + "/me/cookbooks";
    private const string MealPlanEntriesPath = ApiV1Endpoints.Prefix + "/me/meal-plan/entries";

    public static RouteGroupBuilder MapKitchen(this RouteGroupBuilder me)
    {
        ArgumentNullException.ThrowIfNull(me);
        MapSearch(me);
        MapMenus(me);
        MapCookbooks(me);
        MapMealPlan(me);
        return me;
    }

    private static void MapSearch(RouteGroupBuilder me)
    {
        me.MapGet("/kitchen/search", async Task<Results<Ok<KitchenSearchResponse>, ValidationProblem>> (
                [AsParameters] KitchenSearchParameters parameters,
                SearchKitchenHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var query = new KitchenSearchQuery(parameters.Q, EnumParameter.Parse<KitchenSearchKind>(parameters.Kind, "kind", errors));
                if (EnumParameter.Problem(context, errors, ("kind", typeof(KitchenSearchKind))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<KitchenSearchQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SearchKitchen")
            .WithSummary("Search My Kitchen")
            .WithDescription(
                "Any signed-in account. `q` (2–80 characters): every word must appear, accent- and case-insensitive. " +
                "`kind` (`recipes` | `menus` | `cookbooks`) limits the search to one group; omitted, all three. Groups, " +
                "each at most 50: `recipes` (saved and own recipes whose title in the served language matches, by title), " +
                "`menus` (saved and custom menus whose name, theme or recipe titles match; name matches first, then " +
                "newest; same shape as `GET /me/menus`), `cookbooks` (name or description; name matches first, then most " +
                "recently updated). In memory, no catalogue query.");
    }

    private static void MapMenus(RouteGroupBuilder me)
    {
        me.MapGet("/menus", async (ListKitchenMenusHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListMyMenus")
            .WithSummary("My menus (saved and custom)")
            .WithDescription(
                "Any signed-in account. Visible saved menus (`kind` = `generated`: starter, main, dessert; `name` null " +
                "until renamed, then show it instead of the theme) and custom menus (`kind` = `custom`) in one list, " +
                "newest first. A recipe that is no longer listed has `recipe` null (\"No longer available\") and the " +
                "menu's `isComplete` is false. With `savedMenuCount` / `savedMenuLimit`, `customMenuCount` / " +
                "`customMenuLimit` (0 = not in the plan, null = no cap) and `hiddenCustomMenuCount` (kept after a downgrade).");

        me.MapPost("/menus", async Task<Results<Created<KitchenMenuDto>, ValidationProblem>> (
                KitchenMenuWriteRequest body,
                CreateKitchenMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<KitchenMenuWriteRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var menu = await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken);
                return TypedResults.Created($"{MenusPath}/{menu.Id}", menu);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("CreateMyMenu")
            .WithSummary("Create a custom menu")
            .WithDescription(
                "Needs `capabilities.canBuildMenus` (Pro and above; 403 `feature-requires-pro` otherwise). `name`: 1–80 " +
                "characters of plain text. `items`: 1–12 courses in order, each a `recipeId` and a `course`, no recipe " +
                "twice. Every recipe must be listed and saved or written by the caller (404 otherwise). At " +
                "`capabilities.customMenuLimit` visible custom menus: 409 `saved-limit-reached` with `kind` = " +
                "`customMenu` and `limit`. 201 with the menu.");

        me.MapGet("/menus/{menuId:guid}", async Task<Results<Ok<KitchenMenuDto>, ValidationProblem>> (
                Guid menuId,
                GetKitchenMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new KitchenMenuIdCommand(menuId);
                if (await ValidationFilter<KitchenMenuIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetMyMenu")
            .WithSummary("One of my menus")
            .WithDescription(
                "Any signed-in account. A custom menu by its id, or a saved menu by its `menuId`. 404 when the caller has " +
                "no visible menu with that id.");

        me.MapPut("/menus/{menuId:guid}", async Task<Results<Ok<KitchenMenuDto>, ValidationProblem>> (
                Guid menuId,
                KitchenMenuWriteRequest body,
                UpdateKitchenMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<KitchenMenuWriteRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateKitchenMenuCommand(menuId, body);
                if (await ValidationFilter<UpdateKitchenMenuCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateMyMenu")
            .WithSummary("Replace a custom menu")
            .WithDescription(
                "Needs `capabilities.canBuildMenus` (403 otherwise). Replaces the name and the ordered courses, with the " +
                "rules of the create. A recipe the menu already holds may stay even if it is no longer listed; a new one " +
                "must be listed and saved or written by the caller (404 otherwise). 404 when the caller has no visible " +
                "custom menu with that id (saved menus are renamed with `PATCH /me/saved-menus/{menuId}`).");

        me.MapDelete("/menus/{menuId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid menuId,
                DeleteKitchenMenuHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new KitchenMenuIdCommand(menuId);
                if (await ValidationFilter<KitchenMenuIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteMyMenu")
            .WithSummary("Delete a custom menu")
            .WithDescription(
                "Any signed-in account (also after a downgrade; hidden menus included). Also removes the cookbook and " +
                "meal-plan entries that point at it. Idempotent: 204 also when there was nothing to delete. Saved menus " +
                "are removed with `DELETE /me/saved-menus/{menuId}`.");
    }

    private static void MapCookbooks(RouteGroupBuilder me)
    {
        me.MapGet("/cookbooks", async (ListCookbooksHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListMyCookbooks")
            .WithSummary("My cookbooks")
            .WithDescription(
                "Needs `capabilities.canUseCookbooks` (Pro and above; 403 `feature-requires-pro` otherwise). Visible " +
                "cookbooks, most recently updated first, each with `entryCount` and a `coverImageUrl` (or null), plus " +
                "`count`, `limit` (null = no cap) and `hiddenCount` (kept after a downgrade).");

        me.MapPost("/cookbooks", async Task<Results<Created<CookbookDto>, ValidationProblem>> (
                CookbookWriteRequest body,
                CreateCookbookHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CookbookWriteRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var cookbook = await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken);
                return TypedResults.Created($"{CookbooksPath}/{cookbook.Id}", cookbook);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("CreateMyCookbook")
            .WithSummary("Create a cookbook")
            .WithDescription(
                "Needs `capabilities.canUseCookbooks` (403 otherwise). `name`: 1–80 characters of plain text; " +
                "`description`: at most 300 (line feeds allowed) or null; `entries`: 0–200 targets in order " +
                "(`kind` = `recipe` | `savedMenu` | `customMenu`, `id`), none twice. Each must be the caller's: a listed " +
                "recipe they saved or wrote, a saved menu, or a custom menu (404 otherwise). At " +
                "`capabilities.cookbookLimit` visible cookbooks: 409 `saved-limit-reached` with `kind` = `cookbook`. " +
                "201 with the cookbook, entries resolved.");

        me.MapGet("/cookbooks/{cookbookId:guid}", async Task<Results<Ok<CookbookDto>, ValidationProblem>> (
                Guid cookbookId,
                GetCookbookHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CookbookIdCommand(cookbookId);
                if (await ValidationFilter<CookbookIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetMyCookbook")
            .WithSummary("One cookbook")
            .WithDescription(
                "Needs `capabilities.canUseCookbooks` (403 otherwise). The entries in order, each resolved to a recipe " +
                "card (`recipe`) or a menu (`menu`, the shape of `GET /me/menus`). An entry whose target can no longer be " +
                "shown is kept with `isAvailable` false (show \"No longer available\" and offer to remove it). 404 when " +
                "the caller has no visible cookbook with that id.");

        me.MapPut("/cookbooks/{cookbookId:guid}", async Task<Results<Ok<CookbookDto>, ValidationProblem>> (
                Guid cookbookId,
                CookbookWriteRequest body,
                UpdateCookbookHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CookbookWriteRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateCookbookCommand(cookbookId, body);
                if (await ValidationFilter<UpdateCookbookCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateMyCookbook")
            .WithSummary("Replace a cookbook")
            .WithDescription(
                "Needs `capabilities.canUseCookbooks` (403 otherwise). Replaces the name, description and ordered entries " +
                "with the rules of the create. Entries the cookbook already holds may stay as they are (also unavailable " +
                "ones); new ones must be the caller's (404 otherwise). 404 when the caller has no visible cookbook with " +
                "that id.");

        me.MapPost("/cookbooks/recipe-entries", async Task<Results<Ok<AddRecipeToCookbookResponse>, Created<AddRecipeToCookbookResponse>, ValidationProblem>> (
                AddRecipeToCookbookRequest body,
                AddRecipeToCookbookHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddRecipeToCookbookRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var result = await handler.HandleAsync(body, cancellationToken);
                return body.NewCookbook is not null
                    ? TypedResults.Created($"{CookbooksPath}/{result.CookbookId}", result)
                    : TypedResults.Ok(result);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AddRecipeToMyCookbook")
            .WithSummary("Add a recipe to a cookbook (saving it if needed)")
            .WithDescription(
                "\"Add to cookbook\" on the recipe page. Needs `capabilities.canUseCookbooks` (403 " +
                "`feature-requires-pro` otherwise). `recipeId`: a listed recipe or the caller's own approved recipe (404 " +
                "otherwise). Exactly one of `cookbookId` (an existing visible cookbook of the caller, 404 otherwise; the " +
                "recipe is appended at the end) and `newCookbook` (`name` 1–80 characters of plain text, `description` " +
                "at most 300 or null; created with the recipe as its only entry). When the recipe is not saved yet (and " +
                "not the caller's own) it is saved to My Kitchen in the same call (`savedNow` true). Every check runs " +
                "before any write: at `capabilities.cookbookLimit` visible cookbooks (new cookbook) 409 " +
                "`saved-limit-reached` with `kind` = `cookbook`; at the saved-recipe cap (recipe not saved yet) 409 " +
                "`saved-limit-reached` with `kind` = `recipe`; a cookbook already holding 200 entries 400 on " +
                "`cookbookId`. A cookbook that already holds the recipe: 200 with `alreadyInCookbook` true and nothing " +
                "written. 200 when appended to an existing cookbook; 201 (Location: the new cookbook) when one was created.");

        me.MapDelete("/cookbooks/{cookbookId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid cookbookId,
                DeleteCookbookHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CookbookIdCommand(cookbookId);
                if (await ValidationFilter<CookbookIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteMyCookbook")
            .WithSummary("Delete a cookbook")
            .WithDescription(
                "Any signed-in account (also after a downgrade; hidden cookbooks included). The recipes and menus in it " +
                "are not touched. Idempotent: 204 also when there was nothing to delete.");
    }

    private static void MapMealPlan(RouteGroupBuilder me)
    {
        me.MapGet("/meal-plan", async Task<Results<Ok<MealPlanResponse>, ValidationProblem>> (
                [FromQuery(Name = "from")] DateOnly from,
                [FromQuery(Name = "to")] DateOnly to,
                GetMealPlanHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var range = new MealPlanRange(from, to);
                if (await ValidationFilter<MealPlanRange>.CheckAsync(context, range) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(range, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetMyMealPlan")
            .WithSummary("My meal plan for a range")
            .WithDescription(
                "Needs `capabilities.canUsePlanner` (Pro and above; 403 `feature-requires-pro` otherwise). `from` and " +
                "`to` (ISO dates, both included, at most 100 days). Entries by date, slot (`breakfast`, `lunch`, " +
                "`dinner`, `snack`), timed before untimed, `time`, position, then creation; each `target` resolved like " +
                "a cookbook entry (unavailable " +
                "ones kept with `isAvailable` false). `plannerDaysAhead` and `lastPlannableDate` (null = no horizon): " +
                "show later days locked.");

        me.MapPost("/meal-plan/entries", async Task<Results<Created<MealPlanEntryDto>, ValidationProblem>> (
                AddMealPlanEntryRequest body,
                AddMealPlanEntryHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddMealPlanEntryRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var entry = await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken);
                return TypedResults.Created($"{MealPlanEntriesPath}/{entry.Id}", entry);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AddMyMealPlanEntry")
            .WithSummary("Plan a recipe or menu")
            .WithDescription(
                "Needs `capabilities.canUsePlanner` (403 otherwise). `date` (past days allowed), `slot`, `target` " +
                "(`kind` = `recipe` | `savedMenu` | `customMenu`, `id`; a recipe needs no save: any listed recipe or the " +
                "caller's own approved recipe; a menu must be the caller's; 404 otherwise), `servings` (1–24 or null for " +
                "the recipe's own), `position` (0–10,000, or null to append), `time` (optional time of day next to the " +
                "slot, `HH:mm:ss` with seconds 0, or null). A date after " +
                "`lastPlannableDate`: 409 `planner-horizon-exceeded` with `plannerDaysAhead` and `lastPlannableDate`. A " +
                "day already holding 20 entries: 409 `meal-plan-day-full`. 201 with the entry.");

        me.MapPut("/meal-plan/entries/{entryId:guid}", async Task<Results<Ok<MealPlanEntryDto>, ValidationProblem>> (
                Guid entryId,
                UpdateMealPlanEntryRequest body,
                UpdateMealPlanEntryHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UpdateMealPlanEntryCommand(entryId, body);
                if (await ValidationFilter<UpdateMealPlanEntryCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateMyMealPlanEntry")
            .WithSummary("Move or edit a planned entry")
            .WithDescription(
                "Needs `capabilities.canUsePlanner` (403 otherwise). Writes `date`, `slot`, `position` (0–10,000), " +
                "`servings` (1–24 or null) and `time` (`HH:mm:ss` with seconds 0, or null/omitted to clear it); the " +
                "target never changes. Moving to another day after `lastPlannableDate`: " +
                "409 `planner-horizon-exceeded`; into a full day: 409 `meal-plan-day-full`. 404 when the caller has no " +
                "entry with that id.");

        me.MapDelete("/meal-plan/entries/{entryId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid entryId,
                DeleteMealPlanEntryHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new MealPlanEntryIdCommand(entryId);
                if (await ValidationFilter<MealPlanEntryIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteMyMealPlanEntry")
            .WithSummary("Remove a planned entry")
            .WithDescription("Any signed-in account (also with a locked planner). Idempotent: 204 also when there was nothing to remove.");

        me.MapPost("/meal-plan/shopping-list", async Task<Results<Ok<MealPlanShoppingListResponse>, ValidationProblem>> (
                MealPlanRange body,
                AddMealPlanToShoppingListHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<MealPlanRange>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AddMyMealPlanToShoppingList")
            .WithSummary("Add a planned range to the shopping list")
            .WithDescription(
                "Needs `capabilities.canUsePlanner` and `canUseShoppingList` (403 otherwise). `from`, `to` (both " +
                "included, at most 100 days). Every planned recipe in the range, menus expanded into their recipes, is " +
                "added to the shopping list with every ingredient (required, optional and pantry staples) the caller's " +
                "fridge does not cover, quantity-aware like `POST /me/shopping-list/items` without `productIds`: the " +
                "need at the planned servings, summed over the recipes, minus the fridge amount once (`inFridgeCount` " +
                "were left out as fully covered, `partlyInFridgeCount` went on with the fridge amount subtracted), " +
                "and its servings: " +
                "the entry's `servings`, or the recipe's own; a recipe planned more than once adds its servings up (at " +
                "most 50). Entries that are no longer available are skipped (`skippedCount`). `recipeCount` recipes were " +
                "added; `added`, `updated`, `alreadyOnList`, `totalCount` and `limit` as `POST /me/shopping-list/items`. " +
                "Over the list's cap: 409 `shopping-list-full` and nothing is added. `pantryStaplesAdded` (optional, " +
                "names in the request language): the pantry staples this call added or gave a new recipe source, as " +
                "`POST /me/shopping-list/items` in missing mode; null when none.");
    }

    /// <summary>Query string of <c>GET /me/kitchen/search</c>.</summary>
    internal readonly record struct KitchenSearchParameters(
        [FromQuery(Name = "q")] string? Q,
        [FromQuery(Name = "kind"), EnumParameter(typeof(KitchenSearchKind))] string? Kind);
}
