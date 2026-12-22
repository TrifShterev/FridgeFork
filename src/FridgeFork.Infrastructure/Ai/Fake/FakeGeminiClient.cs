using System.Text.RegularExpressions;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Application.Vision;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// The default <see cref="IStructuredAiClient"/>. It is deterministic and offline: no network, no key, no cost.
/// Its answers are schema-valid and derived only from the request, so the same request always gets the same answer:
/// <list type="bullet">
/// <item>Translations prefix every non-empty field with the target code, e.g. <c>[en] Шопска салата</c>.
/// Empty descriptions stay empty. Item counts and order are kept.</item>
/// <item>Recipe classification uses keyword rules on title, category and ingredients (see <see cref="FakeClassificationRules"/>).</item>
/// <item>Product classification uses the glossary's ingredient categories and falls back to Pantry, not a staple.</item>
/// <item>Usage is an estimate of characters / 4 per side, with Calls = 1.</item>
/// </list>
/// This lets the importer dry-run map, classify, translate and load end to end, and lets tests and CI run with zero real calls.
/// </summary>
public sealed partial class FakeGeminiClient(
    TranslationGlossary glossary,
    ILogger<FakeGeminiClient> logger,
    IOptions<AiOptions>? options = null,
    IAiRouteProvider? routeProvider = null,
    AiUsageSink? usageSink = null,
    TimeProvider? timeProvider = null) : IStructuredAiClient
{
    private readonly IAiRouteProvider _routes = routeProvider ?? new StaticAiRouteProvider(options ?? Microsoft.Extensions.Options.Options.Create(new AiOptions()));
    private readonly AiUsageSink _usage = usageSink ?? AiUsageSink.None;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private int _callCount;
    private int _fallbackCallCount;
    private string? _lastServedModel;
    private FakePrimaryFailure? _primaryFailure;
    private IReadOnlyCollection<string>? _photoPickBadSlugRefs;
    private readonly List<AiModelTier> _tiers = [];

    /// <summary>The number of calls served so far (for tests).</summary>
    public int CallCount => Volatile.Read(ref _callCount);

    /// <summary>The number of calls answered by the fallback model after a simulated primary failure (for tests).</summary>
    public int FallbackCallCount => Volatile.Read(ref _fallbackCallCount);

    /// <summary>The model name the last call was "served" by (for tests).</summary>
    public string? LastServedModel => Volatile.Read(ref _lastServedModel);

    /// <summary>
    /// Simulates a failing primary model, so the one-shot fallback path runs offline. Starts from <c>Ai:Fake:PrimaryFailure</c>
    /// (None by default) and can be changed at run time. It only has an effect for a task whose primary and fallback models differ.
    /// </summary>
    public FakePrimaryFailure PrimaryFailure
    {
        get => _primaryFailure ?? options?.Value.Fake?.PrimaryFailure ?? FakePrimaryFailure.None;
        set => _primaryFailure = value;
    }

    /// <summary>The recipe references that get an out-of-list slug with <see cref="FakePrimaryFailure.OutOfListPhotoSlug"/>; empty means every recipe. Starts from <c>Ai:Fake:PhotoPickBadSlugRefs</c>.</summary>
    public IReadOnlyCollection<string> PhotoPickBadSlugRefs
    {
        get => _photoPickBadSlugRefs ?? (IReadOnlyCollection<string>?)options?.Value.Fake?.PhotoPickBadSlugRefs.ToArray() ?? [];
        set => _photoPickBadSlugRefs = value;
    }

    /// <summary>The model tier each request asked for, in call order (for tests). Batch-path calls are not listed.</summary>
    public IReadOnlyList<AiModelTier> RequestedTiers
    {
        get
        {
            lock (_tiers)
            {
                return [.. _tiers];
            }
        }
    }

    /// <summary>The tier the last request asked for, or null before the first call (for tests).</summary>
    public AiModelTier? LastRequestedTier
    {
        get
        {
            lock (_tiers)
            {
                return _tiers.Count == 0 ? null : _tiers[^1];
            }
        }
    }

    public async Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_tiers)
        {
            _tiers.Add(request.Tier);
        }

        // A model test: exactly the given model, no fallback. The feature may be switched off, the kill switch still applies.
        if (request.Tier == AiModelTier.Test)
        {
            var forced = request.ModelOverride ?? throw new ArgumentException("A test request needs a ModelOverride.", nameof(request));
            var testRoute = forced.FeatureKey is { } key
                ? await _routes.GetRouteAsync(key, cancellationToken)
                : await _routes.GetRouteAsync(request.Task, cancellationToken);
            await EnsureAvailableAsync(testRoute, AiCallTier.Test, requireEnabled: false);
            return await ServeRecordedAsync(
                request,
                testRoute,
                new AiRouteModel(null, forced.Slug, forced.SendsTemperature, forced.DisableReasoning),
                forced.Slug,
                hasFallback: false,
                AiCallTier.Test);
        }

        var route = await _routes.GetRouteAsync(request.Task, cancellationToken);
        await EnsureAvailableAsync(route, AiCallTier.Primary, requireEnabled: true);
        var primary = route.Primary.Slug;
        var fallback = route.Fallback;

        // Asked for the fallback model directly: one call, nothing before it and no further fallback.
        if (request.Tier == AiModelTier.Fallback)
        {
            if (fallback is null)
            {
                throw new AiFallbackUnavailableException("No fallback model is configured for this task.");
            }

            return (await ServeRecordedAsync(request, route, fallback, primary, hasFallback: true, AiCallTier.Fallback)) with { FromFallback = true };
        }

        return await AiModelFallback.RunAsync(
            logger,
            request.Task,
            primary,
            fallback?.Slug,
            request.ResponseSchema,
            (model, _) => string.Equals(model, primary, StringComparison.OrdinalIgnoreCase)
                ? ServeRecordedAsync(request, route, route.Primary, primary, fallback is not null, AiCallTier.Primary)
                : ServeRecordedAsync(request, route, fallback!, primary, hasFallback: true, AiCallTier.Fallback),
            cancellationToken);
    }

    /// <summary>
    /// Answers a request as the batch route's fallback model would, without trying the primary model (the fake batch client uses
    /// it after a simulated batch failure). The request keeps its own task's synchronous parameters; the model is the batch fallback.
    /// </summary>
    public async Task<AiJsonResponse> GenerateOnFallbackAsync(AiJsonRequest request, AiRoute batchRoute, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(batchRoute);
        cancellationToken.ThrowIfCancellationRequested();
        var fallback = batchRoute.Fallback ?? throw new AiFallbackUnavailableException("No fallback model is configured for this batch.");
        return await ServeRecordedAsync(request, batchRoute, fallback, batchRoute.Primary.Slug, hasFallback: true, AiCallTier.Fallback);
    }

    /// <summary>Answers a request as the batch route's primary (batch) model would. The batch client records one aggregated row itself, so none is recorded here.</summary>
    public Task<AiJsonResponse> GenerateOnBatchPrimaryAsync(AiJsonRequest request, AiRoute batchRoute, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(batchRoute);
        cancellationToken.ThrowIfCancellationRequested();
        return ServeRecordedAsync(request, batchRoute, batchRoute.Primary, batchRoute.Primary.Slug, hasFallback: batchRoute.Fallback is not null, AiCallTier.Primary, record: false);
    }

    /// <summary>The route provider this client resolves models from (the fake batch client shares it).</summary>
    internal IAiRouteProvider Routes => _routes;

    /// <summary>The usage sink of this client (the fake batch client shares it).</summary>
    internal AiUsageSink Usage => _usage;

    /// <summary>The same with the fallback model of the request task's own route (kept for callers that have no batch route).</summary>
    public async Task<AiJsonResponse> GenerateOnFallbackAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var route = await _routes.GetRouteAsync(request.Task, cancellationToken);
        var fallback = route.Fallback ?? throw new AiFallbackUnavailableException("No fallback model is configured for this task.");
        return await ServeRecordedAsync(request, route, fallback, route.Primary.Slug, hasFallback: true, AiCallTier.Fallback);
    }

    private async Task EnsureAvailableAsync(AiRoute route, AiCallTier tier, bool requireEnabled)
    {
        if (route.AiEnabled && (route.Enabled || !requireEnabled))
        {
            return;
        }

        await _usage.RecordAsync(new AiCallRecord(
            _time.GetUtcNow(), route.FeatureKey, route.Mode, tier, route.Primary.Slug, null, AiCallOutcome.Disabled,
            null, 0, 0, 0, 0, 0m, false, 0, null, 1, _usage.Source));
        throw new AiFeatureUnavailableException(
            route.AiEnabled
                ? $"The AI feature '{route.FeatureKey}' is switched off."
                : "AI is switched off (the global AI kill switch).")
        {
            FeatureKey = route.AiEnabled ? route.FeatureKey : null,
        };
    }

    /// <summary>Serves one request on <paramref name="model"/> and records it as a usage row (best effort), like the real client does.</summary>
    private async Task<AiJsonResponse> ServeRecordedAsync(
        AiJsonRequest request,
        AiRoute route,
        AiRouteModel model,
        string primary,
        bool hasFallback,
        AiCallTier tier,
        bool record = true)
    {
        var mode = tier == AiCallTier.Test ? AiExecutionMode.Sync : route.Mode;
        try
        {
            var response = Serve(request, model.Slug, primary, hasFallback);
            if (!record)
            {
                return response;
            }

            await _usage.RecordAsync(new AiCallRecord(
                _time.GetUtcNow(), route.FeatureKey, mode, tier, model.Slug, model.Slug, AiUsageSink.OutcomeOf(response, request.ResponseSchema),
                null, (int)Math.Min(int.MaxValue, response.Usage.InputTokens), (int)Math.Min(int.MaxValue, response.Usage.OutputTokens), 0, 0,
                0m, false, 0, null, 1, _usage.Source));
            return response;
        }
        catch (AiClientException ex) when (record)
        {
            await _usage.RecordAsync(new AiCallRecord(
                _time.GetUtcNow(), route.FeatureKey, mode, tier, model.Slug, null, AiUsageSink.OutcomeOf(ex),
                ex.StatusCode, 0, 0, 0, 0, 0m, false, 0, null, 1, _usage.Source));
            throw;
        }
    }

    private AiJsonResponse Serve(AiJsonRequest request, string model, string primary, bool hasFallback) =>
        ServeCore(request, model, primary, hasFallback) with { Model = model };

    private AiJsonResponse ServeCore(AiJsonRequest request, string model, string primary, bool hasFallback)
    {
        Volatile.Write(ref _lastServedModel, model);
        var isPrimary = string.Equals(model, primary, StringComparison.OrdinalIgnoreCase);
        if (!isPrimary)
        {
            Interlocked.Increment(ref _fallbackCallCount);
        }

        if (isPrimary && hasFallback)
        {
            switch (PrimaryFailure)
            {
                case FakePrimaryFailure.ProviderError:
                    throw new AiClientException($"Simulated failure of primary model {primary}.") { StatusCode = 404 };
                case FakePrimaryFailure.InvalidOutput:
                    return new AiJsonResponse("{}", AiFinishReason.Completed, new AiUsage(1, EstimateTokens(request.UserContent), 1));
                case FakePrimaryFailure.Truncated:
                    return new AiJsonResponse("{\"picks\":[", AiFinishReason.Truncated, new AiUsage(1, EstimateTokens(request.UserContent), 1));
                case FakePrimaryFailure.OutOfListPhotoSlug when request.Task == AiTask.PickRecipePhoto:
                    return Answer(request, PhotoPickBadSlugRefs);
            }
        }

        return Answer(request);
    }

    /// <summary>The slug the fake primary model returns for a recipe it gets wrong: valid text, but in nobody's candidate list.</summary>
    public const string OutOfListSlug = "fake-out-of-list-slug";

    private AiJsonResponse Answer(AiJsonRequest request, IReadOnlyCollection<string>? badPhotoSlugRefs = null)
    {
        var json = request.Task switch
        {
            AiTask.TranslateRecipes => TranslateRecipes(request.UserContent),
            AiTask.TranslateUserRecipe => TranslateUserRecipe(request.UserContent),
            AiTask.TranslateProducts => TranslateProducts(request.UserContent),
            AiTask.ClassifyRecipes => ClassifyRecipes(request.UserContent),
            AiTask.ClassifyProducts => ClassifyProducts(request.UserContent),
            AiTask.ClassifyProductDiets => ClassifyProductDiets(request.UserContent),
            AiTask.ClassifyRecipeDiets => ClassifyRecipeDiets(request.UserContent),
            AiTask.PickRecipePhoto => PickRecipePhotos(request.UserContent, badPhotoSlugRefs),
            AiTask.StructureRecipes => StructureRecipes(request.UserContent),
            AiTask.DetectFridgeProducts => DetectFridgeProducts(request),
            AiTask.DraftShopHints => DraftShopHints(request.UserContent),
            AiTask.DraftProductAllergens => DraftProductAllergens(request.UserContent),
            AiTask.MatchProductNutrition => MatchProductNutrition(request.UserContent),
            AiTask.VerifyRecipeServings => VerifyRecipeServings(request.UserContent),
            AiTask.ClassifyDishTypes => ClassifyDishTypes(request.UserContent),
            AiTask.ClassifyYieldGroups => ClassifyYieldGroups(request.UserContent),
            _ => throw new NotSupportedException($"The fake AI client does not support {request.Task}."),
        };

        Interlocked.Increment(ref _callCount);
        var usage = new AiUsage(
            1,
            EstimateTokens(request.SystemInstruction) + EstimateTokens(request.UserContent),
            EstimateTokens(json));
        LogFakeCall(logger, request.Task, usage.InputTokens, usage.OutputTokens);
        return new AiJsonResponse(json, AiFinishReason.Completed, usage);
    }

    /// <summary>The fake translation of one field: <c>[xx] text</c>, or the text unchanged when it is empty.</summary>
    public static string Tag(string targetLanguage, string text) =>
        string.IsNullOrWhiteSpace(text) ? text : $"[{targetLanguage}] {text}";

    private static string TranslateRecipes(string userContent)
    {
        var input = AiJson.Deserialize<RecipeTranslationInputPayload>(userContent);
        var target = input.TargetLanguage;
        return AiJson.Serialize(new RecipeTranslationOutputPayload(
            input.Recipes.Select(recipe => new RecipeTextPayload(
                recipe.Key,
                Tag(target, recipe.Title),
                Tag(target, recipe.Description),
                recipe.Ingredients.Select(name => Tag(target, name)).ToArray(),
                recipe.Steps.Select(step => Tag(target, step)).ToArray())).ToArray()));
    }

    /// <summary>
    /// Language detection plus translation of one user recipe, offline. The detected language is the code in a
    /// <c>[lang:xx]</c> marker in the title (two letters, any case), otherwise the UI language of the request. For bg, en
    /// and fi, the answer holds a tagged translation (see <see cref="Tag"/>) for each of the two other languages; for
    /// any other code it holds none. A title containing <c>Ai:Fake:FailTitlesContaining</c> (default
    /// <c>[fail-translation]</c>) fails with a provider error, on every model, so the fallback cannot rescue it.
    /// </summary>
    private string TranslateUserRecipe(string userContent)
    {
        var input = AiJson.Deserialize<UserRecipeInputPayload>(userContent);

        var failMarker = options?.Value.Fake?.FailTitlesContaining;
        if (!string.IsNullOrWhiteSpace(failMarker) && input.Title.Contains(failMarker, StringComparison.OrdinalIgnoreCase))
        {
            throw new AiClientException($"Simulated failure: the recipe title contains '{failMarker}'.") { StatusCode = 500 };
        }

        var marker = LanguageMarker().Match(input.Title);
        var detected = marker.Success ? marker.Groups[1].Value.ToLowerInvariant() : input.UiLanguage;
        var translations = TranslationLanguages.TryParseIsoCode(detected, out var source)
            ? source.OtherLanguages().Select(target =>
            {
                var code = target.ToIsoCode();
                return new UserRecipeLanguagePayload(
                    code,
                    Tag(code, input.Title),
                    Tag(code, input.Description),
                    input.IngredientNotes.Select(note => Tag(code, note.Note)).ToArray(),
                    input.Steps.Select(step => Tag(code, step)).ToArray());
            }).ToArray()
            : [];
        return AiJson.Serialize(new UserRecipeOutputPayload(detected, translations));
    }

    [GeneratedRegex(@"\[lang:([A-Za-z]{2})\]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LanguageMarker();

    private static string TranslateProducts(string userContent)
    {
        var input = AiJson.Deserialize<ProductTranslationInputPayload>(userContent);
        var target = input.TargetLanguage;
        return AiJson.Serialize(new ProductTranslationOutputPayload(
            input.Products.Select(product => new ProductTextPayload(
                product.Key,
                Tag(target, product.Name),
                product.Synonyms.Select(synonym => Tag(target, synonym)).ToArray())).ToArray()));
    }

    private static string ClassifyRecipes(string userContent)
    {
        var input = AiJson.Deserialize<RecipeClassificationInputPayload>(userContent);
        return AiJson.Serialize(new RecipeClassificationOutputPayload(
            input.Recipes.Select(recipe => new RecipeClassificationResultPayload(
                recipe.Key,
                FakeClassificationRules.Course(recipe.Title, recipe.SourceCategory),
                FakeClassificationRules.Cuisine(recipe.Title, recipe.Description, recipe.Ingredients),
                FakeClassificationRules.Difficulty(recipe.StepCount, recipe.Ingredients.Count, recipe.Minutes))).ToArray()));
    }

    private string ClassifyProducts(string userContent)
    {
        var input = AiJson.Deserialize<ProductClassificationInputPayload>(userContent);
        return AiJson.Serialize(new ProductClassificationOutputPayload(
            input.Products.Select(product =>
            {
                var (category, staple) = FakeClassificationRules.Product(product.Name, glossary);
                return new ProductClassificationResultPayload(product.Key, category, staple);
            }).ToArray()));
    }

    /// <summary>Recipe structuring, offline: a naive parse of the ingredient lines plus keyword rules (see <see cref="FakeStructuringRules"/>).</summary>
    private static string StructureRecipes(string userContent)
    {
        var input = AiJson.Deserialize<RecipeStructureInputPayload>(userContent);
        return AiJson.Serialize(new RecipeStructureOutputPayload(input.Recipes.Select(FakeStructuringRules.Structure).ToArray()));
    }

    /// <summary>Shop-hint drafting, offline: see <see cref="FakeShopHintRules"/>. Echoes exactly the keys it was sent, in order.</summary>
    private static string DraftShopHints(string userContent)
    {
        var input = AiJson.Deserialize<FridgeFork.Application.Translation.ShopHints.ShopHintInputPayload>(userContent);
        var target = TranslationLanguages.ParseIsoCode(input.TargetLanguage);
        return AiJson.Serialize(new FridgeFork.Application.Translation.ShopHints.ShopHintOutputPayload(
            input.Products.Select(product =>
            {
                var (term, amount, unit, confidence) = FakeShopHintRules.Draft(
                    target, product.Category, product.IsPantryStaple, product.Bg.Name, product.En.Name, product.Fi.Name);
                return new FridgeFork.Application.Translation.ShopHints.ShopHintResultPayload(product.Key, term, amount, unit, confidence);
            }).ToArray()));
    }

    /// <summary>Allergen drafting, offline: see <see cref="FakeAllergenRules"/>. Echoes exactly the keys it was sent, in order.</summary>
    private static string DraftProductAllergens(string userContent)
    {
        var input = AiJson.Deserialize<FridgeFork.Application.Translation.Allergens.ProductAllergenInputPayload>(userContent);
        return AiJson.Serialize(new FridgeFork.Application.Translation.Allergens.ProductAllergenOutputPayload(
            input.Products.Select(product => FakeAllergenRules.Draft(product.Key, product.Name, product.EnglishName)).ToArray()));
    }

    /// <summary>Nutrition matching, offline: see <see cref="FakeNutritionMatchRules"/>. Echoes exactly the keys it was sent, in order, and only offered candidate keys.</summary>
    private static string MatchProductNutrition(string userContent)
    {
        var input = AiJson.Deserialize<FridgeFork.Application.Translation.Nutrition.ProductNutritionInputPayload>(userContent);
        return AiJson.Serialize(new FridgeFork.Application.Translation.Nutrition.ProductNutritionOutputPayload(
            input.Products.Select(FakeNutritionMatchRules.Match).ToArray()));
    }

    /// <summary>Servings verification, offline: see <see cref="FakeServingsRules"/>. Echoes exactly the keys it was sent, in order.</summary>
    private static string VerifyRecipeServings(string userContent)
    {
        var input = AiJson.Deserialize<FridgeFork.Application.Translation.Nutrition.RecipeServingsInputPayload>(userContent);
        return AiJson.Serialize(new FridgeFork.Application.Translation.Nutrition.RecipeServingsOutputPayload(
            input.Recipes.Select(FakeServingsRules.Verify).ToArray()));
    }

    /// <summary>Dish types, offline: see <see cref="FakeDishTypeRules"/>. Echoes exactly the keys it was sent, in order.</summary>
    private static string ClassifyDishTypes(string userContent)
    {
        var input = AiJson.Deserialize<FridgeFork.Application.Translation.Nutrition.DishTypeInputPayload>(userContent);
        return AiJson.Serialize(new FridgeFork.Application.Translation.Nutrition.DishTypeOutputPayload(
            input.Recipes.Select(FakeDishTypeRules.Classify).ToArray()));
    }

    /// <summary>Yield groups, offline: see <see cref="FakeYieldGroupRules"/>. Echoes exactly the keys it was sent, in order.</summary>
    private static string ClassifyYieldGroups(string userContent)
    {
        var input = AiJson.Deserialize<FridgeFork.Application.Translation.Nutrition.YieldGroupInputPayload>(userContent);
        return AiJson.Serialize(new FridgeFork.Application.Translation.Nutrition.YieldGroupOutputPayload(
            input.Products.Select(FakeYieldGroupRules.Classify).ToArray()));
    }

    private static string ClassifyProductDiets(string userContent)
    {
        var input = AiJson.Deserialize<ProductClassificationInputPayload>(userContent);
        return AiJson.Serialize(new ProductDietOutputPayload(
            input.Products.Select(product =>
                new ProductDietResultPayload(product.Key, FakeClassificationRules.ProductDietTraits(product.Name))).ToArray()));
    }

    private static string ClassifyRecipeDiets(string userContent)
    {
        var input = AiJson.Deserialize<RecipeDietInputPayload>(userContent);
        return AiJson.Serialize(new RecipeDietOutputPayload(
            input.Recipes.Select(recipe =>
                new RecipeDietResultPayload(recipe.Key, FakeClassificationRules.IsMediterranean(recipe.Title, recipe.Ingredients))).ToArray()));
    }

    /// <summary>
    /// Photo picking, offline: the FIRST candidate of every recipe (an empty slug, meaning none, for a recipe without
    /// candidates). With <paramref name="badSlugRefs"/> set (the simulated primary failure), those recipes (all of them
    /// when the collection is empty) get <see cref="OutOfListSlug"/> instead.
    /// </summary>
    private static string PickRecipePhotos(string userContent, IReadOnlyCollection<string>? badSlugRefs)
    {
        var input = AiJson.Deserialize<RecipePhotoInputPayload>(userContent);
        return AiJson.Serialize(new RecipePhotoOutputPayload(
            input.Recipes.Select(recipe =>
            {
                var bad = badSlugRefs is not null && (badSlugRefs.Count == 0 || badSlugRefs.Contains(recipe.RecipeRef));
                var slug = bad ? OutOfListSlug : recipe.Candidates.Count > 0 ? recipe.Candidates[0].Slug : string.Empty;
                return new RecipePhotoPickPayload(recipe.RecipeRef, slug);
            }).ToArray()));
    }

    /// <summary>Fallback trigger: an image whose size cannot be read as JPEG/PNG is "not food" when smaller than this many bytes.</summary>
    public const int TinyImageBytes = 1024;

    /// <summary>Primary trigger: an image whose longest side is below this many pixels is "not food" (so a 1x1 JPEG is, a 64x64 one is not).</summary>
    public const int TinyImageDimension = 32;

    /// <summary>
    /// Fridge vision, offline: five fixed items (milk, egg, cherry tomato, cheddar cheese and a misspelled "yoghurt"), or an
    /// empty list with photo_issue no_food_visible. "Tiny" means: no image, or every image has a longest side under
    /// <see cref="TinyImageDimension"/> px (read from the JPEG SOF or PNG IHDR header), or, when the header is unreadable,
    /// is under <see cref="TinyImageBytes"/> bytes. File size does not matter for a readable JPEG/PNG.
    /// With <c>Ai:Fake:VisionFailure=Both</c> every vision call fails on both tiers.
    /// </summary>
    private string DetectFridgeProducts(AiJsonRequest request)
    {
        if (options?.Value.Fake?.VisionFailure == FakeVisionFailure.Both)
        {
            throw new AiClientException("Simulated failure of both vision models.") { StatusCode = 503 };
        }

        var tiny = request.Images is not { Count: > 0 } images || images.All(image => IsTiny(image.Bytes.Span));
        if (tiny)
        {
            return AiJson.Serialize(new VisionOutputPayload([], "no_food_visible"));
        }

        return AiJson.Serialize(new VisionOutputPayload(
            [
                new VisionItemPayload("milk", "dairy_and_eggs", "high", "item_visible", 0),
                new VisionItemPayload("egg", "dairy_and_eggs", "high", "item_visible", 6),
                new VisionItemPayload("cherry tomato", "vegetables", "medium", "partly_hidden", 0),
                new VisionItemPayload("cheddar cheese", "dairy_and_eggs", "low", "packaging_only", 0),
                new VisionItemPayload("yoghurt", "dairy_and_eggs", "medium", "label_readable", 0),
            ],
            "none"));
    }

    private static bool IsTiny(ReadOnlySpan<byte> b)
    {
        // PNG: signature, then IHDR width/height as big-endian ints at offsets 16 and 20.
        if (b.Length >= 24 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
        {
            var w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
            var h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
            return Math.Max(w, h) < TinyImageDimension;
        }

        // JPEG: walk the segments to the first SOFn marker (height then width, big-endian 16-bit).
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF)
                {
                    i++;
                    continue;
                }

                var marker = b[i + 1];
                if (marker == 0xFF)
                {
                    i++;
                    continue;
                }

                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                {
                    var h = (b[i + 5] << 8) | b[i + 6];
                    var w = (b[i + 7] << 8) | b[i + 8];
                    return Math.Max(w, h) < TinyImageDimension;
                }

                if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
                {
                    i += 2;
                    continue;
                }

                i += 2 + ((b[i + 2] << 8) | b[i + 3]);
            }
        }

        return b.Length < TinyImageBytes;
    }

    private static long EstimateTokens(string text) => (text.Length + 3) / 4;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fake AI {Task} call (offline, no cost): ~{InputTokens} input and ~{OutputTokens} output tokens (estimated)")]
    private static partial void LogFakeCall(ILogger logger, AiTask task, long inputTokens, long outputTokens);
}
