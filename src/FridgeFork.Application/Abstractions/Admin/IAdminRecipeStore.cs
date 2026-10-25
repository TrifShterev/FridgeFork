using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// The admin recipe-review page (<c>GET /admin/recipes/{id}</c>, <c>PUT /admin/recipes/{id}/translations/{lang}</c>,
/// <c>PATCH /admin/recipes/{id}</c>, Wave 2.2). Implemented by domain-data, registered <b>scoped</b> by
/// <c>AddPersistence()</c>. Catalogue recipes only: other origins behave as not found.
/// </summary>
public interface IAdminRecipeStore
{
    /// <summary>Returns the recipe with all three languages, or null when it does not exist or is not a catalogue recipe.</summary>
    Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves an edited EN or FI translation, in one transaction, and returns the new <c>RowVersion</c>.
    /// <list type="bullet">
    /// <item>Throws <see cref="EntityNotFoundException"/> when the recipe or its translation in that language does not exist.</item>
    /// <item>Throws <see cref="ConcurrencyConflictException"/> when the stored RowVersion differs from
    /// <see cref="TranslationEdit.ExpectedRowVersion"/> (map <c>DbUpdateConcurrencyException</c>; RowVersion is the
    /// concurrency token). Nothing is saved.</item>
    /// <item>Replaces Title and Description; replaces the text of each step by <see cref="RecipeStep.Order"/>
    /// (steps are not added or removed here); upserts or deletes ingredient-note rows (null or blank = delete);
    /// updates the product names given (same language).</item>
    /// <item>When <see cref="TranslationEdit.Approve"/> is true: Status = Reviewed, ReviewedBy = actor,
    /// ReviewedAt = now, ApprovalBatchId = null, plus the same product-name and classification side effects as
    /// <see cref="ITranslationApprovalStore.ApproveAsync"/>. When false the status is left unchanged.</item>
    /// <item>Appends an audit row: <see cref="AuditActions.TranslationEdit"/> (or
    /// <see cref="AuditActions.TranslationsApprove"/> when approving), TargetType "Recipe", TargetId = recipe id,
    /// DetailsJson { lang, approved }.</item>
    /// </list>
    /// </summary>
    Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken);

    /// <summary>
    /// Sets Course and Cuisine and marks the classification Confirmed, in one transaction with an audit row
    /// (<see cref="AuditActions.RecipeClassify"/>, TargetType "Recipe"). Throws <see cref="EntityNotFoundException"/>
    /// for an unknown or non-catalogue recipe.
    /// </summary>
    Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken);
}

/// <summary>A catalogue recipe with every language, for review.</summary>
public sealed record AdminRecipeRecord(
    Guid Id,
    string Slug,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    string? SourceCategory,
    string? SourceUrl,
    int Minutes,
    int BaseServings,
    IReadOnlyList<AdminRecipeTranslation> Translations,
    IReadOnlyList<AdminRecipeIngredient> Ingredients,
    IReadOnlyList<AdminRecipeStep> Steps);

/// <summary>
/// Title, description and review state of one language (bg, en, fi as present). <c>RowVersion</c> is the SQL
/// rowversion (8 bytes), exposed as the ETag for <c>If-Match</c>.
/// </summary>
public sealed record AdminRecipeTranslation(
    Language Lang,
    string Title,
    string? Description,
    TranslationStatus Status,
    Guid? ReviewedBy,
    DateTime? ReviewedAt,
    Guid? ApprovalBatchId,
    byte[] RowVersion);

/// <summary>
/// An ingredient line (<c>IngredientId</c> is the <see cref="RecipeIngredient"/> id) with the product's names and
/// their status per language (<c>ProductNames</c>) and the line's note per language (<c>Notes</c>, only languages
/// that have one).
/// </summary>
public sealed record AdminRecipeIngredient(
    Guid IngredientId,
    int Position,
    Guid ProductId,
    ProductCategory Category,
    bool IsPantryStaple,
    Quantity Quantity,
    bool IsOptional,
    IReadOnlyList<AdminProductName> ProductNames,
    IReadOnlyDictionary<Language, string> Notes);

/// <summary>A product's name in one language.</summary>
public sealed record AdminProductName(Language Lang, string Name, TranslationStatus Status);

/// <summary>A step with every language's text.</summary>
public sealed record AdminRecipeStep(int Order, IReadOnlyDictionary<Language, string> Texts);

/// <summary>An edit of one EN/FI translation.</summary>
/// <param name="RecipeId">The recipe (from the URL; existence and origin are checked by the store).</param>
/// <param name="Lang">En or Fi (validated).</param>
/// <param name="ExpectedRowVersion">The RowVersion decoded from <c>If-Match</c>.</param>
/// <param name="Title">New title (validated 1..200 chars, plain text).</param>
/// <param name="Description">New description, or null.</param>
/// <param name="StepTexts">New step texts keyed by step order; orders that do not exist are rejected by the validator.</param>
/// <param name="IngredientNotes">New notes keyed by ingredient id; null/blank deletes the note.</param>
/// <param name="ProductNames">New product names (same language) keyed by product id.</param>
/// <param name="Approve">Also approve the translation.</param>
/// <param name="Actor">The admin.</param>
public sealed record TranslationEdit(
    Guid RecipeId,
    Language Lang,
    byte[] ExpectedRowVersion,
    string Title,
    string? Description,
    IReadOnlyDictionary<int, string> StepTexts,
    IReadOnlyDictionary<Guid, string?> IngredientNotes,
    IReadOnlyDictionary<Guid, string> ProductNames,
    bool Approve,
    ActorContext Actor);

/// <summary>Confirmed course and cuisine of a catalogue recipe.</summary>
public sealed record ClassificationEdit(Guid RecipeId, Course Course, string Cuisine, ActorContext Actor);
