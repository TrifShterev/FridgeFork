using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.ReviewQueue;

/// <summary>
/// Review-queue input (<c>GET /api/v1/admin/review-queue</c>). The filter language is <c>reviewLang</c>, because
/// <c>lang</c> is the response language everywhere.
/// </summary>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
/// <param name="ReviewLang">The language <c>status</c> applies to: en or fi; null = EN or FI.</param>
/// <param name="Status">Translation status to match (usually draft or reviewed).</param>
/// <param name="Course">Exact course.</param>
/// <param name="Cuisine">Exact lower-case cuisine code.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Search">Accent- and case-insensitive text in any title or the slug (max 100 chars).</param>
/// <param name="MinMinutes">Cooking time lower bound in minutes (inclusive, 1..1440) on the total time; with either bound set, recipes with unknown time (0) are excluded.</param>
/// <param name="MaxMinutes">Cooking time upper bound in minutes (inclusive, 1..1440, not below <c>minMinutes</c>).</param>
public sealed record ReviewQueueRequest(
    int? Page,
    int? PageSize,
    Language? ReviewLang,
    TranslationStatus? Status,
    Course? Course,
    string? Cuisine,
    ClassificationStatus? Classification,
    string? Search,
    int? MinMinutes = null,
    int? MaxMinutes = null)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    public ReviewQueueQuery ToQuery() => new(
        new ReviewQueueFilter(
            ReviewLang,
            Status,
            Course,
            string.IsNullOrWhiteSpace(Cuisine) ? null : Cuisine.Trim(),
            Classification,
            string.IsNullOrWhiteSpace(Search) ? null : Search.Trim())
        {
            MinMinutes = MinMinutes,
            MaxMinutes = MaxMinutes,
        },
        Page ?? 1,
        PageSize ?? DefaultPageSize);
}

/// <summary>Rules for <see cref="ReviewQueueRequest"/>.</summary>
public sealed class ReviewQueueRequestValidator : AbstractValidator<ReviewQueueRequest>
{
    public const int MaxSearchLength = 100;

    public ReviewQueueRequestValidator()
    {
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, ReviewQueueRequest.MaxPageSize).When(r => r.PageSize is not null);
        RuleFor(r => r.ReviewLang).IsInEnum().NotEqual(Language.Bg).When(r => r.ReviewLang is not null);
        RuleFor(r => r.Status).IsInEnum().When(r => r.Status is not null);
        RuleFor(r => r.Course).IsInEnum().When(r => r.Course is not null);
        RuleFor(r => r.Classification).IsInEnum().When(r => r.Classification is not null);
        RuleFor(r => r.Cuisine!).CuisineCode().When(r => !string.IsNullOrWhiteSpace(r.Cuisine));
        RuleFor(r => r.Search).MaximumLength(MaxSearchLength);
        this.ApplyCookingTime(r => r.MinMinutes, r => r.MaxMinutes, nameof(ReviewQueueRequest.MinMinutes), nameof(ReviewQueueRequest.MaxMinutes));
    }
}

/// <summary>Shared rule for cuisine codes ("bulgarian", "middle-eastern").</summary>
public static class CuisineRules
{
    public const int MaxLength = 40;

    public static IRuleBuilderOptions<T, string> CuisineCode<T>(this IRuleBuilder<T, string> rule) =>
        rule.MaximumLength(MaxLength).Matches(@"\A[a-z]+(?:-[a-z]+)*\z");
}

/// <summary>Number of EN/FI translations per status.</summary>
/// <param name="Source">Source (not used for EN/FI catalogue translations; normally 0).</param>
/// <param name="Draft">Waiting for review.</param>
/// <param name="Reviewed">Approved.</param>
/// <param name="Machine">Machine translations (normally 0 for the catalogue).</param>
/// <param name="Submissions">User-submitted recipes waiting for approval (the "User recipes" tab; not affected by the filters; list them with <c>GET /admin/submissions</c>).</param>
public sealed record StatusCountsDto(int Source, int Draft, int Reviewed, int Machine, int Submissions);

/// <summary>An EN/FI translation in the queue.</summary>
/// <param name="Lang">en or fi.</param>
/// <param name="Title">Translated title.</param>
/// <param name="Status">Review state.</param>
/// <param name="ReviewedAt">When it was approved, or null.</param>
public sealed record ReviewQueueTranslationDto(Language Lang, string Title, TranslationStatus Status, DateTimeOffset? ReviewedAt);

/// <summary>A recipe in the queue.</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="Slug">Recipe slug.</param>
/// <param name="TitleBg">Bulgarian (source) title.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Translations">EN and FI translations (en first).</param>
/// <param name="UpdatedAt">Last change.</param>
public sealed record ReviewQueueItemDto(
    Guid RecipeId,
    string Slug,
    string TitleBg,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    IReadOnlyList<ReviewQueueTranslationDto> Translations,
    DateTimeOffset UpdatedAt);

/// <summary>A page of the review queue.</summary>
/// <param name="Items">The page's recipes, by Bulgarian title.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Recipes matching the whole filter.</param>
/// <param name="Counts">
/// Translations per status over the recipes matching every filter except <c>status</c> (only <c>reviewLang</c> when
/// set): the numbers on the status tabs, and the <c>expectedCount</c> for "approve all matching".
/// </param>
public sealed record ReviewQueueResponse(
    IReadOnlyList<ReviewQueueItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    StatusCountsDto Counts);

/// <summary>Use case: the admin review queue (paged, filtered, with counts per status).</summary>
public sealed class GetReviewQueueHandler(IReviewQueueReader reader, IUserSubmissionReader submissions, ICurrentUser caller)
{
    public async Task<ReviewQueueResponse> HandleAsync(ReviewQueueRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireAdmin();

        var page = await reader.GetPageAsync(request.ToQuery(), cancellationToken);
        int Count(TranslationStatus status) => page.CountsByStatus.TryGetValue(status, out var n) ? n : 0;

        return new ReviewQueueResponse(
            [.. page.Items.Select(i => new ReviewQueueItemDto(
                i.RecipeId,
                i.Slug,
                i.TitleBg,
                i.Course,
                i.Cuisine,
                i.Classification,
                [.. i.Translations.Select(t => new ReviewQueueTranslationDto(t.Lang, t.Title, t.Status, Utc.From(t.ReviewedAt)))],
                Utc.From(i.UpdatedAt)))],
            page.Page,
            page.PageSize,
            page.TotalCount,
            new StatusCountsDto(
                Count(TranslationStatus.Source),
                Count(TranslationStatus.Draft),
                Count(TranslationStatus.Reviewed),
                Count(TranslationStatus.Machine),
                await submissions.CountPendingAsync(cancellationToken)));
    }
}
