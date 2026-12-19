using FridgeFork.Application.Recipes;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// The independent second opinion on how many servings an AI-estimated recipe makes (docs/nutrition-plan.md section 5.6). It runs only
/// offline (the importer's <c>verify-servings</c> verb), never at request time.
/// <para>
/// <b>Independence is the point.</b> The original estimate came from Gemma, so this feature runs on <c>openai/gpt-6-luna-pro</c> and has no
/// fallback model at all: its two routes (<c>verify-recipe-servings</c> sync, <c>bulk-verify-servings</c> batch) are seeded without one, and
/// <c>AiCompatibilityChecker</c> refuses to assign one. A recipe the model cannot answer comes back as a failure and stays unverified until
/// the next run. The recipe's current servings value is never part of <see cref="RecipeServingsInput"/>, so the model cannot just agree with it.
/// </para>
/// <para>
/// Two paths, one prompt and one validator. <see cref="VerifyAsync"/> is synchronous (chunks of <see cref="RecipeServingsLimits.ChunkSize"/>
/// recipes; use it for retries). <see cref="SubmitAsync"/> / <see cref="PollAsync"/> / <see cref="DeleteBatchAsync"/> use the provider batch API,
/// resumable from the batch id alone: poll with <b>the same request</b>, delete after the results are stored.
/// </para>
/// Recipe keys are opaque strings (1-64 characters of A-Z a-z 0-9 _ . : -). Batch-level mistakes throw <c>FluentValidation.ValidationException</c>;
/// provider failures throw <see cref="Ai.AiClientException"/>.
/// </summary>
public interface IRecipeServingsVerifier
{
    Task<AiBatchResult<RecipeServingsVerdict>> VerifyAsync(
        IReadOnlyList<RecipeServingsInput> recipes,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationTicket> SubmitAsync(RecipeServingsBatchRequest request, CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<RecipeServingsVerdict>> PollAsync(
        string batchId,
        RecipeServingsBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>
/// One recipe to check, as data for the model. <c>IngredientLines</c> are the original English lines with their US amounts (1 to 60, at most
/// 300 characters each); <c>Steps</c> are cut to the first <see cref="RecipeStructuringLimits.MaxStepsSent"/> steps of at most
/// <see cref="RecipeStructuringLimits.MaxStepCharactersSent"/> characters. <c>TotalKcal</c> and <c>TotalMassGrams</c> are the optional hints
/// from the nutrition calculation (the whole recipe's energy and ingredient mass); null when the recipe's nutrition is Unavailable.
/// There is deliberately no field for the current servings.
/// </summary>
public sealed record RecipeServingsInput(
    string Key,
    string Title,
    string? Course,
    string? Cuisine,
    IReadOnlyList<string> IngredientLines,
    IReadOnlyList<string> Steps,
    int? TotalKcal = null,
    int? TotalMassGrams = null);

/// <summary>The recipes of one batch submission (1 to <see cref="RecipeServingsLimits.MaxRecipesPerBatch"/>).</summary>
public sealed record RecipeServingsBatchRequest(IReadOnlyList<RecipeServingsInput> Recipes);

/// <summary>
/// A validated answer. <c>Servings</c> is a whole number from <see cref="RecipeServingsLimits.MinServings"/> to
/// <see cref="RecipeServingsLimits.MaxServings"/>. <c>Evidence</c> is <see cref="RecipeServingsVocabulary.Explicit"/> (the text states the
/// yield), <see cref="RecipeServingsVocabulary.Quantities"/> (derived from the amounts) or <see cref="RecipeServingsVocabulary.Typical"/> (a
/// typical portion count for this kind of dish). <c>Confidence</c> is high or low. <c>Reason</c> is plain text of at most
/// <see cref="RecipeServingsLimits.MaxReasonLength"/> characters, for the report only.
/// </summary>
public sealed record RecipeServingsVerdict(string Key, int Servings, string Evidence, string Confidence, string Reason);

public static class RecipeServingsVocabulary
{
    public const string Explicit = "explicit";
    public const string Quantities = "quantities";
    public const string Typical = "typical";
    public const string High = "high";
    public const string Low = "low";

    public static IReadOnlyList<string> Evidences { get; } = [Explicit, Quantities, Typical];

    public static IReadOnlyList<string> Confidences { get; } = [High, Low];
}

public static class RecipeServingsLimits
{
    public const int MinServings = ServingsScaler.MinServings;

    public const int MaxServings = ServingsScaler.MaxServings;

    /// <summary>Recipes per model call and per provider batch request (the plan: 25, the same as structuring).</summary>
    public const int ChunkSize = RecipeStructuringLimits.MaxBatchRecipes;

    public const int MaxRecipesPerBatch = 5_000;

    public const int MaxLabelLength = 40;

    public const int MaxReasonLength = 200;

    /// <summary>Answers are tiny (one short object per recipe).</summary>
    public const int MaxOutputTokens = 8_192;
}
