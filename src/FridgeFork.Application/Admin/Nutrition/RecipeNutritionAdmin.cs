using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using SkipReason = FridgeFork.Application.Nutrition.EstimateSkipReason;

namespace FridgeFork.Application.Admin.Nutrition;

// Admin → Nutrition, one recipe (nutrition plan M7): the stored values whatever their status or flags, and the Admin hide.
// Admin and above; not behind the public nutrition switch.

// ---------------------------------------------------------------- Contracts

/// <summary>Input of <c>GET /api/v1/admin/nutrition/recipes/{id}</c>.</summary>
/// <param name="RecipeId">The recipe (from the URL).</param>
/// <param name="Lang">The language of the excluded-line product names.</param>
public sealed record RecipeNutritionAdminQuery(Guid RecipeId, Language Lang);

/// <summary>Rules for <see cref="RecipeNutritionAdminQuery"/>.</summary>
public sealed class RecipeNutritionAdminQueryValidator : AbstractValidator<RecipeNutritionAdminQuery>
{
    public RecipeNutritionAdminQueryValidator()
    {
        RuleFor(q => q.RecipeId).NotEmpty();
        RuleFor(q => q.Lang).IsInEnum();
    }
}

/// <summary>The body of <c>PUT /api/v1/admin/nutrition/recipes/{id}/hidden</c>.</summary>
/// <param name="Hidden">True hides the recipe's values from the public (recipe page, cards, JSON-LD); false shows them again (the status rules still apply). Required.</param>
public sealed record SetRecipeNutritionHiddenRequest(bool? Hidden);

/// <summary>Rules for <see cref="SetRecipeNutritionHiddenRequest"/>.</summary>
public sealed class SetRecipeNutritionHiddenRequestValidator : AbstractValidator<SetRecipeNutritionHiddenRequest>
{
    public SetRecipeNutritionHiddenRequestValidator()
    {
        RuleFor(r => r.Hidden).NotNull();
    }
}

/// <summary>Input of the hide use case.</summary>
/// <param name="RecipeId">The recipe (from the URL).</param>
/// <param name="Lang">The response language (excluded-line names).</param>
/// <param name="Body">The body.</param>
public sealed record SetRecipeNutritionHiddenCommand(Guid RecipeId, Language Lang, SetRecipeNutritionHiddenRequest Body);

/// <summary>Rules for <see cref="SetRecipeNutritionHiddenCommand"/>.</summary>
public sealed class SetRecipeNutritionHiddenCommandValidator : AbstractValidator<SetRecipeNutritionHiddenCommand>
{
    public SetRecipeNutritionHiddenCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Lang).IsInEnum();
        RuleFor(c => c.Body).NotNull().SetValidator(new SetRecipeNutritionHiddenRequestValidator());
    }
}

/// <summary>The body of <c>PUT /api/v1/admin/nutrition/recipes/{id}/dish-type</c>.</summary>
/// <param name="DishType">
/// The recipe's dish type (how its estimated final weight is computed): a cooking method for the ingredient method
/// (<c>boil</c>, <c>steam</c>, <c>braise</c>, <c>panFry</c>, <c>oven</c>, <c>grill</c>, <c>deepFry</c>), a whole-dish type
/// (<c>bread</c> ... <c>noCook</c>) or a liquid dish that gets no estimate (<c>soup</c>, <c>stew</c>, <c>sauce</c>). Stored
/// as an Admin label with high confidence. Null (or absent) clears the label, so the rules may fill it again later.
/// </param>
public sealed record SetRecipeDishTypeRequest(DishType? DishType);

/// <summary>Rules for <see cref="SetRecipeDishTypeRequest"/>.</summary>
public sealed class SetRecipeDishTypeRequestValidator : AbstractValidator<SetRecipeDishTypeRequest>
{
    public SetRecipeDishTypeRequestValidator()
    {
        RuleFor(r => r.DishType).IsInEnum().When(r => r.DishType is not null);
    }
}

/// <summary>Input of the set-dish-type use case.</summary>
/// <param name="RecipeId">The recipe (from the URL).</param>
/// <param name="Lang">The response language (excluded-line names).</param>
/// <param name="Body">The body.</param>
public sealed record SetRecipeDishTypeCommand(Guid RecipeId, Language Lang, SetRecipeDishTypeRequest Body);

/// <summary>Rules for <see cref="SetRecipeDishTypeCommand"/>.</summary>
public sealed class SetRecipeDishTypeCommandValidator : AbstractValidator<SetRecipeDishTypeCommand>
{
    public SetRecipeDishTypeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Lang).IsInEnum();
        RuleFor(c => c.Body).NotNull().SetValidator(new SetRecipeDishTypeRequestValidator());
    }
}

/// <summary>A recipe's stored nutrition as an Admin sees it.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug">The recipe slug (link to the recipe page).</param>
/// <param name="IsDeleted">The recipe is soft-deleted.</param>
/// <param name="IsCalculated">False when the recipe has no stored result yet (the worker will calculate it); every field below is then null or false.</param>
/// <param name="Status">The stored status (<c>unavailable</c> included), or null when not calculated.</param>
/// <param name="IsShownToPublic">
/// True when the public would see values while the <c>nutrition</c> feature is on: status High, Medium or Low, with an
/// energy value, not <paramref name="NeedsReview"/> and not <paramref name="HiddenByAdmin"/>. Cards also need High or Medium.
/// </param>
/// <param name="NeedsReview">
/// A plausibility rule fired on the last calculation and no valid acceptance covers it: hidden from the public until an Admin
/// accepts the values or the inputs are fixed.
/// </param>
/// <param name="HiddenByAdmin">An Admin hid the values.</param>
/// <param name="HiddenAt">When they were hidden (UTC), or null.</param>
/// <param name="HiddenBy">Who hid them (user id), or null.</param>
/// <param name="IsStale">Inputs changed since the last calculation; the worker recalculates it shortly.</param>
/// <param name="StaleSince">When it was marked stale (UTC), or null.</param>
/// <param name="CurrentVersion">The calculation rules version now (a lower <c>nutrition.calcVersion</c> is recalculated).</param>
/// <param name="LinesTotal">Required lines, or 0.</param>
/// <param name="LinesCalculated">Required lines calculated or negligible, or 0.</param>
/// <param name="Nutrition">
/// The values at the recipe's base servings (same shape as the recipe page; null values when Unavailable; no JSON-LD), or
/// null when not calculated.
/// </param>
/// <param name="AssumedLines">
/// Required lines without an amount ("to taste") that use their product's default amount per line: label them "assumed
/// amount". Worked out from the current inputs (while <c>isStale</c> is true they may not match the
/// stored values yet); empty when there are none or the inputs cannot be read.
/// </param>
/// <param name="DishType">
/// The recipe's dish type label as stored (how the estimated final weight is computed), or null when unresolved. Editable
/// with <c>PUT /api/v1/admin/nutrition/recipes/{id}/dish-type</c>.
/// </param>
/// <param name="DishTypeSource">Who set the label: <c>rule</c>, <c>ai</c> or <c>admin</c>; null without a label.</param>
/// <param name="DishTypeConfidence">The label's confidence: <c>low</c> or <c>high</c>; null without a label.</param>
/// <param name="EffectiveDishType">
/// The dish type the calculator uses: <paramref name="DishType"/>, or null when it is an AI label with <c>low</c>
/// confidence (it then counts as unresolved).
/// </param>
/// <param name="EstimatedFinalWeightGrams">
/// The estimated weight of the finished dish in grams (1 decimal), worked out live from the current inputs (while
/// <c>isStale</c> is true it may differ from what the stored values use), or null when there is no estimate (see
/// <paramref name="EstimateSkipReason"/>) or the inputs cannot be read.
/// </param>
/// <param name="EstimateSkipReason">
/// Why there is no estimate (live): <c>enteredWeight</c> (an entered final weight wins), <c>noTable</c>,
/// <c>noDishType</c>, <c>lowConfidenceDishType</c>, <c>liquidDish</c> (soup, stew, sauce), <c>statusTooLow</c> (Low or
/// Unavailable), <c>missingYieldGroup</c>, <c>noCookDryStarch</c> (a no-cook dish with a dry grain, pulse, pasta or
/// meal), <c>mealCookedInLiquid</c> (a cooked dish with cornmeal, polenta, semolina or grits and a water or stock line: a
/// porridge), <c>missingFactor</c>, <c>liquidWithoutAmount</c>, <c>notConvertible</c>, <c>nonPositive</c>,
/// <c>ratioOutOfRange</c> or <c>kcalTooHigh</c> (900 kcal per 100 g or more). Null when there is an estimate or the inputs
/// cannot be read.
/// </param>
/// <param name="Per100GSource">
/// Which weight per 100 g would use after a recalculation (live): <c>entered</c>, <c>estimated</c>, or null when per
/// 100 g would be off. The stored values' own source is <c>nutrition.per100GSource</c>.
/// </param>
/// <param name="CalculatedAt">
/// When the stored values were calculated (UTC), or null when not calculated. Send it back unchanged, as the same
/// string, to <c>PUT /api/v1/admin/nutrition/recipes/{id}/review</c>.
/// </param>
/// <param name="AcceptedAt">
/// When an Admin accepted the flagged values (UTC), or null. With <paramref name="NeedsReview"/> true, that acceptance no
/// longer covers the values.
/// </param>
/// <param name="CanAccept">True when accepting is allowed now: flagged, with values, no <c>outOfRange</c> reason, and not waiting for a recalculation.</param>
/// <param name="Reasons">The plausibility rules that fired at the last calculation, accepted or not; empty when none.</param>
public sealed record AdminRecipeNutritionResponse(
    Guid RecipeId,
    string Slug,
    bool IsDeleted,
    bool IsCalculated,
    NutritionStatus? Status,
    bool IsShownToPublic,
    bool NeedsReview,
    bool HiddenByAdmin,
    DateTimeOffset? HiddenAt,
    Guid? HiddenBy,
    bool IsStale,
    DateTimeOffset? StaleSince,
    int CurrentVersion,
    int LinesTotal,
    int LinesCalculated,
    RecipeNutritionDto? Nutrition,
    IReadOnlyList<AdminNutritionAssumedLineDto> AssumedLines,
    DishType? DishType,
    LabelSource? DishTypeSource,
    LabelConfidence? DishTypeConfidence,
    DishType? EffectiveDishType,
    decimal? EstimatedFinalWeightGrams,
    EstimateSkipReason? EstimateSkipReason,
    Per100GSource? Per100GSource,
    DateTimeOffset? CalculatedAt,
    DateTimeOffset? AcceptedAt,
    bool CanAccept,
    IReadOnlyList<AdminRecipeReviewReasonDto> Reasons)
{
    internal static AdminRecipeNutritionResponse From(
        RecipeNutritionLookup lookup,
        CatalogueIndex index,
        Language language,
        RecipeNutritionLive live)
    {
        var effective = NutritionLabel.Effective(lookup.DishType, lookup.DishTypeSource, lookup.DishTypeConfidence);

        // The calculator sees only the effective label; a stored low-confidence AI label is why it found none.
        var skipReason = live.Result?.EstimateSkipReason;
        if (skipReason == SkipReason.NoDishType && lookup.DishType is not null && effective is null)
        {
            skipReason = SkipReason.LowConfidenceDishType;
        }

        var row = lookup.Nutrition;
        var products = index.Snapshot?.Products;
        RecipeNutritionDto? dto = row is null
            ? null
            : NutritionDisplay.Build(
                row,
                row.BaseServings,
                (_, productId) => products is not null && products.TryGetValue(productId, out var product) ? product.NameIn(language) : string.Empty);
        return new AdminRecipeNutritionResponse(
            lookup.RecipeId,
            lookup.Slug,
            lookup.IsDeleted,
            row is not null,
            row?.Status,
            row is not null && NutritionDisplay.ForRecipePage(row, row.BaseServings, (_, _) => string.Empty, false, seesHidden: false) is not null,
            row?.NeedsReview ?? false,
            row?.HiddenByAdmin ?? false,
            row?.HiddenAt is { } hiddenAt ? Utc.From(hiddenAt) : null,
            row?.HiddenBy,
            row?.IsStale ?? false,
            row?.StaleSince is { } staleSince ? Utc.From(staleSince) : null,
            NutritionCalculator.Version,
            row?.LinesTotal ?? 0,
            row?.LinesCalculated ?? 0,
            dto,
            live.AssumedLines,
            lookup.DishType,
            lookup.DishTypeSource,
            lookup.DishTypeConfidence,
            effective,
            live.Result?.EstimatedFinalWeightGrams is { } estimate ? Math.Round(estimate, 1, MidpointRounding.AwayFromZero) : null,
            skipReason,
            live.Result?.Per100GSource,
            row is null ? null : Utc.From(row.CalculatedAt),
            Utc.From(row?.ReviewAcceptedAt),
            row is not null && RecipeNutritionReviewSupport.CanAccept(
                row.NeedsReview, row.Status, row.ReviewRules, row.KcalPerServing, row.IsStale, row.CalcVersion),
            row is null ? [] : RecipeNutritionReviewSupport.Reasons(row.ReviewRules, live.Result, index, language));
    }
}

/// <summary>
/// A recipe line the calculator counts with an assumed amount: its product's default amount per line (a line without an
/// amount), frying fat per serving, or a whole product's portion per serving; <c>path</c> tells which.
/// </summary>
/// <param name="Position">Line position.</param>
/// <param name="ProductId">The product.</param>
/// <param name="Name">The product's name in the requested language.</param>
/// <param name="Grams">The assumed grams for the whole line at base servings (1 decimal).</param>
/// <param name="Quality">Always <c>assumed</c>: show "assumed amount".</param>
/// <param name="Outcome"><c>calculated</c>; <c>negligible</c> or <c>excluded</c> when the product's mapping cannot be used (the grams then do not count).</param>
/// <param name="EnergyKcal">The line's energy when calculated (1 decimal), or null.</param>
/// <param name="Path">
/// Where the amount came from: <c>defaultAmount</c> (the product's default amount per line), <c>fryingOilPerServing</c>
/// (frying fat, 25 ml a serving) or <c>portionPerServing</c> (a whole product, the product's portion grams per serving).
/// </param>
public sealed record AdminNutritionAssumedLineDto(
    int Position,
    Guid ProductId,
    string Name,
    decimal Grams,
    ConversionQuality Quality,
    NutritionLineOutcome Outcome,
    decimal? EnergyKcal,
    ConversionPath Path);

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: a recipe's stored nutrition for an Admin, whatever its status, plausibility flag or hide (so NeedsReview
/// values can be checked). Read-only, not audited. 404 for an unknown recipe; 503 until the store exists.
/// </summary>
public sealed class GetAdminRecipeNutritionHandler(
    ICurrentUser caller,
    CatalogueIndex index,
    IRecipeNutritionAdminStore? store = null,
    INutritionInputReader? inputs = null,
    CookingYieldTable? yields = null)
{
    public async Task<AdminRecipeNutritionResponse> HandleAsync(RecipeNutritionAdminQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var recipes = RecipeNutritionAdminSupport.Require(store);
        var lookup = await recipes.GetAsync(query.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", query.RecipeId.ToString());
        var live = await RecipeNutritionAdminSupport.LiveAsync(inputs, yields, index, query.RecipeId, query.Lang, cancellationToken);
        return AdminRecipeNutritionResponse.From(lookup, index, query.Lang, live);
    }
}

/// <summary>
/// Use case: hide or show a recipe's nutrition for the public (plan M7). Admin and above. Sets or clears
/// <c>HiddenByAdmin</c>, <c>HiddenAt</c> and <c>HiddenBy</c> and writes <c>nutrition.recipe-hidden</c> in the same commit
/// (also when nothing changed); recalculations never touch the flag. The catalogue index is patched in place, so cards
/// follow at once. 404 unknown recipe; 409 <c>nutrition-not-calculated</c> when the recipe has no stored result yet; 503
/// until the store exists. Returns the recipe's nutrition afterwards.
/// </summary>
public sealed class SetRecipeNutritionHiddenHandler(
    ICurrentUser caller,
    CatalogueIndex index,
    TimeProvider timeProvider,
    IRecipeNutritionAdminStore? store = null,
    INutritionInputReader? inputs = null,
    CookingYieldTable? yields = null)
{
    public async Task<AdminRecipeNutritionResponse> HandleAsync(SetRecipeNutritionHiddenCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var recipes = RecipeNutritionAdminSupport.Require(store);
        var hidden = command.Body.Hidden ?? throw new ArgumentException("hidden is required.", nameof(command));

        var before = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (before.Nutrition is not { } row)
        {
            throw new StateConflictException(RecipeNutritionAdminSupport.NotCalculated, "The recipe's nutrition has not been calculated yet.");
        }

        var details = JsonSerializer.Serialize(new
        {
            hidden,
            hiddenBefore = row.HiddenByAdmin,
            status = row.Status.ToString(),
            needsReview = row.NeedsReview,
            energyKcal = row.Total?.EnergyKcal,
            calcVersion = row.CalcVersion,
        });
        var audit = new AuditEntry(actor.ActorId, AuditActions.NutritionRecipeHidden, "Recipe", command.RecipeId.ToString(), actor.Ip, details);
        var outcome = await recipes.SetHiddenAsync(
            new RecipeNutritionHiddenChange(command.RecipeId, hidden, actor.ActorId, timeProvider.GetUtcNow().UtcDateTime, audit),
            cancellationToken);
        switch (outcome)
        {
            case RecipeNutritionHiddenOutcome.RecipeNotFound:
                throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
            case RecipeNutritionHiddenOutcome.NotCalculated:
                throw new StateConflictException(RecipeNutritionAdminSupport.NotCalculated, "The recipe's nutrition has not been calculated yet.");
        }

        index.ApplyNutritionHidden(command.RecipeId, hidden);

        var after = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        var live = await RecipeNutritionAdminSupport.LiveAsync(inputs, yields, index, command.RecipeId, command.Lang, cancellationToken);
        return AdminRecipeNutritionResponse.From(after, index, command.Lang, live);
    }
}

/// <summary>
/// Use case: an Admin sets or clears a recipe's dish type (final-weight plan section 2.4 and F7). Admin and above. A value
/// is stored as <c>Source = Admin</c>, <c>Confidence = High</c>; null clears the label entirely (all three columns null),
/// so the rules may fill it again later. Writes <c>recipes.dish-type-updated</c> (old and new values) in the same commit,
/// also when nothing changed. When the label changed, the recipe's stored nutrition is marked stale in that commit and the
/// recalculation worker is signalled to pick it up (the input hash covers the effective dish type). 404 unknown recipe; 503
/// until the store exists. Returns the recipe's nutrition afterwards (the live estimate already uses the new dish type).
/// </summary>
public sealed class SetRecipeDishTypeHandler(
    ICurrentUser caller,
    CatalogueIndex index,
    TimeProvider timeProvider,
    IRecipeNutritionAdminStore? store = null,
    INutritionInputReader? inputs = null,
    CookingYieldTable? yields = null,
    NutritionRecalcSignal? signal = null)
{
    public async Task<AdminRecipeNutritionResponse> HandleAsync(SetRecipeDishTypeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var recipes = RecipeNutritionAdminSupport.Require(store);
        var dishType = command.Body.DishType;
        if (dishType is { } value && !Enum.IsDefined(value))
        {
            throw new ArgumentException("Unknown dish type.", nameof(command));
        }

        var before = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());

        LabelSource? source = dishType is null ? null : LabelSource.Admin;
        LabelConfidence? confidence = dishType is null ? null : LabelConfidence.High;
        var details = JsonSerializer.Serialize(new
        {
            dishType = dishType?.ToString(),
            source = source?.ToString(),
            confidence = confidence?.ToString(),
            dishTypeBefore = before.DishType?.ToString(),
            sourceBefore = before.DishTypeSource?.ToString(),
            confidenceBefore = before.DishTypeConfidence?.ToString(),
            effectiveBefore = NutritionLabel.Effective(before.DishType, before.DishTypeSource, before.DishTypeConfidence)?.ToString(),
        });
        var audit = new AuditEntry(actor.ActorId, AuditActions.RecipeDishTypeUpdated, "Recipe", command.RecipeId.ToString(), actor.Ip, details);
        var outcome = await recipes.SetDishTypeAsync(
            new RecipeDishTypeChange(command.RecipeId, dishType, source, confidence, timeProvider.GetUtcNow().UtcDateTime, audit),
            cancellationToken);
        if (outcome == RecipeDishTypeOutcome.RecipeNotFound)
        {
            throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        }

        // The store marked the row stale in the same commit (when the label changed).
        signal?.Set();

        var after = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        var live = await RecipeNutritionAdminSupport.LiveAsync(inputs, yields, index, command.RecipeId, command.Lang, cancellationToken);
        return AdminRecipeNutritionResponse.From(after, index, command.Lang, live);
    }
}

/// <summary>Shared pieces of the recipe nutrition admin handlers.</summary>
public static class RecipeNutritionAdminSupport
{
    /// <summary>409 <c>code</c>: the recipe has no stored nutrition yet.</summary>
    public const string NotCalculated = "nutrition-not-calculated";

    internal static IRecipeNutritionAdminStore Require(IRecipeNutritionAdminStore? store) =>
        store ?? throw new NutritionReviewUnavailableException("No IRecipeNutritionAdminStore is registered.");

    /// <summary>
    /// The recipe calculated live from the current inputs through the pure calculator (with the yield table, like the
    /// stored run): the result (estimated final weight, skip reason, per-100 g source) and the required lines that use an
    /// assumed amount (<see cref="ConversionQuality.Assumed"/>). <see cref="RecipeNutritionLive.None"/> without a reader or
    /// when the recipe is not read.
    /// </summary>
    internal static async Task<RecipeNutritionLive> LiveAsync(
        INutritionInputReader? inputs,
        CookingYieldTable? yields,
        CatalogueIndex index,
        Guid recipeId,
        Language language,
        CancellationToken cancellationToken)
    {
        if (inputs is null)
        {
            return RecipeNutritionLive.None;
        }

        var batch = await inputs.ReadAsync([recipeId], cancellationToken);
        var recipe = batch.Recipes.FirstOrDefault(r => r.RecipeId == recipeId);
        if (recipe is null)
        {
            return RecipeNutritionLive.None;
        }

        var result = NutritionCalculator.Calculate(recipe, batch.Products, yields);
        return new RecipeNutritionLive(result, AssumedLines(result, index, language));
    }

    private static IReadOnlyList<AdminNutritionAssumedLineDto> AssumedLines(NutritionResult result, CatalogueIndex index, Language language)
    {
        var products = index.Snapshot?.Products;
        return [.. result.Lines
            .Where(l => l.Conversion is { Quality: ConversionQuality.Assumed, Grams: not null, Path: not null })
            .Select(l => new AdminNutritionAssumedLineDto(
                l.Position,
                l.ProductId,
                products is not null && products.TryGetValue(l.ProductId, out var product) ? product.NameIn(language) : string.Empty,
                Math.Round(l.Conversion!.Grams!.Value, 1, MidpointRounding.AwayFromZero),
                ConversionQuality.Assumed,
                l.Outcome,
                l.Nutrients?.EnergyKcal is { } kcal ? Math.Round(kcal, 1, MidpointRounding.AwayFromZero) : null,
                l.Conversion!.Path!.Value))];
    }
}

/// <summary>A recipe calculated live for the admin view (see <see cref="RecipeNutritionAdminSupport.LiveAsync"/>).</summary>
/// <param name="Result">The calculator's result, or null when the inputs could not be read.</param>
/// <param name="AssumedLines">The lines with an assumed amount (empty without a result).</param>
internal sealed record RecipeNutritionLive(NutritionResult? Result, IReadOnlyList<AdminNutritionAssumedLineDto> AssumedLines)
{
    /// <summary>No live calculation.</summary>
    public static RecipeNutritionLive None { get; } = new(null, []);
}
