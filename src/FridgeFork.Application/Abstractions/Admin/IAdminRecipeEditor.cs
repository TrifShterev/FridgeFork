using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// Admin recipe management: create, update, soft-delete and restore any recipe (<c>POST /admin/recipes</c>,
/// <c>PUT /admin/recipes/{id}</c>, <c>DELETE /admin/recipes/{id}</c>, <c>POST /admin/recipes/{id}/restore</c>), and set
/// or remove its photo (<c>PUT</c> / <c>DELETE /admin/recipes/{id}/photo</c>).
/// Implemented by domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Every command runs in one transaction including its audit row</b>: either everything is applied or nothing
/// is. Audit rows: ActorId and Ip from the command's <see cref="ActorContext"/>, TargetType "Recipe", TargetId = the
/// recipe id, DetailsJson as given by the handler (at most 4,000 chars). Provider exceptions are translated into the
/// <c>Abstractions.Persistence</c> exception types.
/// </para>
/// <para>
/// <b>Requested schema</b> (domain-data owns it): on <see cref="Recipe"/>, <c>RowVersion</c> (SQL rowversion,
/// concurrency token), <c>DeletedAt</c> (DateTime?, UTC), <c>DeletedBy</c> (Guid?) and <c>AdminEditedAt</c>
/// (DateTime?, UTC; set by every admin content write, including translation edits). Soft-deleted recipes keep all
/// their rows (saved recipes and saved menus stay valid and come back on restore) but are left out of
/// <see cref="Catalogue.ICatalogueReader"/> (both methods), the public recipe page, the review queue, bulk approvals
/// and the go-live stats. The importer skips soft-deleted and admin-edited recipes entirely (no resurrection, no
/// overwrite of admin content), matching them by <c>(Origin, ExternalId)</c> as today.
/// </para>
/// <para>
/// <b>Concurrency:</b> the expected <see cref="RecipeVersion"/> (the decoded <c>If-Match</c>) must equal the stored
/// <c>Recipe.RowVersion</c> and the RowVersion of <b>every</b> translation row, with the same set of languages;
/// otherwise throw <see cref="ConcurrencyConflictException"/> and change nothing. Set the expected values as the
/// original values of the concurrency tokens (as <c>AdminRecipeStore.SaveTranslationAsync</c> does) and modify every
/// one of those rows (at least <c>UpdatedAt</c>), so a write that slips in between still fails the UPDATE.
/// </para>
/// </summary>
public interface IAdminRecipeEditor
{
    /// <summary>The ids in <paramref name="productIds"/> that exist as products (any status). Read-only.</summary>
    Task<IReadOnlySet<Guid>> FindExistingProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts a new recipe and returns its id. Origin = Catalogue, ExternalId = null (the importer never touches it),
    /// SourceHash = null, CreatedAt = UpdatedAt = AdminEditedAt = now. Slug = <see cref="AdminRecipeCreate.BaseSlug"/>,
    /// or the first free <c>Slug.WithSuffix(BaseSlug, "2")</c>, <c>"3"</c>, ... when taken (map a unique-key race to
    /// a retry, never to a 500). Ingredient positions and step orders are the list positions, from 1. Translations get
    /// the given statuses; <see cref="AdminRecipeTextWrite.StampReview"/> sets ReviewedBy = actor, ReviewedAt = now.
    /// Audit: <see cref="AuditActions.RecipeCreate"/>, TargetType "Recipe", TargetId = new id,
    /// DetailsJson = <see cref="AdminRecipeCreate.AuditDetailsJson"/>.
    /// </summary>
    Task<Guid> CreateAsync(AdminRecipeCreate command, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a recipe's content (any origin):
    /// <list type="bullet">
    /// <item><see cref="EntityNotFoundException"/> for an unknown id; <see cref="StateConflictException"/>
    /// <c>recipe-deleted</c> when soft-deleted; <see cref="ConcurrencyConflictException"/> on a version mismatch.</item>
    /// <item>Writes every language-neutral field of <see cref="AdminRecipeContent"/> (Slug, Origin, AuthorId,
    /// ExternalId, SourceHash, SourceCategory and ImageKey are kept), UpdatedAt = AdminEditedAt = now. When the stored
    /// <c>Visibility</c> differs from <see cref="AdminRecipeContent.Visibility"/>, <c>Recipe.RequestedVisibility</c> is set
    /// to null (the admin decided; an author's open request is closed). When the visibility is unchanged,
    /// <c>RequestedVisibility</c> is kept.</item>
    /// <item>Ingredient lines and steps are replaced as a whole, in list order (new ids; delete before insert so the
    /// unique (RecipeId, Position) / (RecipeId, Order) indexes hold).</item>
    /// <item>Translations: upserts each one given with its Title, Description and Status; a language not given is
    /// never deleted (the handler rejects that). <see cref="AdminRecipeTextWrite.StampReview"/>: ReviewedBy = actor,
    /// ReviewedAt = now, ApprovalBatchId = null. A status that leaves Reviewed clears ReviewedBy/At and the batch.</item>
    /// <item>Audit: <see cref="AuditActions.RecipeUpdate"/>, DetailsJson = <see cref="AdminRecipeUpdate.AuditDetailsJson"/>.</item>
    /// </list>
    /// </summary>
    Task UpdateAsync(AdminRecipeUpdate command, CancellationToken cancellationToken);

    /// <summary>
    /// Soft-deletes a recipe: DeletedAt = now, DeletedBy = actor, UpdatedAt = now. Nothing else changes (saved
    /// recipes, saved menus, reports and translations stay). <see cref="EntityNotFoundException"/> for an unknown id,
    /// <see cref="StateConflictException"/> <c>recipe-already-deleted</c>, <see cref="ConcurrencyConflictException"/>
    /// on a version mismatch. Audit: <see cref="AuditActions.RecipeDelete"/>.
    /// </summary>
    Task DeleteAsync(AdminRecipeStateChange command, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes a soft delete: DeletedAt = DeletedBy = null, UpdatedAt = now. <see cref="EntityNotFoundException"/>,
    /// <see cref="StateConflictException"/> <c>recipe-not-deleted</c>, <see cref="ConcurrencyConflictException"/>.
    /// Audit: <see cref="AuditActions.RecipeRestore"/>.
    /// </summary>
    Task RestoreAsync(AdminRecipeStateChange command, CancellationToken cancellationToken);

    /// <summary>
    /// Sets an admin-uploaded photo on a recipe (any origin), on the tracked entity with the same
    /// <see cref="RecipeVersion"/> check as <see cref="UpdateAsync"/>:
    /// <list type="bullet">
    /// <item><see cref="EntityNotFoundException"/> for an unknown id; <see cref="StateConflictException"/>
    /// <c>recipe-deleted</c> when soft-deleted; <see cref="ConcurrencyConflictException"/> on a version mismatch.
    /// Nothing changes in those cases.</item>
    /// <item>Writes <c>ImageKey</c> = <see cref="AdminRecipePhotoSet.ImageKey"/>, <c>ImageAttribution</c> =
    /// <see cref="AdminRecipePhotoSet.Attribution"/> (null when none), <c>ImageSourceUrl</c> =
    /// <see cref="AdminRecipePhotoSet.SourceUrl"/> (null when none), <c>ImageSearchStatus</c> = <c>Uploaded</c>
    /// (<c>RecipeImageSearchStatus.Uploaded = 4</c>, requested enum value: an admin photo the stock-photo worker never
    /// replaces), <c>ImageSearchedAt</c> = now and <c>UpdatedAt</c> = now. <b>Not</b> <c>AdminEditedAt</c>: that field
    /// protects text from the importer, and a photo is not text.</item>
    /// <item>Load, deleted check and version check exactly as <see cref="DeleteAsync"/> does (tracked recipe with its
    /// translations, expected values set as the concurrency tokens' original values). The recipe row's RowVersion
    /// changes, so the recipe's ETag changes too.</item>
    /// <item>Audit, in the same transaction: <see cref="AuditActions.RecipePhotoSet"/>, TargetType "Recipe",
    /// DetailsJson = <see cref="AdminRecipePhotoSet.AuditDetailsJson"/>.</item>
    /// </list>
    /// Returns the previous <c>ImageKey</c> (null when the recipe had no photo), read inside the transaction, so the
    /// handler deletes that file only after the commit.
    /// </summary>
    Task<string?> SetPhotoAsync(AdminRecipePhotoSet command, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a recipe's photo (whatever its source: stock, imported or uploaded), with the same checks as
    /// <see cref="SetPhotoAsync"/> plus <see cref="StateConflictException"/> <c>recipe-has-no-photo</c> when the stored
    /// <c>ImageKey</c> is already null (nothing written, no audit row; the API maps it to 409). Otherwise writes
    /// <c>ImageKey</c> = <c>ImageAttribution</c> = <c>ImageSourceUrl</c> = null, <c>ImageSearchStatus</c> =
    /// <c>NotSearched</c>, <c>ImageSearchedAt</c> = null (so the stock-photo worker may fill the recipe again) and
    /// <c>UpdatedAt</c> = now (not <c>AdminEditedAt</c>). The <c>recipe-deleted</c> check runs before the no-photo check.
    /// Audit, in the same transaction: <see cref="AuditActions.RecipePhotoRemove"/>, DetailsJson =
    /// <see cref="AdminRecipeStateChange.AuditDetailsJson"/>. Returns the removed <c>ImageKey</c> (never null), so the
    /// handler deletes that file after the commit.
    /// </summary>
    Task<string> ClearPhotoAsync(AdminRecipeStateChange command, CancellationToken cancellationToken);
}

/// <summary>
/// A recipe's concurrency version: <c>Recipe.RowVersion</c> plus every translation's RowVersion. Sent to clients as
/// one opaque ETag (<c>RecipeVersionTag</c>), so an edit of any translation also makes a stale full update fail.
/// </summary>
/// <param name="Recipe">The recipe row's RowVersion.</param>
/// <param name="Translations">RowVersion per existing translation language.</param>
public sealed record RecipeVersion(byte[] Recipe, IReadOnlyDictionary<Language, byte[]> Translations)
{
    /// <summary>True when both versions hold the same bytes for the recipe and for the same set of languages.</summary>
    public bool SameAs(RecipeVersion other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!Recipe.AsSpan().SequenceEqual(other.Recipe) || Translations.Count != other.Translations.Count)
        {
            return false;
        }

        foreach (var (lang, version) in Translations)
        {
            if (!other.Translations.TryGetValue(lang, out var theirs) || !version.AsSpan().SequenceEqual(theirs))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The current version of <paramref name="record"/>.</summary>
    public static RecipeVersion Of(AdminRecipeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new RecipeVersion(record.RowVersion, record.Translations.ToDictionary(t => t.Lang, t => t.RowVersion));
    }
}

/// <summary>Everything an admin writes about a recipe (validated and normalised by the handler).</summary>
/// <param name="BaseServings">1..100.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="PrepMinutes">Preparation minutes, or null.</param>
/// <param name="CookMinutes">Cooking minutes, or null.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Lower-case cuisine code, or null.</param>
/// <param name="Classification">The classification status to store (computed by the handler).</param>
/// <param name="Visibility">Visibility to store.</param>
/// <param name="SourceUrl">https attribution link, or null.</param>
/// <param name="Translations">One per language, at least Bulgarian on create.</param>
/// <param name="Ingredients">Ingredient lines in order.</param>
/// <param name="Steps">Steps in order; each has a text for every language in <paramref name="Translations"/>.</param>
/// <param name="FinalWeightGrams">
/// <c>Recipe.FinalWeightGrams</c> to store: the measured weight of the finished dish (1..20,000 g, validated by the
/// handler), or null for none. <b>Always written</b>, on insert and on update (null clears a stored weight): both the
/// admin editor and the author's form send the whole recipe (nutrition plan section 9).
/// </param>
/// <param name="ServingsSource">
/// The <c>Recipe.ServingsSource</c> to store, or null to keep the stored value (on insert: the entity default,
/// <c>Source</c>). The admin editor sends <c>Admin</c> on create and when an update changes <c>BaseServings</c>
/// (null otherwise); user-recipe writes always send <c>Source</c> (nutrition plan section 5.6).
/// </param>
public sealed record AdminRecipeContent(
    int BaseServings,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    Visibility Visibility,
    string? SourceUrl,
    IReadOnlyList<AdminRecipeTextWrite> Translations,
    IReadOnlyList<AdminIngredientWrite> Ingredients,
    IReadOnlyList<AdminStepWrite> Steps,
    int? FinalWeightGrams,
    ServingsSource? ServingsSource = null);

/// <summary>Title, description and resulting status of one language.</summary>
/// <param name="Lang">Language.</param>
/// <param name="Title">Plain-text title.</param>
/// <param name="Description">Plain-text description, or null.</param>
/// <param name="Status">The status to store (computed by the handler).</param>
/// <param name="StampReview">Set ReviewedBy = actor, ReviewedAt = now, ApprovalBatchId = null.</param>
public sealed record AdminRecipeTextWrite(Language Lang, string Title, string? Description, TranslationStatus Status, bool StampReview);

/// <summary>An ingredient line.</summary>
/// <param name="ProductId">An existing product (checked by the handler).</param>
/// <param name="Quantity">Amount and unit.</param>
/// <param name="IsOptional">Optional ingredient.</param>
/// <param name="Notes">Notes per language (only non-blank ones; one RecipeIngredientTranslation row each).</param>
public sealed record AdminIngredientWrite(Guid ProductId, Quantity Quantity, bool IsOptional, IReadOnlyDictionary<Language, string> Notes);

/// <summary>A step: its text per language (one RecipeStepTranslation row each).</summary>
public sealed record AdminStepWrite(IReadOnlyDictionary<Language, string> Texts);

/// <summary>A new admin-authored recipe.</summary>
/// <param name="BaseSlug">The slug built from the Bulgarian title (<c>Slug.FromTitle</c>); the store makes it unique.</param>
/// <param name="Content">The recipe.</param>
/// <param name="Actor">The admin.</param>
/// <param name="AuditDetailsJson">Audit details (≤ 4,000 chars).</param>
public sealed record AdminRecipeCreate(string BaseSlug, AdminRecipeContent Content, ActorContext Actor, string AuditDetailsJson);

/// <summary>A full update of an existing recipe.</summary>
/// <param name="RecipeId">Recipe id (from the URL; existence is checked by the store).</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="Content">The new content.</param>
/// <param name="Actor">The admin.</param>
/// <param name="AuditDetailsJson">Audit details (≤ 4,000 chars): changed fields and per-language status before/after.</param>
public sealed record AdminRecipeUpdate(Guid RecipeId, RecipeVersion ExpectedVersion, AdminRecipeContent Content, ActorContext Actor, string AuditDetailsJson);

/// <summary>An admin-uploaded photo to set on a recipe (<see cref="IAdminRecipeEditor.SetPhotoAsync"/>).</summary>
/// <param name="RecipeId">Recipe id (from the URL; existence is checked by the store).</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="ImageKey">The new, already stored file's key (<c>MediaKeys.NewRecipeKey</c>, passes <c>MediaKeys.IsValid</c>).</param>
/// <param name="Attribution">The credit name (trimmed, sanitised, at most 50 chars), or null.</param>
/// <param name="SourceUrl">The credit link (absolute https, at most 400 chars), or null; never set without <paramref name="Attribution"/>.</param>
/// <param name="Actor">The admin.</param>
/// <param name="AuditDetailsJson">Audit details (≤ 4,000 chars).</param>
public sealed record AdminRecipePhotoSet(
    Guid RecipeId,
    RecipeVersion ExpectedVersion,
    string ImageKey,
    string? Attribution,
    string? SourceUrl,
    ActorContext Actor,
    string AuditDetailsJson);

/// <summary>A soft delete, a restore or a photo removal (<see cref="IAdminRecipeEditor.ClearPhotoAsync"/>).</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="Actor">The admin.</param>
/// <param name="AuditDetailsJson">Audit details (≤ 4,000 chars).</param>
public sealed record AdminRecipeStateChange(Guid RecipeId, RecipeVersion ExpectedVersion, ActorContext Actor, string AuditDetailsJson);
