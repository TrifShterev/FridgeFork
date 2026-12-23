using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Admin.Nutrition;

// Admin → Nutrition → Recipes (docs/nutrition-recipe-review-plan.md): the recipes a plausibility rule flagged, and accept /
// undo. Admin and above; not behind the public nutrition switch.

// ---------------------------------------------------------------- Contracts

/// <summary>Status filter of the flagged-recipe list.</summary>
public enum RecipeReviewStatusFilter
{
    /// <summary>High and Medium: the recipes whose values would show everywhere (the default).</summary>
    HighAndMedium = 0,

    High = 1,
    Medium = 2,
    Low = 3,

    /// <summary>Only results that do not fit the stored precision (<c>outOfRange</c>) are both flagged and unavailable.</summary>
    Unavailable = 4,

    /// <summary>Every status.</summary>
    All = 5,
}

/// <summary>Reason filter of the flagged-recipe list: <c>any</c>, or one <see cref="PlausibilityRule"/> by the same name.</summary>
public enum RecipeReviewReasonFilter
{
    /// <summary>No filter.</summary>
    Any = 0,

    EnergyPerServing = 1,
    EnergyDensity = 2,
    DominantLine = 3,
    OutOfRange = 4,
}

/// <summary>Input of <c>GET /api/v1/admin/nutrition/recipes</c>.</summary>
/// <param name="Status">Nutrition status (default <c>highAndMedium</c>).</param>
/// <param name="Reason">The rule that fired (default <c>any</c>).</param>
/// <param name="Review">Review state (default <c>needsReview</c>).</param>
/// <param name="Q">Title or slug search, 1–100 characters of plain text, or null.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="Lang">The language of the titles (shown and searched) and product names.</param>
public sealed record RecipeNutritionReviewQuery(
    RecipeReviewStatusFilter? Status,
    RecipeReviewReasonFilter? Reason,
    RecipeReviewStateFilter? Review,
    string? Q,
    int? Page,
    Language Lang)
{
    public const int PageSize = 50;
    public const int MaxSearchLength = 100;
}

/// <summary>Rules for <see cref="RecipeNutritionReviewQuery"/>.</summary>
public sealed class RecipeNutritionReviewQueryValidator : AbstractValidator<RecipeNutritionReviewQuery>
{
    public RecipeNutritionReviewQueryValidator()
    {
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.Reason).IsInEnum().When(q => q.Reason is not null);
        RuleFor(q => q.Review).IsInEnum().When(q => q.Review is not null);
        RuleFor(q => q.Q).Cascade(CascadeMode.Stop)
            .Must(q => q!.Trim().Length <= RecipeNutritionReviewQuery.MaxSearchLength)
            .WithMessage($"'q' must be at most {RecipeNutritionReviewQuery.MaxSearchLength} characters.")
            .PlainTextLine()
            .When(q => !string.IsNullOrWhiteSpace(q.Q));
        RuleFor(q => q.Page).InclusiveBetween(1, 100_000).When(q => q.Page is not null);
        RuleFor(q => q.Lang).IsInEnum();
    }
}

/// <summary>
/// Why a plausibility rule flagged a recipe. The details are worked out live from the current inputs; they are all null when
/// the live calculation does not give the stored reasons (the recipe or a product changed and waits for its recalculation).
/// </summary>
/// <param name="Rule"><c>energyPerServing</c> (below 15 or above 2,500 kcal), <c>energyDensity</c> (above 900 kcal per 100 g of ingredients), <c>dominantLine</c> (one ingredient gives more than 80 % of the energy, above 500 kcal per serving) or <c>outOfRange</c> (a total too large to store).</param>
/// <param name="Value">
/// The value behind the rule: kcal per serving, kcal per 100 g of ingredients, the ingredient's share of the energy (0 to 1), or
/// the whole recipe's kcal for <c>outOfRange</c>. Null without details.
/// </param>
/// <param name="ProductId"><c>dominantLine</c> only: the ingredient's product; else null.</param>
/// <param name="ProductName"><c>dominantLine</c> only: its name in the requested language (plain text), or null when not known.</param>
public sealed record AdminRecipeReviewReasonDto(PlausibilityRule Rule, decimal? Value, Guid? ProductId, string? ProductName);

/// <summary>A flagged recipe in the review list.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug">Its slug (link to the recipe page).</param>
/// <param name="Title">Its title in the requested language, else in its source language (plain text).</param>
/// <param name="Status">The stored nutrition status.</param>
/// <param name="KcalPerServing">The stored energy per serving (up to 3 decimals), or null when <c>unavailable</c>.</param>
/// <param name="BaseServings">The servings the stored values are for.</param>
/// <param name="NeedsReview">True: hidden from the public until accepted or fixed. False: a valid acceptance covers the reasons.</param>
/// <param name="CanAccept">True when <c>PUT .../review</c> with <c>accepted: true</c> would be allowed now.</param>
/// <param name="HiddenByAdmin">An Admin also hid the values (accepting does not show them then).</param>
/// <param name="IsStale">Inputs changed since the last calculation; it is recalculated shortly (accepting answers 409 until then).</param>
/// <param name="CalculatedAt">When the stored values were calculated (UTC). Send it back unchanged, as the same string, to accept.</param>
/// <param name="AcceptedAt">
/// When an Admin accepted the values (UTC), or null. With <paramref name="NeedsReview"/> true, that acceptance no longer covers
/// the values (a new reason, or the energy per serving moved by more than 10 %).
/// </param>
/// <param name="Reasons">The rules that fired at the last calculation.</param>
public sealed record AdminRecipeReviewRowDto(
    Guid RecipeId,
    string Slug,
    string Title,
    NutritionStatus Status,
    decimal? KcalPerServing,
    int BaseServings,
    bool NeedsReview,
    bool CanAccept,
    bool HiddenByAdmin,
    bool IsStale,
    DateTimeOffset CalculatedAt,
    DateTimeOffset? AcceptedAt,
    IReadOnlyList<AdminRecipeReviewReasonDto> Reasons);

/// <summary>A page of flagged recipes (High first, then by slug).</summary>
/// <param name="Items">The page.</param>
/// <param name="Status">The applied status filter.</param>
/// <param name="Reason">The applied reason filter.</param>
/// <param name="Review">The applied review-state filter.</param>
/// <param name="Q">The applied search (trimmed), or null.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size (always 50).</param>
/// <param name="TotalCount">Recipes matching the filters.</param>
public sealed record RecipeNutritionReviewPageResponse(
    IReadOnlyList<AdminRecipeReviewRowDto> Items,
    RecipeReviewStatusFilter Status,
    RecipeReviewReasonFilter Reason,
    RecipeReviewStateFilter Review,
    string? Q,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>The body of <c>PUT /api/v1/admin/nutrition/recipes/{id}/review</c>.</summary>
/// <param name="Accepted">True shows the flagged values to the public (unless an Admin hid them); false undoes that. Required.</param>
/// <param name="CalculatedAt">
/// The <c>calculatedAt</c> of the recipe exactly as last read (the same string: a value cut to milliseconds does not match).
/// Required to accept; ignored on an undo.
/// </param>
public sealed record SetRecipeNutritionReviewRequest(bool? Accepted, DateTimeOffset? CalculatedAt);

/// <summary>Rules for <see cref="SetRecipeNutritionReviewRequest"/>.</summary>
public sealed class SetRecipeNutritionReviewRequestValidator : AbstractValidator<SetRecipeNutritionReviewRequest>
{
    public SetRecipeNutritionReviewRequestValidator()
    {
        RuleFor(r => r.Accepted).NotNull();
        RuleFor(r => r.CalculatedAt).NotNull().When(r => r.Accepted == true);
    }
}

/// <summary>Input of the accept / undo use case.</summary>
/// <param name="RecipeId">The recipe (from the URL).</param>
/// <param name="Lang">The response language (product names).</param>
/// <param name="Body">The body.</param>
public sealed record SetRecipeNutritionReviewCommand(Guid RecipeId, Language Lang, SetRecipeNutritionReviewRequest Body);

/// <summary>Rules for <see cref="SetRecipeNutritionReviewCommand"/>.</summary>
public sealed class SetRecipeNutritionReviewCommandValidator : AbstractValidator<SetRecipeNutritionReviewCommand>
{
    public SetRecipeNutritionReviewCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Lang).IsInEnum();
        RuleFor(c => c.Body).NotNull().SetValidator(new SetRecipeNutritionReviewRequestValidator());
    }
}

/// <summary>Problem codes (the <c>code</c> extension of 409 answers) of the recipe review.</summary>
public static class RecipeNutritionReviewProblemCodes
{
    /// <summary>The values were recalculated since the Admin loaded them, or wait for a recalculation: reload.</summary>
    public const string Changed = "nutrition-changed";

    /// <summary>No plausibility rule fired, so there is nothing to accept.</summary>
    public const string NothingToAccept = "nutrition-nothing-to-accept";

    /// <summary>The result has no values, or a total out of range: it can never be accepted.</summary>
    public const string NotAcceptable = "nutrition-not-acceptable";
}

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: the recipes a plausibility rule flagged, High first, with filters, 50 a page. The reason details are worked out
/// live for the page's rows only, from one batched input read. Read-only, not audited. 503 until the store exists.
/// </summary>
public sealed partial class ListRecipeNutritionReviewHandler(
    ICurrentUser caller,
    CatalogueIndex index,
    ILogger<ListRecipeNutritionReviewHandler> logger,
    IRecipeNutritionReviewStore? store = null,
    INutritionInputReader? inputs = null,
    CookingYieldTable? yields = null)
{
    public async Task<RecipeNutritionReviewPageResponse> HandleAsync(RecipeNutritionReviewQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var reviews = RecipeNutritionReviewSupport.Require(store);
        var status = query.Status ?? RecipeReviewStatusFilter.HighAndMedium;
        var reason = query.Reason ?? RecipeReviewReasonFilter.Any;
        var state = query.Review ?? RecipeReviewStateFilter.NeedsReview;
        var search = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var page = query.Page ?? 1;

        var result = await reviews.ListAsync(
            new RecipeNutritionReviewFilter(
                StatusesOf(status), RuleOf(reason), state, query.Lang, search, page, RecipeNutritionReviewQuery.PageSize),
            cancellationToken);
        var live = await LiveAsync([.. result.Items.Select(i => i.RecipeId)], cancellationToken);
        return new RecipeNutritionReviewPageResponse(
            [.. result.Items.Select(i => Row(i, live.GetValueOrDefault(i.RecipeId), query.Lang))],
            status,
            reason,
            state,
            search,
            page,
            RecipeNutritionReviewQuery.PageSize,
            result.TotalCount);
    }

    private AdminRecipeReviewRowDto Row(RecipeNutritionReviewItem item, NutritionResult? live, Language language)
    {
        var kcalPerServing = RecipeReviewPolicy.KcalPerServing(item.TotalEnergyKcal, item.BaseServings);
        return new AdminRecipeReviewRowDto(
            item.RecipeId,
            item.Slug,
            item.Title,
            item.Status,
            kcalPerServing,
            item.BaseServings,
            item.NeedsReview,
            RecipeNutritionReviewSupport.CanAccept(
                item.NeedsReview, item.Status, item.ReviewRules, kcalPerServing, item.IsStale, item.CalcVersion),
            item.HiddenByAdmin,
            item.IsStale,
            Utc.From(item.CalculatedAt),
            Utc.From(item.ReviewAcceptedAt),
            RecipeNutritionReviewSupport.Reasons(item.ReviewRules, live, index, language));
    }

    /// <summary>The page's recipes calculated from one input read. A recipe that is not read or whose calculation throws is absent.</summary>
    private async Task<Dictionary<Guid, NutritionResult>> LiveAsync(IReadOnlyList<Guid> recipeIds, CancellationToken cancellationToken)
    {
        var results = new Dictionary<Guid, NutritionResult>(recipeIds.Count);
        if (inputs is null || recipeIds.Count == 0)
        {
            return results;
        }

        var batch = await inputs.ReadAsync(recipeIds, cancellationToken);
        foreach (var recipe in batch.Recipes)
        {
            try
            {
                results[recipe.RecipeId] = NutritionCalculator.Calculate(recipe, batch.Products, yields);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken recipe must not take the list down: its row shows the stored reasons without details.
                LogLiveFailed(logger, ex, recipe.RecipeId);
            }
        }

        return results;
    }

    private static IReadOnlyList<NutritionStatus> StatusesOf(RecipeReviewStatusFilter status) => status switch
    {
        RecipeReviewStatusFilter.HighAndMedium => [NutritionStatus.High, NutritionStatus.Medium],
        RecipeReviewStatusFilter.High => [NutritionStatus.High],
        RecipeReviewStatusFilter.Medium => [NutritionStatus.Medium],
        RecipeReviewStatusFilter.Low => [NutritionStatus.Low],
        RecipeReviewStatusFilter.Unavailable => [NutritionStatus.Unavailable],
        _ => [],
    };

    private static RecipeReviewRules RuleOf(RecipeReviewReasonFilter reason) => reason switch
    {
        RecipeReviewReasonFilter.EnergyPerServing => RecipeReviewRules.EnergyPerServing,
        RecipeReviewReasonFilter.EnergyDensity => RecipeReviewRules.EnergyDensity,
        RecipeReviewReasonFilter.DominantLine => RecipeReviewRules.DominantLine,
        RecipeReviewReasonFilter.OutOfRange => RecipeReviewRules.OutOfRange,
        _ => RecipeReviewRules.None,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nutrition calculation failed for recipe {RecipeId} in the review list; its reasons are shown without details")]
    private static partial void LogLiveFailed(ILogger logger, Exception exception, Guid recipeId);
}

/// <summary>
/// Use case: accept a recipe's flagged nutrition values, or undo it (recipe review plan section 3.2). Admin and above.
/// Accepting never changes a value and does not override an Admin hide. Writes <c>nutrition.recipe-review</c> in the same
/// commit (also when nothing changed) and patches the catalogue index, so cards follow at once.
/// <list type="bullet">
/// <item>404 unknown recipe; 409 <c>nutrition-not-calculated</c> without a stored result; 503 until the stores exist.</item>
/// <item>Accept: 409 <c>nutrition-changed</c> when the values were recalculated since the Admin loaded them or wait for a
/// recalculation (stale, or an older calculation version); 409 <c>nutrition-not-acceptable</c> for an Unavailable or
/// out-of-range result; 409 <c>nutrition-nothing-to-accept</c> when no rule fired. Accepting again keeps the first
/// acceptance.</item>
/// <item>Undo is always allowed and idempotent.</item>
/// </list>
/// Returns the recipe's nutrition afterwards.
/// </summary>
public sealed class SetRecipeNutritionReviewHandler(
    ICurrentUser caller,
    CatalogueIndex index,
    TimeProvider timeProvider,
    IRecipeNutritionAdminStore? store = null,
    IRecipeNutritionReviewStore? reviewStore = null,
    INutritionInputReader? inputs = null,
    CookingYieldTable? yields = null)
{
    public async Task<AdminRecipeNutritionResponse> HandleAsync(SetRecipeNutritionReviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var recipes = RecipeNutritionAdminSupport.Require(store);
        var reviews = RecipeNutritionReviewSupport.Require(reviewStore);
        var accepted = command.Body.Accepted ?? throw new ArgumentException("accepted is required.", nameof(command));

        var before = await recipes.GetAsync(command.RecipeId, cancellationToken) ?? throw NotFound(command);
        var row = before.Nutrition ?? throw NotCalculated();

        RecipeReviewAcceptance? acceptance = null;
        DateTime? expectedCalculatedAt = null;
        if (accepted)
        {
            expectedCalculatedAt = (command.Body.CalculatedAt
                ?? throw new ArgumentException("calculatedAt is required to accept.", nameof(command))).UtcDateTime;
            acceptance = Accept(row, expectedCalculatedAt.Value);
        }

        var details = JsonSerializer.Serialize(new
        {
            accepted,
            rules = Names(row.ReviewRules),
            kcalPerServing = row.KcalPerServing,
            status = row.Status.ToString(),
            calcVersion = row.CalcVersion,
            needsReview = RecipeReviewPolicy.NeedsReview(row.ReviewRules, row.KcalPerServing, acceptance),
            needsReviewBefore = row.NeedsReview,
            acceptedRulesBefore = row.ReviewAcceptance is { } previous ? Names(previous.Rules) : null,
            acceptedKcalPerServingBefore = row.ReviewAcceptance?.KcalPerServing,
            acceptedAtBefore = Utc.From(row.ReviewAcceptedAt),
        });
        var audit = new AuditEntry(actor.ActorId, AuditActions.NutritionRecipeReview, "Recipe", command.RecipeId.ToString(), actor.Ip, details);
        var outcome = await reviews.SetReviewAsync(
            new RecipeNutritionReviewChange(
                command.RecipeId, acceptance, expectedCalculatedAt, actor.ActorId, timeProvider.GetUtcNow().UtcDateTime, audit),
            cancellationToken);
        switch (outcome)
        {
            case RecipeNutritionReviewOutcome.RecipeNotFound:
                throw NotFound(command);
            case RecipeNutritionReviewOutcome.NotCalculated:
                throw NotCalculated();
            case RecipeNutritionReviewOutcome.ValuesChanged:
                throw Changed();
        }

        // The acceptance as stored: an accept on a still valid one keeps the first.
        var after = await recipes.GetAsync(command.RecipeId, cancellationToken) ?? throw NotFound(command);
        index.ApplyNutritionReview(command.RecipeId, after.Nutrition?.ReviewAcceptance);

        var live = await RecipeNutritionAdminSupport.LiveAsync(inputs, yields, index, command.RecipeId, command.Lang, cancellationToken);
        return AdminRecipeNutritionResponse.From(after, index, command.Lang, live);
    }

    /// <summary>What an accept of <paramref name="row"/> stores, or a 409. The store checks the calculation time again under its lock.</summary>
    private static RecipeReviewAcceptance Accept(RecipeNutritionRecord row, DateTime expectedCalculatedAt)
    {
        // Ticks, not a formatted value: datetime2(7) and the JSON string both carry 100 ns.
        if (row.CalculatedAt.Ticks != expectedCalculatedAt.Ticks || RecipeNutritionReviewSupport.AwaitsRecalculation(row.IsStale, row.CalcVersion))
        {
            throw Changed();
        }

        if (row.Status == NutritionStatus.Unavailable
            || row.KcalPerServing is not { } kcalPerServing
            || (row.ReviewRules & RecipeReviewRules.OutOfRange) != 0)
        {
            throw new StateConflictException(
                RecipeNutritionReviewProblemCodes.NotAcceptable, "A result without values, or with a total out of range, cannot be accepted.");
        }

        return row.ReviewRules == RecipeReviewRules.None
            ? throw new StateConflictException(RecipeNutritionReviewProblemCodes.NothingToAccept, "No plausibility rule flagged this recipe.")
            : new RecipeReviewAcceptance(row.ReviewRules, kcalPerServing);
    }

    private static string[] Names(RecipeReviewRules rules) => [.. RecipeReviewPolicy.RulesIn(rules).Select(r => r.ToString())];

    private static EntityNotFoundException NotFound(SetRecipeNutritionReviewCommand command) =>
        new("Recipe", command.RecipeId.ToString());

    private static StateConflictException NotCalculated() =>
        new(RecipeNutritionAdminSupport.NotCalculated, "The recipe's nutrition has not been calculated yet.");

    private static StateConflictException Changed() =>
        new(RecipeNutritionReviewProblemCodes.Changed, "The recipe's nutrition changed since it was loaded, or waits for a recalculation.");
}

/// <summary>Shared pieces of the recipe review (the list, accept / undo and the single-recipe view).</summary>
internal static class RecipeNutritionReviewSupport
{
    public static IRecipeNutritionReviewStore Require(IRecipeNutritionReviewStore? store) =>
        store ?? throw new NutritionReviewUnavailableException("No IRecipeNutritionReviewStore is registered.");

    /// <summary>The worker will recalculate the row: its inputs changed, or it comes from an older calculation version.</summary>
    public static bool AwaitsRecalculation(bool isStale, int calcVersion) => isStale || calcVersion < NutritionCalculator.Version;

    /// <summary>True when an accept would be allowed and would change something: flagged, acceptable and up to date.</summary>
    public static bool CanAccept(
        bool needsReview, NutritionStatus status, RecipeReviewRules rules, decimal? kcalPerServing, bool isStale, int calcVersion) =>
        needsReview
        && status != NutritionStatus.Unavailable
        && RecipeReviewPolicy.CanAccept(rules, kcalPerServing)
        && !AwaitsRecalculation(isStale, calcVersion);

    /// <summary>
    /// The stored rules as structured reasons, with the details of <paramref name="live"/>. When the live calculation is
    /// missing or gives other rules, the stored rules come without details: they would describe other values.
    /// </summary>
    public static IReadOnlyList<AdminRecipeReviewReasonDto> Reasons(
        RecipeReviewRules stored, NutritionResult? live, CatalogueIndex index, Language language)
    {
        var issues = live is not null && live.ReviewRules == stored ? live.Plausibility : [];
        return [.. RecipeReviewPolicy.RulesIn(stored).Select(rule =>
        {
            var issue = issues.FirstOrDefault(i => i.Rule == rule);
            var productId = issue?.Position is { } position
                ? live!.Lines.FirstOrDefault(l => l.Position == position)?.ProductId
                : null;
            return new AdminRecipeReviewReasonDto(rule, issue?.Value, productId, NameOf(productId, index, language));
        })];
    }

    private static string? NameOf(Guid? productId, CatalogueIndex index, Language language) =>
        productId is { } id && index.Snapshot?.Products is { } products && products.TryGetValue(id, out var product)
            ? product.NameIn(language)
            : null;
}
