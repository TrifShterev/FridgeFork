using FluentValidation;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Common;

/// <summary>An amount with a unit, optionally a range ("2–3 tablespoons"). <c>amount</c> is null for "to taste" and unspecified amounts.</summary>
/// <param name="Unit">The unit. <c>toTaste</c> and <c>unspecified</c> carry no amount.</param>
/// <param name="Amount">The amount, or the lower bound of a range; null when unspecified.</param>
/// <param name="AmountMax">The upper bound of a range, or null.</param>
public sealed record QuantityDto(Unit Unit, decimal? Amount = null, decimal? AmountMax = null)
{
    public static QuantityDto From(Quantity quantity)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        return new QuantityDto(quantity.Unit, quantity.Amount, quantity.AmountMax);
    }
}

/// <summary>Rules for a <see cref="QuantityDto"/> sent by a client.</summary>
public sealed class QuantityDtoValidator : AbstractValidator<QuantityDto>
{
    public const decimal MaxAmount = 100_000m;

    public QuantityDtoValidator()
    {
        RuleFor(q => q.Unit).IsInEnum();
        RuleFor(q => q.Amount).InclusiveBetween(0m, MaxAmount).When(q => q.Amount is not null);
        // A range needs a lower bound. Built-in messages only, so FluentValidation localizes them (bg, en, fi).
        RuleFor(q => q.AmountMax).Null().When(q => q.Amount is null);
        RuleFor(q => q.AmountMax!.Value)
            .InclusiveBetween(0m, MaxAmount)
            .GreaterThanOrEqualTo(q => q.Amount!.Value)
            .When(q => q.Amount is not null && q.AmountMax is not null)
            .OverridePropertyName(nameof(QuantityDto.AmountMax));

        // "To taste" carries no amount.
        RuleFor(q => q.Amount).Null().When(q => q.Unit is Unit.ToTaste);
    }
}
