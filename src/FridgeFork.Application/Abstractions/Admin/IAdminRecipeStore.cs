using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// The admin recipe page (<c>GET /admin/recipes/{id}</c>, <c>PUT /admin/recipes/{id}/translations/{lang}</c>,
/// <c>PATCH /admin/recipes/{id}</c>). Implemented by domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Recipe management (contract change):</b> every origin is managed here, not only the catalogue.
/// <see cref="GetAsync"/> returns Catalogue and User recipes, <b>soft-deleted ones included</b> (with
/// <see cref="AdminRecipeRecord.DeletedAt"/> set), and fills every <c>init</c> member of <see cref="AdminRecipeRecord"/>.
/// The writes (<see cref="SaveTranslationAsync"/>, <see cref="UpdateClassificationAsync"/>) accept every origin too,
/// and throw <see cref="StateConflictException"/> with code <c>recipe-deleted</c> for a soft-deleted recipe.
/// </para>
/// </summary>
public interface IAdminRecipeStore
{
    /// <summary>
    /// Returns the recipe with every language it has, or null when no recipe has that id. Any origin, soft-deleted
    /// recipes included.
    /// </summary>
    Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves an edited non-source translation (any language whose stored status is not Source), in one transaction,
    /// and returns the new <c>RowVersion</c>.
    /// <list type="bullet">
    /// <item>Throws <see cref="EntityNotFoundException"/> when the recipe or its translation in that language does not exist.</item>
    /// <item>Throws <see cref="StateConflictException"/> (<c>recipe-deleted</c>) when the recipe is soft-deleted.</item>
    /// <item>Throws <see cref="StateConflictException"/> (<c>translation-is-source</c>) when the stored row in that
    /// language has status Source. The handler rejects this first with a 400; the store guard only catches a race.</item>
    /// <item>Throws <see cref="ConcurrencyConflictException"/> when the stored RowVersion differs from
    /// <see cref="TranslationEdit.ExpectedRowVersion"/> (map <c>DbUpdateConcurrencyException</c>; RowVersion is the
    /// concurrency token). Nothing is saved.</item>
    /// <item>Replaces Title and Description; replaces the text of each step by <see cref="RecipeStep.Order"/>
    /// (steps are not added or removed here); upserts or deletes ingredient-note rows (null or blank = delete);
    /// updates the product names given (same language).</item>
    /// <item>When <see cref="TranslationEdit.Approve"/> is true: Status = Reviewed, ReviewedBy = actor,
    /// ReviewedAt = now, ApprovalBatchId = null, plus the same product-name and classification side effects as
    /// <see cref="ITranslationApprovalStore.ApproveAsync"/>. When false the status is left unchanged.
    /// The handler always sends <c>Approve = true</c> when the translation is already Reviewed: an admin's edit of
    /// reviewed text is a re-review, so it stays Reviewed, is re-stamped with the editor and leaves its approval batch
    /// (undoing that batch can no longer revert the correction).</item>
    /// <item>Appends an audit row, TargetType "Recipe", TargetId = recipe id: <see cref="AuditActions.TranslationsApprove"/>
    /// when the stored status was not Reviewed and <see cref="TranslationEdit.Approve"/> is true, otherwise
    /// <see cref="AuditActions.TranslationEdit"/>. DetailsJson <c>{ lang, approved, statusBefore, statusAfter }</c>
    /// (camelCase status names, the "before" read inside the transaction).</item>
    /// <item>Sets <c>Recipe.AdminEditedAt</c> = now (see <see cref="IAdminRecipeEditor"/>), so the importer never
    /// overwrites text an admin corrected.</item>
    /// </list>
    /// </summary>
    Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken);

    /// <summary>
    /// Sets Course and Cuisine and marks the classification Confirmed, in one transaction with an audit row
    /// (<see cref="AuditActions.RecipeClassify"/>, TargetType "Recipe"). Throws <see cref="EntityNotFoundException"/>
    /// for an unknown recipe and <see cref="StateConflictException"/> (<c>recipe-deleted</c>) for a soft-deleted one.
    /// </summary>
    Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken);
}

/// <summary>
/// A recipe with every language, for the admin. The positional members are the Phase 2 review page; the
/// <c>init</c> members were added for recipe management and must be filled by the store (until it does they keep
/// the values of an imported catalogue recipe).
/// </summary>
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
    IReadOnlyList<AdminRecipeStep> Steps)
{
    /// <summary><see cref="Recipe.Origin"/>.</summary>
    public Origin Origin { get; init; } = Origin.Catalogue;

    /// <summary><see cref="Recipe.Visibility"/>.</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;

    /// <summary>
    /// <see cref="Recipe.RequestedVisibility"/>: the visibility the author of a user recipe asked for (Private or Public),
    /// or null. Pending or Rejected (a rejection keeps it): the visibility an approval gives; Public or Private: an open
    /// change request. Filled by <see cref="IAdminRecipeStore.GetAsync"/> and
    /// <c>IUserRecipeStore.GetAsync</c>.
    /// </summary>
    public Visibility? RequestedVisibility { get; init; }

    /// <summary><see cref="Recipe.AuthorId"/> (User recipes), or null.</summary>
    public Guid? AuthorId { get; init; }

    /// <summary><see cref="Recipe.ExternalId"/>: the import source id of catalogue recipes; null for admin-created ones.</summary>
    public string? ExternalId { get; init; }

    /// <summary><see cref="Recipe.PrepMinutes"/>.</summary>
    public int? PrepMinutes { get; init; }

    /// <summary><see cref="Recipe.CookMinutes"/>.</summary>
    public int? CookMinutes { get; init; }

    /// <summary><see cref="Recipe.Difficulty"/>.</summary>
    public Difficulty? Difficulty { get; init; }

    /// <summary><see cref="Recipe.ImageKey"/>.</summary>
    public string? ImageKey { get; init; }

    /// <summary><see cref="Recipe.ImageAttribution"/>: the photo credit name (stock source or admin-given), or null.</summary>
    public string? ImageAttribution { get; init; }

    /// <summary><see cref="Recipe.ImageSourceUrl"/>: the photo credit link (https), or null.</summary>
    public string? ImageSourceUrl { get; init; }

    /// <summary>
    /// <see cref="Recipe.ImageSearchStatus"/>: where the photo came from. <c>Uploaded</c> (requested value 4) = an admin
    /// upload; <c>Matched</c> = a stock or imported (Kaggle) photo; any other value with an <see cref="ImageKey"/> is a
    /// legacy photo. Without an <see cref="ImageKey"/> it is the stock-photo search state.
    /// </summary>
    public RecipeImageSearchStatus ImageSearchStatus { get; init; } = RecipeImageSearchStatus.NotSearched;

    /// <summary><see cref="Recipe.ModerationNote"/>.</summary>
    public string? ModerationNote { get; init; }

    /// <summary>
    /// <see cref="Recipe.FinalWeightGrams"/>: the measured weight of the finished dish in grams, or null. Filled by
    /// <see cref="IAdminRecipeStore.GetAsync"/> and <c>IUserRecipeStore.GetAsync</c>, so both editors can prefill it.
    /// </summary>
    public int? FinalWeightGrams { get; init; }

    /// <summary><see cref="Recipe.CreatedAt"/> (UTC).</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary><see cref="Recipe.UpdatedAt"/> (UTC).</summary>
    public DateTime UpdatedAt { get; init; }

    /// <summary>When an admin last changed the content (<c>Recipe.AdminEditedAt</c>, requested column), or null.</summary>
    public DateTime? AdminEditedAt { get; init; }

    /// <summary>When the recipe was soft-deleted (<c>Recipe.DeletedAt</c>, requested column), or null.</summary>
    public DateTime? DeletedAt { get; init; }

    /// <summary>The admin who soft-deleted it (<c>Recipe.DeletedBy</c>, requested column), or null.</summary>
    public Guid? DeletedBy { get; init; }

    /// <summary>
    /// The recipe row's SQL rowversion (<c>Recipe.RowVersion</c>, requested column). With every translation's
    /// RowVersion it forms the recipe ETag (<see cref="RecipeVersion"/>). Empty until the column exists.
    /// </summary>
    public byte[] RowVersion { get; init; } = [];
}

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

/// <summary>An edit of one non-source translation.</summary>
/// <param name="RecipeId">The recipe (from the URL; existence and origin are checked by the store).</param>
/// <param name="Lang">A non-source language of the recipe (the handler and the store both reject the Source row).</param>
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
