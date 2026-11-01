using FluentValidation;
using FridgeFork.Application.Common;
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
    }
}

/// <summary>Use case: suggest recipes and menus from the local catalogue.</summary>
public sealed class GetSuggestionsHandler([FromKeyedServices(SuggestionEngineKeys.Local)] ISuggestionEngine engine)
{
    public Task<SuggestionsResponse> HandleAsync(SuggestionsRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = new SuggestionQuery(language, request.Items)
        {
            MinMinutes = request.MinMinutes,
            MaxMinutes = request.MaxMinutes,
            Diets = DietCodes.ToFlags(request.Diets),
        };
        return engine.SuggestAsync(query, cancellationToken);
    }
}
