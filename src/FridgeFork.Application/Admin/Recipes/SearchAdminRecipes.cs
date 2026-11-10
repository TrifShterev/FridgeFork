using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.Recipes;

/// <summary>
/// Admin recipe list input (<c>GET /api/v1/admin/recipes</c>). Every recipe is listed, whatever its origin,
/// visibility or translation statuses; soft-deleted ones only on request (<c>deleted</c>).
/// </summary>
/// <param name="Q">Free text (max 100 chars): slug, title in any language, or a product name of an ingredient. Accent- and case-insensitive.</param>
/// <param name="Origin">Exact origin.</param>
/// <param name="Visibility">Exact visibility.</param>
/// <param name="Course">Exact course.</param>
/// <param name="Cuisine">Exact lower-case cuisine code.</param>
/// <param name="Difficulty">Exact difficulty.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="BgStatus">The Bulgarian translation's status, or <c>missing</c>.</param>
/// <param name="EnStatus">The English translation's status, or <c>missing</c>.</param>
/// <param name="FiStatus">The Finnish translation's status, or <c>missing</c>.</param>
/// <param name="Deleted">exclude (default), include or only soft-deleted recipes.</param>
/// <param name="Sort">Order (default updatedDesc).</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
/// <param name="MinMinutes">Cooking time lower bound in minutes (inclusive, 1..1440) on the total time; with either bound set, recipes with unknown time (0) are excluded.</param>
/// <param name="MaxMinutes">Cooking time upper bound in minutes (inclusive, 1..1440, not below <c>minMinutes</c>).</param>
public sealed record AdminRecipeListRequest(
    string? Q,
    Origin? Origin,
    Visibility? Visibility,
    Course? Course,
    string? Cuisine,
    Difficulty? Difficulty,
    ClassificationStatus? Classification,
    TranslationStateFilter? BgStatus,
    TranslationStateFilter? EnStatus,
    TranslationStateFilter? FiStatus,
    DeletedFilter? Deleted,
    AdminRecipeSort? Sort,
    int? Page,
    int? PageSize,
    int? MinMinutes = null,
    int? MaxMinutes = null)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    public AdminRecipeSearchQuery ToQuery(Language displayLang)
    {
        var states = new Dictionary<Language, TranslationStateFilter>();
        if (BgStatus is { } bg)
        {
            states[Language.Bg] = bg;
        }

        if (EnStatus is { } en)
        {
            states[Language.En] = en;
        }

        if (FiStatus is { } fi)
        {
            states[Language.Fi] = fi;
        }

        return new AdminRecipeSearchQuery(
            string.IsNullOrWhiteSpace(Q) ? null : Q.Trim(),
            Origin,
            Visibility,
            Course,
            string.IsNullOrWhiteSpace(Cuisine) ? null : Cuisine.Trim(),
            Difficulty,
            Classification,
            states,
            Deleted ?? DeletedFilter.Exclude,
            displayLang,
            Sort ?? AdminRecipeSort.UpdatedDesc,
            Page ?? 1,
            PageSize ?? DefaultPageSize)
        {
            MinMinutes = MinMinutes,
            MaxMinutes = MaxMinutes,
        };
    }
}

/// <summary>Rules for <see cref="AdminRecipeListRequest"/>.</summary>
public sealed class AdminRecipeListRequestValidator : AbstractValidator<AdminRecipeListRequest>
{
    public const int MaxTextLength = 100;

    public AdminRecipeListRequestValidator()
    {
        RuleFor(r => r.Q).MaximumLength(MaxTextLength).PlainTextLine();
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, AdminRecipeListRequest.MaxPageSize).When(r => r.PageSize is not null);
        this.ApplyCookingTime(r => r.MinMinutes, r => r.MaxMinutes, nameof(AdminRecipeListRequest.MinMinutes), nameof(AdminRecipeListRequest.MaxMinutes));
        RuleFor(r => r.Origin).IsInEnum().When(r => r.Origin is not null);
        RuleFor(r => r.Visibility).IsInEnum().When(r => r.Visibility is not null);
        RuleFor(r => r.Course).IsInEnum().When(r => r.Course is not null);
        RuleFor(r => r.Difficulty).IsInEnum().When(r => r.Difficulty is not null);
        RuleFor(r => r.Classification).IsInEnum().When(r => r.Classification is not null);
        RuleFor(r => r.BgStatus).IsInEnum().When(r => r.BgStatus is not null);
        RuleFor(r => r.EnStatus).IsInEnum().When(r => r.EnStatus is not null);
        RuleFor(r => r.FiStatus).IsInEnum().When(r => r.FiStatus is not null);
        RuleFor(r => r.Deleted).IsInEnum().When(r => r.Deleted is not null);
        RuleFor(r => r.Sort).IsInEnum().When(r => r.Sort is not null);
        RuleFor(r => r.Cuisine!).CuisineCode().When(r => !string.IsNullOrWhiteSpace(r.Cuisine));
    }
}

/// <summary>A recipe's title in one language with its status.</summary>
/// <param name="Lang">Language.</param>
/// <param name="Title">Title.</param>
/// <param name="Status">source, draft, reviewed or machine.</param>
public sealed record AdminRecipeTitleDto(Language Lang, string Title, TranslationStatus Status);

/// <summary>A recipe in the admin list.</summary>
/// <param name="Id">Recipe id (open it with <c>GET /admin/recipes/{id}</c>).</param>
/// <param name="Slug">Slug.</param>
/// <param name="Title">The title in the request language, or the source-language one (then the Bulgarian one, then the first present) when missing.</param>
/// <param name="TitleLang">The language <paramref name="Title"/> is in.</param>
/// <param name="Origin">catalogue, web or user.</param>
/// <param name="Visibility">private, pending, public or rejected.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Minutes">Total time.</param>
/// <param name="BaseServings">Servings.</param>
/// <param name="IngredientCount">Ingredient lines.</param>
/// <param name="StepCount">Steps.</param>
/// <param name="HasImage">Has a photo.</param>
/// <param name="Translations">Every language's title and status (bg, en, fi as present). A language not listed is missing.</param>
/// <param name="CreatedAt">Created.</param>
/// <param name="UpdatedAt">Last change.</param>
/// <param name="DeletedAt">When soft-deleted, or null.</param>
public sealed record AdminRecipeSummaryDto(
    Guid Id,
    string Slug,
    string Title,
    Language TitleLang,
    Origin Origin,
    Visibility Visibility,
    Course? Course,
    string? Cuisine,
    Difficulty? Difficulty,
    ClassificationStatus Classification,
    int Minutes,
    int BaseServings,
    int IngredientCount,
    int StepCount,
    bool HasImage,
    IReadOnlyList<AdminRecipeTitleDto> Translations,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

/// <summary>A page of the admin recipe list.</summary>
/// <param name="Items">The page's recipes.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Recipes matching the whole query.</param>
public sealed record AdminRecipeListResponse(IReadOnlyList<AdminRecipeSummaryDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Use case: search and page every recipe in the database for the admin (read-only).</summary>
public sealed class SearchAdminRecipesHandler(IAdminRecipeSearch search, ICurrentUser caller)
{
    public async Task<AdminRecipeListResponse> HandleAsync(AdminRecipeListRequest request, Language displayLang, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireAdmin();

        var query = request.ToQuery(displayLang);
        var page = await search.SearchAsync(query, cancellationToken);

        return new AdminRecipeListResponse(
            [.. page.Items.Select(i => ToDto(i, displayLang))],
            query.Page,
            query.PageSize,
            page.TotalCount);
    }

    private static AdminRecipeSummaryDto ToDto(AdminRecipeSummary item, Language displayLang)
    {
        var titles = item.Translations.OrderBy(t => t.Lang).ToList();
        var shown = titles.FirstOrDefault(t => t.Lang == displayLang)
            ?? titles.FirstOrDefault(t => t.Status == TranslationStatus.Source)
            ?? titles.FirstOrDefault(t => t.Lang == Language.Bg)
            ?? titles.FirstOrDefault();

        return new AdminRecipeSummaryDto(
            item.Id,
            item.Slug,
            shown?.Title ?? item.Slug,
            shown?.Lang ?? Language.Bg,
            item.Origin,
            item.Visibility,
            item.Course,
            item.Cuisine,
            item.Difficulty,
            item.Classification,
            item.Minutes,
            item.BaseServings,
            item.IngredientCount,
            item.StepCount,
            item.HasImage,
            [.. titles.Select(t => new AdminRecipeTitleDto(t.Lang, t.Title, t.Status))],
            Utc.From(item.CreatedAt),
            Utc.From(item.UpdatedAt),
            Utc.From(item.DeletedAt));
    }
}
