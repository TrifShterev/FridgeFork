using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation;

/// <summary>
/// <see cref="ITranslationService"/> over <see cref="IStructuredAiClient"/>. Each call:
/// <list type="number">
/// <item>validates the batch structure, and throws ValidationException when it is wrong;</item>
/// <item>normalises each item and checks its input rules, so a rejected item is never sent;</item>
/// <item>makes one model call per target language (halving the batch if the answer is cut off);</item>
/// <item>validates every answer strictly.</item>
/// </list>
/// Stateless and thread-safe.
/// </summary>
public sealed class TranslationService(IStructuredAiClient client, TranslationGlossary glossary) : ITranslationService
{
    /// <summary>The output-token hint for a recipe batch (one target language).</summary>
    public const int RecipeMaxOutputTokens = 32_768;

    public const int ProductMaxOutputTokens = 16_384;

    private static readonly RecipeTranslationBatchRequestValidator RecipeRequestValidator = new();
    private static readonly ProductTranslationBatchRequestValidator ProductRequestValidator = new();

    public async Task<AiBatchResult<TranslatedRecipe>> TranslateRecipesAsync(
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RecipeRequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeTranslationSource>();
        foreach (var recipe in request.Recipes)
        {
            var normalized = recipe with { Text = AiInputRules.Normalize(recipe.Text) };
            var error = AiInputRules.CheckRecipe(normalized.Text);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.AddRange(request.Targets.Select(target =>
                    new AiItemFailure(recipe.Key, target, AiFailureReason.InputRejected, error)));
            }
        }

        var items = new List<TranslatedRecipe>();
        var usage = AiUsage.Zero;
        if (accepted.Count == 0)
        {
            return new AiBatchResult<TranslatedRecipe>(items, failures, usage);
        }

        foreach (var target in request.Targets)
        {
            var systemInstruction = TranslationPrompts.RecipeSystemInstruction(request.Source, target, glossary);
            var result = await AiBatchRunner.RunAsync<RecipeTranslationSource, RecipeTranslationOutputPayload, TranslatedRecipe>(
                client,
                accepted,
                recipe => recipe.Key,
                target,
                chunk => new AiJsonRequest(
                    AiTask.TranslateRecipes,
                    systemInstruction,
                    TranslationPrompts.RecipeUserContent(request.Source, target, chunk),
                    AiResponseSchemas.RecipeTranslation(chunk.Count),
                    RecipeMaxOutputTokens),
                (chunk, output) => TranslationOutputValidator.ValidateRecipes(chunk, output, target),
                cancellationToken);

            items.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<TranslatedRecipe>(items, failures, usage);
    }

    public async Task<AiBatchResult<TranslatedProduct>> TranslateProductsAsync(
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ProductRequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<ProductTranslationSource>();
        foreach (var product in request.Products)
        {
            var normalized = AiInputRules.Normalize(product);
            var error = AiInputRules.CheckProduct(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.AddRange(request.Targets.Select(target =>
                    new AiItemFailure(product.Key, target, AiFailureReason.InputRejected, error)));
            }
        }

        var items = new List<TranslatedProduct>();
        var usage = AiUsage.Zero;
        if (accepted.Count == 0)
        {
            return new AiBatchResult<TranslatedProduct>(items, failures, usage);
        }

        foreach (var target in request.Targets)
        {
            var systemInstruction = TranslationPrompts.ProductSystemInstruction(request.Source, target, glossary);
            var result = await AiBatchRunner.RunAsync<ProductTranslationSource, ProductTranslationOutputPayload, TranslatedProduct>(
                client,
                accepted,
                product => product.Key,
                target,
                chunk => new AiJsonRequest(
                    AiTask.TranslateProducts,
                    systemInstruction,
                    TranslationPrompts.ProductUserContent(request.Source, target, chunk),
                    AiResponseSchemas.ProductTranslation(chunk.Count),
                    ProductMaxOutputTokens),
                (chunk, output) => TranslationOutputValidator.ValidateProducts(chunk, output, target),
                cancellationToken);

            items.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<TranslatedProduct>(items, failures, usage);
    }
}

/// <summary><see cref="ICatalogueClassifier"/> over <see cref="IStructuredAiClient"/>, with the same pipeline as <see cref="TranslationService"/>.</summary>
public sealed class CatalogueClassifier(IStructuredAiClient client, TranslationGlossary glossary) : ICatalogueClassifier
{
    public const int RecipeMaxOutputTokens = 8_192;
    public const int ProductMaxOutputTokens = 16_384;

    private static readonly RecipeClassificationBatchValidator RecipeBatchValidator = new();
    private static readonly ProductClassificationBatchValidator ProductBatchValidator = new();
    private static readonly RecipeDietBatchValidator RecipeDietBatchValidator = new();

    public async Task<AiBatchResult<RecipeClassification>> ClassifyRecipesAsync(
        IReadOnlyList<RecipeClassificationInput> recipes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        await RecipeBatchValidator.ValidateAndThrowAsync(recipes, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeClassificationInput>();
        foreach (var recipe in recipes)
        {
            var normalized = AiInputRules.Normalize(recipe);
            var error = AiInputRules.CheckRecipeForClassification(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.Add(new AiItemFailure(recipe.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        if (accepted.Count == 0)
        {
            return new AiBatchResult<RecipeClassification>([], failures, AiUsage.Zero);
        }

        var systemInstruction = ClassificationPrompts.RecipeSystemInstruction();
        var result = await AiBatchRunner.RunAsync<RecipeClassificationInput, RecipeClassificationOutputPayload, RecipeClassification>(
            client,
            accepted,
            recipe => recipe.Key,
            language: null,
            chunk => new AiJsonRequest(
                AiTask.ClassifyRecipes,
                systemInstruction,
                ClassificationPrompts.RecipeUserContent(chunk),
                AiResponseSchemas.RecipeClassification(chunk.Count),
                RecipeMaxOutputTokens),
            ClassificationOutputValidator.ValidateRecipes,
            cancellationToken);

        return result with { Failures = [.. failures, .. result.Failures] };
    }

    public async Task<AiBatchResult<ProductClassification>> ClassifyProductsAsync(
        IReadOnlyList<ProductClassificationInput> products,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        await ProductBatchValidator.ValidateAndThrowAsync(products, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<ProductClassificationInput>();
        foreach (var product in products)
        {
            var normalized = AiInputRules.Normalize(product);
            var error = AiInputRules.CheckProductForClassification(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.Add(new AiItemFailure(product.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        if (accepted.Count == 0)
        {
            return new AiBatchResult<ProductClassification>([], failures, AiUsage.Zero);
        }

        var systemInstruction = ClassificationPrompts.ProductSystemInstruction(glossary);
        var result = await AiBatchRunner.RunAsync<ProductClassificationInput, ProductClassificationOutputPayload, ProductClassification>(
            client,
            accepted,
            product => product.Key,
            language: null,
            chunk => new AiJsonRequest(
                AiTask.ClassifyProducts,
                systemInstruction,
                ClassificationPrompts.ProductUserContent(chunk),
                AiResponseSchemas.ProductClassification(chunk.Count),
                ProductMaxOutputTokens),
            ClassificationOutputValidator.ValidateProducts,
            cancellationToken);

        return result with { Failures = [.. failures, .. result.Failures] };
    }

    public async Task<AiBatchResult<ProductDietClassification>> ClassifyProductDietsAsync(
        IReadOnlyList<ProductClassificationInput> products,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        await ProductBatchValidator.ValidateAndThrowAsync(products, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<ProductClassificationInput>();
        foreach (var product in products)
        {
            var normalized = AiInputRules.Normalize(product);
            var error = AiInputRules.CheckProductForClassification(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.Add(new AiItemFailure(product.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        if (accepted.Count == 0)
        {
            return new AiBatchResult<ProductDietClassification>([], failures, AiUsage.Zero);
        }

        var systemInstruction = ClassificationPrompts.ProductDietSystemInstruction();
        var result = await AiBatchRunner.RunAsync<ProductClassificationInput, ProductDietOutputPayload, ProductDietClassification>(
            client,
            accepted,
            product => product.Key,
            language: null,
            chunk => new AiJsonRequest(
                AiTask.ClassifyProductDiets,
                systemInstruction,
                ClassificationPrompts.ProductUserContent(chunk),
                AiResponseSchemas.ProductDiets(chunk.Count),
                ProductMaxOutputTokens),
            ClassificationOutputValidator.ValidateProductDiets,
            cancellationToken);

        return result with { Failures = [.. failures, .. result.Failures] };
    }

    public async Task<AiBatchResult<RecipeDietClassification>> ClassifyRecipeDietsAsync(
        IReadOnlyList<RecipeDietInput> recipes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        await RecipeDietBatchValidator.ValidateAndThrowAsync(recipes, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeDietInput>();
        foreach (var recipe in recipes)
        {
            var normalized = AiInputRules.Normalize(recipe);
            var error = AiInputRules.CheckRecipeForDiet(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.Add(new AiItemFailure(recipe.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        if (accepted.Count == 0)
        {
            return new AiBatchResult<RecipeDietClassification>([], failures, AiUsage.Zero);
        }

        var systemInstruction = ClassificationPrompts.RecipeDietSystemInstruction();
        var result = await AiBatchRunner.RunAsync<RecipeDietInput, RecipeDietOutputPayload, RecipeDietClassification>(
            client,
            accepted,
            recipe => recipe.Key,
            language: null,
            chunk => new AiJsonRequest(
                AiTask.ClassifyRecipeDiets,
                systemInstruction,
                ClassificationPrompts.RecipeDietUserContent(chunk),
                AiResponseSchemas.RecipeDiets(chunk.Count),
                RecipeMaxOutputTokens),
            ClassificationOutputValidator.ValidateRecipeDiets,
            cancellationToken);

        return result with { Failures = [.. failures, .. result.Failures] };
    }
}
