using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.UserRecipes;

/// <summary>
/// Use case: submit a new recipe (<c>POST /me/recipes</c>). User level and above with a confirmed e-mail (403
/// <c>email-not-confirmed</c>). Order: the daily limit (429), the products
/// (400), then one AI call that detects the language and translates, <b>before</b> anything is stored:
/// <list type="bullet">
/// <item>unsupported language → only a submission row is stored (it counts toward the limit) and 422 <c>unsupported-language</c>;</item>
/// <item>translated → the recipe is stored with the detected language as Source and the two others as Machine;</item>
/// <item>failed → the recipe is stored with the request language as Source only ("translation missing"; retry later).</item>
/// </list>
/// The recipe is Pending (in the admin queue) with the visibility the author asked for (<c>private</c> or <c>public</c>);
/// when an admin approves it, it gets that visibility and is added to the author's My Kitchen. Returns the stored recipe.
/// </summary>
public sealed class SubmitUserRecipeHandler(
    IUserRecipeStore store,
    IAdminRecipeEditor editor,
    IUserRecipeTranslator translator,
    CatalogueIndex index,
    ICurrentUser caller,
    IUserAccounts accounts,
    UserRecipesOptions options,
    TimeProvider time,
    NutritionRecalculator? nutrition = null)
{
    public async Task<MyRecipeDto> HandleAsync(UserRecipeWriteRequest request, Language responseLanguage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireLevel(RoleLevel.User);
        await UserRecipeWrites.RequireCanSubmitAsync(accounts, userId, cancellationToken);
        await UserRecipeWrites.CheckDailyLimitAsync(store, userId, options, time, cancellationToken);
        await UserRecipeWrites.CheckProductsAsync(editor, request, cancellationToken);

        var result = await translator.TranslateAsync(
            UserRecipeWrites.Input(request, index), UserRecipeWrites.ToAi(request.Lang), cancellationToken);
        if (result is UserRecipeTranslationResult.UnsupportedLanguage unsupported)
        {
            await store.RecordSubmissionAsync(userId, null, cancellationToken);
            throw UnsupportedLanguageException.For(unsupported.DetectedCode);
        }

        var content = result is UserRecipeTranslationResult.Translated translated && UserRecipeWrites.Fits(translated.Translations, request.Steps.Count)
            ? UserRecipeWrites.Content(request, UserRecipeWrites.ToDomain(translated.Source), translated.Translations)
            : UserRecipeWrites.Content(request, request.Lang, []);

        var id = await store.CreateAsync(
            new UserRecipeCreate(userId, Slug.FromTitle(request.Title.Trim()), content, request.Visibility), cancellationToken);
        if (nutrition is not null)
        {
            await nutrition.TryRecalculateAsync(id, NutritionTrigger.Edit, cancellationToken);
        }

        var record = await store.GetAsync(id, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", id.ToString());
        return UserRecipeWrites.Detail(record, responseLanguage);
    }
}

/// <summary>
/// Use case: the author edits a recipe (<c>PUT /me/recipes/{id}</c>), with <c>If-Match</c>. Author only (another user's id
/// is 404), Pending or Rejected only (409 <c>recipe-not-editable</c>), confirmed e-mail (403 <c>email-not-confirmed</c>).
/// Counts toward the daily limit. The existence, state and
/// version are checked before the AI call; then the language is detected and the recipe translated again, as on submit.
/// Unsupported language → a submission row, nothing changed, 422. Otherwise the whole content and translation set are
/// replaced (failed translation: the source row only), the recipe is Pending again and the rejection note cleared.
/// </summary>
public sealed class UpdateUserRecipeHandler(
    IUserRecipeStore store,
    IAdminRecipeEditor editor,
    IUserRecipeTranslator translator,
    CatalogueIndex index,
    ICurrentUser caller,
    IUserAccounts accounts,
    UserRecipesOptions options,
    TimeProvider time,
    NutritionRecalculator? nutrition = null)
{
    public async Task<MyRecipeDto> HandleAsync(UpdateUserRecipeCommand command, Language responseLanguage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        await UserRecipeWrites.RequireCanSubmitAsync(accounts, userId, cancellationToken);
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);

        var record = await store.GetAsync(command.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (!UserRecipeWrites.IsEditable(record.Visibility))
        {
            throw new StateConflictException(UserRecipeProblemCodes.RecipeNotEditable, "Only a recipe that is waiting for approval or rejected can be changed.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        var body = command.Body;
        await UserRecipeWrites.CheckDailyLimitAsync(store, userId, options, time, cancellationToken);
        await UserRecipeWrites.CheckProductsAsync(editor, body, cancellationToken);

        var result = await translator.TranslateAsync(
            UserRecipeWrites.Input(body, index), UserRecipeWrites.ToAi(body.Lang), cancellationToken);
        if (result is UserRecipeTranslationResult.UnsupportedLanguage unsupported)
        {
            await store.RecordSubmissionAsync(userId, command.RecipeId, cancellationToken);
            throw UnsupportedLanguageException.For(unsupported.DetectedCode);
        }

        var content = result is UserRecipeTranslationResult.Translated translated && UserRecipeWrites.Fits(translated.Translations, body.Steps.Count)
            ? UserRecipeWrites.Content(body, UserRecipeWrites.ToDomain(translated.Source), translated.Translations)
            : UserRecipeWrites.Content(body, body.Lang, []);

        await store.UpdateAsync(new UserRecipeUpdate(command.RecipeId, userId, expected, content, body.Visibility), cancellationToken);
        if (nutrition is not null)
        {
            await nutrition.TryRecalculateAsync(command.RecipeId, NutritionTrigger.Edit, cancellationToken);
        }

        var updated = await store.GetAsync(command.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return UserRecipeWrites.Detail(updated, responseLanguage);
    }
}

/// <summary>
/// Use case: the author deletes a recipe (<c>DELETE /me/recipes/{id}</c>): a soft delete, Pending or Rejected only
/// (409 <c>recipe-not-editable</c>; an approved recipe stays). Author only (404 otherwise). <c>If-Match</c> is optional; when
/// sent it must be current (412).
/// </summary>
public sealed class DeleteUserRecipeHandler(IUserRecipeStore store, ICurrentUser caller)
{
    public async Task HandleAsync(DeleteUserRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        RecipeVersion? expected = null;
        if (!string.IsNullOrWhiteSpace(command.IfMatch) && command.IfMatch.Trim() != "*")
        {
            expected = RecipeVersionTag.TryParse(command.IfMatch, out var version) ? version : throw new ConcurrencyConflictException();
        }

        await store.DeleteAsync(new UserRecipeDelete(command.RecipeId, userId, expected), cancellationToken);
    }
}

/// <summary>
/// Use case: "my recipes" (<c>GET /me/recipes</c>): the caller's recipes, most recently updated first, with their status,
/// plus how many submissions the daily limit has counted in the last 24 hours.
/// </summary>
public sealed class ListMyRecipesHandler(IUserRecipeStore store, ICurrentUser caller, UserRecipesOptions options, TimeProvider time)
{
    public async Task<MyRecipesResponse> HandleAsync(Language responseLanguage, CancellationToken cancellationToken)
    {
        var userId = caller.RequireLevel(RoleLevel.User);
        var recipes = await store.ListByAuthorAsync(userId, cancellationToken);
        var since = time.GetUtcNow().UtcDateTime - UserRecipesOptions.Window;
        var used = await store.CountSubmissionsSinceAsync(userId, since, cancellationToken);
        return new MyRecipesResponse(
            [.. recipes.Select(r => UserRecipeWrites.Summary(r, responseLanguage))],
            used,
            Math.Max(0, options.DailyLimit));
    }
}

/// <summary>Use case: one of the caller's recipes, for the edit form (<c>GET /me/recipes/{id}</c>). Author only (404 otherwise).</summary>
public sealed class GetMyRecipeHandler(IUserRecipeStore store, ICurrentUser caller)
{
    public async Task<MyRecipeDto> HandleAsync(UserRecipeIdCommand query, Language responseLanguage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var userId = caller.RequireLevel(RoleLevel.User);
        var record = await store.GetAsync(query.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", query.RecipeId.ToString());
        return UserRecipeWrites.Detail(record, responseLanguage);
    }
}

/// <summary>
/// Use case: the author retries the translation of a recipe whose translation is missing
/// (<c>POST /me/recipes/{id}/retry-translation</c>). Author only (404 otherwise). Does not count toward the daily limit (a
/// rate limit applies instead). See <see cref="UserRecipeWrites.RetryTranslationAsync"/> for the outcomes.
/// </summary>
public sealed class RetryMyRecipeTranslationHandler(IUserRecipeStore store, IUserRecipeTranslator translator, ICurrentUser caller)
{
    public async Task<MyRecipeDto> HandleAsync(UserRecipeIdCommand command, Language responseLanguage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        var record = await store.GetAsync(command.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());

        await UserRecipeWrites.RetryTranslationAsync(store, translator, record, cancellationToken);

        var updated = await store.GetAsync(command.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return UserRecipeWrites.Detail(updated, responseLanguage);
    }
}

/// <summary>
/// Use case: the author asks to switch an approved recipe between private and public
/// (<c>POST /me/recipes/{id}/visibility-request</c>), with <c>If-Match</c>. Author only (another user's id is 404). The
/// recipe must be approved (409 <c>recipe-not-approved</c>) and the asked visibility must differ from the current one (409
/// <c>visibility-unchanged</c>); an open request is replaced. The recipe keeps its visibility (and its place in My
/// Kitchen) until an admin approves or declines the change; it appears in the admin queue as a visibility change. Writes
/// no submission row: it does <b>not</b> count toward the daily limit (the API rate limit applies instead) and needs no
/// AI call. Returns the recipe.
/// </summary>
public sealed class RequestMyRecipeVisibilityHandler(IUserRecipeStore store, ICurrentUser caller)
{
    public async Task<MyRecipeDto> HandleAsync(RequestMyRecipeVisibilityCommand command, Language responseLanguage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);

        var record = await store.GetAsync(command.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (!UserRecipeVisibility.IsApproved(record.Visibility))
        {
            throw new StateConflictException(UserRecipeProblemCodes.RecipeNotApproved, "Only an approved recipe can be made private or public.");
        }

        if (record.Visibility == command.Body.Visibility)
        {
            throw new StateConflictException(UserRecipeProblemCodes.VisibilityUnchanged, "The recipe already has this visibility.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        await store.RequestVisibilityAsync(
            new UserRecipeVisibilityRequest(command.RecipeId, userId, expected, command.Body.Visibility),
            cancellationToken);
        var updated = await store.GetAsync(command.RecipeId, userId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return UserRecipeWrites.Detail(updated, responseLanguage);
    }
}
