using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Kitchen;

/// <summary>
/// Use case: the caller's menus, saved (generated) and custom together, newest first, with the counts and caps. Any
/// signed-in user (saved menus are in every plan; a plan without custom menus simply has none visible).
/// </summary>
public sealed class ListKitchenMenusHandler(
    ISavedItemsStore savedItems,
    IKitchenMenuStore kitchenMenus,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<KitchenMenuListResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        var saved = await savedItems.ListAsync(userId, cancellationToken);
        var custom = await kitchenMenus.ListAsync(userId, cancellationToken);
        var view = await views.WithAsync(userId, language, saved.Menus, custom.Menus, null, cancellationToken);
        return new KitchenMenuListResponse(
            view.AllMenus(),
            saved.Menus.Count,
            tier.SavedMenus,
            custom.Menus.Count,
            tier.CustomMenus,
            custom.HiddenCount);
    }
}

/// <summary>
/// Use case: one menu by id: a custom menu of the caller's, else a saved menu of the caller's (its <c>menuId</c>). Any
/// signed-in user. 404 when the caller has no visible menu with that id (another user's id included).
/// </summary>
public sealed class GetKitchenMenuHandler(
    ISavedItemsStore savedItems,
    IKitchenMenuStore kitchenMenus,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync)
{
    public async Task<KitchenMenuDto> HandleAsync(KitchenMenuIdCommand command, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        if (await kitchenMenus.GetAsync(userId, command.MenuId, cancellationToken) is { } custom)
        {
            return (await views.WithAsync(userId, language, [], [custom], null, cancellationToken)).Menu(custom);
        }

        var saved = (await savedItems.ListAsync(userId, cancellationToken)).Menus.FirstOrDefault(m => m.MenuId == command.MenuId)
            ?? throw new EntityNotFoundException("Menu", command.MenuId.ToString());
        return (await views.WithAsync(userId, language, [saved], [], null, cancellationToken)).Menu(saved);
    }
}

/// <summary>
/// Use case: create a custom menu. Needs custom menus in the plan (Pro and above; 403 <c>feature-requires-pro</c>
/// otherwise). Every recipe must be saved by or written by the caller and listed, or the caller's own approved (also private) recipe (404 otherwise). At the plan's cap of
/// visible custom menus: 409 <c>saved-limit-reached</c> with <c>kind</c> = <c>customMenu</c>.
/// </summary>
public sealed class CreateKitchenMenuHandler(
    IKitchenMenuStore store,
    IKitchenTargetReader targetReader,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<KitchenMenuDto> HandleAsync(KitchenMenuWriteRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        KitchenAccess.RequireMenus(tier);

        var targets = await targetReader.ReadAsync(userId, cancellationToken);
        foreach (var item in request.Items)
        {
            KitchenAccess.RequireOwned(targets, KitchenItemKind.Recipe, item.RecipeId);
        }

        await views.RequireAvailableAsync(userId, [.. request.Items.Select(i => i.RecipeId)], cancellationToken);

        var write = new KitchenMenuWrite(
            Guid.CreateVersion7(),
            request.Name.Trim(),
            [.. request.Items.Select(i => new KitchenMenuItemWrite(i.RecipeId, i.Course))]);
        if (await store.CreateAsync(userId, write, tier.CustomMenus, cancellationToken) == KitchenWriteOutcome.LimitReached)
        {
            throw new SavedLimitReachedException(SavedItemKind.CustomMenu, tier.CustomMenus ?? 0);
        }

        var created = await store.GetAsync(userId, write.Id, cancellationToken)
            ?? throw new EntityNotFoundException("Menu", write.Id.ToString());
        return (await views.WithAsync(userId, language, [], [created], null, cancellationToken)).Menu(created);
    }
}

/// <summary>
/// Use case: replace a custom menu's name and courses. Needs custom menus in the plan (403 otherwise). 404 when the
/// caller has no visible custom menu with that id. A recipe the menu already holds is kept as it is (also when it is no
/// longer listed); a new one must be saved or written by the caller and listed, or the caller's own approved recipe (404
/// otherwise).
/// </summary>
public sealed class UpdateKitchenMenuHandler(
    IKitchenMenuStore store,
    IKitchenTargetReader targetReader,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task<KitchenMenuDto> HandleAsync(UpdateKitchenMenuCommand command, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        KitchenAccess.RequireMenus(limits.For(level));

        var current = await store.GetAsync(userId, command.MenuId, cancellationToken)
            ?? throw new EntityNotFoundException("Menu", command.MenuId.ToString());
        var kept = current.Items.Select(i => i.RecipeId).ToHashSet();
        var newRecipes = command.Body.Items.Select(i => i.RecipeId).Where(id => !kept.Contains(id)).ToList();
        if (newRecipes.Count > 0)
        {
            var targets = await targetReader.ReadAsync(userId, cancellationToken);
            foreach (var recipeId in newRecipes)
            {
                KitchenAccess.RequireOwned(targets, KitchenItemKind.Recipe, recipeId);
            }

            await views.RequireAvailableAsync(userId, newRecipes, cancellationToken);
        }

        var write = new KitchenMenuWrite(
            command.MenuId,
            command.Body.Name.Trim(),
            [.. command.Body.Items.Select(i => new KitchenMenuItemWrite(i.RecipeId, i.Course))]);
        if (await store.UpdateAsync(userId, write, cancellationToken) != KitchenWriteOutcome.Updated)
        {
            throw new EntityNotFoundException("Menu", command.MenuId.ToString());
        }

        var updated = await store.GetAsync(userId, command.MenuId, cancellationToken)
            ?? throw new EntityNotFoundException("Menu", command.MenuId.ToString());
        return (await views.WithAsync(userId, language, [], [updated], null, cancellationToken)).Menu(updated);
    }
}

/// <summary>
/// Use case: delete a custom menu (visible or hidden), with the cookbook and meal-plan entries that point at it.
/// Idempotent and open to every signed-in user, so a downgraded account can always clean up.
/// </summary>
public sealed class DeleteKitchenMenuHandler(IKitchenMenuStore store, SavedItemsPlanSync planSync)
{
    public async Task HandleAsync(KitchenMenuIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        await store.DeleteAsync(userId, command.MenuId, cancellationToken);
    }
}
