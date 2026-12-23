using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Admin.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Nutrition (nutrition plan N2): the product-to-food review queue, product detail with candidates and example
/// recipes, reference food search, the review actions (confirm, change food, no match, negligible, density, default amount,
/// unit weights, reset, bulk confirm), a read-only preview and the gate progress. Admin and above: the <c>admin</c> policy (Admin signed
/// in with TOTP) guards the group and every handler checks again. Every write is audited
/// (<c>nutrition.product-reviewed</c>), uses the profile's <c>rowVersion</c> for optimistic concurrency (412 when stale)
/// and marks the recipes using the product for recalculation. The estimated-final-weight labels are the exception: the
/// product's yield group (<c>nutrition.yield-group-updated</c>) and the recipe's dish type
/// (<c>recipes.dish-type-updated</c>) are last-writer-wins labels without a <c>rowVersion</c>, and mark only the recipes
/// whose input hash they change. Flagged recipes are listed and accepted here too (<c>nutrition.recipe-review</c>). Responses are <c>no-store</c>. Not behind the launch switch nor the public nutrition
/// switch.
/// </summary>
internal static class AdminNutritionEndpoints
{
    private const string ConcurrencyNote =
        "Send the product's `rowVersion` exactly as last read (null when `hasProfile` was false); a stale one answers 412 " +
        "(reload and redo). Audited (`nutrition.product-reviewed`) in the same commit; the recipes using the product are " +
        "marked for recalculation (`recipesMarkedStale`, null when that failed). Returns the product afterwards with its " +
        "new `rowVersion`. 404 unknown product; 503 `nutrition-review-unavailable` until the persistence ports exist.";

    public static RouteGroupBuilder MapAdminNutrition(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var nutrition = v1.MapGroup("/admin/nutrition")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        MapReads(nutrition);
        MapActions(nutrition);
        MapRecipes(nutrition);
        return v1;
    }

    private static void MapRecipes(RouteGroupBuilder nutrition)
    {
        nutrition.MapGet("/recipes", async Task<Results<Ok<RecipeNutritionReviewPageResponse>, ValidationProblem>> (
                [FromQuery(Name = "status"), EnumParameter(typeof(RecipeReviewStatusFilter))] string? status,
                [FromQuery(Name = "reason"), EnumParameter(typeof(RecipeReviewReasonFilter))] string? reason,
                [FromQuery(Name = "review"), EnumParameter(typeof(RecipeReviewStateFilter))] string? review,
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                ListRecipeNutritionReviewHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var parsedStatus = EnumParameter.Parse<RecipeReviewStatusFilter>(status, "status", errors);
                var parsedReason = EnumParameter.Parse<RecipeReviewReasonFilter>(reason, "reason", errors);
                var parsedReview = EnumParameter.Parse<RecipeReviewStateFilter>(review, "review", errors);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(
                        context,
                        errors,
                        ("status", typeof(RecipeReviewStatusFilter)),
                        ("reason", typeof(RecipeReviewReasonFilter)),
                        ("review", typeof(RecipeReviewStateFilter)),
                        ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new RecipeNutritionReviewQuery(
                    parsedStatus, parsedReason, parsedReview, q, page, language ?? context.GetRequestLanguage());
                if (await ValidationFilter<RecipeNutritionReviewQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListRecipeNutritionReview")
            .WithSummary("Recipes whose nutrition a plausibility rule flagged (Admin)")
            .WithDescription(
                "Recipes that are not deleted and on which a plausibility rule fired at the last calculation, High first, then " +
                "by slug. `status`: `highAndMedium` (default), `high`, `medium`, `low`, `unavailable` or `all`. " +
                "`reason`: `any` (default), `energyPerServing`, `energyDensity`, `dominantLine` or `outOfRange`. " +
                "`review`: `needsReview` (default: hidden from the public), `accepted` or `all`. `q` (max 100 chars " +
                "plain text) searches the title in `lang` (`bg`, `en`, `fi`; default the request language) and the slug. " +
                "`page` from 1, 50 rows a page. `reasons` are data, not sentences: the rule, its value and, for " +
                "`dominantLine`, the product with its name in `lang`; the value and product are null while the recipe waits " +
                "for a recalculation that changes the reasons. 503 `nutrition-review-unavailable` until the persistence ports " +
                "exist.");

        nutrition.MapPut("/recipes/{id:guid}/review", async Task<Results<Ok<AdminRecipeNutritionResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                SetRecipeNutritionReviewRequest body,
                SetRecipeNutritionReviewHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new SetRecipeNutritionReviewCommand(id, language ?? context.GetRequestLanguage(), body);
                if (await ValidationFilter<SetRecipeNutritionReviewCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetRecipeNutritionReview")
            .WithSummary("Accept a recipe's flagged nutrition, or undo it (Admin)")
            .WithDescription(
                "`accepted` (required) true makes the flagged values public although a plausibility rule fired; false undoes it. " +
                "No value changes, and a value hidden by an Admin stays hidden. The acceptance survives recalculations while " +
                "the same reasons (or fewer) apply and the energy per serving stays within 10 % of the accepted value. " +
                "To accept, send `calculatedAt` exactly as last read (the same string, all decimals); it is ignored on an " +
                "undo. Accepting again keeps the first acceptance, and an undo is always allowed. Audited " +
                "(`nutrition.recipe-review`, also when nothing changed); cards follow at once. Returns the recipe's nutrition " +
                "afterwards. 404 unknown recipe; 409 `nutrition-not-calculated` (no stored result), `nutrition-changed` " +
                "(recalculated since, or waiting for a recalculation: reload), `nutrition-not-acceptable` (unavailable or out " +
                "of range) or `nutrition-nothing-to-accept` (no rule fired); 503 `nutrition-review-unavailable`.");

        nutrition.MapGet("/recipes/{id:guid}", async Task<Results<Ok<AdminRecipeNutritionResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                GetAdminRecipeNutritionHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new RecipeNutritionAdminQuery(id, language ?? context.GetRequestLanguage());
                if (await ValidationFilter<RecipeNutritionAdminQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAdminRecipeNutrition")
            .WithSummary("A recipe's stored nutrition, hidden values included (Admin)")
            .WithDescription(
                "The recipe's stored result whatever its status or flags, so values waiting for review (`needsReview`: a " +
                "plausibility rule fired and no Admin acceptance covers it) or hidden by an Admin (`hiddenByAdmin`) can be " +
                "checked. `reasons` are the rules that fired, `acceptedAt` when an Admin accepted them, `canAccept` whether " +
                "`PUT .../review` can accept them now (send `calculatedAt` back unchanged). `nutrition` has the same " +
                "shape as on the recipe page, at the recipe's base servings (null values when `unavailable`, no `jsonLd`); " +
                "excluded-line names in `lang` (`bg`, `en`, `fi`; default the request language). `isCalculated` false: no " +
                "result yet (the background recalculation adds it). `isShownToPublic` says whether the public would see the " +
                "values once the `nutrition` feature is on. `assumedLines`: required lines without an amount that use their " +
                "product's default amount per line (quality `assumed`: label them \"assumed amount\"), worked out from the " +
                "current inputs. Estimated final weight: `dishType`, `dishTypeSource` and `dishTypeConfidence` as stored, " +
                "`effectiveDishType` (null when the label is a low-confidence AI one), and, worked out live, " +
                "`estimatedFinalWeightGrams`, `estimateSkipReason` (why there is none) and `per100GSource` (`entered` or " +
                "`estimated`). `nutrition.per100GSource` is the stored values' source. Not behind the feature switch. 404 " +
                "unknown recipe.");

        nutrition.MapPut("/recipes/{id:guid}/hidden", async Task<Results<Ok<AdminRecipeNutritionResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                SetRecipeNutritionHiddenRequest body,
                SetRecipeNutritionHiddenHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new SetRecipeNutritionHiddenCommand(id, language ?? context.GetRequestLanguage(), body);
                if (await ValidationFilter<SetRecipeNutritionHiddenCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetRecipeNutritionHidden")
            .WithSummary("Hide or show a recipe's nutrition for the public (Admin)")
            .WithDescription(
                "`hidden` (required) true hides the recipe's values from the recipe page, cards and JSON-LD for everyone " +
                "below Admin; false shows them again (the status rules still apply, and values with `needsReview` stay " +
                "hidden until an Admin accepts them with `PUT .../review` or a recalculation no longer flags them). " +
                "Recalculations and accepting never change the flag. Audited " +
                "(`nutrition.recipe-hidden`, also when nothing changed); cards follow at once. Returns the recipe's " +
                "nutrition afterwards. 404 unknown recipe; 409 `nutrition-not-calculated` when it has no stored result yet.");

        nutrition.MapPut("/recipes/{id:guid}/dish-type", async Task<Results<Ok<AdminRecipeNutritionResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                SetRecipeDishTypeRequest body,
                SetRecipeDishTypeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new SetRecipeDishTypeCommand(id, language ?? context.GetRequestLanguage(), body);
                if (await ValidationFilter<SetRecipeDishTypeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetRecipeDishType")
            .WithSummary("Set or clear a recipe's dish type for the estimated final weight (Admin)")
            .WithDescription(
                "`dishType`: a cooking method for the ingredient method (`boil`, `steam`, `braise`, `panFry`, `oven`, " +
                "`grill`, `deepFry`), a whole-dish type (`bread` ... `noCook`) or a liquid dish that gets no estimate " +
                "(`soup`, `stew`, `sauce`); stored with source `admin` and confidence `high`. Null (or absent) clears the " +
                "label (source and confidence too), so the rules may fill it again later. Audited " +
                "(`recipes.dish-type-updated`, old and new values, also when nothing changed). When the label changed, the " +
                "recipe's stored nutrition is marked stale and recalculated shortly. Returns the recipe's nutrition " +
                "afterwards: `estimatedFinalWeightGrams`, `estimateSkipReason` and `per100GSource` are worked out live with " +
                "the new dish type; `nutrition` stays the stored values until the recalculation. 404 unknown recipe.");
    }

    private static void MapReads(RouteGroupBuilder nutrition)
    {
        nutrition.MapGet("/products", async Task<Results<Ok<NutritionReviewPageResponse>, ValidationProblem>> (
                [FromQuery(Name = "status"), EnumParameter(typeof(NutritionReviewStatusFilter))] string? status,
                [FromQuery(Name = "method"), EnumParameter(typeof(NutritionMethodFilter))] string? method,
                [FromQuery(Name = "confidence"), EnumParameter(typeof(NutritionConfidenceFilter))] string? confidence,
                [FromQuery(Name = "source")] string? source,
                [FromQuery(Name = "hasDensity")] bool? hasDensity,
                [FromQuery(Name = "needsUnitWeight")] bool? needsUnitWeight,
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                GetNutritionReviewQueueHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var parsedStatus = EnumParameter.Parse<NutritionReviewStatusFilter>(status, "status", errors);
                var parsedMethod = EnumParameter.Parse<NutritionMethodFilter>(method, "method", errors);
                var parsedConfidence = EnumParameter.Parse<NutritionConfidenceFilter>(confidence, "confidence", errors);
                if (EnumParameter.Problem(
                        context,
                        errors,
                        ("status", typeof(NutritionReviewStatusFilter)),
                        ("method", typeof(NutritionMethodFilter)),
                        ("confidence", typeof(NutritionConfidenceFilter))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new NutritionReviewQueueQuery(
                    parsedStatus,
                    parsedMethod,
                    parsedConfidence,
                    string.IsNullOrWhiteSpace(source) ? null : source.Trim(),
                    hasDensity,
                    needsUnitWeight,
                    q,
                    page,
                    pageSize);
                if (await ValidationFilter<NutritionReviewQueueQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListNutritionReview")
            .WithSummary("Nutrition review queue (Admin)")
            .WithDescription(
                "Catalogue products for the nutrition review, most recipe lines first (`usageCount`). `status`: `all` " +
                "(default), `unmatched` (no profile or unmatched), `suggested`, `confirmed`, `noMatch` (reviewed or an " +
                "unreviewed AI \"none\"), `pending` (not done) or `done` (confirmed, reviewed no-match or negligible). " +
                "`method`: `any` (default), `none`, `exact`, `synonym`, `fuzzy`, `ai`, `admin`. `confidence`: `any` " +
                "(default), `high`, `low` (the AI pick's). `source`: the mapped food's source code (see " +
                "`GET /admin/nutrition/sources`). `hasDensity`, `needsUnitWeight`: true/false. `q` (max 100 chars plain " +
                "text) searches the name in any language and the external id. Paged: `page`, `pageSize` 1–100 (default " +
                "25). Each row has the names, `usageCount`, the profile (status, method, score, AI confidence and reason, " +
                "negligible, density), `rowVersion`, the mapped food with its key values per 100 g, the unit-weight counts " +
                "by status, `needsUnitWeight` and `isDone`.");

        nutrition.MapGet("/products/{id:guid}", async Task<Results<Ok<NutritionProductDetailResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                GetNutritionProductHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new NutritionProductQuery(id, language ?? context.GetRequestLanguage());
                if (await ValidationFilter<NutritionProductQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetNutritionProduct")
            .WithSummary("One product for the nutrition review (Admin)")
            .WithDescription(
                "The product's review row, its reviewed typical pack, the mapped food in full (values per 100 g, portions " +
                "with their densities), every unit weight, up to 8 deterministic candidate foods (the ranking " +
                "`match-nutrition` uses; `isCurrent` marks the mapped one), every unit the product is used with (line " +
                "counts, and how one unit converts to grams with the stored data: path, quality or failure) and up to 10 " +
                "example recipes chosen to cover the most frequent units, with the product's lines. Titles in `lang` " +
                "(`bg`, `en`, `fi`; default the request language). 404 unknown product.");

        nutrition.MapGet("/foods", async Task<Results<Ok<NutritionFoodSearchResponse>, ValidationProblem>> (
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "source")] string? source,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                [FromQuery(Name = "includeUnusable")] bool? includeUnusable,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                SearchNutritionFoodsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new NutritionFoodSearchQuery(
                    q,
                    string.IsNullOrWhiteSpace(source) ? null : source.Trim(),
                    language,
                    includeUnusable,
                    page,
                    pageSize);
                if (await ValidationFilter<NutritionFoodSearchQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("SearchNutritionFoods")
            .WithSummary("Search the reference foods (Admin)")
            .WithDescription(
                "Reference foods whose source name contains `q` (required, 2–100 chars plain text), across sources: exact " +
                "names first, then prefixes, then the rest. `source`: only one source code; `lang`: only names in `bg`, " +
                "`en` or `fi`; `includeUnusable` (default false) also lists retired, energy-flagged and energy-less foods " +
                "(they cannot be confirmed). Paged: `page`, `pageSize` 1–50 (default 20). Each hit has the food (source, " +
                "names, state, flags, values per 100 g) and the name that matched.");

        nutrition.MapGet("/sources", async Task<Ok<NutritionSourcesResponse>> (
                ListNutritionSourcesHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("ListNutritionSources")
            .WithSummary("Reference data sources (Admin)")
            .WithDescription("Every nutrition source with its code (the `source` filter), name, licence, credit, release and food count.");

        nutrition.MapGet("/stats", async Task<Results<Ok<NutritionReviewStatsResponse>, ValidationProblem>> (
                [FromQuery(Name = "top")] int? top,
                GetNutritionReviewStatsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new NutritionReviewStatsQuery(top);
                if (await ValidationFilter<NutritionReviewStatsQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("GetNutritionReviewStats")
            .WithSummary("Nutrition review progress and the N2 gate (Admin)")
            .WithDescription(
                "Over the `top` most-used products (1–5,000, default 1,000): how many are confirmed, reviewed no-match, " +
                "negligible and done, still suggested, an unreviewed AI no-match or unmatched; their share of all lines; " +
                "and how many of their required lines convert to grams with the stored data (a negligible product's lines " +
                "always count), with the failures by reason. `gate`: at least 1,000 done and at least 95 % convertible.");

        nutrition.MapPost("/products/{id:guid}/preview", async Task<Results<Ok<NutritionPreviewResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                PreviewNutritionRequest body,
                PreviewNutritionChangeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new PreviewNutritionCommand(id, language ?? context.GetRequestLanguage(), body);
                if (await ValidationFilter<PreviewNutritionCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("PreviewNutritionChange")
            .WithSummary("Preview a nutrition change on recipes (Admin, read-only)")
            .WithDescription(
                "Runs the nutrition calculator on up to 5 recipes that use the product (covering its most frequent units), " +
                "with the stored data (`before`) and with the change applied to this product (`after`): status, " +
                "plausibility, per-serving values and the product's lines (grams, conversion, energy). The change: at most " +
                "one of `foodId` (as a confirmed match), `noMatch`, `confirm` (the current suggestion); plus optional " +
                "`isNegligible`, `densityGPerMl` (0.05–3), `defaultAmountGrams` (0.1–1,000 g per line without an amount) " +
                "and `unitWeights` (≤ 20, each unit once, 0.01–20,000 g). A line that used the default amount shows path " +
                "`defaultAmount` and quality `assumed`. Nothing is stored and nothing is audited. 400 `foodId` unknown " +
                "food; 404 unknown product.");
    }

    private static void MapActions(RouteGroupBuilder nutrition)
    {
        nutrition.MapPost("/products/{id:guid}/confirm", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                NutritionReviewActionRequest body,
                ConfirmNutritionMatchHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new NutritionReviewCommand(id, body.RowVersion);
                if (await ValidationFilter<NutritionReviewCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("ConfirmNutritionMatch")
            .WithSummary("Confirm a product's current nutrition match (Admin)")
            .WithDescription(
                "A suggested food becomes `confirmed` (method kept; the food must be usable, else 409 " +
                "`nutrition-food-unusable`). A `noMatch` (also an AI \"none\") becomes a reviewed no-match (method " +
                "`admin`). Unmatched: 409 `nutrition-nothing-to-confirm`. Stamps the reviewer. " + ConcurrencyNote);

        nutrition.MapPut("/products/{id:guid}/food", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                ChangeNutritionFoodRequest body,
                ChangeNutritionFoodHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ChangeNutritionFoodCommand(id, body);
                if (await ValidationFilter<ChangeNutritionFoodCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("ChangeNutritionFood")
            .WithSummary("Map a product to another reference food (Admin)")
            .WithDescription(
                "Stores `foodId` as the product's `confirmed` match with method `admin` (no score, no AI note). The food " +
                "must exist (400 `foodId`) and be usable (409 `nutrition-food-unusable`). When the food changes, what was " +
                "derived from the old one goes: a `portion` density and the `suggested` `portion` unit weights. " + ConcurrencyNote);

        nutrition.MapPost("/products/{id:guid}/no-match", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                NutritionReviewActionRequest body,
                MarkNutritionNoMatchHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new NutritionReviewCommand(id, body.RowVersion);
                if (await ValidationFilter<NutritionReviewCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("MarkNutritionNoMatch")
            .WithSummary("Mark that no reference food matches a product (Admin)")
            .WithDescription(
                "Stores `noMatch` with method `admin` and no food (its recipe lines are excluded from nutrition). Stamps " +
                "the reviewer. " + ConcurrencyNote);

        nutrition.MapPut("/products/{id:guid}/negligible", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                SetNutritionNegligibleRequest body,
                SetNutritionNegligibleHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetNutritionNegligibleCommand(id, body);
                if (await ValidationFilter<SetNutritionNegligibleCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("SetNutritionNegligible")
            .WithSummary("Mark or unmark a product as negligible (Admin)")
            .WithDescription(
                "`isNegligible` (required): a negligible product's lines without an amount (or without a conversion) count " +
                "as 0 and cost nothing (salt, pepper, dried spices, water...); a default amount per line, when set, is used " +
                "first. The match is untouched. " + ConcurrencyNote);

        nutrition.MapPut("/products/{id:guid}/density", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                SetNutritionDensityRequest body,
                SetNutritionDensityHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetNutritionDensityCommand(id, body);
                if (await ValidationFilter<SetNutritionDensityCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("SetNutritionDensity")
            .WithSummary("Set, confirm or remove a product's density (Admin)")
            .WithDescription(
                "`densityGPerMl` 0.05–3 (at most 4 decimals) is stored with source `admin` (send the current value to " +
                "confirm it); null removes the density, so volume lines use the food's own volume portions. " + ConcurrencyNote);

        nutrition.MapPut("/products/{id:guid}/default-amount", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                SetNutritionDefaultAmountRequest body,
                SetNutritionDefaultAmountHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetNutritionDefaultAmountCommand(id, body);
                if (await ValidationFilter<SetNutritionDefaultAmountCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("SetNutritionDefaultAmount")
            .WithSummary("Set, confirm or remove a product's default amount per line without an amount (Admin)")
            .WithDescription(
                "`defaultAmountGrams` 0.1–1,000 (at most 2 decimals): the grams assumed for one recipe line of the product " +
                "that has no amount (\"to taste\", unspecified), for the whole recipe at its base servings, not per serving " +
                "(for example 25 for sunflower oil, 15 for butter). Such lines are then calculated with quality `assumed` " +
                "(path `defaultAmount`; the recipe is at most `medium`) instead of being left out; the default applies before " +
                "the negligible rule, and a line with an amount never uses it. Send the current value to confirm it; null " +
                "removes it. The match is untouched; a product without a profile gets one. " + ConcurrencyNote);

        nutrition.MapPut("/products/{id:guid}/yield-group", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                SetNutritionYieldGroupRequest body,
                SetNutritionYieldGroupHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetNutritionYieldGroupCommand(id, body);
                if (await ValidationFilter<SetNutritionYieldGroupCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetNutritionYieldGroup")
            .WithSummary("Set or clear a product's yield group for the estimated final weight (Admin)")
            .WithDescription(
                "`yieldGroup`: the product's food group for its cooking yield factor (`noChange`, `cookingLiquid`, " +
                "`redMeat`, `poultry`, `mincedMeat`, ... `fruit`), stored with source `admin` and confidence `high`. Null " +
                "(or absent) clears the label, so the rules may fill it again later. No `rowVersion` (a label is " +
                "last-writer-wins); the answer carries the product's new `rowVersion`, so use it for the next review " +
                "action. Audited (`nutrition.yield-group-updated`, old and new values, also when nothing changed). When the " +
                "group changed, only the recipes using the product that have a dish type are marked for recalculation " +
                "(`recipesMarkedStale`, null when that failed). Returns the product afterwards. 404 unknown product; 409 " +
                "`nutrition-no-profile` when the product has no nutrition profile yet.");

        nutrition.MapPut("/products/{id:guid}/unit-weights/{unit}", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                [EnumParameter(typeof(Unit))] string unit,
                SaveNutritionUnitWeightRequest body,
                SaveNutritionUnitWeightHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var parsedUnit = EnumParameter.Parse<Unit>(unit, "unit", errors);
                if (EnumParameter.Problem(context, errors, ("unit", typeof(Unit))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new SaveNutritionUnitWeightCommand(id, parsedUnit ?? Unit.Unspecified, body);
                if (await ValidationFilter<SaveNutritionUnitWeightCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("SaveNutritionUnitWeight")
            .WithSummary("Add, edit or confirm a product's unit weight (Admin)")
            .WithDescription(
                "`unit`: a countable, volume or pinch unit (not g, kg, `toTaste` or `unspecified`: 400). " +
                "`gramsPerUnit` 0.01–20,000 (at most 3 decimals) is stored with source `admin`, status `confirmed`; null " +
                "confirms the stored weight as it is (404 when the unit has none). " + ConcurrencyNote);

        nutrition.MapDelete("/products/{id:guid}/unit-weights/{unit}", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                [EnumParameter(typeof(Unit))] string unit,
                [FromQuery(Name = "rowVersion")] string? rowVersion,
                DeleteNutritionUnitWeightHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var parsedUnit = EnumParameter.Parse<Unit>(unit, "unit", errors);
                if (EnumParameter.Problem(context, errors, ("unit", typeof(Unit))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new DeleteNutritionUnitWeightCommand(id, parsedUnit ?? Unit.Unspecified, rowVersion);
                if (await ValidationFilter<DeleteNutritionUnitWeightCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("DeleteNutritionUnitWeight")
            .WithSummary("Delete a product's unit weight (Admin)")
            .WithDescription(
                "Deletes the weight of `unit` (404 when there is none). `rowVersion` goes in the query string. " + ConcurrencyNote);

        nutrition.MapPost("/products/{id:guid}/reset", async Task<Results<Ok<NutritionProductStateResponse>, ValidationProblem>> (
                Guid id,
                NutritionReviewActionRequest body,
                ResetNutritionMatchHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new NutritionReviewCommand(id, body.RowVersion);
                if (await ValidationFilter<NutritionReviewCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesActionProblems()
            .WithName("ResetNutritionMatch")
            .WithSummary("Reset a product's nutrition match to unmatched (Admin)")
            .WithDescription(
                "Clears the food, method, score, AI note and review stamp (so `match-nutrition` may suggest again); " +
                "negligible, density and unit weights are kept. " + ConcurrencyNote);

        nutrition.MapPost("/products/confirm", async Task<Results<Ok<ConfirmNutritionBulkResponse>, ValidationProblem>> (
                ConfirmNutritionBulkRequest body,
                ConfirmNutritionMatchesBulkHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<ConfirmNutritionBulkRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .WithName("ConfirmNutritionMatchesBulk")
            .WithSummary("Confirm a selection of suggested nutrition matches (Admin)")
            .WithDescription(
                "`items` (required, 1–100, each `productId` at most once, with its `rowVersion` as shown in the queue). " +
                "Per product, in request order and in its own commit with its own audit row (`bulk: true`): a suggested, " +
                "usable food becomes `confirmed`; an unreviewed no-match becomes a reviewed one. Anything else is skipped " +
                "with a `reason`: `notSuggested`, `alreadyReviewed`, `foodUnusable` or `conflict` (stale `rowVersion`). " +
                "Unknown ids go to `notFound`. Neither is an error. Returns the confirmed products with their new " +
                "`rowVersion`, and how many recipes were marked for recalculation.");

        nutrition.MapPost("/products/confirm-all", async Task<Results<Ok<ConfirmNutritionAllResponse>, ValidationProblem>> (
                ConfirmNutritionAllRequest body,
                ConfirmNutritionMatchesAllHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<ConfirmNutritionAllRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .WithName("ConfirmNutritionMatchesAll")
            .WithSummary("Confirm every suggested nutrition match matching the queue filters, across all pages (Admin)")
            .WithDescription(
                "`scope` (required): `suggested` (suggested foods only) or `all` (also unreviewed no-matches, an AI " +
                "\"none\"). The queue filters of `GET /admin/nutrition/products` (`status`, `method`, `confidence`, " +
                "`source`, `hasDensity`, `needsUnitWeight`, `q`; same rules) narrow it; the scope is intersected with " +
                "`status` (e.g. `confirmed` + `suggested` selects nothing). The server reads the selection and the current " +
                "versions itself, most-used first, and confirms up to `limit` products (1–500, default 200) exactly like " +
                "the bulk confirmation: each in its own commit with its own audit row (`bulk: true`, `scope`). Returns " +
                "`matched` (confirmable before the call), `lowConfidence` (of those, low-confidence AI picks), " +
                "`unusableFood` (suggested foods that cannot be confirmed: never selected), `confirmed`, `skipped` by " +
                "reason, `notFound`, `recipesMarkedStale` and `remaining`: call again while `remaining` > 0 and the last " +
                "call confirmed something. `dryRun: true` only counts (nothing written or audited; `remaining` = `matched`).");
    }

    /// <summary>The problems every single-product action can answer besides 400/401/403/503.</summary>
    private static RouteHandlerBuilder ProducesActionProblems(this RouteHandlerBuilder builder) => builder
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed);

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
