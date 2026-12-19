using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Application.Suggestions.Local.GetSuggestions;

/// <summary>A fridge to match against the catalogue (<c>POST /api/v1/suggestions</c>).</summary>
public sealed record SuggestionsRequest
{
    /// <summary>The products in the fridge, at most 100. Duplicates are merged.</summary>
    public required IReadOnlyList<FridgeItemDto> Items { get; init; }

    /// <summary>
    /// Cooking time lower bound in minutes (inclusive, 1..1440), or null: filters on the recipe's total time
    /// (prep + cook). When <c>minMinutes</c> or <c>maxMinutes</c> is set, recipes with an unknown time (0 minutes) are
    /// left out, and menus are built only from recipes in the range.
    /// </summary>
    public int? MinMinutes { get; init; }

    /// <summary>
    /// Cooking time upper bound in minutes (inclusive, 1..1440, not below <c>minMinutes</c>), or null. See
    /// <c>minMinutes</c>.
    /// </summary>
    public int? MaxMinutes { get; init; }

    /// <summary>
    /// Diets the suggestions must fit, or null/empty for none: <c>vegetarian</c>, <c>vegan</c>, <c>glutenFree</c>,
    /// <c>lactoseFree</c>, <c>keto</c>, <c>mediterranean</c>, <c>pescatarian</c> (case-sensitive, no duplicates, at most
    /// 7). Only recipes that fit every chosen diet are suggested or put in a menu; a recipe fits a diet only when
    /// every required ingredient (pantry staples included) is classified and allowed. The response is a normal 200 even
    /// when the filter leaves both lists empty.
    /// </summary>
    public IReadOnlyList<string>? Diets { get; init; }

    /// <summary>
    /// "Spin the fork!" on recipes, 0..20 (default 0 = the best set). Round k excludes every recipe shown in
    /// rounds 0..k−1, so "Rewind" is round − 1 (same request, same answer). Above 0 is a recipe spin: it needs a
    /// signed-in user (401 for guests) and counts toward the plan's recipe spins per rolling 24 hours (429
    /// <c>spin-quota-exceeded</c> when used up). The same fridge search and round is counted once: a round already
    /// counted replays the same answer for free, every other round counts (also one that comes back empty).
    /// </summary>
    public int RecipeRound { get; init; }

    /// <summary>
    /// "Spin the fork!" on menus, 0..20 (default 0). Round k excludes every recipe used in the menus of rounds
    /// 0..k−1; independent of <c>recipeRound</c>. Above 0 is a menu spin: it needs a signed-in user (401 for guests)
    /// and counts toward the plan's menu spins per rolling 24 hours (429 <c>spin-quota-exceeded</c> when used up). The
    /// same fridge search and round is counted once, as for <c>recipeRound</c>.
    /// </summary>
    public int MenuRound { get; init; }
}

/// <summary>Rules for <see cref="SuggestionsRequest"/>.</summary>
public sealed class SuggestionsRequestValidator : AbstractValidator<SuggestionsRequest>
{
    public SuggestionsRequestValidator()
    {
        RuleFor(r => r.Items).NotNull();
        RuleFor(r => r.Items.Count)
            .LessThanOrEqualTo(SuggestionRules.MaxFridgeItems)
            .When(r => r.Items is not null)
            .OverridePropertyName(nameof(SuggestionsRequest.Items));
        RuleForEach(r => r.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.ProductId).NotEmpty();
            item.RuleFor(i => i.Quantity!).SetValidator(new QuantityDtoValidator()).When(i => i.Quantity is not null);
        });
        this.ApplyCookingTime(r => r.MinMinutes, r => r.MaxMinutes, nameof(SuggestionsRequest.MinMinutes), nameof(SuggestionsRequest.MaxMinutes));
        this.ApplyDietCodes(r => r.Diets, nameof(SuggestionsRequest.Diets));
        RuleFor(r => r.RecipeRound).InclusiveBetween(0, SuggestionRules.MaxRound);
        RuleFor(r => r.MenuRound).InclusiveBetween(0, SuggestionRules.MaxRound);
    }
}

/// <summary>
/// Use case: suggest recipes and menus from the local catalogue. Anonymous callers are welcome for round 0 (the first
/// set of results is always free). A spin (<c>recipeRound</c> &gt; 0 or <c>menuRound</c> &gt; 0) needs a signed-in
/// user (<see cref="AccessDeniedException"/>: 401 for guests) and is charged against the plan's recipe or menu spin
/// limit of the rolling 24-hour window (<see cref="SpinCharger"/>): the same fridge search and round is charged once,
/// and over the limit the request fails with 429 <c>spin-quota-exceeded</c> before any matching runs.
/// </summary>
public sealed class GetSuggestionsHandler(
    [FromKeyedServices(SuggestionEngineKeys.Local)] ISuggestionEngine engine,
    ICurrentUser caller,
    SpinCharger spins,
    NutritionAccess? nutrition = null)
{
    public async Task<SuggestionsResponse> HandleAsync(SuggestionsRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RecipeRound > 0 || request.MenuRound > 0)
        {
            var queryKey = SpinRules.QueryKey(request.Items, request.MinMinutes, request.MaxMinutes, request.Diets);
            await spins.ChargeAsync(queryKey, request.RecipeRound, request.MenuRound, cancellationToken);
        }

        var query = new SuggestionQuery(language, request.Items, caller.IsAuthenticated ? caller.UserId : null)
        {
            MinMinutes = request.MinMinutes,
            MaxMinutes = request.MaxMinutes,
            Diets = DietCodes.ToFlags(request.Diets),
            RecipeRound = request.RecipeRound,
            MenuRound = request.MenuRound,
            WithNutrition = nutrition is not null && await nutrition.IsShownAsync(cancellationToken),
        };
        return await engine.SuggestAsync(query, cancellationToken);
    }
}
