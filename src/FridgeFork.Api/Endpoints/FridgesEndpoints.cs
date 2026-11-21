using FridgeFork.Api.Http;
using FridgeFork.Application.MyFridge;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The signed-in user's fridges (<c>/me/fridges</c>): the main fridge plus the named extra fridges of a paid plan, and
/// which one is active. The items of the active fridge stay under <c>/me/fridge</c> (<see cref="FridgeEndpoints"/>).
/// Mapped on the <c>/me</c> group, so it inherits its rules: signed-in users only (guests 401), <c>no-store</c>, tag
/// <c>Me</c>. The owner is always the caller from the access token: a fridge id that is another user's, hidden by a
/// downgrade or unknown answers 404. Creating needs the plan (403 <c>feature-requires-pro</c>,
/// <c>capabilities.canSaveFridges</c>); renaming, deleting and switching never do.
/// </summary>
internal static class FridgesEndpoints
{
    private const string FridgesPath = ApiV1Endpoints.Prefix + "/me/fridges";

    public static RouteGroupBuilder MapFridges(this RouteGroupBuilder me)
    {
        ArgumentNullException.ThrowIfNull(me);
        var fridges = me.MapGroup("/fridges");

        fridges.MapGet(string.Empty, async (ListFridgesHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetMyFridges")
            .WithSummary("My fridges")
            .WithDescription(
                "Any signed-in account. The visible fridges: the main fridge first (`isMain`, `name` null: show it as " +
                "\"My fridge\"; created on first use), then the extra fridges oldest first, each with `itemCount`. Exactly one " +
                "has `isActive` (its id is also `activeFridgeId`): every `/me/fridge` call, SnapMyFridge, the shopping " +
                "list's missing mode and the guest merge use it. `extraFridgeCount` / `extraFridgeLimit` (0 Free, 1 Pro, " +
                "3 Premium, null = no cap for Admin and above; the main fridge never counts). `hiddenCount`: extra fridges " +
                "hidden by a downgrade (the main fridge is active again), kept and restored on an upgrade.");

        fridges.MapPost(string.Empty, async Task<Results<Created<FridgeSummaryDto>, ValidationProblem>> (
                CreateFridgeRequest body,
                CreateFridgeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CreateFridgeRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var fridge = await handler.HandleAsync(body, cancellationToken);
                return TypedResults.Created($"{FridgesPath}/{fridge.Id}", fridge);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateMyFridge")
            .WithSummary("Save my fridge as an extra fridge")
            .WithDescription(
                "Saves a copy of the **active** fridge (every item with its quantity, expiry and source) as a new extra " +
                "fridge. The active fridge does not change: switch with `PUT /me/fridges/active`. Needs " +
                "`capabilities.canSaveFridges` (Pro and above; 403 `feature-requires-pro` otherwise). `name`: 1–40 " +
                "characters of one-line plain text (trimmed). At `capabilities.extraFridgeLimit` visible extra fridges: 409 " +
                "`saved-limit-reached` with `kind` = `fridge` and `limit`. A name another visible extra fridge has " +
                "(case- and accent-insensitive): 409 `fridge-name-taken`. 201 with the new fridge.");

        fridges.MapPatch("/{fridgeId:guid}", async Task<Results<Ok<FridgeSummaryDto>, ValidationProblem>> (
                Guid fridgeId,
                RenameFridgeRequest body,
                RenameFridgeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RenameFridgeCommand(fridgeId, body);
                if (await ValidationFilter<RenameFridgeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RenameMyFridge")
            .WithSummary("Rename an extra fridge")
            .WithDescription(
                "Any signed-in account. `name`: 1–40 characters of one-line plain text (trimmed). 404 for a fridge that is " +
                "not one of the caller's visible fridges; 409 `main-fridge` for the main fridge; 409 `fridge-name-taken` " +
                "when another visible extra fridge has the name (renaming to its own name is fine). 200 with the fridge.");

        fridges.MapDelete("/{fridgeId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid fridgeId,
                DeleteFridgeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new FridgeIdCommand(fridgeId);
                if (await ValidationFilter<FridgeIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DeleteMyFridge")
            .WithSummary("Delete an extra fridge")
            .WithDescription(
                "Any signed-in account. Deletes the fridge and every item in it; when it was the active fridge, the main " +
                "fridge becomes active. 404 for a fridge that is not one of the caller's visible fridges; 409 `main-fridge` " +
                "for the main fridge. 204 on success.");

        fridges.MapPut("/active", async Task<Results<Ok<FridgesResponse>, ValidationProblem>> (
                SetActiveFridgeRequest body,
                SetActiveFridgeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<SetActiveFridgeRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetMyActiveFridge")
            .WithSummary("Switch the active fridge")
            .WithDescription(
                "Any signed-in account. `fridgeId`: one of the caller's visible fridges, the main one included (404 " +
                "otherwise). Idempotent. From now on every `/me/fridge` call, SnapMyFridge, the shopping list's missing " +
                "mode and the guest merge use that fridge: reload them. 200 with the fridges, as `GET /me/fridges`.");

        return me;
    }
}
