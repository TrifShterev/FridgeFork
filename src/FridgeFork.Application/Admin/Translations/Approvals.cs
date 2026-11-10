using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.Translations;

/// <summary>The review-queue filter a bulk command targets (its language and status come from the command).</summary>
/// <param name="Course">Exact course.</param>
/// <param name="Cuisine">Exact cuisine code.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Search">Text in any title or the slug (max 100 chars).</param>
/// <param name="MinMinutes">Cooking time lower bound in minutes (inclusive, 1..1440), as in the review queue; with either bound set, recipes with unknown time (0) are excluded.</param>
/// <param name="MaxMinutes">Cooking time upper bound in minutes (inclusive, 1..1440, not below <c>minMinutes</c>), as in the review queue.</param>
public sealed record ApprovalFilterDto(
    Course? Course,
    string? Cuisine,
    ClassificationStatus? Classification,
    string? Search,
    int? MinMinutes = null,
    int? MaxMinutes = null)
{
    public ReviewQueueFilter ToFilter() => new(
        null,
        null,
        Course,
        string.IsNullOrWhiteSpace(Cuisine) ? null : Cuisine.Trim(),
        Classification,
        string.IsNullOrWhiteSpace(Search) ? null : Search.Trim())
    {
        MinMinutes = MinMinutes,
        MaxMinutes = MaxMinutes,
    };
}

/// <summary>
/// Bulk approve or unapprove (<c>POST /api/v1/admin/translations/approve</c> and <c>/unapprove</c>).
/// </summary>
/// <param name="Scope"><c>selection</c> (the <c>recipeIds</c>), <c>filter</c> (everything matching <c>filter</c>) or <c>all</c>.</param>
/// <param name="Langs">Any of bg, en, fi. Only draft (approve) or reviewed (unapprove) translations change, so a recipe's source-language text is never touched: bg is approvable on English-source recipes.</param>
/// <param name="RecipeIds">Selection only: 1..500 distinct ids to approve, 1..90 to unapprove.</param>
/// <param name="Filter">Filter only: the confirmed queue filter.</param>
/// <param name="ExpectedCount">
/// The number of translations the admin confirmed (from <c>POST /admin/translations/preview</c> or the queue counts).
/// When the server counts differently, nothing changes and the answer is 409 <c>count-mismatch</c> with
/// <c>expectedCount</c> and <c>actualCount</c>.
/// </param>
public sealed record ApprovalRequest(
    ApprovalScope Scope,
    IReadOnlyList<Language> Langs,
    IReadOnlyList<Guid>? RecipeIds,
    ApprovalFilterDto? Filter,
    int ExpectedCount)
{
    public ApprovalTarget ToTarget() => ApprovalTargets.From(Scope, Langs, RecipeIds, Filter);
}

/// <summary>What a bulk command would change (<c>POST /api/v1/admin/translations/preview</c>), for the confirmation dialog.</summary>
/// <param name="Action">approve (counts drafts) or unapprove (counts reviewed).</param>
/// <param name="Scope">As in <see cref="ApprovalRequest"/>.</param>
/// <param name="Langs">As in <see cref="ApprovalRequest"/>.</param>
/// <param name="RecipeIds">As in <see cref="ApprovalRequest"/>.</param>
/// <param name="Filter">As in <see cref="ApprovalRequest"/>.</param>
public sealed record ApprovalPreviewRequest(
    ApprovalAction Action,
    ApprovalScope Scope,
    IReadOnlyList<Language> Langs,
    IReadOnlyList<Guid>? RecipeIds,
    ApprovalFilterDto? Filter)
{
    public ApprovalTarget ToTarget() => ApprovalTargets.From(Scope, Langs, RecipeIds, Filter);
}

/// <summary>A bulk command.</summary>
public enum ApprovalAction
{
    Approve = 0,
    Unapprove = 1,
}

/// <summary>The number a bulk command would change.</summary>
/// <param name="Count">Translations (recipe × language).</param>
public sealed record ApprovalPreviewResponse(int Count);

/// <summary>The result of a bulk command.</summary>
/// <param name="BatchId">The approval batch (approve: undo it with <c>POST /admin/approval-batches/{id}/undo</c>; undo: the undone batch); null for unapprove and for an approval that changed nothing.</param>
/// <param name="Count">Translations changed.</param>
/// <param name="RecipeCount">Recipes affected.</param>
/// <param name="CatalogueUpdated">False when the in-process catalogue update failed (run <c>POST /admin/catalogue/reload</c>).</param>
public sealed record ApprovalResultResponse(Guid? BatchId, int Count, int RecipeCount, bool CatalogueUpdated);

/// <summary>Undo input (<c>POST /api/v1/admin/approval-batches/{batchId}/undo</c>).</summary>
public sealed record UndoBatchRequest(Guid BatchId);

internal static class ApprovalTargets
{
    public static ApprovalTarget From(ApprovalScope scope, IReadOnlyList<Language> langs, IReadOnlyList<Guid>? recipeIds, ApprovalFilterDto? filter) =>
        new(
            scope,
            [.. langs.Distinct().Order()],
            scope == ApprovalScope.Selection ? [.. (recipeIds ?? []).Distinct()] : null,
            scope == ApprovalScope.Filter ? filter?.ToFilter() : null);
}

/// <summary>Shared target rules.</summary>
internal static class ApprovalTargetRules
{
    /// <summary>Approve selections: the audit row holds no ids, so up to 500.</summary>
    public const int MaxApproveSelection = 500;

    /// <summary>
    /// Unapprove selections: the audit row lists the recipe ids (36 chars each) in its 4,000-char details, so at most
    /// 90 per command.
    /// </summary>
    public const int MaxUnapproveSelection = 90;

    public static void Apply<T>(
        AbstractValidator<T> validator,
        Func<T, ApprovalScope> scope,
        Func<T, IReadOnlyList<Language>> langs,
        Func<T, IReadOnlyList<Guid>?> recipeIds,
        Func<T, ApprovalFilterDto?> filter,
        Func<T, int> maxSelection)
    {
        validator.RuleFor(r => scope(r)).IsInEnum().OverridePropertyName("scope");
        validator.RuleFor(r => langs(r)).NotEmpty().OverridePropertyName("langs");
        validator.RuleForEach(r => langs(r)).IsInEnum().OverridePropertyName("langs");
        validator.RuleFor(r => langs(r).Distinct().Count()).Equal(r => langs(r).Count).When(r => langs(r) is not null).OverridePropertyName("langs");

        validator.When(r => scope(r) == ApprovalScope.Selection, () =>
        {
            validator.RuleFor(r => recipeIds(r)).NotEmpty().OverridePropertyName("recipeIds");
            validator.RuleFor(r => recipeIds(r)!.Count).LessThanOrEqualTo(r => maxSelection(r)).When(r => recipeIds(r) is not null).OverridePropertyName("recipeIds");
            validator.RuleFor(r => recipeIds(r)!.Distinct().Count()).Equal(r => recipeIds(r)!.Count).When(r => recipeIds(r) is not null).OverridePropertyName("recipeIds");
            validator.RuleForEach(r => recipeIds(r)).NotEmpty().OverridePropertyName("recipeIds");
            validator.RuleFor(r => filter(r)).Null().OverridePropertyName("filter");
        });

        validator.When(r => scope(r) == ApprovalScope.Filter, () =>
        {
            validator.RuleFor(r => filter(r)).NotNull().OverridePropertyName("filter");
            validator.RuleFor(r => recipeIds(r)).Null().OverridePropertyName("recipeIds");
            validator.RuleFor(r => filter(r)!.Course).IsInEnum().When(r => filter(r)?.Course is not null).OverridePropertyName("filter.course");
            validator.RuleFor(r => filter(r)!.Classification).IsInEnum().When(r => filter(r)?.Classification is not null).OverridePropertyName("filter.classification");
            validator.RuleFor(r => filter(r)!.Cuisine!).CuisineCode().When(r => !string.IsNullOrWhiteSpace(filter(r)?.Cuisine)).OverridePropertyName("filter.cuisine");
            validator.RuleFor(r => filter(r)!.Search).MaximumLength(ReviewQueueRequestValidator.MaxSearchLength).When(r => filter(r) is not null).OverridePropertyName("filter.search");
            validator.ApplyCookingTime(r => filter(r)?.MinMinutes, r => filter(r)?.MaxMinutes, "filter.minMinutes", "filter.maxMinutes", when: r => filter(r) is not null);
        });

        validator.When(r => scope(r) == ApprovalScope.All, () =>
        {
            validator.RuleFor(r => recipeIds(r)).Null().OverridePropertyName("recipeIds");
            validator.RuleFor(r => filter(r)).Null().OverridePropertyName("filter");
        });
    }
}

/// <summary>Rules for <see cref="ApprovalRequest"/>. The selection cap depends on the command, so each has its own validator.</summary>
public sealed class ApproveRequestValidator : AbstractValidator<ApprovalRequest>
{
    public ApproveRequestValidator()
    {
        ApprovalTargetRules.Apply(this, r => r.Scope, r => r.Langs, r => r.RecipeIds, r => r.Filter, _ => ApprovalTargetRules.MaxApproveSelection);
        RuleFor(r => r.ExpectedCount).InclusiveBetween(0, 1_000_000);
    }
}

/// <summary>Rules for an unapprove <see cref="ApprovalRequest"/> (selection capped at 90).</summary>
public sealed class UnapproveRequestValidator : AbstractValidator<UnapproveCommand>
{
    public UnapproveRequestValidator()
    {
        ApprovalTargetRules.Apply(this, c => c.Request.Scope, c => c.Request.Langs, c => c.Request.RecipeIds, c => c.Request.Filter, _ => ApprovalTargetRules.MaxUnapproveSelection);
        RuleFor(c => c.Request.ExpectedCount).InclusiveBetween(0, 1_000_000).OverridePropertyName("expectedCount");
    }
}

/// <summary>Wraps an unapprove <see cref="ApprovalRequest"/>, so it gets its own validator.</summary>
public sealed record UnapproveCommand(ApprovalRequest Request);

/// <summary>Rules for <see cref="ApprovalPreviewRequest"/>.</summary>
public sealed class ApprovalPreviewRequestValidator : AbstractValidator<ApprovalPreviewRequest>
{
    public ApprovalPreviewRequestValidator()
    {
        RuleFor(r => r.Action).IsInEnum();
        ApprovalTargetRules.Apply(
            this, r => r.Scope, r => r.Langs, r => r.RecipeIds, r => r.Filter,
            r => r.Action == ApprovalAction.Unapprove ? ApprovalTargetRules.MaxUnapproveSelection : ApprovalTargetRules.MaxApproveSelection);
    }
}

/// <summary>Rules for <see cref="UndoBatchRequest"/>.</summary>
public sealed class UndoBatchRequestValidator : AbstractValidator<UndoBatchRequest>
{
    public UndoBatchRequestValidator()
    {
        RuleFor(r => r.BatchId).NotEmpty();
    }
}

/// <summary>Use case: count what a bulk command would change. Read-only.</summary>
public sealed class PreviewApprovalHandler(ITranslationApprovalStore store, ICurrentUser caller)
{
    public async Task<ApprovalPreviewResponse> HandleAsync(ApprovalPreviewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireAdmin();
        var from = request.Action == ApprovalAction.Approve ? TranslationStatus.Draft : TranslationStatus.Reviewed;
        return new ApprovalPreviewResponse(await store.CountAsync(request.ToTarget(), from, cancellationToken));
    }
}

/// <summary>
/// Use case: approve every draft translation of the target as one undoable batch, with its draft product names and
/// the recipes' course and cuisine (one transaction, audited <c>translations.approve</c> by the store; 409 when the
/// count differs from <c>expectedCount</c>). The approved recipes are then refreshed in the catalogue index.
/// </summary>
public sealed class ApproveTranslationsHandler(ITranslationApprovalStore store, CatalogueIndexUpdater index, ICurrentUser caller)
{
    public async Task<ApprovalResultResponse> HandleAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();
        var outcome = await store.ApproveAsync(new ApprovalCommand(request.ToTarget(), request.ExpectedCount, actor), cancellationToken);
        return await ApprovalResults.CompleteAsync(outcome, index, cancellationToken);
    }
}

/// <summary>
/// Use case: put reviewed translations of the target back to draft (one transaction, audited
/// <c>translations.unapprove</c>; 409 on a count mismatch). Their recipes leave the public catalogue at once.
/// </summary>
public sealed class UnapproveTranslationsHandler(ITranslationApprovalStore store, CatalogueIndexUpdater index, ICurrentUser caller)
{
    public async Task<ApprovalResultResponse> HandleAsync(UnapproveCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var request = command.Request;
        var outcome = await store.UnapproveAsync(new ApprovalCommand(request.ToTarget(), request.ExpectedCount, actor), cancellationToken);
        return await ApprovalResults.CompleteAsync(outcome, index, cancellationToken);
    }
}

/// <summary>
/// Use case: undo one approval batch (translations still in it go back to draft; audited
/// <c>translations.undo-batch</c>; 404 unknown batch, 409 <c>batch-already-undone</c>).
/// </summary>
public sealed class UndoApprovalBatchHandler(ITranslationApprovalStore store, CatalogueIndexUpdater index, ICurrentUser caller)
{
    public async Task<ApprovalResultResponse> HandleAsync(UndoBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();
        var outcome = await store.UndoBatchAsync(new UndoBatchCommand(request.BatchId, actor), cancellationToken);
        return await ApprovalResults.CompleteAsync(outcome, index, cancellationToken);
    }
}

internal static class ApprovalResults
{
    public static async Task<ApprovalResultResponse> CompleteAsync(ApprovalOutcome outcome, CatalogueIndexUpdater index, CancellationToken cancellationToken)
    {
        var updated = outcome.RecipeIds.Count == 0 || await index.RefreshAsync(outcome.RecipeIds, cancellationToken);
        return new ApprovalResultResponse(outcome.BatchId, outcome.Count, outcome.RecipeIds.Count, updated);
    }
}
