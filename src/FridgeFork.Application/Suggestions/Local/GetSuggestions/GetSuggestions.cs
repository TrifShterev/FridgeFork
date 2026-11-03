using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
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
    /// rounds 0..k−1, so "Rewind" is round − 1 (same request, same answer). Above 0 needs Pro or higher: 401 for
    /// guests, 403 below Pro.
    /// </summary>
    public int RecipeRound { get; init; }

    /// <summary>
    /// "Spin the fork!" on menus, 0..20 (default 0). Round k excludes every recipe used in the menus of rounds
    /// 0..k−1; independent of <c>recipeRound</c>. Above 0 needs a signed-in user (401 for guests).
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
/// Use case: suggest recipes and menus from the local catalogue. Anonymous callers are welcome for round 0; further
/// rounds check the caller's level from the access token: <c>menuRound</c> &gt; 0 needs a signed-in user,
/// <c>recipeRound</c> &gt; 0 Pro or higher (<see cref="AccessDeniedException"/>: 401 guest, 403 below Pro).
/// </summary>
public sealed class GetSuggestionsHandler(
    [FromKeyedServices(SuggestionEngineKeys.Local)] ISuggestionEngine engine,
    ICurrentUser caller)
{
    public Task<SuggestionsResponse> HandleAsync(SuggestionsRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MenuRound > 0)
        {
            caller.RequireLevel(RoleLevel.User);
        }

        if (request.RecipeRound > 0)
        {
            caller.RequireLevel(RoleLevel.Pro);
        }

        var query = new SuggestionQuery(language, request.Items, caller.IsAuthenticated ? caller.UserId : null)
        {
            MinMinutes = request.MinMinutes,
            MaxMinutes = request.MaxMinutes,
            Diets = DietCodes.ToFlags(request.Diets),
            RecipeRound = request.RecipeRound,
            MenuRound = request.MenuRound,
        };
        return engine.SuggestAsync(query, cancellationToken);
    }
}
