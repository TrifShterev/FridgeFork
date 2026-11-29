using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Kitchen;

/// <summary>Shared checks of the cookbook writes.</summary>
internal static class CookbookWrites
{
    /// <summary>
    /// Checks every entry that is not in <paramref name="kept"/>: the caller must own the target (404 otherwise), and a
    /// recipe must be listed or the caller's own approved recipe (404 otherwise). Returns the entries to store.
    /// </summary>
    public static async Task<List<CookbookEntryWrite>> CheckAsync(
        Guid userId,
        IReadOnlyList<KitchenTargetRequest> entries,
        IReadOnlySet<(KitchenItemKind, Guid)> kept,
        IKitchenTargetReader targetReader,
        KitchenViewLoader views,
        CancellationToken cancellationToken)
    {
        var writes = entries.Select(e => new CookbookEntryWrite(e.Kind.ToItemKind(), e.Id)).ToList();
        var fresh = writes.Where(w => !kept.Contains((w.Kind, w.TargetId))).ToList();
        if (fresh.Count == 0)
        {
            return writes;
        }

        var targets = await targetReader.ReadAsync(userId, cancellationToken);
        foreach (var entry in fresh)
        {
            KitchenAccess.RequireOwned(targets, entry.Kind, entry.TargetId);
        }

        await views.RequireAvailableAsync(
            userId,
            [.. fresh.Where(e => e.Kind == KitchenItemKind.Recipe).Select(e => e.TargetId)],
            cancellationToken);
        return writes;
    }

    /// <summary>Every entry target of the cookbooks, for <see cref="KitchenViewLoader.LoadAsync"/>.</summary>
    public static IEnumerable<(KitchenItemKind Kind, Guid TargetId)> Targets(IEnumerable<CookbookRecord> cookbooks) =>
        cookbooks.SelectMany(c => c.Entries.Select(e => (e.Kind, e.TargetId)));
}

/// <summary>
/// Use case: the caller's cookbooks with the count and cap. Needs cookbooks in the plan (403 <c>feature-requires-pro</c>
/// otherwise: show the locked card).
/// </summary>
public sealed class ListCookbooksHandler(
    ICookbookStore store,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<CookbookListResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequireCookbooks(tier);

        var list = await store.ListAsync(userId, cancellationToken);
        var view = await views.LoadAsync(
            userId,
            language,
            CookbookWrites.Targets(list.Cookbooks),
            cancellationToken);
        return new CookbookListResponse(
            [.. list.Cookbooks.Select(view.Summary)],
            list.Cookbooks.Count,
            tier.Cookbooks,
            list.HiddenCount);
    }
}

/// <summary>
/// Use case: one cookbook with its entries resolved (unavailable ones kept, flagged). Needs cookbooks in the plan (403).
/// 404 when the caller has no visible cookbook with that id.
/// </summary>
public sealed class GetCookbookHandler(
    ICookbookStore store,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<CookbookDto> HandleAsync(CookbookIdCommand command, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        KitchenAccess.RequireCookbooks(limits.For(level));

        var cookbook = await store.GetAsync(userId, command.CookbookId, cancellationToken)
            ?? throw new EntityNotFoundException("Cookbook", command.CookbookId.ToString());
        return await DetailAsync(views, userId, cookbook, language, cancellationToken);
    }

    internal static async Task<CookbookDto> DetailAsync(
        KitchenViewLoader views,
        Guid userId,
        CookbookRecord cookbook,
        Language language,
        CancellationToken cancellationToken)
    {
        var view = await views.LoadAsync(
            userId,
            language,
            cookbook.Entries.Select(e => (e.Kind, e.TargetId)),
            cancellationToken);
        return view.Detail(cookbook);
    }
}

/// <summary>
/// Use case: create a cookbook (with entries, possibly none). Needs cookbooks in the plan (403). Every entry must point
/// at something the caller owns (404 otherwise). At the plan's cap of visible cookbooks: 409 <c>saved-limit-reached</c>
/// with <c>kind</c> = <c>cookbook</c>.
/// </summary>
public sealed class CreateCookbookHandler(
    ICookbookStore store,
    IKitchenTargetReader targetReader,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<CookbookDto> HandleAsync(CookbookWriteRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequireCookbooks(tier);

        var entries = await CookbookWrites.CheckAsync(
            userId, request.Entries, new HashSet<(KitchenItemKind, Guid)>(), targetReader, views, cancellationToken);
        var write = new CookbookWrite(Guid.CreateVersion7(), request.Name.Trim(), KitchenRules.Clean(request.Description), entries);
        if (await store.CreateAsync(userId, write, tier.Cookbooks, cancellationToken) == KitchenWriteOutcome.LimitReached)
        {
            throw new SavedLimitReachedException(SavedItemKind.Cookbook, tier.Cookbooks ?? 0);
        }

        var created = await store.GetAsync(userId, write.Id, cancellationToken)
            ?? throw new EntityNotFoundException("Cookbook", write.Id.ToString());
        return await GetCookbookHandler.DetailAsync(views, userId, created, language, cancellationToken);
    }
}

/// <summary>
/// Use case: replace a cookbook's name, description and entries. Needs cookbooks in the plan (403). 404 when the caller
/// has no visible cookbook with that id. Entries the cookbook already holds are kept as they are (also unavailable ones);
/// new ones must point at something the caller owns (404 otherwise).
/// </summary>
public sealed class UpdateCookbookHandler(
    ICookbookStore store,
    IKitchenTargetReader targetReader,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<CookbookDto> HandleAsync(UpdateCookbookCommand command, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        KitchenAccess.RequireCookbooks(limits.For(level));

        var current = await store.GetAsync(userId, command.CookbookId, cancellationToken)
            ?? throw new EntityNotFoundException("Cookbook", command.CookbookId.ToString());
        var kept = current.Entries.Select(e => (e.Kind, e.TargetId)).ToHashSet();
        var entries = await CookbookWrites.CheckAsync(userId, command.Body.Entries, kept, targetReader, views, cancellationToken);

        var write = new CookbookWrite(command.CookbookId, command.Body.Name.Trim(), KitchenRules.Clean(command.Body.Description), entries);
        if (await store.UpdateAsync(userId, write, cancellationToken) != KitchenWriteOutcome.Updated)
        {
            throw new EntityNotFoundException("Cookbook", command.CookbookId.ToString());
        }

        var updated = await store.GetAsync(userId, command.CookbookId, cancellationToken)
            ?? throw new EntityNotFoundException("Cookbook", command.CookbookId.ToString());
        return await GetCookbookHandler.DetailAsync(views, userId, updated, language, cancellationToken);
    }
}

/// <summary>
/// Use case: "Add to cookbook" on the recipe page (<c>POST /me/cookbooks/recipe-entries</c>): put a recipe at the end of
/// an existing cookbook, or in a new cookbook created in the same call, saving the recipe to My Kitchen first when it is
/// not saved yet. Every check runs before any write:
/// <list type="number">
/// <item>Cookbooks in the plan (403 <c>feature-requires-pro</c>).</item>
/// <item>The recipe is listed in the catalogue index, or the caller's own approved recipe (or shared in their company),
/// exactly like <see cref="SaveRecipeHandler"/> (404 otherwise).</item>
/// <item>An existing cookbook must be the caller's and visible (404). When it already holds the recipe: nothing is
/// written and nothing saved (<c>alreadyInCookbook</c> true). A cookbook already holding
/// <see cref="KitchenRules.MaxCookbookEntries"/> entries: 400 on <c>cookbookId</c>, like the 200-entry rule of
/// <c>PUT /me/cookbooks/{id}</c>.</item>
/// <item>A new cookbook: at the plan's cap of visible cookbooks, 409 <c>saved-limit-reached</c> with <c>kind</c> =
/// <c>cookbook</c> (as <see cref="CreateCookbookHandler"/>).</item>
/// <item>A recipe that is neither visibly saved nor the caller's own: at the plan's saved-recipe cap, 409
/// <c>saved-limit-reached</c> with <c>kind</c> = <c>recipe</c> (as <see cref="SaveRecipeHandler"/>; a save hidden by a
/// downgrade counts as not saved and is made visible again).</item>
/// </list>
/// Then the writes: the save (idempotent, the store's atomic cap), then the cookbook create or the append. The caps are
/// re-checked atomically by the stores; only a concurrent request between the checks and the writes can make the second
/// write fail after the save (the save is then kept, which is harmless).
/// </summary>
public sealed class AddRecipeToCookbookHandler(
    ICookbookStore store,
    ISavedItemsStore savedItems,
    IOwnRecipeCardReader ownRecipes,
    IKitchenTargetReader targetReader,
    CatalogueIndex index,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<AddRecipeToCookbookResponse> HandleAsync(AddRecipeToCookbookRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequireCookbooks(tier);

        var isOwn = await RecipeSaves.ResolveAsync(ownRecipes, index, userId, request.RecipeId, cancellationToken);

        CookbookRecord? current = null;
        if (request.CookbookId is { } cookbookId)
        {
            current = await store.GetAsync(userId, cookbookId, cancellationToken)
                ?? throw new EntityNotFoundException("Cookbook", cookbookId.ToString());
            if (current.Entries.Any(e => e.Kind == KitchenItemKind.Recipe && e.TargetId == request.RecipeId))
            {
                return new AddRecipeToCookbookResponse(current.Id, current.Name, AlreadyInCookbook: true, SavedNow: false);
            }

            if (current.Entries.Count >= KitchenRules.MaxCookbookEntries)
            {
                throw new ValidationException([new ValidationFailure(
                    "cookbookId", $"A cookbook holds at most {KitchenRules.MaxCookbookEntries} entries.")]);
            }
        }
        else if (tier.Cookbooks is { } cookbookLimit && (await store.ListAsync(userId, cancellationToken)).Cookbooks.Count >= cookbookLimit)
        {
            throw new SavedLimitReachedException(SavedItemKind.Cookbook, cookbookLimit);
        }

        var targets = await targetReader.ReadAsync(userId, cancellationToken);
        var needsSave = !isOwn && !targets.SavedRecipeIds.Contains(request.RecipeId);
        var saveLimit = RecipeSaves.LimitFor(isOwn, tier);
        if (needsSave && saveLimit is { } recipeLimit && await savedItems.CountRecipesAsync(userId, cancellationToken) >= recipeLimit)
        {
            throw new SavedLimitReachedException(SavedItemKind.Recipe, recipeLimit);
        }

        // Writes: the save first (idempotent), then the cookbook.
        var savedNow = needsSave
            && await RecipeSaves.SaveAsync(savedItems, userId, request.RecipeId, saveLimit, cancellationToken) == SaveOutcome.Saved;
        var entry = new CookbookEntryWrite(KitchenItemKind.Recipe, request.RecipeId);
        if (current is not null)
        {
            var write = new CookbookWrite(
                current.Id,
                current.Name,
                current.Description,
                [.. current.Entries.OrderBy(e => e.Position).Select(e => new CookbookEntryWrite(e.Kind, e.TargetId)), entry]);
            if (await store.UpdateAsync(userId, write, cancellationToken) != KitchenWriteOutcome.Updated)
            {
                throw new EntityNotFoundException("Cookbook", current.Id.ToString());
            }

            return new AddRecipeToCookbookResponse(current.Id, current.Name, AlreadyInCookbook: false, savedNow);
        }

        var created = new CookbookWrite(
            Guid.CreateVersion7(), request.NewCookbook!.Name.Trim(), KitchenRules.Clean(request.NewCookbook.Description), [entry]);
        if (await store.CreateAsync(userId, created, tier.Cookbooks, cancellationToken) == KitchenWriteOutcome.LimitReached)
        {
            throw new SavedLimitReachedException(SavedItemKind.Cookbook, tier.Cookbooks ?? 0);
        }

        return new AddRecipeToCookbookResponse(created.Id, created.Name, AlreadyInCookbook: false, savedNow);
    }
}

/// <summary>Use case: delete a cookbook (visible or hidden) with its entries. Idempotent; every signed-in user.</summary>
public sealed class DeleteCookbookHandler(ICookbookStore store, SavedItemsPlanSync planSync)
{
    public async Task HandleAsync(CookbookIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        await store.DeleteAsync(userId, command.CookbookId, cancellationToken);
    }
}
