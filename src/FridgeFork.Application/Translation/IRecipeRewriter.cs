namespace FridgeFork.Application.Translation;

/// <summary>
/// Rewrites Bulgarian recipe text in new Bulgarian wording (BG to BG), so the original source text is never stored
/// (port; implemented by <see cref="RecipeRewriter"/> over the AI client registered by <c>AddAi()</c>).
/// The importer rewrites the catalogue first, stores the rewritten text as the <c>Source</c> translation, then
/// translates EN and FI from that rewritten text with <see cref="ITranslationService"/>.
/// <para>
/// Quantities, units, temperatures and times are facts and are kept exactly: the validator rejects an answer in
/// which any number of a source step is missing from the matching rewritten step, and an answer that is too close to
/// the source wording. Both come back as <see cref="AiFailureReason.InvalidOutput"/>.
/// </para>
/// <para>
/// Error behaviour is the same as <see cref="ITranslationService"/>: batch-level mistakes (empty batch, more
/// than 50 recipes, duplicate or malformed keys, more than 40,000 source characters) throw
/// <c>FluentValidation.ValidationException</c> (a null list throws <see cref="ArgumentNullException"/>); item-level problems never throw and come back as
/// <see cref="AiItemFailure"/> (with <c>Language</c> null); provider failures throw <see cref="Ai.AiClientException"/>.
/// </para>
/// </summary>
public interface IRecipeRewriter
{
    Task<AiBatchResult<RewrittenRecipe>> RewriteRecipesAsync(
        IReadOnlyList<RecipeRewriteSource> recipes,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A recipe to rewrite. <c>Key</c> follows the same rules as <see cref="RecipeTranslationSource.Key"/>.
/// <c>IngredientNames</c> are context only for the model: they are never rewritten and never returned.
/// </summary>
public sealed record RecipeRewriteSource(
    string Key,
    string Title,
    string? Description,
    IReadOnlyList<string> IngredientNames,
    IReadOnlyList<string> Steps);

/// <summary>
/// The rewritten text. <c>Steps</c> has exactly as many items as the source (same order); <c>Description</c> is null
/// exactly when the source description was null or empty. Store it as the Source (BG) translation.
/// </summary>
public sealed record RewrittenRecipe(string Key, string Title, string? Description, IReadOnlyList<string> Steps);
