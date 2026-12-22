using FluentValidation;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.UserRecipes;

/// <summary>
/// The <c>UserRecipes</c> configuration section. Registered as a singleton by the API (bound from configuration), with
/// these defaults when the section is missing.
/// </summary>
public sealed record UserRecipesOptions
{
    public const string SectionName = "UserRecipes";

    /// <summary>The default number of submissions (new recipes and edits) per user in any 24 hours.</summary>
    public const int DefaultDailyLimit = 10;

    /// <summary>The rolling window the daily limit counts over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>
    /// Submissions (each submit, each edit and each attempt refused for its language) a user may make in any 24 hours
    /// (<c>UserRecipes:DailyLimit</c>, default 10). Visibility requests on approved recipes do not count. Negative values
    /// count as 0.
    /// </summary>
    public int DailyLimit { get; init; } = DefaultDailyLimit;
}

/// <summary>Stable <c>code</c> values of the 409 Problem Details the user-recipe use cases answer.</summary>
public static class UserRecipeProblemCodes
{
    /// <summary>The author may only change or delete a recipe while it waits for approval or was rejected.</summary>
    public const string RecipeNotEditable = "recipe-not-editable";

    /// <summary>Approve or reject a recipe that is not waiting for approval.</summary>
    public const string RecipeNotPending = "recipe-not-pending";

    /// <summary>Approve a recipe that is not translated into every language yet (retry the translation first).</summary>
    public const string TranslationMissing = "translation-missing";

    /// <summary>Retry the translation of a recipe that already has every language.</summary>
    public const string TranslationNotMissing = "translation-not-missing";

    /// <summary>
    /// The retry found the recipe written in another supported language than the stored source language. The author edits
    /// the recipe (an edit detects the language again and re-translates).
    /// </summary>
    public const string SourceLanguageMismatch = "source-language-mismatch";

    /// <summary>The author asked to switch a recipe between private and public that is not approved (pending or rejected).</summary>
    public const string RecipeNotApproved = "recipe-not-approved";

    /// <summary>The author asked for the visibility the recipe already has.</summary>
    public const string VisibilityUnchanged = "visibility-unchanged";

    /// <summary>An admin declined a visibility change on a recipe that has no open request.</summary>
    public const string NoVisibilityRequest = "no-visibility-request";
}

/// <summary>
/// The user reached the daily submission limit (<see cref="UserRecipesOptions.DailyLimit"/> in any 24 hours). Maps to
/// <b>429</b> <c>user-recipe-limit</c> with the <c>limit</c> extension. Nothing was stored.
/// </summary>
public sealed class SubmissionLimitException : Exception
{
    public SubmissionLimitException(int limit)
        : base($"The limit of {limit} recipe submissions a day is reached.")
    {
        Limit = limit;
    }

    public SubmissionLimitException()
        : base("The daily recipe submission limit is reached.")
    {
    }

    public SubmissionLimitException(string message)
        : base(message)
    {
    }

    public SubmissionLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public int Limit { get; }
}

/// <summary>
/// The recipe is written in a language the site does not support. Maps to <b>422</b> <c>unsupported-language</c> with the
/// <c>detectedLanguage</c> extension (two-letter ISO 639-1 code, <c>xx</c> when it could not be told). Nothing was stored
/// except the submission row that counts toward the daily limit.
/// </summary>
public sealed class UnsupportedLanguageException : Exception
{
    public UnsupportedLanguageException()
        : base("The recipe is written in an unsupported language.")
    {
    }

    public UnsupportedLanguageException(string message)
        : base(message)
    {
    }

    public UnsupportedLanguageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public string DetectedLanguage { get; private init; } = "xx";

    /// <summary>The exception for a recipe detected as <paramref name="detectedLanguage"/>.</summary>
    public static UnsupportedLanguageException For(string detectedLanguage) =>
        new($"The recipe is written in an unsupported language ({detectedLanguage}).")
        {
            DetectedLanguage = string.IsNullOrWhiteSpace(detectedLanguage) ? "xx" : detectedLanguage.Trim(),
        };
}

/// <summary>
/// A translation retry got no usable answer from the AI (provider failure, budget, invalid output). Nothing changed.
/// Maps to <b>503</b> <c>translation-failed</c> with <c>Retry-After</c>.
/// </summary>
public sealed class TranslationFailedException : Exception
{
    public TranslationFailedException()
        : base("The translation failed.")
    {
    }

    public TranslationFailedException(string message)
        : base(message)
    {
    }

    public TranslationFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A recipe as its author writes it (<c>POST /api/v1/me/recipes</c> and <c>PUT /api/v1/me/recipes/{id}</c>), in one language.
/// Plain text only. The language is checked by the AI: a recipe written in bg, en or fi is stored in that language even
/// when it differs from <paramref name="Lang"/>, and translated into the two others; any other language is refused (422).
/// </summary>
/// <param name="Lang">The language the author wrote in (send the UI language for a new recipe, the recipe's <c>sourceLang</c> for an edit).</param>
/// <param name="Title">Title (1..120 chars, one line).</param>
/// <param name="Description">Description (up to 500 chars, line breaks allowed), or null.</param>
/// <param name="BaseServings">Servings the amounts are for (1..100).</param>
/// <param name="Minutes">Total time in minutes (1..10,080).</param>
/// <param name="PrepMinutes">Preparation minutes (0..10,080, at most <paramref name="Minutes"/>), or null.</param>
/// <param name="CookMinutes">Cooking minutes (0..10,080, at most <paramref name="Minutes"/>), or null.</param>
/// <param name="Difficulty">easy, medium or hard, or null.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Lower-case cuisine code such as <c>bulgarian</c>, or null.</param>
/// <param name="Ingredients">1..40 ingredient lines, in display order (pick products with <c>GET /api/v1/products</c>).</param>
/// <param name="Steps">1..30 steps in order, each 1..1,000 chars (line breaks allowed).</param>
/// <param name="Visibility">
/// What the author asks for once an admin approves it: <c>private</c> (only the author sees it; the default) or
/// <c>public</c> (everyone). Any other value is 400. Either way the approved recipe is added to the author's My Kitchen.
/// </param>
/// <param name="FinalWeightGrams">
/// Optional "Final weight after cooking (g)": the measured weight of the finished dish in grams (1..20,000), or null when
/// unknown. Enables the per-100 g nutrition values. An edit replaces the whole recipe, so null clears a stored weight
/// (send the recipe's <c>finalWeightGrams</c> to keep it).
/// </param>
public sealed record UserRecipeWriteRequest(
    Language Lang,
    string Title,
    string? Description,
    int BaseServings,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    Course? Course,
    string? Cuisine,
    IReadOnlyList<UserRecipeIngredientRequest> Ingredients,
    IReadOnlyList<string> Steps,
    Visibility Visibility = Visibility.Private,
    int? FinalWeightGrams = null);

/// <summary>An ingredient line of a user recipe.</summary>
/// <param name="ProductId">An existing product (pick it with <c>GET /api/v1/products</c>).</param>
/// <param name="Quantity">Amount and unit; <c>toTaste</c> and <c>unspecified</c> carry no amount.</param>
/// <param name="IsOptional">Optional ingredient (never penalised by matching).</param>
/// <param name="Note">A note such as "finely chopped" (up to 200 chars, one line), or null.</param>
public sealed record UserRecipeIngredientRequest(Guid ProductId, QuantityDto Quantity, bool IsOptional, string? Note);

/// <summary>Rules for <see cref="UserRecipeWriteRequest"/> (the user-recipe limits of the architecture doc).</summary>
public sealed class UserRecipeWriteRequestValidator : AbstractValidator<UserRecipeWriteRequest>
{
    public const int MaxTitleLength = 120;
    public const int MaxDescriptionLength = 500;
    public const int MaxStepLength = 1000;
    public const int MaxNoteLength = 200;
    public const int MaxIngredients = 40;
    public const int MaxSteps = 30;

    /// <summary>All text together (title, description, notes, steps), so the recipe fits one translation call.</summary>
    public const int MaxTotalTextLength = 10_000;

    public UserRecipeWriteRequestValidator()
    {
        RuleFor(r => r.Lang).IsInEnum();
        RuleFor(r => r.Visibility).Must(UserRecipeVisibility.IsRequestable).WithMessage("'visibility' must be 'private' or 'public'.");
        RuleFor(r => r.Title).NotEmpty().MaximumLength(MaxTitleLength).PlainTextLine();
        RuleFor(r => r.Description).MaximumLength(MaxDescriptionLength).PlainTextBlock();
        RuleFor(r => r.BaseServings).InclusiveBetween(1, AdminRecipeWriteRequestValidator.MaxServings);
        RuleFor(r => r.Minutes).InclusiveBetween(1, AdminRecipeWriteRequestValidator.MaxMinutes);
        RuleFor(r => r.PrepMinutes!.Value).InclusiveBetween(0, AdminRecipeWriteRequestValidator.MaxMinutes).LessThanOrEqualTo(r => r.Minutes)
            .When(r => r.PrepMinutes is not null).OverridePropertyName(nameof(UserRecipeWriteRequest.PrepMinutes));
        RuleFor(r => r.CookMinutes!.Value).InclusiveBetween(0, AdminRecipeWriteRequestValidator.MaxMinutes).LessThanOrEqualTo(r => r.Minutes)
            .When(r => r.CookMinutes is not null).OverridePropertyName(nameof(UserRecipeWriteRequest.CookMinutes));
        RuleFor(r => r.Difficulty).IsInEnum().When(r => r.Difficulty is not null);
        RuleFor(r => r.Course).IsInEnum().When(r => r.Course is not null);
        RuleFor(r => r.Cuisine!).CuisineCode().When(r => !string.IsNullOrWhiteSpace(r.Cuisine));
        RuleFor(r => r.FinalWeightGrams!.Value).InclusiveBetween(1, AdminRecipeWriteRequestValidator.MaxFinalWeightGrams)
            .When(r => r.FinalWeightGrams is not null).OverridePropertyName(nameof(UserRecipeWriteRequest.FinalWeightGrams));

        RuleFor(r => r.Ingredients).NotNull().NotEmpty();
        When(r => r.Ingredients is not null, () =>
        {
            RuleFor(r => r.Ingredients.Count).LessThanOrEqualTo(MaxIngredients).OverridePropertyName(nameof(UserRecipeWriteRequest.Ingredients));
            RuleForEach(r => r.Ingredients).NotNull().ChildRules(line =>
            {
                line.RuleFor(l => l.ProductId).NotEmpty();
                line.RuleFor(l => l.Quantity).NotNull().SetValidator(new QuantityDtoValidator());
                line.RuleFor(l => l.Note).MaximumLength(MaxNoteLength).PlainTextLine();
            });
        });

        RuleFor(r => r.Steps).NotNull().NotEmpty();
        When(r => r.Steps is not null, () =>
        {
            RuleFor(r => r.Steps.Count).LessThanOrEqualTo(MaxSteps).OverridePropertyName(nameof(UserRecipeWriteRequest.Steps));
            RuleForEach(r => r.Steps).NotEmpty().MaximumLength(MaxStepLength).PlainTextBlock();
        });

        RuleFor(r => r)
            .Must(r => TotalTextLength(r) <= MaxTotalTextLength)
            .WithMessage($"The recipe is too long: at most {MaxTotalTextLength} characters of text in total.")
            .OverridePropertyName("recipe")
            .When(r => r.Ingredients is not null && r.Steps is not null);
    }

    private static int TotalTextLength(UserRecipeWriteRequest request) =>
        (request.Title?.Length ?? 0)
        + (request.Description?.Length ?? 0)
        + request.Ingredients.Sum(i => i?.Note?.Length ?? 0)
        + request.Steps.Sum(s => s?.Length ?? 0);
}

/// <summary>An edit by the author: URL, <c>If-Match</c> (the recipe's <c>etag</c>) and body.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
/// <param name="Body">The new content (validated by <see cref="UserRecipeWriteRequestValidator"/>).</param>
public sealed record UpdateUserRecipeCommand(Guid RecipeId, string? IfMatch, UserRecipeWriteRequest Body);

/// <summary>Rules for <see cref="UpdateUserRecipeCommand"/> (the body has its own validator).</summary>
public sealed class UpdateUserRecipeCommandValidator : AbstractValidator<UpdateUserRecipeCommand>
{
    public UpdateUserRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>A delete by the author: URL and an optional <c>If-Match</c> (when sent, it must be current: 412 otherwise).</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header, or null to skip the version check.</param>
public sealed record DeleteUserRecipeCommand(Guid RecipeId, string? IfMatch);

/// <summary>Rules for <see cref="DeleteUserRecipeCommand"/>.</summary>
public sealed class DeleteUserRecipeCommandValidator : AbstractValidator<DeleteUserRecipeCommand>
{
    public DeleteUserRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}

/// <summary>A user recipe named by its id (read one, retry its translation).</summary>
/// <param name="RecipeId">Recipe id (route).</param>
public sealed record UserRecipeIdCommand(Guid RecipeId);

/// <summary>Rules for <see cref="UserRecipeIdCommand"/>.</summary>
public sealed class UserRecipeIdCommandValidator : AbstractValidator<UserRecipeIdCommand>
{
    public UserRecipeIdCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}


/// <summary>
/// The author asks to switch an approved recipe between private and public (<c>POST /api/v1/me/recipes/{id}/visibility-request</c>).
/// An admin decides; until then the recipe keeps its visibility.
/// </summary>
/// <param name="Visibility"><c>private</c> or <c>public</c> (anything else is 400); it must differ from the current one (409 <c>visibility-unchanged</c>).</param>
public sealed record VisibilityRequestRequest(Visibility Visibility);

/// <summary>A visibility request: URL, <c>If-Match</c> (the recipe's <c>etag</c>) and body.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
/// <param name="Body">The requested visibility.</param>
public sealed record RequestMyRecipeVisibilityCommand(Guid RecipeId, string? IfMatch, VisibilityRequestRequest Body);

/// <summary>Rules for <see cref="RequestMyRecipeVisibilityCommand"/>: a recipe id and <c>private</c> or <c>public</c>.</summary>
public sealed class RequestMyRecipeVisibilityCommandValidator : AbstractValidator<RequestMyRecipeVisibilityCommand>
{
    public RequestMyRecipeVisibilityCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Visibility)
            .Must(UserRecipeVisibility.IsRequestable)
            .WithMessage("'visibility' must be 'private' or 'public'.")
            .OverridePropertyName("visibility")
            .When(c => c.Body is not null);
    }
}

/// <summary>The visibility rules of user recipes, for their author.</summary>
public static class UserRecipeVisibility
{
    /// <summary>True for the visibilities an author may ask for: Private and Public.</summary>
    public static bool IsRequestable(Visibility visibility) => visibility is Visibility.Private or Visibility.Public;

    /// <summary>True when an admin approved the recipe (Public or Private).</summary>
    public static bool IsApproved(Visibility visibility) => visibility is Visibility.Public or Visibility.Private;

    /// <summary>The author may ask to switch between private and public: approved, and no request is open.</summary>
    public static bool CanRequestChange(Visibility visibility, Visibility? requested) => IsApproved(visibility) && requested is null;
}

/// <summary>Where a user recipe stands, for its author.</summary>
public enum MyRecipeStatus
{
    /// <summary>Waiting for an admin's approval (after every submit and edit).</summary>
    Pending = 0,

    /// <summary>Approved and public: everyone can find and open it (in every language).</summary>
    Public = 1,

    /// <summary>Approved and private: only the author (and admins) can open it; it is never in search or suggestions.</summary>
    Private = 2,

    /// <summary>Rejected by an admin; <c>moderationNote</c> says why. The author may edit it (it goes back to the queue) or delete it.</summary>
    Rejected = 3,
}

/// <summary>One language of a user recipe.</summary>
/// <param name="Lang">bg, en or fi.</param>
/// <param name="Status"><c>source</c> (the language it was written in), <c>machine</c> (AI translation) or <c>reviewed</c>/<c>draft</c> (after an admin edit).</param>
public sealed record RecipeLanguageDto(Language Lang, TranslationStatus Status);

/// <summary>A recipe in "my recipes".</summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug">Slug (the recipe page is <c>/recipes/{slug}</c>; the author can open it in every status).</param>
/// <param name="Title">The title in the request language when that language is shown, else in the source language.</param>
/// <param name="Status">pending, public, private or rejected.</param>
/// <param name="ModerationNote">Why an admin rejected it or declined a visibility request, or null. Show it whenever present.</param>
/// <param name="TranslationMissing">True when it is not in all three languages yet (the AI translation failed): offer "Retry"; it cannot be approved until then.</param>
/// <param name="CanEdit">True while pending or rejected: edit, delete and retry are allowed.</param>
/// <param name="SourceLang">The language it was written in.</param>
/// <param name="Languages">Its translations (bg, en, fi as present).</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="CreatedAt">First submitted.</param>
/// <param name="UpdatedAt">Last submit, edit, request or moderation.</param>
/// <param name="Etag">The recipe's version: send it as <c>If-Match</c> with <c>PUT</c>, <c>DELETE</c> and the visibility request.</param>
/// <param name="RequestedVisibility">
/// What the author asked for (<c>private</c> or <c>public</c>), or null. On a pending or rejected recipe: the visibility it
/// gets when approved (a rejection keeps it). On a public or private one: an open change request.
/// </param>
/// <param name="CanRequestVisibilityChange">True when approved (public or private) with no open request: offer "Make private" / "Make public". Always false for pending and rejected.</param>
/// <param name="InKitchen">True when it is in the author's My Kitchen (saved). Approved and false: offer "Add to My Kitchen" (<c>PUT /me/saved-recipes/{id}</c>, never capped).</param>
public sealed record MyRecipeSummaryDto(
    Guid Id,
    string Slug,
    string Title,
    MyRecipeStatus Status,
    string? ModerationNote,
    bool TranslationMissing,
    bool CanEdit,
    Language SourceLang,
    IReadOnlyList<RecipeLanguageDto> Languages,
    int Minutes,
    Course? Course,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Etag,
    Visibility? RequestedVisibility,
    bool CanRequestVisibilityChange,
    bool InKitchen);

/// <summary>"My recipes" (<c>GET /api/v1/me/recipes</c>).</summary>
/// <param name="Items">The caller's recipes, most recently updated first.</param>
/// <param name="SubmissionsLast24Hours">Submissions (new recipes and edits) counted toward the daily limit in the last 24 hours.</param>
/// <param name="DailyLimit">Submissions allowed in any 24 hours.</param>
public sealed record MyRecipesResponse(IReadOnlyList<MyRecipeSummaryDto> Items, int SubmissionsLast24Hours, int DailyLimit);

/// <summary>An ingredient line of the author's recipe.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="ProductName">The product's name in the request language (else Bulgarian), for the product picker.</param>
/// <param name="Quantity">Amount and unit.</param>
/// <param name="IsOptional">Optional ingredient.</param>
/// <param name="Note">The note in the source language, or null.</param>
public sealed record MyRecipeIngredientDto(Guid ProductId, string ProductName, QuantityDto Quantity, bool IsOptional, string? Note);

/// <summary>
/// The author's recipe with everything the edit form needs (<c>GET</c>, <c>POST</c>, <c>PUT /api/v1/me/recipes…</c>, the
/// visibility request). Texts are in the source language. Same status fields as <see cref="MyRecipeSummaryDto"/>.
/// </summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug">Slug.</param>
/// <param name="Status">pending, public, private or rejected.</param>
/// <param name="ModerationNote">Why an admin rejected it or declined a visibility request, or null.</param>
/// <param name="TranslationMissing">True when it is not in all three languages yet.</param>
/// <param name="CanEdit">True while pending or rejected.</param>
/// <param name="SourceLang">The language it was written in (send it as <c>lang</c> when editing).</param>
/// <param name="Languages">Its translations.</param>
/// <param name="Title">Title (source language).</param>
/// <param name="Description">Description (source language), or null.</param>
/// <param name="BaseServings">Servings the amounts are for.</param>
/// <param name="FinalWeightGrams">
/// Measured weight of the finished dish after cooking, in grams, or null. Prefill the form's "Final weight after cooking
/// (g)" field with it and send it back with <c>PUT</c> (null clears it).
/// </param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="PrepMinutes">Preparation minutes, or null.</param>
/// <param name="CookMinutes">Cooking minutes, or null.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Ingredients">Ingredient lines in order.</param>
/// <param name="Steps">Step texts in order (source language).</param>
/// <param name="CreatedAt">First submitted.</param>
/// <param name="UpdatedAt">Last change.</param>
/// <param name="Etag">The recipe's version (also the <c>ETag</c> header): the <c>If-Match</c> for <c>PUT</c>, <c>DELETE</c> and the visibility request.</param>
/// <param name="RequestedVisibility">
/// What the author asked for (<c>private</c> or <c>public</c>), or null. On a pending or rejected recipe: the visibility
/// it gets when approved (a rejection keeps it). On a public or private one: an open change request. Preselect the edit form's visibility with it
/// (else the current status).
/// </param>
/// <param name="CanRequestVisibilityChange">True when approved (public or private) with no open request; always false for pending and rejected.</param>
public sealed record MyRecipeDto(
    Guid Id,
    string Slug,
    MyRecipeStatus Status,
    string? ModerationNote,
    bool TranslationMissing,
    bool CanEdit,
    Language SourceLang,
    IReadOnlyList<RecipeLanguageDto> Languages,
    string Title,
    string? Description,
    int BaseServings,
    int? FinalWeightGrams,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    Course? Course,
    string? Cuisine,
    IReadOnlyList<MyRecipeIngredientDto> Ingredients,
    IReadOnlyList<string> Steps,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Etag,
    Visibility? RequestedVisibility,
    bool CanRequestVisibilityChange);
