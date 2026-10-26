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
    }
}

/// <summary>Use case: suggest recipes and menus from the local catalogue.</summary>
public sealed class GetSuggestionsHandler([FromKeyedServices(SuggestionEngineKeys.Local)] ISuggestionEngine engine)
{
    public Task<SuggestionsResponse> HandleAsync(SuggestionsRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return engine.SuggestAsync(new SuggestionQuery(language, request.Items), cancellationToken);
    }
}
