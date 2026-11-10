using FluentValidation;

namespace FridgeFork.Application.Translation.Validation;

// Batch-level (structural) rules. Breaking one is a programming error in the caller, so the services throw
// FluentValidation.ValidationException and send nothing. Per-item content rules live in AiInputRules.

public sealed class RecipeTranslationBatchRequestValidator : AbstractValidator<RecipeTranslationBatchRequest>
{
    public RecipeTranslationBatchRequestValidator()
    {
        RuleFor(request => request.Source).IsInEnum();

        RuleFor(request => request.Targets).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(TargetRules.AreValid).WithMessage(TargetRules.Message);

        RuleFor(request => request)
            .Must(request => request.Targets is null || !request.Targets.Contains(request.Source))
            .WithName("Targets")
            .WithMessage("A target language must differ from the source language.");

        RuleFor(request => request.Recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= TranslationLimits.MaxBatchRecipes)
            .WithMessage($"A batch holds 1 to {TranslationLimits.MaxBatchRecipes} recipes.")
            .Must(recipes => recipes.All(recipe => recipe?.Text is not null))
            .WithMessage("Every recipe needs text.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -")
            .Must(recipes => recipes.Sum(recipe => (long)recipe.Text.CharacterCount) <= TranslationLimits.MaxBatchSourceCharacters)
            .WithMessage($"A batch holds at most {TranslationLimits.MaxBatchSourceCharacters} source characters; use AiBatchPlanner.");
    }
}

public sealed class ProductTranslationBatchRequestValidator : AbstractValidator<ProductTranslationBatchRequest>
{
    public ProductTranslationBatchRequestValidator()
    {
        RuleFor(request => request.Source).IsInEnum();

        RuleFor(request => request.Targets).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(TargetRules.AreValid).WithMessage(TargetRules.Message);

        RuleFor(request => request)
            .Must(request => request.Targets is null || !request.Targets.Contains(request.Source))
            .WithName("Targets")
            .WithMessage("A target language must differ from the source language.");

        RuleFor(request => request.Products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= TranslationLimits.MaxBatchProducts)
            .WithMessage($"A batch holds 1 to {TranslationLimits.MaxBatchProducts} products.")
            .Must(products => products.All(product => product is not null))
            .WithMessage("A product is null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

public sealed class RecipeClassificationBatchValidator : AbstractValidator<IReadOnlyList<RecipeClassificationInput>>
{
    public RecipeClassificationBatchValidator()
    {
        RuleFor(recipes => recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= ClassificationLimits.MaxBatchRecipes)
            .WithMessage($"A batch holds 1 to {ClassificationLimits.MaxBatchRecipes} recipes.")
            .Must(recipes => recipes.All(recipe => recipe is not null))
            .WithMessage("A recipe is null.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -")
            .OverridePropertyName("Recipes");
    }
}

public sealed class ProductClassificationBatchValidator : AbstractValidator<IReadOnlyList<ProductClassificationInput>>
{
    public ProductClassificationBatchValidator()
    {
        RuleFor(products => products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= ClassificationLimits.MaxBatchProducts)
            .WithMessage($"A batch holds 1 to {ClassificationLimits.MaxBatchProducts} products.")
            .Must(products => products.All(product => product is not null))
            .WithMessage("A product is null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -")
            .OverridePropertyName("Products");
    }
}

public sealed class RecipeDietBatchValidator : AbstractValidator<IReadOnlyList<RecipeDietInput>>
{
    public RecipeDietBatchValidator()
    {
        RuleFor(recipes => recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= ClassificationLimits.MaxBatchRecipes)
            .WithMessage($"A batch holds 1 to {ClassificationLimits.MaxBatchRecipes} recipes.")
            .Must(recipes => recipes.All(recipe => recipe is not null))
            .WithMessage("A recipe is null.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -")
            .OverridePropertyName("Recipes");
    }
}

public sealed class RecipeStructureBatchValidator : AbstractValidator<IReadOnlyList<RecipeStructureInput>>
{
    public RecipeStructureBatchValidator()
    {
        RuleFor(recipes => recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= RecipeStructuringLimits.MaxBatchRecipes)
            .WithMessage($"A batch holds 1 to {RecipeStructuringLimits.MaxBatchRecipes} recipes.")
            .Must(recipes => recipes.All(recipe => recipe is not null))
            .WithMessage("A recipe is null.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -")
            .OverridePropertyName("Recipes");
    }
}

internal static class TargetRules
{
    public const string Message = "Targets must hold 1 or 2 distinct supported languages.";

    public static bool AreValid(IReadOnlyList<TranslationLanguage> targets) =>
        targets.Count is >= 1 and <= 2
        && targets.All(target => target.IsSupported())
        && targets.Distinct().Count() == targets.Count;
}
