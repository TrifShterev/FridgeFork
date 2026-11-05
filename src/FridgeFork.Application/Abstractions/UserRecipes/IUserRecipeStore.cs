using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.UserRecipes;

/// <summary>
/// User-submitted recipes (<c>/me/recipes</c> and the moderation of them). Implemented by domain-data
/// (<c>UserRecipeStore</c>), registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// A user recipe is a <see cref="Recipe"/> with <c>Origin = User</c> and <c>AuthorId</c> set. Its visibility is
/// <see cref="Visibility.Pending"/> after every submit or edit, <see cref="Visibility.Rejected"/> (with a note) or
/// <see cref="Visibility.Public"/>. The source language has a translation row with status <see cref="TranslationStatus.Source"/>;
/// the other languages have <see cref="TranslationStatus.Machine"/> rows, or no row when translation failed.
/// "Translation missing" means fewer than three translations with a shown status (Source, Reviewed or Machine).
/// </para>
/// <para>
/// Every write is one serializable transaction on a private context. Errors (never EF types):
/// <see cref="EntityNotFoundException"/> when the recipe does not exist, is deleted, is not a user recipe or has
/// another author (so a foreign id and an unknown id look the same: 404);
/// <see cref="StateConflictException"/> <c>recipe-not-editable</c> when an author command needs Pending or Rejected;
/// <see cref="ConcurrencyConflictException"/> on a version mismatch.
/// </para>
/// <para>
/// To read a recipe in full (the edit form, the translator's input, the admin detail) use <see cref="GetAsync"/>, which
/// returns the same <see cref="AdminRecipeRecord"/> as <see cref="IAdminRecipeStore"/>. Product ids are checked with
/// <see cref="IAdminRecipeEditor.FindExistingProductsAsync"/>.
/// </para>
/// </summary>
public interface IUserRecipeStore
{
    /// <summary>Submission rows of the user with <c>At &gt;= sinceUtc</c> (the daily limit counts these).</summary>
    Task<int> CountSubmissionsSinceAsync(Guid userId, DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Adds one submission row at now. <see cref="CreateAsync"/> and <see cref="UpdateAsync"/> add their own row, so call
    /// this only for an attempt that stores nothing (unsupported language, <paramref name="recipeId"/> null) or whose
    /// recipe was just discarded.
    /// </summary>
    Task RecordSubmissionAsync(Guid userId, Guid? recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts a recipe: Origin User, AuthorId, Visibility Pending, ModerationNote null, SourceUrl null, ExternalId null,
    /// CreatedAt = UpdatedAt = now, AdminEditedAt null. Slug = <see cref="UserRecipeCreate.BaseSlug"/> or the first free
    /// <c>Slug.WithSuffix(BaseSlug, "2")</c>, <c>"3"</c>, ... (a unique-key race is retried). Translations, ingredient notes and
    /// step texts are stored as given (<see cref="AdminRecipeContent.Translations"/> must hold exactly one Source row);
    /// <c>Content.Visibility</c> is ignored. Also adds one submission row (RecipeId = the new id). Returns the new id.
    /// </summary>
    Task<Guid> CreateAsync(UserRecipeCreate command, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the recipe's content for an edit: author only, Pending or Rejected only. Neutral fields, ingredients and steps
    /// are replaced as a whole; the translation set becomes exactly <c>Content.Translations</c> (rows of other languages are
    /// deleted, so a changed source language or a dropped machine translation leaves nothing stale). Visibility = Pending,
    /// ModerationNote = null, UpdatedAt = now; Slug is kept. Adds one submission row. Returns the new version.
    /// </summary>
    Task<RecipeVersion> UpdateAsync(UserRecipeUpdate command, CancellationToken cancellationToken);

    /// <summary>
    /// The author's recipe in full, or null when it is not theirs, not a user recipe or deleted. Same record as
    /// <see cref="IAdminRecipeStore.GetAsync"/> (title/description per language with status and RowVersion, ingredients with
    /// product names and per-language notes, steps with per-language texts, Visibility, ModerationNote, RowVersion).
    /// </summary>
    Task<AdminRecipeRecord?> GetAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken);

    /// <summary>The author's non-deleted user recipes, most recently updated first. Read-only projection.</summary>
    Task<IReadOnlyList<UserRecipeSummary>> ListByAuthorAsync(Guid authorId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores machine translations of a Pending or Rejected user recipe (no author check: the handler authorizes the author
    /// or an admin first; no version check: this is a system write). For each given language: a row with status Source or
    /// Reviewed is left alone, otherwise the title/description row, the step texts and the ingredient notes of that
    /// language are replaced and the status becomes Machine. Languages not given are untouched. Does not change
    /// Visibility, ModerationNote or the recipe's UpdatedAt. Returns the new version.
    /// </summary>
    Task<RecipeVersion> ReplaceMachineTranslationsAsync(UserRecipeMachineTranslations command, CancellationToken cancellationToken);

    /// <summary>
    /// An admin approves (Public) a Pending or Rejected user recipe, or rejects (Rejected) a Pending one. Throws
    /// <see cref="StateConflictException"/> <c>recipe-not-pending</c> when an approval finds it neither Pending nor
    /// Rejected, or a rejection finds it not Pending; and for an approval <c>translation-missing</c> when fewer than three
    /// shown translations exist. Public clears ModerationNote (also when approving a rejected recipe); Rejected stores the note. UpdatedAt = now. Writes the audit row
    /// in the same transaction (TargetType "Recipe", TargetId = recipe id). Returns the new version.
    /// </summary>
    Task<RecipeVersion> SetModerationAsync(UserRecipeModeration command, CancellationToken cancellationToken);

    /// <summary>
    /// Soft delete by the author: Pending or Rejected only (<c>recipe-not-editable</c> otherwise). DeletedAt = now,
    /// DeletedBy = author. <see cref="UserRecipeDelete.ExpectedVersion"/> null skips the version check.
    /// </summary>
    Task DeleteAsync(UserRecipeDelete command, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a just-created Pending recipe for good (its submission rows stay, with RecipeId null). Use it when the
    /// language check refuses a new submission after <see cref="CreateAsync"/>. Same not-found rules as the other commands.
    /// </summary>
    Task DiscardAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken);
}

/// <summary>The admin queue of pending user recipes (<c>GET /admin/submissions</c>). Read-only; scoped.</summary>
public interface IUserSubmissionReader
{
    /// <summary>
    /// Origin User, Visibility Pending, not deleted; oldest <c>UpdatedAt</c> first, then id. <paramref name="page"/> is 1-based,
    /// <paramref name="pageSize"/> 1..100.
    /// </summary>
    Task<UserSubmissionPage> ListPendingAsync(int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>The number of pending submissions (the "User recipes (n)" tab).</summary>
    Task<int> CountPendingAsync(CancellationToken cancellationToken);
}

/// <summary>A new user recipe.</summary>
/// <param name="AuthorId">The signed-in user.</param>
/// <param name="BaseSlug"><c>Slug.FromTitle</c> of the source-language title; the store makes it unique.</param>
/// <param name="Content">Content with the Source row and any Machine rows; Visibility is ignored.</param>
public sealed record UserRecipeCreate(Guid AuthorId, string BaseSlug, AdminRecipeContent Content);

/// <summary>An edit of the author's recipe.</summary>
/// <param name="RecipeId">Recipe id from the URL.</param>
/// <param name="AuthorId">The signed-in user.</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="Content">The complete new content (see <see cref="IUserRecipeStore.UpdateAsync"/>).</param>
public sealed record UserRecipeUpdate(Guid RecipeId, Guid AuthorId, RecipeVersion ExpectedVersion, AdminRecipeContent Content);

/// <summary>Soft delete by the author.</summary>
public sealed record UserRecipeDelete(Guid RecipeId, Guid AuthorId, RecipeVersion? ExpectedVersion);

/// <summary>Approve or reject.</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="NewVisibility">Public (approve) or Rejected (reject); anything else throws <see cref="ArgumentException"/>.</param>
/// <param name="Note">Required for Rejected (non-blank, at most 1,000 chars); ignored for Public.</param>
/// <param name="Actor">The admin.</param>
/// <param name="Action">The audit action code (new constants in <c>AuditActions</c>).</param>
/// <param name="AuditDetailsJson">Audit details (at most 4,000 chars).</param>
public sealed record UserRecipeModeration(
    Guid RecipeId,
    RecipeVersion ExpectedVersion,
    Visibility NewVisibility,
    string? Note,
    ActorContext Actor,
    string Action,
    string AuditDetailsJson);

/// <summary>Machine translations to store.</summary>
public sealed record UserRecipeMachineTranslations(Guid RecipeId, IReadOnlyList<UserRecipeMachineTranslation> Translations);

/// <summary>One language of a machine translation.</summary>
/// <param name="Lang">The target language (not the source).</param>
/// <param name="Title">Translated title.</param>
/// <param name="Description">Translated description, or null.</param>
/// <param name="StepTexts">One text per step, in step order (must match the recipe's step count).</param>
/// <param name="IngredientNotes">Translated notes by ingredient position (1-based); positions without an entry get no note.</param>
public sealed record UserRecipeMachineTranslation(
    Language Lang,
    string Title,
    string? Description,
    IReadOnlyList<string> StepTexts,
    IReadOnlyDictionary<int, string> IngredientNotes);

/// <summary>A row of "my recipes".</summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug">Slug.</param>
/// <param name="Visibility">Pending, Rejected or Public.</param>
/// <param name="ModerationNote">The rejection note, or null.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="CreatedAt">UTC.</param>
/// <param name="UpdatedAt">UTC.</param>
/// <param name="Languages">Every translation row, ordered bg, en, fi.</param>
/// <param name="Version">The current version, for the ETag.</param>
public sealed record UserRecipeSummary(
    Guid Id,
    string Slug,
    Visibility Visibility,
    string? ModerationNote,
    int Minutes,
    Course? Course,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<UserRecipeLanguage> Languages,
    RecipeVersion Version);

/// <summary>One translation row of a user recipe.</summary>
public sealed record UserRecipeLanguage(Language Lang, string Title, TranslationStatus Status);

/// <summary>A page of pending submissions.</summary>
public sealed record UserSubmissionPage(IReadOnlyList<UserSubmissionItem> Items, int Page, int PageSize, int TotalCount);

/// <summary>A pending user recipe in the admin queue.</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="Slug">Slug.</param>
/// <param name="Title">The source-language title.</param>
/// <param name="SourceLanguage">The language with status Source.</param>
/// <param name="AuthorId">Author user id.</param>
/// <param name="AuthorName">The author's display name, or null.</param>
/// <param name="SubmittedAt">The author's latest submit or edit (UTC), from the UserRecipeSubmissions ledger; falls back
/// to the recipe's UpdatedAt for rows that predate the ledger. Admin edits do not change it. The queue is ordered by it.</param>
/// <param name="Languages">Languages with a shown translation (Source, Reviewed or Machine), ordered bg, en, fi.</param>
/// <param name="TranslationMissing">True when fewer than three languages are shown.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
public sealed record UserSubmissionItem(
    Guid RecipeId,
    string Slug,
    string Title,
    Language SourceLanguage,
    Guid AuthorId,
    string? AuthorName,
    DateTime SubmittedAt,
    IReadOnlyList<Language> Languages,
    bool TranslationMissing,
    int Minutes,
    Course? Course);
