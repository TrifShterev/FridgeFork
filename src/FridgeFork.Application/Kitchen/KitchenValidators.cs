using FluentValidation;
using FridgeFork.Application.Common;

namespace FridgeFork.Application.Kitchen;

/// <summary>Shared rule pieces of the kitchen validators.</summary>
internal static class KitchenValidation
{
    public const string DuplicatesMessage = "'{PropertyName}' must not contain the same item twice.";

    /// <summary>A required name: 1–80 characters of one-line plain text after trimming.</summary>
    public static IRuleBuilderOptions<T, string?> Name<T>(IRuleBuilder<T, string?> rule) =>
        rule.Must(name => !string.IsNullOrWhiteSpace(name))
            .WithMessage("'{PropertyName}' must not be empty.")
            .Must(name => name is null || name.Trim().Length <= KitchenRules.MaxNameLength)
            .WithMessage($"'{{PropertyName}}' must be {KitchenRules.MaxNameLength} characters or fewer.")
            .PlainTextLine();

    /// <summary>An optional description: at most 300 characters after trimming, plain text with line feeds allowed.</summary>
    public static IRuleBuilderOptions<T, string?> Description<T>(IRuleBuilder<T, string?> rule) =>
        rule.Must(d => d is null || d.Trim().Length <= KitchenRules.MaxDescriptionLength)
            .WithMessage($"'{{PropertyName}}' must be {KitchenRules.MaxDescriptionLength} characters or fewer.")
            .PlainTextBlock();

    public static bool IsPlannable(DateOnly date) => date >= MealPlanRules.MinDate && date <= MealPlanRules.MaxDate;

    public const string DateMessage = "'{PropertyName}' must be a date between 2000-01-01 and 2100-12-31.";

    /// <summary>True when the time of day is null or whole minutes (no seconds or fractions).</summary>
    public static bool IsWholeMinutes(TimeOnly? time) => time is not { } t || t.Ticks % TimeSpan.TicksPerMinute == 0;

    public const string TimeMessage = "'{PropertyName}' must be a time of day in whole minutes (seconds 0).";
}

/// <summary>Rules for <see cref="KitchenSearchQuery"/>: <c>q</c> of 2–80 characters (trimmed) of one-line plain text; a known <c>kind</c>.</summary>
public sealed class KitchenSearchQueryValidator : AbstractValidator<KitchenSearchQuery>
{
    public KitchenSearchQueryValidator()
    {
        RuleFor(q => q.Q)
            .Must(q => q is not null && q.Trim().Length >= KitchenRules.MinSearchLength)
            .WithMessage($"'{{PropertyName}}' must be at least {KitchenRules.MinSearchLength} characters.")
            .Must(q => q is null || q.Trim().Length <= KitchenRules.MaxSearchLength)
            .WithMessage($"'{{PropertyName}}' must be {KitchenRules.MaxSearchLength} characters or fewer.")
            .PlainTextLine();
        RuleFor(q => q.Kind).IsInEnum().When(q => q.Kind is not null);
    }
}

/// <summary>Rules for <see cref="KitchenTargetRequest"/>: a known kind and a non-empty id.</summary>
public sealed class KitchenTargetRequestValidator : AbstractValidator<KitchenTargetRequest>
{
    public KitchenTargetRequestValidator()
    {
        RuleFor(t => t.Kind).IsInEnum();
        RuleFor(t => t.Id).NotEmpty();
    }
}

/// <summary>Rules for <see cref="KitchenMenuWriteRequest"/>: a name; 1–12 items with a recipe id and a known course; no recipe twice.</summary>
public sealed class KitchenMenuWriteRequestValidator : AbstractValidator<KitchenMenuWriteRequest>
{
    public KitchenMenuWriteRequestValidator()
    {
        KitchenValidation.Name(RuleFor(r => r.Name));
        RuleFor(r => r.Items).NotEmpty();
        RuleFor(r => r.Items.Count)
            .LessThanOrEqualTo(KitchenRules.MaxMenuItems)
            .OverridePropertyName(nameof(KitchenMenuWriteRequest.Items))
            .When(r => r.Items is not null);
        RuleForEach(r => r.Items).NotNull().ChildRules(item =>
        {
            item.RuleFor(i => i.RecipeId).NotEmpty();
            item.RuleFor(i => i.Course).IsInEnum();
        }).When(r => r.Items is not null);
        RuleFor(r => r.Items)
            .Must(items => items.Where(i => i is not null).Select(i => i.RecipeId).Distinct().Count() == items.Count)
            .WithMessage(KitchenValidation.DuplicatesMessage)
            .When(r => r.Items is not null);
    }
}

/// <summary>
/// Rules for <see cref="UpdateKitchenMenuCommand"/>: a menu id and a body. The body itself is validated with
/// <see cref="KitchenMenuWriteRequestValidator"/> first, so its errors are keyed like the create's (<c>name</c>, <c>items[0].course</c>).
/// </summary>
public sealed class UpdateKitchenMenuCommandValidator : AbstractValidator<UpdateKitchenMenuCommand>
{
    public UpdateKitchenMenuCommandValidator()
    {
        RuleFor(c => c.MenuId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>Rules for <see cref="KitchenMenuIdCommand"/>.</summary>
public sealed class KitchenMenuIdCommandValidator : AbstractValidator<KitchenMenuIdCommand>
{
    public KitchenMenuIdCommandValidator()
    {
        RuleFor(c => c.MenuId).NotEmpty();
    }
}

/// <summary>
/// Rules for <see cref="CookbookWriteRequest"/>: a name; a description of at most 300 characters of plain text (line feeds
/// allowed) or null; 0–200 entries, each with a known kind and an id, none twice.
/// </summary>
public sealed class CookbookWriteRequestValidator : AbstractValidator<CookbookWriteRequest>
{
    public CookbookWriteRequestValidator()
    {
        KitchenValidation.Name(RuleFor(r => r.Name));
        KitchenValidation.Description(RuleFor(r => r.Description)).When(r => r.Description is not null);
        RuleFor(r => r.Entries).NotNull();
        RuleFor(r => r.Entries.Count)
            .LessThanOrEqualTo(KitchenRules.MaxCookbookEntries)
            .OverridePropertyName(nameof(CookbookWriteRequest.Entries))
            .When(r => r.Entries is not null);
        RuleForEach(r => r.Entries).NotNull().SetValidator(new KitchenTargetRequestValidator()).When(r => r.Entries is not null);
        RuleFor(r => r.Entries)
            .Must(entries => entries.Where(e => e is not null).Select(e => (e.Kind, e.Id)).Distinct().Count() == entries.Count)
            .WithMessage(KitchenValidation.DuplicatesMessage)
            .When(r => r.Entries is not null);
    }
}

/// <summary>
/// Rules for <see cref="UpdateCookbookCommand"/>: a cookbook id and a body. The body itself is validated with
/// <see cref="CookbookWriteRequestValidator"/> first, so its errors are keyed like the create's.
/// </summary>
public sealed class UpdateCookbookCommandValidator : AbstractValidator<UpdateCookbookCommand>
{
    public UpdateCookbookCommandValidator()
    {
        RuleFor(c => c.CookbookId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>Rules for <see cref="CookbookIdCommand"/>.</summary>
public sealed class CookbookIdCommandValidator : AbstractValidator<CookbookIdCommand>
{
    public CookbookIdCommandValidator()
    {
        RuleFor(c => c.CookbookId).NotEmpty();
    }
}

/// <summary>Rules for <see cref="MealPlanRange"/>: both dates within 2000–2100, <c>from</c> ≤ <c>to</c>, at most 100 days (inclusive).</summary>
public sealed class MealPlanRangeValidator : AbstractValidator<MealPlanRange>
{
    public MealPlanRangeValidator()
    {
        RuleFor(r => r.From).Must(KitchenValidation.IsPlannable).WithMessage(KitchenValidation.DateMessage);
        RuleFor(r => r.To).Must(KitchenValidation.IsPlannable).WithMessage(KitchenValidation.DateMessage);
        RuleFor(r => r.To)
            .Must((r, to) => to >= r.From)
            .WithMessage("'{PropertyName}' must be on or after 'from'.")
            .Must((r, to) => MealPlanRules.Days(r.From, to) <= MealPlanRules.MaxRangeDays)
            .WithMessage($"The range must be at most {MealPlanRules.MaxRangeDays} days.");
    }
}

/// <summary>
/// Rules for <see cref="AddMealPlanEntryRequest"/>: a date within 2000–2100, a known slot, a target, servings 1–24 or
/// null, position 0–10,000 or null, a time of day in whole minutes or null.
/// </summary>
public sealed class AddMealPlanEntryRequestValidator : AbstractValidator<AddMealPlanEntryRequest>
{
    public AddMealPlanEntryRequestValidator()
    {
        RuleFor(r => r.Date).Must(KitchenValidation.IsPlannable).WithMessage(KitchenValidation.DateMessage);
        RuleFor(r => r.Slot).IsInEnum();
        RuleFor(r => r.Target).NotNull().SetValidator(new KitchenTargetRequestValidator());
        RuleFor(r => r.Servings).InclusiveBetween(MealPlanRules.MinServings, MealPlanRules.MaxServings).When(r => r.Servings is not null);
        RuleFor(r => r.Position).InclusiveBetween(0, MealPlanRules.MaxPosition).When(r => r.Position is not null);
        RuleFor(r => r.Time).Must(KitchenValidation.IsWholeMinutes).WithMessage(KitchenValidation.TimeMessage);
    }
}

/// <summary>
/// Rules for <see cref="UpdateMealPlanEntryCommand"/>: an entry id, a date within 2000–2100, a known slot, position
/// 0–10,000, servings 1–24 or null, a time of day in whole minutes or null.
/// </summary>
public sealed class UpdateMealPlanEntryCommandValidator : AbstractValidator<UpdateMealPlanEntryCommand>
{
    public UpdateMealPlanEntryCommandValidator()
    {
        RuleFor(c => c.EntryId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Date)
            .Must(KitchenValidation.IsPlannable)
            .WithMessage(KitchenValidation.DateMessage)
            .OverridePropertyName("date")
            .When(c => c.Body is not null);
        RuleFor(c => c.Body.Slot).IsInEnum().OverridePropertyName("slot").When(c => c.Body is not null);
        RuleFor(c => c.Body.Position)
            .InclusiveBetween(0, MealPlanRules.MaxPosition)
            .OverridePropertyName("position")
            .When(c => c.Body is not null);
        RuleFor(c => c.Body.Servings)
            .InclusiveBetween(MealPlanRules.MinServings, MealPlanRules.MaxServings)
            .OverridePropertyName("servings")
            .When(c => c.Body?.Servings is not null);
        RuleFor(c => c.Body.Time)
            .Must(KitchenValidation.IsWholeMinutes)
            .WithMessage(KitchenValidation.TimeMessage)
            .OverridePropertyName("time")
            .When(c => c.Body is not null);
    }
}

/// <summary>
/// Rules for <see cref="AddRecipeToCookbookRequest"/>: a recipe id; exactly one of <c>cookbookId</c> (non-empty) and
/// <c>newCookbook</c>; a new cookbook's name and description follow <see cref="CookbookWriteRequestValidator"/>.
/// </summary>
public sealed class AddRecipeToCookbookRequestValidator : AbstractValidator<AddRecipeToCookbookRequest>
{
    public AddRecipeToCookbookRequestValidator()
    {
        RuleFor(r => r.RecipeId).NotEmpty();
        RuleFor(r => r)
            .Must(r => (r.CookbookId is null) != (r.NewCookbook is null))
            .WithMessage("Send exactly one of 'cookbookId' and 'newCookbook'.")
            .OverridePropertyName("cookbookId");
        // NotEmpty on a Guid? only rejects null; Guid.Empty must be refused explicitly.
        RuleFor(r => r.CookbookId)
            .Must(id => id != Guid.Empty)
            .WithMessage("'{PropertyName}' must not be empty.")
            .When(r => r.CookbookId is not null);
        When(r => r.NewCookbook is not null, () =>
        {
            KitchenValidation.Name(RuleFor(r => r.NewCookbook!.Name)).OverridePropertyName("newCookbook.name");
            KitchenValidation.Description(RuleFor(r => r.NewCookbook!.Description))
                .OverridePropertyName("newCookbook.description")
                .When(r => r.NewCookbook!.Description is not null);
        });
    }
}

/// <summary>Rules for <see cref="MealPlanEntryIdCommand"/>.</summary>
public sealed class MealPlanEntryIdCommandValidator : AbstractValidator<MealPlanEntryIdCommand>
{
    public MealPlanEntryIdCommandValidator()
    {
        RuleFor(c => c.EntryId).NotEmpty();
    }
}
