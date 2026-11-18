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
/// <see cref="Visibility.Pending"/> after every submit or edit, then <see cref="Visibility.Rejected"/> (with a note),
/// <see cref="Visibility.Public"/> or <see cref="Visibility.Private"/> ("approved": public for everyone, or private for the
/// author only). <see cref="Recipe.RequestedVisibility"/> holds what the author asked for (only Private or Public, or null):
/// set on every submit and edit, and on an approved recipe when the author asks to switch between private and public
/// (<see cref="RequestVisibilityAsync"/>). An approval and a declined change clear it; a rejection keeps it, so a later
/// approval of the rejected recipe still gives what the author asked for. On a Pending or Rejected recipe it is the
/// visibility the recipe gets when approved; on a Public or Private one it is an open change request.
/// </para>
/// <para>
/// The source language has a translation row with status <see cref="TranslationStatus.Source"/>; the other languages have
/// <see cref="TranslationStatus.Machine"/> rows, or no row when translation failed. "Translation missing" means fewer than
/// three translations with a shown status (Source, Reviewed or Machine).
/// </para>
/// <para>
/// Every write is one serializable transaction on a private context. Errors (never EF types):
/// <see cref="EntityNotFoundException"/> when the recipe does not exist, is deleted, is not a user recipe or has
/// another author (so a foreign id and an unknown id look the same: 404);
/// <see cref="StateConflictException"/> with the codes named on each method;
/// <see cref="ConcurrencyConflictException"/> on a version mismatch.
/// </para>
/// <para>
/// To read a recipe in full (the edit form, the translator's input, the admin detail) use <see cref="GetAsync"/>, which
/// returns the same <see cref="AdminRecipeRecord"/> as <see cref="IAdminRecipeStore"/> (with
/// <see cref="AdminRecipeRecord.RequestedVisibility"/> filled). Product ids are checked with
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
    /// Inserts a recipe: Origin User, AuthorId, Visibility Pending, <c>RequestedVisibility</c> =
    /// <see cref="UserRecipeCreate.RequestedVisibility"/> (Private or Public), ModerationNote null, SourceUrl null,
    /// ExternalId null, CreatedAt = UpdatedAt = now, AdminEditedAt null. Slug = <see cref="UserRecipeCreate.BaseSlug"/> or the
    /// first free <c>Slug.WithSuffix(BaseSlug, "2")</c>, <c>"3"</c>, ... (a unique-key race is retried). Translations,
    /// ingredient notes and step texts are stored as given (<see cref="AdminRecipeContent.Translations"/> must hold exactly
    /// one Source row); <c>Content.Visibility</c> is ignored. Also adds one submission row (RecipeId = the new id). Returns
    /// the new id. A <c>RequestedVisibility</c> other than Private or Public throws <see cref="ArgumentException"/>.
    /// </summary>
    Task<Guid> CreateAsync(UserRecipeCreate command, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the recipe's content for an edit: author only, Pending or Rejected only (409 <c>recipe-not-editable</c>
    /// otherwise). Neutral fields, ingredients and steps are replaced as a whole; the translation set becomes exactly
    /// <c>Content.Translations</c> (rows of other languages are deleted, so a changed source language or a dropped machine
    /// translation leaves nothing stale). Visibility = Pending, <c>RequestedVisibility</c> =
    /// <see cref="UserRecipeUpdate.RequestedVisibility"/> (Private or Public; anything else throws
    /// <see cref="ArgumentException"/>), ModerationNote = null, UpdatedAt = now; Slug is kept. Adds one submission row.
    /// Returns the new version.
    /// </summary>
    Task<RecipeVersion> UpdateAsync(UserRecipeUpdate command, CancellationToken cancellationToken);

    /// <summary>
    /// The author's recipe in full, or null when it is not theirs, not a user recipe or deleted. Same record as
    /// <see cref="IAdminRecipeStore.GetAsync"/> (title/description per language with status and RowVersion, ingredients with
    /// product names and per-language notes, steps with per-language texts, Visibility, RequestedVisibility, ModerationNote,
    /// RowVersion).
    /// </summary>
    Task<AdminRecipeRecord?> GetAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken);

    /// <summary>
    /// The author's non-deleted user recipes, most recently updated first. Read-only projection; for each recipe also
    /// <see cref="UserRecipeSummary.RequestedVisibility"/> and <see cref="UserRecipeSummary.InKitchen"/> (a <b>visible</b>
    /// <c>SavedRecipes</c> row with <c>UserId</c> = <paramref name="authorId"/> and this <c>RecipeId</c> exists, i.e.
    /// <c>HiddenAt</c> is null). No N+1: one query (or a fixed few).
    /// </summary>
    Task<IReadOnlyList<UserRecipeSummary>> ListByAuthorAsync(Guid authorId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores machine translations of a Pending or Rejected user recipe (no author check: the handler authorizes the author
    /// or an admin first; no version check: this is a system write). For each given language: a row with status Source or
    /// Reviewed is left alone, otherwise the title/description row, the step texts and the ingredient notes of that
    /// language are replaced and the status becomes Machine. Languages not given are untouched. Does not change
    /// Visibility, RequestedVisibility, ModerationNote or the recipe's UpdatedAt. Returns the new version.
    /// </summary>
    Task<RecipeVersion> ReplaceMachineTranslationsAsync(UserRecipeMachineTranslations command, CancellationToken cancellationToken);

    /// <summary>
    /// An admin decides on a user recipe. Inside the transaction (version check first: <see cref="ConcurrencyConflictException"/>):
    /// <list type="bullet">
    /// <item><b>Approve</b> (<see cref="UserRecipeModeration.NewVisibility"/> = Public or Private). Allowed when the recipe
    /// is Pending or Rejected (a <b>submission</b>), or when it is Public or Private with <c>RequestedVisibility</c> not
    /// null (a <b>visibility change</b>); otherwise 409 <c>recipe-not-pending</c>. 409 <c>translation-missing</c> when
    /// fewer than three shown translations exist (also for an approval to Private). Sets Visibility = NewVisibility,
    /// RequestedVisibility = null, ModerationNote = null (also when approving a rejected recipe), UpdatedAt = now.
    /// <b>Only for a submission</b> (the recipe was Pending or Rejected before) and only when <c>AuthorId</c> is not null:
    /// also puts the recipe in the author's My Kitchen in the same transaction: no <c>SavedRecipes</c> row
    /// (UserId = AuthorId, RecipeId) → insert one with SavedAt = now (no cap: own recipes never count); a hidden row →
    /// make it visible (HiddenAt and HiddenFromPlan cleared); a visible row → nothing. A visibility change never touches
    /// <c>SavedRecipes</c> (an author who removed the recipe from My Kitchen keeps it removed).</item>
    /// <item><b>Reject</b> (NewVisibility = Rejected): Pending only (409 <c>recipe-not-pending</c> otherwise). Sets
    /// Visibility = Rejected, ModerationNote = <see cref="UserRecipeModeration.Note"/>, UpdatedAt = now;
    /// <b>RequestedVisibility is kept</b> (the author's choice, used by a later approval). A Rejected recipe is never an
    /// open visibility change: the queue, <see cref="RequestVisibilityAsync"/>, <see cref="DeclineVisibilityRequestAsync"/>
    /// and the change check above all require Public or Private.</item>
    /// <item>Any other NewVisibility throws <see cref="ArgumentException"/>.</item>
    /// </list>
    /// Writes the audit row in the same transaction (Action = <see cref="UserRecipeModeration.Action"/>, TargetType
    /// "Recipe", TargetId = recipe id, DetailsJson = <see cref="UserRecipeModeration.AuditDetailsJson"/>). Returns the new
    /// version.
    /// </summary>
    Task<RecipeVersion> SetModerationAsync(UserRecipeModeration command, CancellationToken cancellationToken);

    /// <summary>
    /// The author asks to switch an <b>approved</b> recipe between private and public; an admin decides later
    /// (<see cref="SetModerationAsync"/> approves it, <see cref="DeclineVisibilityRequestAsync"/> declines it). Author only
    /// (<see cref="EntityNotFoundException"/> otherwise), version check (<see cref="UserRecipeVisibilityRequest.ExpectedVersion"/>,
    /// <see cref="ConcurrencyConflictException"/>). 409 <c>recipe-not-approved</c> unless Visibility is Public or Private;
    /// 409 <c>visibility-unchanged</c> when <see cref="UserRecipeVisibilityRequest.Requested"/> equals the current
    /// Visibility. Otherwise sets RequestedVisibility = Requested (an open request is replaced), ModerationNote = null and
    /// UpdatedAt = now (the queue orders a visibility change by it). Visibility, the translations and <c>SavedRecipes</c>
    /// are untouched, and <b>no submission row</b> is added (a request does not count toward the daily limit).
    /// <c>Requested</c> other than Private or Public throws <see cref="ArgumentException"/>. Returns the new version.
    /// </summary>
    Task<RecipeVersion> RequestVisibilityAsync(UserRecipeVisibilityRequest command, CancellationToken cancellationToken);

    /// <summary>
    /// An admin declines the author's open visibility request. Any user recipe (no author check; deleted or not a user
    /// recipe: <see cref="EntityNotFoundException"/>), version check (<see cref="ConcurrencyConflictException"/>). 409
    /// <c>no-visibility-request</c> when RequestedVisibility is null or Visibility is not Public or Private. Sets
    /// RequestedVisibility = null, ModerationNote = <see cref="UserRecipeVisibilityDecline.Note"/>, UpdatedAt = now;
    /// Visibility and <c>SavedRecipes</c> stay. Writes the audit row in the same transaction (Action =
    /// <see cref="UserRecipeVisibilityDecline.Action"/>, TargetType "Recipe", TargetId = recipe id, DetailsJson =
    /// <see cref="UserRecipeVisibilityDecline.AuditDetailsJson"/>). Returns the new version.
    /// </summary>
    Task<RecipeVersion> DeclineVisibilityRequestAsync(UserRecipeVisibilityDecline command, CancellationToken cancellationToken);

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

/// <summary>
/// The admin queue of user recipes waiting for a decision (<c>GET /admin/submissions</c>). Read-only; scoped.
/// <para>
/// <b>Queue filter</b> (used by both methods): <c>Origin = User</c>, <c>DeletedAt</c> null, and either
/// <c>Visibility = Pending</c> (a new recipe or an edit) or <c>RequestedVisibility</c> not null with Visibility Public or
/// Private (a visibility change); and the author's account is <b>not soft-deleted</b> (<c>AspNetUsers.DeletedAt</c> null;
/// a recipe whose <c>AuthorId</c> is null is left out too).
/// </para>
/// </summary>
public interface IUserSubmissionReader
{
    /// <summary>
    /// The queue (see the filter above), oldest <see cref="UserSubmissionItem.SubmittedAt"/> first, then id.
    /// <paramref name="page"/> is 1-based, <paramref name="pageSize"/> 1..100.
    /// </summary>
    Task<UserSubmissionPage> ListPendingAsync(int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>The number of queue items (same filter; the "User recipes (n)" tab).</summary>
    Task<int> CountPendingAsync(CancellationToken cancellationToken);
}

/// <summary>A new user recipe.</summary>
/// <param name="AuthorId">The signed-in user.</param>
/// <param name="BaseSlug"><c>Slug.FromTitle</c> of the source-language title; the store makes it unique.</param>
/// <param name="Content">Content with the Source row and any Machine rows; Visibility is ignored.</param>
/// <param name="RequestedVisibility">What the author asked for: Private or Public (stored as <c>Recipe.RequestedVisibility</c>).</param>
public sealed record UserRecipeCreate(Guid AuthorId, string BaseSlug, AdminRecipeContent Content, Visibility RequestedVisibility);

/// <summary>An edit of the author's recipe.</summary>
/// <param name="RecipeId">Recipe id from the URL.</param>
/// <param name="AuthorId">The signed-in user.</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="Content">The complete new content (see <see cref="IUserRecipeStore.UpdateAsync"/>).</param>
/// <param name="RequestedVisibility">What the author asks for now: Private or Public.</param>
public sealed record UserRecipeUpdate(
    Guid RecipeId,
    Guid AuthorId,
    RecipeVersion ExpectedVersion,
    AdminRecipeContent Content,
    Visibility RequestedVisibility);

/// <summary>Soft delete by the author.</summary>
public sealed record UserRecipeDelete(Guid RecipeId, Guid AuthorId, RecipeVersion? ExpectedVersion);

/// <summary>Approve or reject (see <see cref="IUserRecipeStore.SetModerationAsync"/>).</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="NewVisibility">
/// Public or Private (approve: a submission, or an open visibility change), or Rejected (reject); anything else throws
/// <see cref="ArgumentException"/>. The handler approves with <c>RequestedVisibility</c> (kept through a rejection), or
/// Public when there is none (older rows only), for Pending and Rejected alike.
/// </param>
/// <param name="Note">Required for Rejected (non-blank, at most 1,000 chars); ignored for Public and Private.</param>
/// <param name="Actor">The admin.</param>
/// <param name="Action">The audit action code (<c>AuditActions</c>).</param>
/// <param name="AuditDetailsJson">Audit details (at most 4,000 chars).</param>
public sealed record UserRecipeModeration(
    Guid RecipeId,
    RecipeVersion ExpectedVersion,
    Visibility NewVisibility,
    string? Note,
    ActorContext Actor,
    string Action,
    string AuditDetailsJson);

/// <summary>The author asks to switch an approved recipe between private and public (see <see cref="IUserRecipeStore.RequestVisibilityAsync"/>).</summary>
/// <param name="RecipeId">Recipe id from the URL.</param>
/// <param name="AuthorId">The signed-in user (from the access token).</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="Requested">Private or Public.</param>
public sealed record UserRecipeVisibilityRequest(Guid RecipeId, Guid AuthorId, RecipeVersion ExpectedVersion, Visibility Requested);

/// <summary>An admin declines an open visibility request (see <see cref="IUserRecipeStore.DeclineVisibilityRequestAsync"/>).</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="ExpectedVersion">The decoded <c>If-Match</c>.</param>
/// <param name="Note">Why (trimmed plain text, 1..1,000 chars); stored as <c>ModerationNote</c>, the author sees it.</param>
/// <param name="Actor">The admin.</param>
/// <param name="Action">The audit action code (<c>AuditActions.UserRecipeDeclineVisibility</c>).</param>
/// <param name="AuditDetailsJson">Audit details (at most 4,000 chars).</param>
public sealed record UserRecipeVisibilityDecline(
    Guid RecipeId,
    RecipeVersion ExpectedVersion,
    string Note,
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
/// <param name="Visibility">Pending, Rejected, Public or Private.</param>
/// <param name="ModerationNote">The rejection (or declined-request) note, or null.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="CreatedAt">UTC.</param>
/// <param name="UpdatedAt">UTC.</param>
/// <param name="Languages">Every translation row, ordered bg, en, fi.</param>
/// <param name="Version">The current version, for the ETag.</param>
/// <param name="RequestedVisibility">
/// <c>Recipe.RequestedVisibility</c>: Private, Public or null. Pending or Rejected: the visibility it gets when approved;
/// Public or Private: an open change request.
/// </param>
/// <param name="InKitchen">True when the author has a visible <c>SavedRecipes</c> row for it (it is in their My Kitchen).</param>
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
    RecipeVersion Version,
    Visibility? RequestedVisibility,
    bool InKitchen);

/// <summary>One translation row of a user recipe.</summary>
public sealed record UserRecipeLanguage(Language Lang, string Title, TranslationStatus Status);

/// <summary>A page of the submission queue.</summary>
public sealed record UserSubmissionPage(IReadOnlyList<UserSubmissionItem> Items, int Page, int PageSize, int TotalCount);

/// <summary>A user recipe in the admin queue (see the filter on <see cref="IUserSubmissionReader"/>).</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="Slug">Slug.</param>
/// <param name="Title">The source-language title.</param>
/// <param name="SourceLanguage">The language with status Source.</param>
/// <param name="AuthorId">Author user id.</param>
/// <param name="AuthorName">The author's display name, or null.</param>
/// <param name="SubmittedAt">
/// When it entered the queue (UTC). For a Pending recipe: the author's latest submit or edit, from the
/// UserRecipeSubmissions ledger, falling back to the recipe's UpdatedAt for rows that predate the ledger (admin edits do
/// not change it). For a visibility change (Visibility Public or Private): the recipe's UpdatedAt (set by
/// <see cref="IUserRecipeStore.RequestVisibilityAsync"/>). The queue is ordered by it.
/// </param>
/// <param name="Languages">Languages with a shown translation (Source, Reviewed or Machine), ordered bg, en, fi.</param>
/// <param name="TranslationMissing">True when fewer than three languages are shown.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Visibility"><c>Recipe.Visibility</c>: Pending (a new recipe or edit), or Public / Private (a visibility change).</param>
/// <param name="RequestedVisibility"><c>Recipe.RequestedVisibility</c>: Private, Public, or null (older pending rows).</param>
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
    Course? Course,
    Visibility Visibility,
    Visibility? RequestedVisibility);
