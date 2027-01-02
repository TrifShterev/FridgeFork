using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.UserSubmissions;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The Company area (<c>/company/*</c>) of an Owner: the company's accounts (create, change plan, soft-delete),
/// their fridges (view and edit items), menus and meal plans (read-only), shopping lists (view, preview and build) and
/// the company's private recipe submissions. The <c>companyadmin</c> policy (the <c>CompanyAdmin</c> role; no TOTP
/// requirement) guards the group; every handler re-reads the caller's organization from the database (403 when the role
/// was revoked; 403 <c>company-inactive</c> for a deactivated organization) and answers 404 for any account, fridge or
/// recipe outside it. Writes are audited and gated by the legal re-acceptance. Responses are <c>no-store</c>.
/// Also <c>GET /me/company-recipes</c> for every signed-in member.
/// </summary>
internal static class CompanyEndpoints
{
    public const string CompanyTag = "Company";

    public static RouteGroupBuilder MapCompany(this RouteGroupBuilder v1)
    {
        var company = v1.MapGroup("/company")
            .WithTags(CompanyTag)
            .RequireAuthorization(AuthPolicies.CompanyAdmin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        company.MapGet(string.Empty, async (GetMyCompanyHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetMyCompany")
            .WithSummary("My company")
            .WithDescription(
                "The caller's organization: name, registry id, country and member counts, plus the caller's own seats: " +
                "`userLimit`, `usersCreated` (live accounts that count as the caller's users) and `canCreateUsers` (`usersCreated < userLimit`).");

        company.MapGet("/business", async (GetCompanyBusinessHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetCompanyBusiness")
            .WithSummary("My company's Business plan")
            .WithDescription(
                "The caller's organization's Business plan: `plan`, paid `kitchens`, `businessExpiresAt` and `active`, and " +
                "its current (else newest) Business subscription: `status` (`trialing`, `active`, `cancelAtPeriodEnd`, " +
                "`ended`, …), `period`, `trialEndsAt` (only while the free trial runs, else null), `currentPeriodEnd`, " +
                "the next charge when it renews (else null): `nextAmountNet` (excl. VAT: Business prices are net), " +
                "`nextVatAmount` (the VAT from the payment provider's preview of the next invoice, 0 with reverse charge; " +
                "null when unknown) and `nextAmount` (the total the next invoice charges; equals `nextAmountNet` when " +
                "`nextVatAmount` is null: then say \"excl. VAT\"), `reverseCharge` (the latest paid invoice had no VAT), " +
                "`currency`, and `paymentFailedAt` + `payInvoiceUrl` (a charge failed: the provider retries and access " +
                "continues; show a message with the https link to pay the open invoice with another card, or the plain " +
                "message when the link is null). All null fields when the company never had a subscription. " +
                "FridgeFork changes kitchens and cancels on request: there are no self-service writes.");

        MapUsers(company.MapGroup("/users"));
        MapFridges(company.MapGroup("/users/{userId:guid}/fridges"));
        MapKitchen(company.MapGroup("/users/{userId:guid}"));
        MapSubmissions(company.MapGroup("/submissions"));

        var me = v1.MapGroup("/me")
            .WithTags(AuthEndpoints.MeTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        me.MapGet("/company-recipes", async Task<Results<Ok<CompanyRecipeListResponse>, ValidationProblem>> (
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListCompanyRecipesHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var request = new CompanyRecipeListRequest(page, pageSize);
                if (await ValidationFilter<CompanyRecipeListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken));
            })
            .WithName("ListCompanyRecipes")
            .WithSummary("Recipes shared in my company")
            .WithDescription(
                "Colleagues' approved private recipes (never the caller's own, never pending or rejected ones, never a deleted " +
                "colleague's), newest first, as cards in the request language with the author. They are not in search, " +
                "suggestions or ratings; open one with `GET /recipes/{slug}` (`isCompanyShared` = true). An account without a " +
                "company gets an empty page. Paged: `page`, `pageSize` 1–100 (default 24).");

        return v1;
    }

    private static void MapUsers(RouteGroupBuilder users)
    {
        users.MapGet(string.Empty, async Task<Results<Ok<CompanyUserListResponse>, ValidationProblem>> (
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "status"), EnumParameter(typeof(UserStatusFilter))] string? status,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListCompanyUsersHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = new CompanyUserListRequest(q, EnumParameter.Parse<UserStatusFilter>(status, "status", errors), page, pageSize);
                if (EnumParameter.Problem(context, errors, ("status", typeof(UserStatusFilter))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<CompanyUserListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListCompanyUsers")
            .WithSummary("The company's accounts")
            .WithDescription(
                "Members of the caller's company (the caller and other Owners included: `isSelf`, `isCompanyAdmin`; " +
                "no write is allowed on those). Ordered by e-mail. `q` (max 100 chars) matches e-mail or display name; " +
                "`status` = `active` (default), `deleted` or `all`. Paged: `page`, `pageSize` 1–100 (default 25).");

        users.MapGet("/{userId:guid}", async Task<Results<Ok<CompanyUserDto>, ValidationProblem>> (
                Guid userId,
                GetCompanyUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanyMemberQuery(userId);
                if (await ValidationFilter<CompanyMemberQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCompanyUser")
            .WithSummary("One account of the company")
            .WithDescription("404 for an account outside the caller's company (or an unknown id).");

        users.MapPost(string.Empty, async Task<Results<Created<CompanyUserDto>, ValidationProblem>> (
                CreateCompanyUserRequest body,
                CreateCompanyUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CreateCompanyUserRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var user = await handler.HandleAsync(body, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/company/users/{user.Id}", user);
            })
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateCompanyUser")
            .WithSummary("Create an account in the company")
            .WithDescription(
                "A new account in the caller's company with a confirmed e-mail and `plan` = `user`, `pro` or `premium` (no " +
                "expiry while in the company; the member cannot change it). `password` 10–128 characters (400 on `password` " +
                "when the policy rejects it), never echoed, logged or audited. Existing accounts cannot be attached. Counts " +
                "against the caller's user limit: 409 `code` = `company-user-limit-reached` (extensions `limit`, `used`) " +
                "when all seats are taken (see `GET /company`); soft-deleting a member frees a seat. 409 `email-taken`. " +
                "Audited (`company.users.create`). 201 with `Location`.");

        users.MapPut("/{userId:guid}/plan", async Task<Results<Ok<CompanyUserDto>, ValidationProblem>> (
                Guid userId,
                ChangeCompanyUserPlanRequest body,
                ChangeCompanyUserPlanHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ChangeCompanyUserPlanCommand(userId, body);
                if (await ValidationFilter<ChangeCompanyUserPlanCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeCompanyUserPlan")
            .WithSummary("Change a member's plan")
            .WithDescription(
                "`plan` = `user`, `pro` or `premium`, without expiry. Every session of the member ends at once; extra fridges, " +
                "menus and saves over the new plan are hidden right away (and restored on an upgrade). 403 `code` = " +
                "`cannot-manage-self` (your own account) or `user-not-manageable` (another Owner); 409 `user-deleted`; " +
                "404 outside the company. Audited (`company.users.plan-changed`).");

        users.MapDelete("/{userId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid userId,
                SoftDeleteCompanyUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CompanyMemberQuery(userId);
                if (await ValidationFilter<CompanyMemberQuery>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("SoftDeleteCompanyUser")
            .WithSummary("Soft-delete a member")
            .WithDescription(
                "The account keeps its data but can no longer sign in, and every session ends at once; restore and erase stay " +
                "with the SuperAdmin. 403 `cannot-manage-self` / `user-not-manageable`; 409 `user-deleted` when already " +
                "deleted; 404 outside the company. Should the member have a personal plan that renews, it is stopped first (it ends " +
                "with the paid period) and the member gets an e-mail; 502 `payment-provider-error`: that failed and nothing is " +
                "deleted. Audited (`company.users.soft-delete`). 204.");
    }

    private static void MapFridges(RouteGroupBuilder fridges)
    {
        fridges.MapGet(string.Empty, async Task<Results<Ok<FridgesResponse>, ValidationProblem>> (
                Guid userId,
                ListCompanyUserFridgesHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanyMemberQuery(userId);
                if (await ValidationFilter<CompanyMemberQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListCompanyUserFridges")
            .WithSummary("A member's fridges")
            .WithDescription(
                "The member's visible fridges (main first), which one is active and the extra-fridge cap of the member's plan. " +
                "The member's plan is synced first, so fridges over it are hidden. 404 outside the company.");

        fridges.MapGet("/{fridgeId:guid}", async Task<Results<Ok<CompanyFridgeDto>, ValidationProblem>> (
                Guid userId,
                Guid fridgeId,
                GetCompanyUserFridgeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanyFridgeQuery(userId, fridgeId);
                if (await ValidationFilter<CompanyFridgeQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCompanyUserFridge")
            .WithSummary("One of a member's fridges with its items")
            .WithDescription("Names in the request language. A hidden fridge, another user's fridge or an unknown id: 404.");

        fridges.MapPost("/{fridgeId:guid}/items", async Task<Results<Ok<AddFridgeItemsResponse>, ValidationProblem>> (
                Guid userId,
                Guid fridgeId,
                AddFridgeItemsRequest body,
                AddCompanyFridgeItemsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddFridgeItemsRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new CompanyAddFridgeItemsCommand(userId, fridgeId, body);
                if (await ValidationFilter<CompanyAddFridgeItemsCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddCompanyFridgeItems")
            .WithSummary("Add products to a member's fridge")
            .WithDescription(
                "The body of `POST /me/fridge/items` (`guestMerge` must be false): active catalogue products only (400 on " +
                "`items[i].productId`); a given quantity or expiry replaces the stored one. Any visible fridge of the member; " +
                "the active fridge never changes. Over the cap: 409 `fridge-full`, nothing added. 403 `cannot-manage-self` / " +
                "`user-not-manageable`; 409 `user-deleted`; 404 for a fridge or member outside reach. Audited " +
                "(`company.fridge.items-add`).");

        fridges.MapPatch("/{fridgeId:guid}/items/{productId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid userId,
                Guid fridgeId,
                Guid productId,
                UpdateFridgeItemRequest body,
                UpdateCompanyFridgeItemHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UpdateFridgeItemCommand>.CheckAsync(context, new UpdateFridgeItemCommand(productId, body)) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new CompanyUpdateFridgeItemCommand(userId, fridgeId, productId, body);
                if (await ValidationFilter<CompanyUpdateFridgeItemCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UpdateCompanyFridgeItem")
            .WithSummary("Change an item of a member's fridge")
            .WithDescription(
                "The body of `PATCH /me/fridge/items/{productId}`. 404 when the fridge is not a visible fridge of the member " +
                "or the product is not in it. Same write guards as the add. Audited (`company.fridge.item-update`). 204.");

        fridges.MapDelete("/{fridgeId:guid}/items/{productId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid userId,
                Guid fridgeId,
                Guid productId,
                RemoveCompanyFridgeItemHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CompanyFridgeItemCommand(userId, fridgeId, productId);
                if (await ValidationFilter<CompanyFridgeItemCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RemoveCompanyFridgeItem")
            .WithSummary("Remove an item from a member's fridge")
            .WithDescription(
                "Idempotent (204 also when the product was not in it). 404 when the fridge is not a visible fridge of the " +
                "member. Same write guards as the add. Audited (`company.fridge.item-remove`) when an item was removed.");
    }

    private static void MapKitchen(RouteGroupBuilder member)
    {
        member.MapGet("/menus", async Task<Results<Ok<KitchenMenuListResponse>, ValidationProblem>> (
                Guid userId,
                ListCompanyUserMenusHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanyMemberQuery(userId);
                if (await ValidationFilter<CompanyMemberQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListCompanyUserMenus")
            .WithSummary("A member's menus (read-only)")
            .WithDescription("Saved and custom menus, newest first, with the counts and caps of the member's plan. 404 outside the company.");

        member.MapGet("/meal-plan", async Task<Results<Ok<MealPlanResponse>, ValidationProblem>> (
                Guid userId,
                [FromQuery(Name = "from")] DateOnly from,
                [FromQuery(Name = "to")] DateOnly to,
                GetCompanyUserMealPlanHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanyMealPlanQuery(userId, from, to);
                if (await ValidationFilter<CompanyMealPlanQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCompanyUserMealPlan")
            .WithSummary("A member's meal plan (read-only)")
            .WithDescription(
                "`from`–`to` (at most 100 days), entries resolved like `GET /me/meal-plan`, with the member's horizon. 403 " +
                "`code` = `feature-requires-pro` when the member's plan has no planner. 404 outside the company.");

        member.MapGet("/shopping-list", async Task<Results<Ok<ShoppingListResponse>, ValidationProblem>> (
                Guid userId,
                GetCompanyUserShoppingListHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanyMemberQuery(userId);
                if (await ValidationFilter<CompanyMemberQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCompanyUserShoppingList")
            .WithSummary("A member's shopping list (read-only)")
            .WithDescription("The same view as `GET /me/shopping-list`. 404 outside the company.");

        member.MapPost("/shopping-list/preview", async Task<Results<Ok<CompanyShoppingListPreviewResponse>, ValidationProblem>> (
                Guid userId,
                CompanyShoppingListRequest body,
                PreviewCompanyShoppingListHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CompanyShoppingListCommand(userId, body);
                if (await ValidationFilter<CompanyShoppingListCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PreviewCompanyShoppingList")
            .WithSummary("Preview a shopping list for a member")
            .WithDescription(
                "Nothing is written. `fridgeId` (any visible fridge of the member) and at least one of `customMenuIds`, " +
                "`savedMenuIds` (at most 50 each; every id must be one of the member's visible menus, else 404) and " +
                "`mealPlan` {`from`, `to`} (at most 100 days; needs the planner in the member's plan, else 403 " +
                "`feature-requires-pro`). Per product: `coverage` by the chosen fridge, `need`, `fridge`, `toBuy`, " +
                "`alreadyOnList`; plus `projectedTotal` and `limit` (a build above it answers 409 `shopping-list-full`). " +
                "Same write guards as the build (403 / 409 `user-deleted`).");

        member.MapPost("/shopping-list", async Task<Results<Ok<CompanyShoppingListBuildResponse>, ValidationProblem>> (
                Guid userId,
                CompanyShoppingListRequest body,
                BuildCompanyShoppingListHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CompanyShoppingListCommand(userId, body);
                if (await ValidationFilter<CompanyShoppingListCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("BuildCompanyShoppingList")
            .WithSummary("Build a member's shopping list")
            .WithDescription(
                "The same body and rules as the preview. Puts the missing products (quantity-aware, against the chosen " +
                "fridge) on the member's own list in one atomic add and sets the recipes' servings there; over the cap: 409 " +
                "`shopping-list-full` and nothing is added. `skippedCount`: picked or planned items no longer available. " +
                "403 `cannot-manage-self` / `user-not-manageable`; 409 `user-deleted`. Audited (`company.shopping-list.build`).");
    }

    private static void MapSubmissions(RouteGroupBuilder submissions)
    {
        submissions.MapGet(string.Empty, async Task<Results<Ok<SubmissionListResponse>, ValidationProblem>> (
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListCompanySubmissionsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var request = new SubmissionListRequest(page, pageSize);
                if (await ValidationFilter<SubmissionListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListCompanySubmissions")
            .WithSummary("The company's private recipes waiting for a decision")
            .WithDescription(
                "Recipes of the company's members (the caller's own included) that ask to be private: new or edited recipes " +
                "(`kind` = `newRecipe`) and approved public recipes whose author asks to make them private " +
                "(`visibilityChange`). Oldest first. Public requests stay with the Admins. Paged: `page`, `pageSize` 1–100.");

        submissions.MapGet("/{recipeId:guid}", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid recipeId,
                GetCompanySubmissionHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CompanySubmissionQuery(recipeId);
                if (await ValidationFilter<CompanySubmissionQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(query, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCompanySubmission")
            .WithSummary("One recipe of a member")
            .WithDescription(
                "Every language, with the recipe `etag` (also the `ETag` header): send it as `If-Match` to approve, reject or " +
                "decline. 404 for a recipe outside the company (or of a deleted member).");

        submissions.MapPost("/{recipeId:guid}/approve", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid recipeId,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                ApproveCompanySubmissionHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ApproveUserRecipeCommand(recipeId, ifMatch);
                if (await ValidationFilter<ApproveUserRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("ApproveCompanySubmission")
            .WithSummary("Approve a member's private recipe")
            .WithDescription(
                "Requires `If-Match` (missing: 428; stale: 412). Only when the recipe asks to be private (403 `code` = " +
                "`company-public-approval-forbidden` otherwise; a missing request counts as public); the caller's own private " +
                "recipes may be approved too. The recipe becomes private and is shared with the whole company. 409 " +
                "`recipe-not-pending` / `translation-missing` as for the Admins. Audited (`user-recipes.approve`, `scope` = " +
                "`company`). Returns the recipe and its new `ETag`.");

        submissions.MapPost("/{recipeId:guid}/reject", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid recipeId,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                RejectUserRecipeRequest body,
                RejectCompanySubmissionHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RejectUserRecipeCommand(recipeId, ifMatch, body);
                if (await ValidationFilter<RejectUserRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("RejectCompanySubmission")
            .WithSummary("Reject a member's private recipe")
            .WithDescription(
                "Requires `If-Match`. `note` (1–1,000 chars) is shown to the author. Only when the recipe asks to be private " +
                "(403 `company-public-approval-forbidden`). 409 `recipe-not-pending`. Audited (`user-recipes.reject`, `scope` " +
                "= `company`). Returns the recipe and its new `ETag`.");

        submissions.MapPost("/{recipeId:guid}/decline-visibility", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid recipeId,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                DeclineVisibilityChangeRequest body,
                DeclineCompanyVisibilityChangeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new DeclineVisibilityChangeCommand(recipeId, ifMatch, body);
                if (await ValidationFilter<DeclineVisibilityChangeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("DeclineCompanyVisibilityChange")
            .WithSummary("Decline a member's request to make a recipe private")
            .WithDescription(
                "Requires `If-Match`. The recipe stays public; `note` is shown to the author. A private → public request stays " +
                "with the Admins (403 `company-public-approval-forbidden`); 409 `no-visibility-request` when none is open. " +
                "Audited (`user-recipes.decline-visibility`, `scope` = `company`). Returns the recipe and its new `ETag`.");
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
