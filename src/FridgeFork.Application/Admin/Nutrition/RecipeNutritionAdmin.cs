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
/// <param name="NeedsReview">A plausibility rule fired on the last calculation: hidden from the public until the inputs are fixed.</param>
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
    RecipeNutritionDto? Nutrition)
{
    internal static AdminRecipeNutritionResponse From(RecipeNutritionLookup lookup, CatalogueIndex index, Language language)
    {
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
            dto);
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: a recipe's stored nutrition for an Admin, whatever its status, plausibility flag or hide (so NeedsReview
/// values can be checked). Read-only, not audited. 404 for an unknown recipe; 503 until the store exists.
/// </summary>
public sealed class GetAdminRecipeNutritionHandler(ICurrentUser caller, CatalogueIndex index, IRecipeNutritionAdminStore? store = null)
{
    public async Task<AdminRecipeNutritionResponse> HandleAsync(RecipeNutritionAdminQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var recipes = RecipeNutritionAdminSupport.Require(store);
        var lookup = await recipes.GetAsync(query.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", query.RecipeId.ToString());
        return AdminRecipeNutritionResponse.From(lookup, index, query.Lang);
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
    IRecipeNutritionAdminStore? store = null)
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
        return AdminRecipeNutritionResponse.From(after, index, command.Lang);
    }
}

/// <summary>Shared pieces of the recipe nutrition admin handlers.</summary>
public static class RecipeNutritionAdminSupport
{
    /// <summary>409 <c>code</c>: the recipe has no stored nutrition yet.</summary>
    public const string NotCalculated = "nutrition-not-calculated";

    internal static IRecipeNutritionAdminStore Require(IRecipeNutritionAdminStore? store) =>
        store ?? throw new NutritionReviewUnavailableException("No IRecipeNutritionAdminStore is registered.");
}
