namespace FridgeFork.Application.Translation;

/// <summary>
/// Picks the stock photo that best shows each recipe's dish, from a short list of candidates per recipe (port; implemented
/// by <see cref="RecipePhotoPicker"/> over <c>IStructuredAiClient</c>: the primary model, with the one-shot fallback model).
/// <list type="bullet">
/// <item>One synchronous call covers up to <see cref="PhotoPickLimits.MaxBatchRecipes"/> recipes (a larger batch is sent in
/// consecutive calls of that size). An empty batch makes no call.</item>
/// <item>The answer is validated before it is returned. A returned <see cref="PhotoPick"/> is always usable: its
/// <c>Slug</c> is either null or one of that recipe's own candidates.</item>
/// <item><b>A recipe with no entry in the result was not decided</b> (the model skipped it, the answer for it was a
/// duplicate or unusable, or the request was rejected as invalid). The caller must treat a missing recipe as "retry later",
/// never as "no match". Only an entry with a null <c>Slug</c> means "no candidate shows this dish".</item>
/// <item>Throws <see cref="Ai.AiClientException"/> when the provider or transport fails after retries, when the answer is
/// cut off (Truncated), blocked, or does not parse: the caller leaves the whole batch undecided and tries it again in a
/// later cycle. <see cref="Ai.AiBudgetExceededException"/> propagates unchanged: no request was sent.</item>
/// </list>
/// </summary>
public interface IRecipePhotoPicker
{
    /// <summary>Picks one photo (or none) for each recipe in <paramref name="batch"/>. See <see cref="IRecipePhotoPicker"/> for the semantics of a missing result.</summary>
    Task<IReadOnlyList<PhotoPick>> PickAsync(
        IReadOnlyList<PhotoPickRequest> batch,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// One recipe to find a photo for. <c>RecipeRef</c> is the caller's correlation key (1-64 characters of
/// <c>A-Z a-z 0-9 _ . : -</c>, unique in the batch, e.g. the recipe id). <c>TitleEn</c> is the English recipe title.
/// <c>Course</c> (for example "Main", "Dessert") is only a hint and may be null. <c>Candidates</c> is the shortlist
/// (at most <see cref="PhotoPickLimits.MaxCandidates"/> are sent; a request with none is rejected and gets no result).
/// </summary>
public sealed record PhotoPickRequest(string RecipeRef, string TitleEn, string? Course, IReadOnlyList<PhotoCandidate> Candidates);

/// <summary>A stock photo candidate: its slug (the identifier the answer must use) and its title, derived from the slug (e.g. "pizza salami close up").</summary>
public sealed record PhotoCandidate(string Slug, string Title);

/// <summary>The decision for one recipe. <c>Slug</c> is one of the recipe's candidate slugs, or null when no candidate shows this dish.</summary>
public sealed record PhotoPick(string RecipeRef, string? Slug);

/// <summary>Size limits for photo picking.</summary>
public static class PhotoPickLimits
{
    /// <summary>Recipes per model call.</summary>
    public const int MaxBatchRecipes = 20;

    /// <summary>Candidates sent per recipe; the rest are ignored.</summary>
    public const int MaxCandidates = 10;

    public const int MaxTitleLength = TranslationLimits.MaxTitleLength;
    public const int MaxCandidateTitleLength = 200;
    public const int MaxSlugLength = 150;
    public const int MaxCourseLength = 40;
}
