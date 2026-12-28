using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.Recipes;

/// <summary>
/// A whole recipe as the admin writes it (<c>POST /api/v1/admin/recipes</c> and <c>PUT /api/v1/admin/recipes/{id}</c>).
/// Plain text only. Ingredient lines and steps are given in order and replace the stored ones as a whole.
/// </summary>
/// <param name="BaseServings">Servings the amounts are for (1..100).</param>
/// <param name="Minutes">Total time in minutes (1..10,080).</param>
/// <param name="PrepMinutes">Preparation minutes (0..10,080, at most <paramref name="Minutes"/>), or null.</param>
/// <param name="CookMinutes">Cooking minutes (0..10,080, at most <paramref name="Minutes"/>), or null.</param>
/// <param name="Difficulty">easy, medium or hard, or null.</param>
/// <param name="Course">Course, or null (menus need it).</param>
/// <param name="Cuisine">Lower-case cuisine code such as <c>bulgarian</c>, or null.</param>
/// <param name="Visibility">
/// private or public. Create: null = public (pending/rejected → 400). Update: null or the current value = unchanged;
/// pending/rejected are never a new value, and a pending or rejected user recipe keeps its visibility (publish it with
/// approve, not here).
/// </param>
/// <param name="SourceUrl">An absolute https attribution link (max 2,048 chars), or null.</param>
/// <param name="Translations">
/// One entry per language (1..3, distinct). Create needs bg (the source of an admin-created recipe). Update must list
/// every language the recipe already has (a translation cannot be removed) and may add new ones; the source language
/// stays the stored one (<c>sourceLang</c> on the response: bg for the catalogue, the author's language for a user recipe).
/// </param>
/// <param name="Ingredients">1..100 ingredient lines, in display order (the same product may appear twice).</param>
/// <param name="Steps">1..100 steps, in order. Each has a text for exactly the languages in <paramref name="Translations"/>.</param>
/// <param name="FinalWeightGrams">
/// Measured weight of the finished dish after cooking, in grams (1..20,000), or null when unknown. Enables the per-100 g
/// nutrition values. Update: null clears a stored weight (send the recipe's <c>finalWeightGrams</c> to keep it).
/// </param>
public sealed record AdminRecipeWriteRequest(
    int BaseServings,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    Course? Course,
    string? Cuisine,
    Visibility? Visibility,
    string? SourceUrl,
    IReadOnlyList<AdminRecipeTextRequest> Translations,
    IReadOnlyList<AdminIngredientRequest> Ingredients,
    IReadOnlyList<AdminStepRequest> Steps,
    int? FinalWeightGrams = null);

/// <summary>Title and description in one language.</summary>
/// <param name="Lang">bg, en or fi.</param>
/// <param name="Title">Title (1..200 chars, one line).</param>
/// <param name="Description">Description (up to 1,000 chars, line breaks allowed), or null.</param>
/// <param name="Approve">
/// Mark this draft (or machine) translation reviewed. Ignored for the source language; a reviewed translation stays
/// reviewed (and is re-stamped with the editor when its text changed) whatever this says.
/// </param>
public sealed record AdminRecipeTextRequest(Language Lang, string Title, string? Description, bool Approve = false);

/// <summary>An ingredient line.</summary>
/// <param name="ProductId">An existing product (pick it with <c>GET /api/v1/products</c>).</param>
/// <param name="Quantity">Amount and unit; <c>toTaste</c> and <c>unspecified</c> carry no amount.</param>
/// <param name="IsOptional">Optional ingredient (never penalised by matching).</param>
/// <param name="Notes">The line's note per language (up to 400 chars, one line; blank = no note), only for languages in <c>translations</c>.</param>
public sealed record AdminIngredientRequest(Guid ProductId, QuantityDto Quantity, bool IsOptional, IReadOnlyList<LocalizedTextDto>? Notes);

/// <summary>A step.</summary>
/// <param name="Texts">Its text per language (1..4,000 chars, line breaks allowed), one per language in <c>translations</c>.</param>
public sealed record AdminStepRequest(IReadOnlyList<LocalizedTextDto> Texts);

/// <summary>Rules for <see cref="AdminRecipeWriteRequest"/> (create and update).</summary>
public sealed class AdminRecipeWriteRequestValidator : AbstractValidator<AdminRecipeWriteRequest>
{
    public const int MaxServings = 100;
    public const int MaxMinutes = 10_080;
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 1000;
    public const int MaxStepLength = 4000;
    public const int MaxNoteLength = 400;
    public const int MaxIngredients = 100;
    public const int MaxSteps = 100;
    public const int MaxSourceUrlLength = 2048;

    /// <summary>The largest final weight after cooking, in grams, a recipe may give (admin and user recipes).</summary>
    public const int MaxFinalWeightGrams = 20_000;

    public AdminRecipeWriteRequestValidator()
    {
        RuleFor(r => r.BaseServings).InclusiveBetween(1, MaxServings);
        RuleFor(r => r.Minutes).InclusiveBetween(1, MaxMinutes);
        RuleFor(r => r.PrepMinutes!.Value).InclusiveBetween(0, MaxMinutes).LessThanOrEqualTo(r => r.Minutes)
            .When(r => r.PrepMinutes is not null).OverridePropertyName(nameof(AdminRecipeWriteRequest.PrepMinutes));
        RuleFor(r => r.CookMinutes!.Value).InclusiveBetween(0, MaxMinutes).LessThanOrEqualTo(r => r.Minutes)
            .When(r => r.CookMinutes is not null).OverridePropertyName(nameof(AdminRecipeWriteRequest.CookMinutes));
        RuleFor(r => r.Difficulty).IsInEnum().When(r => r.Difficulty is not null);
        RuleFor(r => r.Course).IsInEnum().When(r => r.Course is not null);
        RuleFor(r => r.Cuisine!).CuisineCode().When(r => !string.IsNullOrWhiteSpace(r.Cuisine));
        // Pending and Rejected are accepted only as "unchanged" (a user recipe's form echoes its state); the handlers
        // refuse them as a new value (create: never; update: only approve/reject move a submission).
        RuleFor(r => r.Visibility!.Value).IsInEnum()
            .When(r => r.Visibility is not null).OverridePropertyName(nameof(AdminRecipeWriteRequest.Visibility));
        RuleFor(r => r.SourceUrl).MaximumLength(MaxSourceUrlLength).Must(BeHttpsUrl)
            .When(r => !string.IsNullOrWhiteSpace(r.SourceUrl));
        RuleFor(r => r.FinalWeightGrams!.Value).InclusiveBetween(1, MaxFinalWeightGrams)
            .When(r => r.FinalWeightGrams is not null).OverridePropertyName(nameof(AdminRecipeWriteRequest.FinalWeightGrams));

        RuleFor(r => r.Translations).NotNull().NotEmpty();
        When(r => r.Translations is not null, () =>
        {
            RuleFor(r => r.Translations.Count).LessThanOrEqualTo(3).OverridePropertyName(nameof(AdminRecipeWriteRequest.Translations));
            RuleFor(r => r.Translations.Where(t => t != null).Select(t => t.Lang).Distinct().Count())
                .Equal(r => r.Translations.Count).OverridePropertyName(nameof(AdminRecipeWriteRequest.Translations));
            RuleForEach(r => r.Translations).NotNull().ChildRules(text =>
            {
                text.RuleFor(t => t.Lang).IsInEnum();
                text.RuleFor(t => t.Title).NotEmpty().MaximumLength(MaxTitleLength).PlainTextLine();
                text.RuleFor(t => t.Description).MaximumLength(MaxDescriptionLength).PlainTextBlock();
            });
        });

        RuleFor(r => r.Ingredients).NotNull().NotEmpty();
        When(r => r.Ingredients is not null, () =>
        {
            RuleFor(r => r.Ingredients.Count).LessThanOrEqualTo(MaxIngredients).OverridePropertyName(nameof(AdminRecipeWriteRequest.Ingredients));
            RuleForEach(r => r.Ingredients).NotNull().ChildRules(line =>
            {
                line.RuleFor(l => l.ProductId).NotEmpty();
                line.RuleFor(l => l.Quantity).NotNull().SetValidator(new QuantityDtoValidator());
                line.When(l => l.Notes is not null, () =>
                {
                    line.RuleFor(l => l.Notes!.Count).LessThanOrEqualTo(3).OverridePropertyName(nameof(AdminIngredientRequest.Notes));
                    line.RuleFor(l => l.Notes!.Where(n => n != null).Select(n => n.Lang).Distinct().Count())
                        .Equal(l => l.Notes!.Count).OverridePropertyName(nameof(AdminIngredientRequest.Notes));
                    line.RuleForEach(l => l.Notes).NotNull().ChildRules(note =>
                    {
                        note.RuleFor(n => n.Lang).IsInEnum();
                        note.RuleFor(n => n.Text).MaximumLength(MaxNoteLength).PlainTextLine();
                    });
                });
            });
            RuleForEach(r => r.Ingredients)
                .Must((request, line) => line?.Notes is null || line.Notes.All(n => n is null || HasLanguage(request, n.Lang)))
                .When(r => r.Translations is not null)
                .WithMessage("A note may only be given in a language of the recipe's translations.");
        });

        RuleFor(r => r.Steps).NotNull().NotEmpty();
        When(r => r.Steps is not null, () =>
        {
            RuleFor(r => r.Steps.Count).LessThanOrEqualTo(MaxSteps).OverridePropertyName(nameof(AdminRecipeWriteRequest.Steps));
            RuleForEach(r => r.Steps).NotNull().ChildRules(step =>
            {
                step.RuleFor(s => s.Texts).NotNull().NotEmpty();
                step.RuleForEach(s => s.Texts).NotNull().ChildRules(text =>
                {
                    text.RuleFor(t => t.Lang).IsInEnum();
                    text.RuleFor(t => t.Text).NotEmpty().MaximumLength(MaxStepLength).PlainTextBlock();
                });
            });
            RuleForEach(r => r.Steps)
                .Must(HaveEveryLanguageOnce)
                .When(r => r.Translations is not null && r.Translations.All(t => t is not null))
                .WithMessage("Each step needs exactly one text per language of the recipe's translations.");
        });
    }

    private static bool HasLanguage(AdminRecipeWriteRequest request, Language lang) =>
        request.Translations.Any(t => t is not null && t.Lang == lang);

    private static bool HaveEveryLanguageOnce(AdminRecipeWriteRequest request, AdminStepRequest? step)
    {
        if (step?.Texts is null || step.Texts.Any(t => t is null))
        {
            return true; // reported by the child rules
        }

        var wanted = request.Translations.Select(t => t.Lang).ToHashSet();
        return step.Texts.Count == wanted.Count && step.Texts.Select(t => t.Lang).ToHashSet().SetEquals(wanted);
    }

    private static bool BeHttpsUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrEmpty(uri.Host)
        && string.IsNullOrEmpty(uri.UserInfo);
}

/// <summary>A full update: URL, <c>If-Match</c> (the recipe's <c>etag</c>) and body.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
/// <param name="Body">The new content (validated by <see cref="AdminRecipeWriteRequestValidator"/>).</param>
public sealed record UpdateAdminRecipeCommand(Guid RecipeId, string? IfMatch, AdminRecipeWriteRequest Body);

/// <summary>Rules for <see cref="UpdateAdminRecipeCommand"/> (the body has its own validator).</summary>
public sealed class UpdateAdminRecipeCommandValidator : AbstractValidator<UpdateAdminRecipeCommand>
{
    public UpdateAdminRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>A soft delete or restore: URL and <c>If-Match</c> (the recipe's <c>etag</c>).</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
public sealed record AdminRecipeStateCommand(Guid RecipeId, string? IfMatch);

/// <summary>Rules for <see cref="AdminRecipeStateCommand"/>.</summary>
public sealed class AdminRecipeStateCommandValidator : AbstractValidator<AdminRecipeStateCommand>
{
    public AdminRecipeStateCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}

/// <summary>
/// Use case: create an admin-authored recipe. Origin catalogue without an import id (the importer never touches
/// it); visibility public unless <c>private</c> is asked. bg is the source; en/fi are drafts unless
/// <c>approve</c> (then reviewed by this admin). Course/cuisine given = confirmed. The store audits
/// <c>recipes.create</c>; the recipe is then added to the catalogue index. Returns the new recipe.
/// </summary>
public sealed class CreateAdminRecipeHandler(
    IAdminRecipeEditor editor,
    IAdminRecipeStore store,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    NutritionRecalculator? nutrition = null)
{
    public async Task<AdminRecipeResponse> HandleAsync(AdminRecipeWriteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();

        var bg = request.Translations.FirstOrDefault(t => t.Lang == Language.Bg)
            ?? throw new ValidationException([new ValidationFailure("translations", "A new recipe needs its Bulgarian (bg) text.")]);
        if (request.Visibility is Visibility.Pending or Visibility.Rejected)
        {
            throw new ValidationException([new ValidationFailure("visibility", "A new recipe is private or public.")]);
        }

        await AdminRecipeWrites.CheckProductsAsync(editor, request, cancellationToken);

        var texts = request.Translations
            .Select(t =>
            {
                var (status, stamp) = t.Lang == Language.Bg
                    ? (TranslationStatus.Source, false)
                    : AdminRecipeWrites.ResolveStatus(null, t.Approve, textChanged: true, Origin.Catalogue);
                return AdminRecipeWrites.Text(t, status, stamp);
            })
            .ToList();
        var classification = request.Course is null && string.IsNullOrWhiteSpace(request.Cuisine)
            ? ClassificationStatus.Unclassified
            : ClassificationStatus.Confirmed;
        var content = AdminRecipeWrites.Content(
            request,
            classification,
            request.Visibility ?? Visibility.Public,
            texts,
            AdminRecipeWrites.ServingsSourceFor(null, request.BaseServings));

        var details = AdminRecipeWrites.Json(new
        {
            visibility = content.Visibility,
            classification,
            translations = texts.Select(t => new { lang = t.Lang, status = t.Status }),
            ingredients = content.Ingredients.Count,
            steps = content.Steps.Count,
            finalWeightGrams = content.FinalWeightGrams,
        });

        var id = await editor.CreateAsync(
            new AdminRecipeCreate(Slug.FromTitle(bg.Title.Trim()), content, actor, details),
            cancellationToken);
        await index.RefreshAsync([id], cancellationToken);
        if (nutrition is not null)
        {
            await nutrition.TryRecalculateAsync(id, NutritionTrigger.Edit);
        }

        var created = await store.GetAsync(id, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", id.ToString());
        return AdminRecipeResponse.From(created);
    }
}

/// <summary>
/// Use case: replace a recipe's content (any origin), with <c>If-Match</c> concurrency on the recipe <c>etag</c>.
/// Translation statuses after the edit: the stored source language stays source (bg for the catalogue; whatever the
/// author wrote in for a user recipe); reviewed stays reviewed (re-stamped with this admin when its text changed: the
/// admin did the edit); draft and machine stay as they are unless <c>approve</c>; a new language is a draft (catalogue)
/// or machine (web/user recipes, which show machine text) unless <c>approve</c>. The classification becomes confirmed
/// when course or cuisine changed. Visibility: null or the current value keeps it; pending/rejected are never a new
/// value, and a pending or rejected user recipe cannot change visibility here (approve/reject do that). Origin, author,
/// slug and photo are kept by the store; the author's submission ledger is not touched. A change of <c>baseServings</c>
/// stores <c>ServingsSource = Admin</c> (the importers then keep it); otherwise the servings source is kept. The store audits
/// <c>recipes.update</c> with the changed fields and each language's status before/after; the catalogue index is
/// refreshed and the recipe's nutrition recalculated in the same request (a changed <c>finalWeightGrams</c> changes the
/// nutrition input hash, so the per-100 g values follow at once). Returns the updated recipe.
/// </summary>
public sealed class UpdateAdminRecipeHandler(
    IAdminRecipeEditor editor,
    IAdminRecipeStore store,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    NutritionRecalculator? nutrition = null)
{
    public async Task<AdminRecipeResponse> HandleAsync(UpdateAdminRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);

        var record = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (record.DeletedAt is not null)
        {
            throw new StateConflictException("recipe-deleted", "Restore the recipe before editing it.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        var body = command.Body;
        var removed = record.Translations.Where(t => body.Translations.All(b => b.Lang != t.Lang)).ToList();
        if (removed.Count > 0)
        {
            throw new ValidationException(
                [.. removed.Select(t => new ValidationFailure("translations", $"The {LanguageCodes.ToCode(t.Lang)} translation cannot be removed; send it too."))]);
        }

        var visibility = AdminRecipeWrites.ResolveVisibility(record, body.Visibility);
        await AdminRecipeWrites.CheckProductsAsync(editor, body, cancellationToken);

        var changes = new List<object>();
        var texts = new List<AdminRecipeTextWrite>();
        foreach (var text in body.Translations.OrderBy(t => t.Lang))
        {
            var before = record.Translations.FirstOrDefault(t => t.Lang == text.Lang);
            var textChanged = AdminRecipeWrites.TextChanged(record, before, text, body);
            var (status, stamp) = AdminRecipeWrites.ResolveStatus(before?.Status, text.Approve, textChanged, record.Origin);
            texts.Add(AdminRecipeWrites.Text(text, status, stamp));
            changes.Add(new { lang = text.Lang, statusBefore = before?.Status, statusAfter = status, textChanged });
        }

        var cuisine = string.IsNullOrWhiteSpace(body.Cuisine) ? null : body.Cuisine.Trim();
        var classification = body.Course == record.Course && string.Equals(cuisine, record.Cuisine, StringComparison.Ordinal)
            ? record.Classification
            : body.Course is null && cuisine is null ? ClassificationStatus.Unclassified : ClassificationStatus.Confirmed;
        var content = AdminRecipeWrites.Content(
            body,
            classification,
            visibility,
            texts,
            AdminRecipeWrites.ServingsSourceFor(record, body.BaseServings));

        var details = AdminRecipeWrites.Json(new
        {
            origin = record.Origin,
            sourceLang = AdminRecipeResponse.SourceLanguageOf(record),
            authorId = record.AuthorId,
            fields = AdminRecipeWrites.ChangedFields(record, content),
            ingredientsChanged = AdminRecipeWrites.IngredientsChanged(record, content),
            stepsChanged = record.Steps.Count != content.Steps.Count,
            translations = changes,
        });

        await editor.UpdateAsync(new AdminRecipeUpdate(command.RecipeId, expected, content, actor, details), cancellationToken);
        await index.RefreshAsync([command.RecipeId], cancellationToken);
        if (nutrition is not null)
        {
            await nutrition.TryRecalculateAsync(command.RecipeId, NutritionTrigger.Edit);
        }

        var updated = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: soft-delete a recipe (any origin), with <c>If-Match</c>. Every row is kept, so saved recipes and saved
/// menus stay valid (they hide the recipe while it is deleted) and a restore brings it all back; imports never
/// resurrect it. Audited <c>recipes.delete</c>; the recipe leaves the catalogue index at once and its in-memory comment
/// count follows (comments of a deleted recipe do not count).
/// </summary>
public sealed class DeleteAdminRecipeHandler(
    IAdminRecipeEditor editor,
    IAdminRecipeStore store,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public async Task HandleAsync(AdminRecipeStateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);

        var record = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (record.DeletedAt is not null)
        {
            throw new StateConflictException("recipe-already-deleted", "The recipe is already deleted.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        var details = AdminRecipeWrites.Json(new { slug = record.Slug, origin = record.Origin, visibility = record.Visibility, externalId = record.ExternalId });
        await editor.DeleteAsync(new AdminRecipeStateChange(command.RecipeId, expected, actor, details), cancellationToken);
        await CommentCounts.RefreshAsync(commentCounts, commentCountReader, command.RecipeId);
        await index.RefreshAsync([command.RecipeId], cancellationToken);
    }
}

/// <summary>
/// Use case: restore a soft-deleted recipe, with <c>If-Match</c>. Audited <c>recipes.restore</c>; the recipe returns
/// to the catalogue index (when public) and its in-memory comment count is read again. A recipe that has no stored
/// nutrition (deleted before it was calculated) is back in the recalculation queue, so the worker is signalled. Returns the
/// restored recipe.
/// </summary>
public sealed class RestoreAdminRecipeHandler(
    IAdminRecipeEditor editor,
    IAdminRecipeStore store,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null,
    NutritionRecalcSignal? nutrition = null)
{
    public async Task<AdminRecipeResponse> HandleAsync(AdminRecipeStateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);

        var record = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (record.DeletedAt is null)
        {
            throw new StateConflictException("recipe-not-deleted", "The recipe is not deleted.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        var details = AdminRecipeWrites.Json(new { slug = record.Slug, deletedAt = record.DeletedAt, deletedBy = record.DeletedBy });
        await editor.RestoreAsync(new AdminRecipeStateChange(command.RecipeId, expected, actor, details), cancellationToken);
        nutrition?.Set();
        await CommentCounts.RefreshAsync(commentCounts, commentCountReader, command.RecipeId);
        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var restored = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(restored);
    }
}

/// <summary>Shared pieces of the recipe write handlers.</summary>
internal static class AdminRecipeWrites
{
    public const int MaxAuditDetailsLength = 4000;

    private static readonly JsonSerializerOptions AuditJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The decoded recipe <c>If-Match</c>: missing or <c>*</c> → 428, anything else unparseable → 412.</summary>
    public static RecipeVersion RequireVersion(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch) || ifMatch.Trim() == "*")
        {
            throw new PreconditionRequiredException();
        }

        return RecipeVersionTag.TryParse(ifMatch, out var version) ? version : throw new ConcurrencyConflictException();
    }

    /// <summary>Every product must exist (400 on the offending lines).</summary>
    public static async Task CheckProductsAsync(IAdminRecipeEditor editor, AdminRecipeWriteRequest request, CancellationToken cancellationToken)
    {
        var ids = request.Ingredients.Select(i => i.ProductId).Distinct().ToList();
        var existing = await editor.FindExistingProductsAsync(ids, cancellationToken);
        var failures = new List<ValidationFailure>();
        for (var i = 0; i < request.Ingredients.Count; i++)
        {
            if (!existing.Contains(request.Ingredients[i].ProductId))
            {
                failures.Add(new ValidationFailure($"ingredients[{i}].productId", "This product does not exist.", request.Ingredients[i].ProductId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    /// <summary>
    /// The visibility an update stores: null or the current value keeps it; pending/rejected are never a new value; a
    /// pending or rejected recipe (a user submission) keeps its state, because only approve/reject move it (400 otherwise).
    /// </summary>
    public static Visibility ResolveVisibility(AdminRecipeRecord record, Visibility? requested)
    {
        if (requested is null || requested == record.Visibility)
        {
            return record.Visibility;
        }

        if (requested is Visibility.Pending or Visibility.Rejected)
        {
            throw new ValidationException([new ValidationFailure("visibility", "Visibility can be changed to private or public only.")]);
        }

        if (record.Visibility is Visibility.Pending or Visibility.Rejected)
        {
            throw new ValidationException([new ValidationFailure(
                "visibility",
                "A user recipe waiting for approval or rejected keeps its visibility; approve it to publish it.")]);
        }

        return requested.Value;
    }

    /// <summary>The status rule shared by create and update (see <see cref="UpdateAdminRecipeHandler"/>).</summary>
    /// <remarks>
    /// A new language is a draft on a catalogue recipe, but machine on a web or user recipe (those show machine text, so
    /// a language the admin fills in for a submission whose translation failed is shown like the rest).
    /// </remarks>
    public static (TranslationStatus Status, bool StampReview) ResolveStatus(TranslationStatus? before, bool approve, bool textChanged, Origin origin) => before switch
    {
        null when approve => (TranslationStatus.Reviewed, true),
        null => origin == Origin.Catalogue ? (TranslationStatus.Draft, false) : (TranslationStatus.Machine, false),
        TranslationStatus.Source => (TranslationStatus.Source, false),
        TranslationStatus.Reviewed => (TranslationStatus.Reviewed, textChanged),
        { } other => approve ? (TranslationStatus.Reviewed, true) : (other, false),
    };

    public static AdminRecipeTextWrite Text(AdminRecipeTextRequest text, TranslationStatus status, bool stamp) =>
        new(text.Lang, text.Title.Trim(), Blank(text.Description), status, stamp);

    public static AdminRecipeContent Content(
        AdminRecipeWriteRequest request,
        ClassificationStatus classification,
        Visibility visibility,
        IReadOnlyList<AdminRecipeTextWrite> texts,
        ServingsSource? servingsSource) =>
        new(
            request.BaseServings,
            request.Minutes,
            request.PrepMinutes,
            request.CookMinutes,
            request.Difficulty,
            request.Course,
            Blank(request.Cuisine),
            classification,
            visibility,
            Blank(request.SourceUrl),
            texts,
            [.. request.Ingredients.Select(i => new AdminIngredientWrite(
                i.ProductId,
                new Quantity(i.Quantity.Amount, i.Quantity.AmountMax, i.Quantity.Unit),
                i.IsOptional,
                (i.Notes ?? [])
                    .Where(n => !string.IsNullOrWhiteSpace(n.Text))
                    .ToDictionary(n => n.Lang, n => n.Text.Trim())))],
            [.. request.Steps.Select(s => new AdminStepWrite(s.Texts.ToDictionary(t => t.Lang, t => t.Text.Trim())))],
            request.FinalWeightGrams,
            servingsSource);

    /// <summary>
    /// The servings source an admin write stores (nutrition plan section 5.6): <c>Admin</c> on create and when an update
    /// changes <c>BaseServings</c>, so the importers never overwrite it; null (keep) when an update leaves the servings alone.
    /// </summary>
    public static ServingsSource? ServingsSourceFor(AdminRecipeRecord? before, int baseServings) =>
        before is null || before.BaseServings != baseServings ? ServingsSource.Admin : null;

    /// <summary>Did the admin change this language's title, description, step texts or ingredient notes?</summary>
    public static bool TextChanged(AdminRecipeRecord record, AdminRecipeTranslation? before, AdminRecipeTextRequest text, AdminRecipeWriteRequest body)
    {
        if (before is null)
        {
            return true;
        }

        if (!string.Equals(before.Title, text.Title.Trim(), StringComparison.Ordinal)
            || !string.Equals(before.Description, Blank(text.Description), StringComparison.Ordinal))
        {
            return true;
        }

        var lang = text.Lang;
        var oldSteps = record.Steps.OrderBy(s => s.Order).Select(s => s.Texts.GetValueOrDefault(lang));
        var newSteps = body.Steps.Select(s => s.Texts.FirstOrDefault(t => t.Lang == lang)?.Text.Trim());
        if (!oldSteps.SequenceEqual(newSteps, StringComparer.Ordinal))
        {
            return true;
        }

        var oldNotes = record.Ingredients.OrderBy(i => i.Position).Select(i => i.Notes.GetValueOrDefault(lang));
        var newNotes = body.Ingredients.Select(i => Blank(i.Notes?.FirstOrDefault(n => n.Lang == lang)?.Text));
        return !oldNotes.SequenceEqual(newNotes, StringComparer.Ordinal);
    }

    public static bool IngredientsChanged(AdminRecipeRecord record, AdminRecipeContent content)
    {
        var old = record.Ingredients.OrderBy(i => i.Position).Select(i => (i.ProductId, i.Quantity, i.IsOptional));
        var next = content.Ingredients.Select(i => (i.ProductId, i.Quantity, i.IsOptional));
        return !old.SequenceEqual(next);
    }

    public static List<string> ChangedFields(AdminRecipeRecord record, AdminRecipeContent content)
    {
        var fields = new List<string>();
        void Check(bool changed, string name)
        {
            if (changed)
            {
                fields.Add(name);
            }
        }

        Check(record.BaseServings != content.BaseServings, "baseServings");
        Check(record.Minutes != content.Minutes, "minutes");
        Check(record.PrepMinutes != content.PrepMinutes, "prepMinutes");
        Check(record.CookMinutes != content.CookMinutes, "cookMinutes");
        Check(record.Difficulty != content.Difficulty, "difficulty");
        Check(record.Course != content.Course, "course");
        Check(!string.Equals(record.Cuisine, content.Cuisine, StringComparison.Ordinal), "cuisine");
        Check(record.Classification != content.Classification, "classification");
        Check(record.Visibility != content.Visibility, "visibility");
        Check(!string.Equals(record.SourceUrl, content.SourceUrl, StringComparison.Ordinal), "sourceUrl");
        Check(record.FinalWeightGrams != content.FinalWeightGrams, "finalWeightGrams");
        return fields;
    }

    /// <summary>Audit details as camelCase JSON, cut to the column size.</summary>
    public static string Json(object details)
    {
        var json = JsonSerializer.Serialize(details, AuditJson);
        return json.Length <= MaxAuditDetailsLength ? json : JsonSerializer.Serialize(new { truncated = true }, AuditJson);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
