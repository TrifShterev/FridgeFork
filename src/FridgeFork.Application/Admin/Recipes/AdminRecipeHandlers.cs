using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.Recipes;

/// <summary>Recipe id from the URL (<c>GET /api/v1/admin/recipes/{id}</c>).</summary>
public sealed record AdminRecipeQuery(Guid Id);

/// <summary>Rules for <see cref="AdminRecipeQuery"/>.</summary>
public sealed class AdminRecipeQueryValidator : AbstractValidator<AdminRecipeQuery>
{
    public AdminRecipeQueryValidator()
    {
        RuleFor(q => q.Id).NotEmpty();
    }
}

/// <summary>Use case: the admin page of one recipe, any origin, soft-deleted included (404 for unknown ids).</summary>
public sealed class GetAdminRecipeHandler(IAdminRecipeStore store, ICurrentUser caller)
{
    public async Task<AdminRecipeResponse?> HandleAsync(AdminRecipeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var record = await store.GetAsync(query.Id, cancellationToken);
        return record is null ? null : AdminRecipeResponse.From(record);
    }
}

/// <summary>
/// The edited text of one translation, i.e. any language but the recipe's source
/// (<c>PUT /api/v1/admin/recipes/{id}/translations/{lang}</c>, with <c>If-Match</c>).
/// </summary>
/// <param name="Title">Title (1..200 chars).</param>
/// <param name="Description">Description (up to 1,000 chars), or null.</param>
/// <param name="Steps">Step texts by step number; steps not listed keep their text. Steps are never added or removed here.</param>
/// <param name="IngredientNotes">Notes by ingredient line id; a null or blank note deletes it.</param>
/// <param name="ProductNames">Product names in this language, by product id (only products of this recipe).</param>
/// <param name="Approve">Also approve the translation (and its draft product names, and the course and cuisine).</param>
public sealed record SaveTranslationRequest(
    string Title,
    string? Description,
    IReadOnlyList<StepTextDto>? Steps,
    IReadOnlyList<IngredientNoteDto>? IngredientNotes,
    IReadOnlyList<ProductNameDto>? ProductNames,
    bool Approve);

/// <summary>A step's new text.</summary>
/// <param name="Order">Step number, from 1.</param>
/// <param name="Text">Plain text (1..2,000 chars, line breaks allowed).</param>
public sealed record StepTextDto(int Order, string Text);

/// <summary>An ingredient line's new note.</summary>
/// <param name="IngredientId">Ingredient line id.</param>
/// <param name="Note">Plain text (up to 400 chars); null or blank deletes the note.</param>
public sealed record IngredientNoteDto(Guid IngredientId, string? Note);

/// <summary>A product's new name in the translation's language.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Name">Name (1..100 chars).</param>
public sealed record ProductNameDto(Guid ProductId, string Name);

/// <summary>A translation edit: URL, <c>If-Match</c> and body.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="Lang">bg, en or fi (route): any language but the recipe's source (<c>sourceLang</c>; 400 for it).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
/// <param name="Body">The edited text.</param>
public sealed record SaveTranslationCommand(Guid RecipeId, Language Lang, string? IfMatch, SaveTranslationRequest Body);

/// <summary>Rules for <see cref="SaveTranslationCommand"/>.</summary>
public sealed class SaveTranslationCommandValidator : AbstractValidator<SaveTranslationCommand>
{
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 1000;
    public const int MaxStepLength = 2000;
    public const int MaxNoteLength = 400;
    public const int MaxProductNameLength = 100;
    public const int MaxItems = 100;

    public SaveTranslationCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        // Any language: whether it is the recipe's source (not editable here) depends on the stored recipe, so the
        // handler checks that (bg is the source of the catalogue, but a machine translation of an en/fi user recipe).
        RuleFor(c => c.Lang).IsInEnum();
        RuleFor(c => c.Body).NotNull();
        When(c => c.Body is not null, () =>
        {
            RuleFor(c => c.Body.Title).NotEmpty().MaximumLength(MaxTitleLength).PlainTextLine().OverridePropertyName("title");
            RuleFor(c => c.Body.Description).MaximumLength(MaxDescriptionLength).PlainTextBlock().OverridePropertyName("description");

            RuleFor(c => c.Body.Steps!.Count).LessThanOrEqualTo(MaxItems).When(c => c.Body.Steps is not null).OverridePropertyName("steps");
            RuleFor(c => c.Body.Steps!.Select(s => s.Order).Distinct().Count())
                .Equal(c => c.Body.Steps!.Count).When(c => c.Body.Steps is not null && c.Body.Steps.All(x => x is not null)).OverridePropertyName("steps");
            RuleForEach(c => c.Body.Steps).NotNull().ChildRules(step =>
            {
                step.RuleFor(s => s.Order).InclusiveBetween(1, 1000);
                step.RuleFor(s => s.Text).NotEmpty().MaximumLength(MaxStepLength).PlainTextBlock();
            }).OverridePropertyName("steps");

            RuleFor(c => c.Body.IngredientNotes!.Count).LessThanOrEqualTo(MaxItems).When(c => c.Body.IngredientNotes is not null).OverridePropertyName("ingredientNotes");
            RuleFor(c => c.Body.IngredientNotes!.Select(n => n.IngredientId).Distinct().Count())
                .Equal(c => c.Body.IngredientNotes!.Count).When(c => c.Body.IngredientNotes is not null && c.Body.IngredientNotes.All(x => x is not null)).OverridePropertyName("ingredientNotes");
            RuleForEach(c => c.Body.IngredientNotes).NotNull().ChildRules(note =>
            {
                note.RuleFor(n => n.IngredientId).NotEmpty();
                note.RuleFor(n => n.Note).MaximumLength(MaxNoteLength).PlainTextLine();
            }).OverridePropertyName("ingredientNotes");

            RuleFor(c => c.Body.ProductNames!.Count).LessThanOrEqualTo(MaxItems).When(c => c.Body.ProductNames is not null).OverridePropertyName("productNames");
            RuleFor(c => c.Body.ProductNames!.Select(n => n.ProductId).Distinct().Count())
                .Equal(c => c.Body.ProductNames!.Count).When(c => c.Body.ProductNames is not null && c.Body.ProductNames.All(x => x is not null)).OverridePropertyName("productNames");
            RuleForEach(c => c.Body.ProductNames).NotNull().ChildRules(name =>
            {
                name.RuleFor(n => n.ProductId).NotEmpty();
                name.RuleFor(n => n.Name).NotEmpty().MaximumLength(MaxProductNameLength).PlainTextLine();
            }).OverridePropertyName("productNames");
        });
    }
}

/// <summary>A translation edit was sent without <c>If-Match</c>. Maps to <b>428 Precondition Required</b>.</summary>
public sealed class PreconditionRequiredException : Exception
{
    public PreconditionRequiredException()
        : base("If-Match is required.")
    {
    }

    public PreconditionRequiredException(string message)
        : base(message)
    {
    }

    public PreconditionRequiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Use case: save an edited translation (any language except the recipe's source: bg on the catalogue, the author's
/// language on a user recipe; 400 <c>lang</c> for it), optionally approving it, at any time (reviewed translations
/// included). Optimistic concurrency through <c>If-Match</c> (the translation's RowVersion): two reviewers can't
/// overwrite each other. Step numbers, ingredient lines and products must belong to the recipe (400); a soft-deleted
/// recipe answers 409 <c>recipe-deleted</c>. Status after the edit: draft/machine stay unless <c>approve</c>;
/// reviewed stays reviewed with ReviewedBy/At updated to this admin. The store audits the edit
/// (<c>translations.edit</c> or <c>translations.approve</c>, with the status before and after). Then the recipe is
/// refreshed in the catalogue index. Returns the updated recipe.
/// </summary>
public sealed class SaveTranslationHandler(IAdminRecipeStore store, CatalogueIndexUpdater index, ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(SaveTranslationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();

        if (string.IsNullOrWhiteSpace(command.IfMatch) || command.IfMatch.Trim() == "*")
        {
            throw new PreconditionRequiredException();
        }

        if (!RowVersionTag.TryParse(command.IfMatch, out var expected))
        {
            throw new ConcurrencyConflictException();
        }

        var record = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (record.DeletedAt is not null)
        {
            throw new StateConflictException("recipe-deleted", "Restore the recipe before editing it.");
        }

        var current = record.Translations.FirstOrDefault(t => t.Lang == command.Lang)
            ?? throw new EntityNotFoundException("RecipeTranslation", command.RecipeId.ToString());
        if (current.Status == TranslationStatus.Source)
        {
            throw new ValidationException([new ValidationFailure(
                "lang",
                $"{LanguageCodes.ToCode(command.Lang)} is this recipe's source language: edit it with PUT /admin/recipes/{{id}}.")]);
        }

        var body = command.Body;
        CheckKeys(record, body);

        // An admin's edit of reviewed text is a re-review: it stays reviewed, is re-stamped with this admin and leaves
        // its approval batch (so undoing that batch cannot revert the correction). The importer never overwrites it:
        // a recipe with a reviewed translation is frozen, and the store marks the recipe admin-edited.
        var approve = body.Approve || current.Status == TranslationStatus.Reviewed;

        await store.SaveTranslationAsync(
            new TranslationEdit(
                command.RecipeId,
                command.Lang,
                expected,
                body.Title.Trim(),
                string.IsNullOrWhiteSpace(body.Description) ? null : body.Description.Trim(),
                (body.Steps ?? []).ToDictionary(s => s.Order, s => s.Text.Trim()),
                (body.IngredientNotes ?? []).ToDictionary(n => n.IngredientId, n => string.IsNullOrWhiteSpace(n.Note) ? null : n.Note.Trim()),
                (body.ProductNames ?? []).ToDictionary(n => n.ProductId, n => n.Name.Trim()),
                approve,
                actor),
            cancellationToken);

        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }

    private static void CheckKeys(AdminRecipeRecord record, SaveTranslationRequest body)
    {
        var failures = new List<ValidationFailure>();
        var orders = record.Steps.Select(s => s.Order).ToHashSet();
        var lines = record.Ingredients.Select(i => i.IngredientId).ToHashSet();
        var products = record.Ingredients.Select(i => i.ProductId).ToHashSet();

        var steps = body.Steps ?? [];
        for (var i = 0; i < steps.Count; i++)
        {
            if (!orders.Contains(steps[i].Order))
            {
                failures.Add(new ValidationFailure($"steps[{i}].order", "This step does not exist.", steps[i].Order));
            }
        }

        var notes = body.IngredientNotes ?? [];
        for (var i = 0; i < notes.Count; i++)
        {
            if (!lines.Contains(notes[i].IngredientId))
            {
                failures.Add(new ValidationFailure($"ingredientNotes[{i}].ingredientId", "This ingredient line is not part of the recipe.", notes[i].IngredientId));
            }
        }

        var names = body.ProductNames ?? [];
        for (var i = 0; i < names.Count; i++)
        {
            if (!products.Contains(names[i].ProductId))
            {
                failures.Add(new ValidationFailure($"productNames[{i}].productId", "This product is not used by the recipe.", names[i].ProductId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }
}

/// <summary>Confirmed course and cuisine (<c>PATCH /api/v1/admin/recipes/{id}</c>).</summary>
/// <param name="Course">Course.</param>
/// <param name="Cuisine">Lower-case cuisine code, e.g. "bulgarian".</param>
public sealed record ConfirmClassificationRequest(Course Course, string Cuisine);

/// <summary>A classification edit: URL and body.</summary>
public sealed record ConfirmClassificationCommand(Guid RecipeId, ConfirmClassificationRequest Body);

/// <summary>Rules for <see cref="ConfirmClassificationCommand"/>.</summary>
public sealed class ConfirmClassificationCommandValidator : AbstractValidator<ConfirmClassificationCommand>
{
    public ConfirmClassificationCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        When(c => c.Body is not null, () =>
        {
            RuleFor(c => c.Body.Course).IsInEnum().OverridePropertyName("course");
            RuleFor(c => c.Body.Cuisine).NotEmpty().CuisineCode().OverridePropertyName("cuisine");
        });
    }
}

/// <summary>
/// Use case: set and confirm a recipe's course and cuisine (audited by the store as <c>recipes.classify</c>), then
/// refresh it in the catalogue index (menus use both). Returns the updated recipe.
/// </summary>
public sealed class ConfirmClassificationHandler(IAdminRecipeStore store, CatalogueIndexUpdater index, ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(ConfirmClassificationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();

        await store.UpdateClassificationAsync(
            new ClassificationEdit(command.RecipeId, command.Body.Course, command.Body.Cuisine.Trim(), actor),
            cancellationToken);
        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}
