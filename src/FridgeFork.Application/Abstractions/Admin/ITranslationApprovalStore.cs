using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// Approves and unapproves catalogue translations in bulk, and undoes approval batches
/// (<c>POST /admin/translations/approve|unapprove</c>, Wave 2.2). Implemented by domain-data, registered
/// <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Every command runs in one database transaction</b> (serializable, or repeatable-read with update locks on the
/// selected rows), including its audit row: either everything is applied or nothing is. Only catalogue recipes
/// (<see cref="Origin.Catalogue"/>) that are not soft-deleted (<c>Recipe.DeletedAt</c> null) and only Draft/Reviewed
/// translations (any language, Bg included: English-source recipes review Bg and Fi) are ever touched; a Source translation never changes status.
/// </para>
/// </summary>
public interface ITranslationApprovalStore
{
    /// <summary>
    /// Counts the translations a command on <paramref name="target"/> would change: those in
    /// <paramref name="fromStatus"/> (Draft for approve, Reviewed for unapprove). Used for the admin's confirmation
    /// dialog. Read-only.
    /// </summary>
    Task<int> CountAsync(ApprovalTarget target, TranslationStatus fromStatus, CancellationToken cancellationToken);

    /// <summary>
    /// Approves every <see cref="TranslationStatus.Draft"/> translation of <see cref="ApprovalCommand.Target"/>, in
    /// one transaction:
    /// <list type="number">
    /// <item>Selects the Draft translations (recipe × language) of the target. If their number differs from
    /// <see cref="ApprovalCommand.ExpectedCount"/>, throws <see cref="CountMismatchException"/> and changes nothing.</item>
    /// <item>Inserts an <see cref="ApprovalBatch"/> (AdminId = actor, CreatedAt = now, Langs, Scope,
    /// FilterJson = the target filter as camelCase JSON when Scope is Filter, Count).</item>
    /// <item>Sets each selected translation to <see cref="TranslationStatus.Reviewed"/>, ReviewedBy = actor,
    /// ReviewedAt = now, ApprovalBatchId = the batch, UpdatedAt = now.</item>
    /// <item>Sets to Reviewed every <b>Draft</b> product name in the same language of a product the approved recipes
    /// reference.</item>
    /// <item>Sets <see cref="Recipe.ClassificationStatus"/> to Confirmed on each approved recipe whose Course and
    /// Cuisine are both set.</item>
    /// <item>Appends an <see cref="AuditLog"/> row: Action <see cref="AuditActions.TranslationsApprove"/>,
    /// TargetType "ApprovalBatch", TargetId = batch id, DetailsJson { scope, langs, count }.</item>
    /// </list>
    /// With ExpectedCount 0 and nothing selected, it returns Count 0 and <c>BatchId</c> null without writing.
    /// </summary>
    Task<ApprovalOutcome> ApproveAsync(ApprovalCommand command, CancellationToken cancellationToken);

    /// <summary>
    /// The reverse of <see cref="ApproveAsync"/> for every <see cref="TranslationStatus.Reviewed"/> translation of the
    /// target, in one transaction: count check as above (<see cref="CountMismatchException"/>), then Status = Draft,
    /// ReviewedBy/ReviewedAt/ApprovalBatchId = null, UpdatedAt = now. Product names and classification are left as
    /// they are. No <see cref="ApprovalBatch"/> is created (BatchId is null in the outcome). Audit row:
    /// <see cref="AuditActions.TranslationsUnapprove"/>, TargetType "Recipe" (Selection: the single id, or none for
    /// more), DetailsJson { scope, langs, count, recipeIds (at most 100) }.
    /// </summary>
    Task<ApprovalOutcome> UnapproveAsync(ApprovalCommand command, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes one batch, in one transaction: every translation still pointing at the batch and still Reviewed goes
    /// back to Draft (ReviewedBy/ReviewedAt/ApprovalBatchId = null, UpdatedAt = now); the batch gets UndoneAt = now,
    /// UndoneBy = actor. Product names and classification are left as they are. Audit row
    /// <see cref="AuditActions.ApprovalBatchUndo"/>, TargetType "ApprovalBatch", TargetId = batch id.
    /// <para>
    /// Throws <see cref="EntityNotFoundException"/> when the batch does not exist, and
    /// <see cref="StateConflictException"/> with code <c>batch-already-undone</c> when it was already undone.
    /// The outcome's Count is the number of translations reverted (it may be below the batch's Count when some were
    /// edited or unapproved since).
    /// </para>
    /// </summary>
    Task<ApprovalOutcome> UndoBatchAsync(UndoBatchCommand command, CancellationToken cancellationToken);
}

/// <summary>Which translations a bulk command applies to.</summary>
/// <param name="Scope">
/// <see cref="ApprovalScope.Selection"/>: the recipes in <see cref="RecipeIds"/>;
/// <see cref="ApprovalScope.Filter"/>: the recipes matching <see cref="Filter"/> (its <c>Lang</c> and <c>Status</c>
/// fields are ignored; <see cref="Langs"/> and the command decide);
/// <see cref="ApprovalScope.All"/>: every catalogue recipe.
/// </param>
/// <param name="Langs">The languages to change: any of Bg, En, Fi (validated, distinct, non-empty). Do not filter Bg out: only Draft/Reviewed rows are selected, so Source rows are never touched.</param>
/// <param name="RecipeIds">Selection only: distinct recipe ids (validated 1..500). Ids that are not catalogue recipes are ignored.</param>
/// <param name="Filter">Filter only: the review-queue filter the admin confirmed.</param>
public sealed record ApprovalTarget(
    ApprovalScope Scope,
    IReadOnlyList<Language> Langs,
    IReadOnlyList<Guid>? RecipeIds = null,
    ReviewQueueFilter? Filter = null);

/// <summary>A bulk approve or unapprove.</summary>
/// <param name="Target">What to change.</param>
/// <param name="ExpectedCount">The number of translations the admin confirmed (from <see cref="ITranslationApprovalStore.CountAsync"/> or the queue counts).</param>
/// <param name="Actor">The admin, from the access token.</param>
public sealed record ApprovalCommand(ApprovalTarget Target, int ExpectedCount, ActorContext Actor);

/// <summary>Undo of one approval batch.</summary>
/// <param name="BatchId">The <see cref="ApprovalBatch"/> id.</param>
/// <param name="Actor">The admin, from the access token.</param>
public sealed record UndoBatchCommand(Guid BatchId, ActorContext Actor);

/// <summary>The result of a bulk command.</summary>
/// <param name="BatchId">The created (approve) or undone (undo) batch; null for unapprove and for no-op approvals.</param>
/// <param name="Count">Translations changed.</param>
/// <param name="RecipeIds">
/// Distinct ids of the recipes whose translations changed. The handler passes them to the catalogue index refresh,
/// so recipes appear in or disappear from search without a full reload.
/// </param>
public sealed record ApprovalOutcome(Guid? BatchId, int Count, IReadOnlyList<Guid> RecipeIds);
