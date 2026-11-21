using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// User-submitted recipes. Reads use no-tracking projections on the request's context; every write is one serializable
/// transaction on a private context (<see cref="UnitOfWork"/>). A foreign, unknown, deleted or non-user recipe is always
/// <see cref="EntityNotFoundException"/>, so ids of other users' recipes are not revealed.
/// </summary>
public sealed class UserRecipeStore(
    FridgeForkDbContext db,
    DbContextOptions<FridgeForkDbContext> options,
    TimeProvider time) : IUserRecipeStore
{
    private const string NotEditable = "recipe-not-editable";

    /// <summary>Translations in these states are shown on the site for a user recipe (RecipeVisibility).</summary>
    private static readonly TranslationStatus[] ShownStatuses = [TranslationStatus.Source, TranslationStatus.Reviewed, TranslationStatus.Machine];

    public Task<int> CountSubmissionsSinceAsync(Guid userId, DateTime sinceUtc, CancellationToken cancellationToken) =>
        db.UserRecipeSubmissions.AsNoTracking().CountAsync(s => s.UserId == userId && s.At >= sinceUtc, cancellationToken);

    public Task RecordSubmissionAsync(Guid userId, Guid? recipeId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                tx.UserRecipeSubmissions.Add(new UserRecipeSubmission { UserId = userId, RecipeId = recipeId, At = now });
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    public async Task<Guid> CreateAsync(UserRecipeCreate command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireSourceRow(command.Content);
        RequireRequestable(command.RequestedVisibility);

        // A unique-key race on the slug is retried with the next free suffix, never surfaced as a 500.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CreateOnceAsync(command, cancellationToken);
            }
            catch (DbUpdateException ex) when (AdminRecipeEditor.IsUniqueViolation(ex) && attempt < AdminRecipeEditor.MaxSlugAttempts)
            {
                // Try again: the slug lookup now sees the row that won the race.
            }
        }
    }

    private Task<Guid> CreateOnceAsync(UserRecipeCreate command, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var content = command.Content;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = new Recipe
                {
                    Slug = await AdminRecipeEditor.FreeSlugAsync(tx, command.BaseSlug, ct),
                    Origin = Origin.User,
                    ContentSource = ContentSource.User,
                    AuthorId = command.AuthorId,
                    ExternalId = null,
                    SourceHash = null,
                    CreatedAt = now,
                    UpdatedAt = now,
                };

                AdminRecipeEditor.ApplyNeutralFields(recipe, content);
                ApplySubmissionState(recipe, command.RequestedVisibility);
                foreach (var text in content.Translations)
                {
                    recipe.Translations.Add(NewTranslation(text, now));
                }

                AdminRecipeEditor.AddChildren(recipe, content);
                tx.Recipes.Add(recipe);
                tx.UserRecipeSubmissions.Add(new UserRecipeSubmission { UserId = command.AuthorId, RecipeId = recipe.Id, At = now });
                await tx.SaveChangesAsync(ct);
                return recipe.Id;
            },
            cancellationToken);
    }

    public Task<RecipeVersion> UpdateAsync(UserRecipeUpdate command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireSourceRow(command.Content);
        RequireRequestable(command.RequestedVisibility);
        var now = time.GetUtcNow().UtcDateTime;
        var content = command.Content;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadOwnAsync(tx, command.RecipeId, command.AuthorId, ct);
                RequireEditable(recipe);
                CheckVersion(tx, recipe, command.ExpectedVersion);

                AdminRecipeEditor.ApplyNeutralFields(recipe, content);
                ApplySubmissionState(recipe, command.RequestedVisibility);
                recipe.UpdatedAt = now;

                // The translation set becomes exactly the given one. Every existing row is modified or deleted,
                // so a concurrent write to any language fails the UPDATE / DELETE.
                var wanted = content.Translations.ToDictionary(t => t.Lang);
                foreach (var row in recipe.Translations.ToList())
                {
                    if (wanted.TryGetValue(row.Lang, out var text))
                    {
                        row.Title = text.Title;
                        row.Description = text.Description;
                        row.Status = text.Status;
                        row.ReviewedBy = null;
                        row.ReviewedAt = null;
                        row.ApprovalBatchId = null;
                        row.UpdatedAt = now;
                    }
                    else
                    {
                        tx.RecipeTranslations.Remove(row);
                    }
                }

                foreach (var text in wanted.Values.Where(t => recipe.Translations.All(r => r.Lang != t.Lang)))
                {
                    recipe.Translations.Add(NewTranslation(text, now));
                }

                // Delete before insert: the (RecipeId, Position) and (RecipeId, Order) indexes are unique.
                await tx.RecipeIngredients.Where(i => i.RecipeId == recipe.Id).ExecuteDeleteAsync(ct);
                await tx.RecipeSteps.Where(s => s.RecipeId == recipe.Id).ExecuteDeleteAsync(ct);
                recipe.Ingredients.Clear();
                recipe.Steps.Clear();
                AdminRecipeEditor.AddChildren(recipe, content);

                tx.UserRecipeSubmissions.Add(new UserRecipeSubmission { UserId = command.AuthorId, RecipeId = recipe.Id, At = now });
                await tx.SaveChangesAsync(ct);
                return await ReadVersionAsync(tx, recipe.Id, ct);
            },
            cancellationToken);
    }

    public async Task<AdminRecipeRecord?> GetAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken)
    {
        var owned = await db.Recipes
            .AsNoTracking()
            .AnyAsync(r => r.Id == recipeId && r.Origin == Origin.User && r.AuthorId == authorId && r.DeletedAt == null, cancellationToken);
        return owned
            ? await new AdminRecipeStore(db, options, time).GetAsync(recipeId, cancellationToken)
            : null;
    }

    public async Task<IReadOnlyList<UserRecipeSummary>> ListByAuthorAsync(Guid authorId, CancellationToken cancellationToken)
    {
        var rows = await db.Recipes
            .AsNoTracking()
            .Where(r => r.Origin == Origin.User && r.AuthorId == authorId && r.DeletedAt == null)
            .OrderByDescending(r => r.UpdatedAt)
            .ThenBy(r => r.Id)
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Visibility,
                r.RequestedVisibility,
                InKitchen = db.SavedRecipes.Any(s => s.UserId == authorId && s.RecipeId == r.Id && s.HiddenAt == null),
                r.ModerationNote,
                r.Minutes,
                r.Course,
                r.CreatedAt,
                r.UpdatedAt,
                r.RowVersion,
                Translations = r.Translations
                    .Select(t => new { t.Lang, t.Title, t.Status, t.RowVersion })
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(r => new UserRecipeSummary(
                r.Id,
                r.Slug,
                r.Visibility,
                r.ModerationNote,
                r.Minutes,
                r.Course,
                r.CreatedAt,
                r.UpdatedAt,
                [.. r.Translations.OrderBy(t => t.Lang).Select(t => new UserRecipeLanguage(t.Lang, t.Title, t.Status))],
                new RecipeVersion(r.RowVersion, r.Translations.ToDictionary(t => t.Lang, t => t.RowVersion)),
                r.RequestedVisibility,
                r.InKitchen)),
        ];
    }

    public Task<RecipeVersion> ReplaceMachineTranslationsAsync(UserRecipeMachineTranslations command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await tx.Recipes
                    .Include(r => r.Translations)
                    .Include(r => r.Ingredients).ThenInclude(i => i.Translations)
                    .Include(r => r.Steps).ThenInclude(s => s.Translations)
                    .AsSplitQuery()
                    .FirstOrDefaultAsync(r => r.Id == command.RecipeId && r.Origin == Origin.User && r.DeletedAt == null, ct)
                    ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
                RequireEditable(recipe);

                var steps = recipe.Steps.OrderBy(s => s.Order).ToList();
                foreach (var machine in command.Translations)
                {
                    if (machine.StepTexts.Count != steps.Count)
                    {
                        throw new ArgumentException(
                            $"Expected {steps.Count} step texts for {UnitOfWork.LangCode(machine.Lang)}, got {machine.StepTexts.Count}.",
                            nameof(command));
                    }

                    var row = recipe.Translations.FirstOrDefault(t => t.Lang == machine.Lang);
                    if (row is { Status: TranslationStatus.Source or TranslationStatus.Reviewed })
                    {
                        continue;
                    }

                    if (row is null)
                    {
                        recipe.Translations.Add(new RecipeTranslation
                        {
                            RecipeId = recipe.Id,
                            Lang = machine.Lang,
                            Title = machine.Title,
                            Description = machine.Description,
                            Status = TranslationStatus.Machine,
                            UpdatedAt = now,
                        });
                    }
                    else
                    {
                        row.Title = machine.Title;
                        row.Description = machine.Description;
                        row.Status = TranslationStatus.Machine;
                        row.ReviewedBy = null;
                        row.ReviewedAt = null;
                        row.ApprovalBatchId = null;
                        row.UpdatedAt = now;
                    }

                    for (var i = 0; i < steps.Count; i++)
                    {
                        var existing = steps[i].Translations.FirstOrDefault(t => t.Lang == machine.Lang);
                        if (existing is null)
                        {
                            steps[i].Translations.Add(new RecipeStepTranslation { Lang = machine.Lang, Text = machine.StepTexts[i] });
                        }
                        else
                        {
                            existing.Text = machine.StepTexts[i];
                        }
                    }

                    foreach (var line in recipe.Ingredients)
                    {
                        var existing = line.Translations.FirstOrDefault(n => n.Lang == machine.Lang);
                        var hasNote = machine.IngredientNotes.TryGetValue(line.Position, out var note) && !string.IsNullOrWhiteSpace(note);
                        if (!hasNote)
                        {
                            if (existing is not null)
                            {
                                tx.RecipeIngredientTranslations.Remove(existing);
                            }
                        }
                        else if (existing is null)
                        {
                            line.Translations.Add(new RecipeIngredientTranslation { Lang = machine.Lang, Note = note! });
                        }
                        else
                        {
                            existing.Note = note!;
                        }
                    }
                }

                await tx.SaveChangesAsync(ct);
                return await ReadVersionAsync(tx, recipe.Id, ct);
            },
            cancellationToken);
    }

    public Task<RecipeVersion> SetModerationAsync(UserRecipeModeration command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.NewVisibility is not (Visibility.Public or Visibility.Private or Visibility.Rejected))
        {
            throw new ArgumentException("A moderation result is Public, Private or Rejected.", nameof(command));
        }

        if (command.NewVisibility == Visibility.Rejected && string.IsNullOrWhiteSpace(command.Note))
        {
            throw new ArgumentException("A rejection needs a note.", nameof(command));
        }

        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await tx.Recipes
                    .Include(r => r.Translations)
                    .FirstOrDefaultAsync(r => r.Id == command.RecipeId && r.Origin == Origin.User && r.DeletedAt == null, ct)
                    ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());

                var approve = command.NewVisibility != Visibility.Rejected;
                var wasSubmission = recipe.Visibility is Visibility.Pending or Visibility.Rejected;
                var isChange = recipe.Visibility is Visibility.Public or Visibility.Private && recipe.RequestedVisibility is not null;

                // Reject is for a recipe waiting for approval only. Approve also accepts a rejected recipe (an admin may fix
                // and then publish) and an approved recipe with an open visibility request.
                var allowed = approve
                    ? wasSubmission || isChange
                    : recipe.Visibility == Visibility.Pending;
                if (!allowed)
                {
                    throw new StateConflictException("recipe-not-pending", "The recipe is not waiting for approval.");
                }

                CheckVersion(tx, recipe, command.ExpectedVersion);

                if (approve
                    && recipe.Translations.Count(t => ShownStatuses.Contains(t.Status)) < Enum.GetValues<Language>().Length)
                {
                    throw new StateConflictException("translation-missing", "The recipe is not translated into every language yet.");
                }

                recipe.Visibility = command.NewVisibility;
                if (approve)
                {
                    // Reject keeps the author's choice so a later direct approval knows what was asked for.
                    recipe.RequestedVisibility = null;
                }

                recipe.ModerationNote = command.NewVisibility == Visibility.Rejected ? command.Note!.Trim() : null;
                recipe.UpdatedAt = now;
                foreach (var row in recipe.Translations)
                {
                    row.UpdatedAt = now;
                }

                if (approve && wasSubmission && recipe.AuthorId is { } authorId)
                {
                    var saved = await tx.SavedRecipes.FirstOrDefaultAsync(s => s.UserId == authorId && s.RecipeId == recipe.Id, ct);
                    if (saved is null)
                    {
                        tx.SavedRecipes.Add(new SavedRecipe { UserId = authorId, RecipeId = recipe.Id, SavedAt = now });
                    }
                    else if (saved.HiddenAt is not null)
                    {
                        saved.HiddenAt = null;
                        saved.HiddenFromPlan = null;
                    }
                }

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, command.Action, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return await ReadVersionAsync(tx, recipe.Id, ct);
            },
            cancellationToken);
    }

    public Task<RecipeVersion> RequestVisibilityAsync(UserRecipeVisibilityRequest command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireRequestable(command.Requested);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadOwnAsync(tx, command.RecipeId, command.AuthorId, ct);
                CheckVersion(tx, recipe, command.ExpectedVersion);
                if (recipe.Visibility is not (Visibility.Public or Visibility.Private))
                {
                    throw new StateConflictException("recipe-not-approved", "Only an approved recipe can change its visibility.");
                }

                if (command.Requested == recipe.Visibility)
                {
                    throw new StateConflictException("visibility-unchanged", "The recipe already has that visibility.");
                }

                recipe.RequestedVisibility = command.Requested;
                recipe.ModerationNote = null;
                recipe.UpdatedAt = now;
                await tx.SaveChangesAsync(ct);
                return await ReadVersionAsync(tx, recipe.Id, ct);
            },
            cancellationToken);
    }

    public Task<RecipeVersion> DeclineVisibilityRequestAsync(UserRecipeVisibilityDecline command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await tx.Recipes
                    .Include(r => r.Translations)
                    .FirstOrDefaultAsync(r => r.Id == command.RecipeId && r.Origin == Origin.User && r.DeletedAt == null, ct)
                    ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
                CheckVersion(tx, recipe, command.ExpectedVersion);
                if (recipe.RequestedVisibility is null || recipe.Visibility is not (Visibility.Public or Visibility.Private))
                {
                    throw new StateConflictException("no-visibility-request", "The recipe has no open visibility request.");
                }

                recipe.RequestedVisibility = null;
                recipe.ModerationNote = command.Note;
                recipe.UpdatedAt = now;
                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, command.Action, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return await ReadVersionAsync(tx, recipe.Id, ct);
            },
            cancellationToken);
    }

    public Task DeleteAsync(UserRecipeDelete command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadOwnAsync(tx, command.RecipeId, command.AuthorId, ct);
                RequireEditable(recipe);
                if (command.ExpectedVersion is not null)
                {
                    CheckVersion(tx, recipe, command.ExpectedVersion);
                }

                recipe.DeletedAt = now;
                recipe.DeletedBy = command.AuthorId;
                recipe.UpdatedAt = now;
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    public Task DiscardAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken) =>
        UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await tx.Recipes
                    .AsNoTracking()
                    .Where(r => r.Id == recipeId && r.Origin == Origin.User && r.AuthorId == authorId && r.DeletedAt == null)
                    .Select(r => new { r.Visibility })
                    .FirstOrDefaultAsync(ct)
                    ?? throw new EntityNotFoundException("Recipe", recipeId.ToString());
                if (recipe.Visibility != Visibility.Pending)
                {
                    throw new StateConflictException(NotEditable, "Only a recipe waiting for approval can be discarded.");
                }

                // Children cascade; the submission rows keep counting, with RecipeId set to null (SET NULL).
                var oneRecipe = tx.Recipes.Where(r => r.Id == recipeId);
                var menusToDrop = tx.SavedMenus.Where(m => m.StarterId == recipeId || m.MainId == recipeId || m.DessertId == recipeId);
                await KitchenDependents.DeleteForSavedMenusAsync(tx, menusToDrop, ct);
                await menusToDrop.ExecuteDeleteAsync(ct);
                await KitchenDependents.DeleteForRecipesAsync(tx, oneRecipe.Select(r => r.Id), ct);
                await oneRecipe.ExecuteDeleteAsync(ct);
                return true;
            },
            cancellationToken);

    // ------------------------------------------------------------------ helpers
    private static void RequireSourceRow(AdminRecipeContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Translations.Count(t => t.Status == TranslationStatus.Source) != 1)
        {
            throw new ArgumentException("A user recipe has exactly one Source translation.", nameof(content));
        }
    }

    /// <summary>Every submit or edit puts the recipe back in the queue, with a user-chosen classification.</summary>
    private static void ApplySubmissionState(Recipe recipe, Visibility requested)
    {
        recipe.Visibility = Visibility.Pending;
        recipe.RequestedVisibility = requested;
        recipe.ModerationNote = null;
        recipe.SourceUrl = null;
    }

    private static void RequireRequestable(Visibility requested)
    {
        if (requested is not (Visibility.Private or Visibility.Public))
        {
            throw new ArgumentException("A requested visibility is Private or Public.", nameof(requested));
        }
    }

    private static RecipeTranslation NewTranslation(AdminRecipeTextWrite text, DateTime now) =>
        new()
        {
            Lang = text.Lang,
            Title = text.Title,
            Description = text.Description,
            Status = text.Status,
            UpdatedAt = now,
        };

    private static void RequireEditable(Recipe recipe)
    {
        if (recipe.Visibility is not (Visibility.Pending or Visibility.Rejected))
        {
            throw new StateConflictException(NotEditable, "Only a recipe that is waiting for approval or rejected can be changed.");
        }
    }

    /// <summary>Loads the author's own recipe with its translations (tracked); a foreign or unknown id is not found.</summary>
    private static async Task<Recipe> LoadOwnAsync(FridgeForkDbContext tx, Guid recipeId, Guid authorId, CancellationToken ct) =>
        await tx.Recipes
            .Include(r => r.Translations)
            .FirstOrDefaultAsync(
                r => r.Id == recipeId && r.Origin == Origin.User && r.AuthorId == authorId && r.DeletedAt == null,
                ct)
        ?? throw new EntityNotFoundException("Recipe", recipeId.ToString());

    /// <summary>Compares the expected version and registers it as the concurrency tokens' original values.</summary>
    private static void CheckVersion(FridgeForkDbContext tx, Recipe recipe, RecipeVersion expected)
    {
        var current = new RecipeVersion(recipe.RowVersion, recipe.Translations.ToDictionary(t => t.Lang, t => t.RowVersion));
        if (!expected.SameAs(current))
        {
            throw new ConcurrencyConflictException();
        }

        tx.Entry(recipe).Property(r => r.RowVersion).OriginalValue = expected.Recipe;
        foreach (var row in recipe.Translations)
        {
            tx.Entry(row).Property(t => t.RowVersion).OriginalValue = expected.Translations[row.Lang];
        }
    }

    private static async Task<RecipeVersion> ReadVersionAsync(FridgeForkDbContext tx, Guid recipeId, CancellationToken ct)
    {
        var recipe = await tx.Recipes
            .AsNoTracking()
            .Where(r => r.Id == recipeId)
            .Select(r => new { r.RowVersion, Translations = r.Translations.Select(t => new { t.Lang, t.RowVersion }).ToList() })
            .FirstAsync(ct);
        return new RecipeVersion(recipe.RowVersion, recipe.Translations.ToDictionary(t => t.Lang, t => t.RowVersion));
    }
}
