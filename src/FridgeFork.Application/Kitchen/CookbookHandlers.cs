using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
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
    /// recipe must be listed (404 otherwise). Returns the entries to store.
    /// </summary>
    public static async Task<List<CookbookEntryWrite>> CheckAsync(
        Guid userId,
        IReadOnlyList<KitchenTargetRequest> entries,
        IReadOnlySet<(KitchenItemKind, Guid)> kept,
        IKitchenTargetReader targetReader,
        CatalogueData data,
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
            if (entry.Kind == KitchenItemKind.Recipe)
            {
                KitchenAccess.RequireListed(data, entry.TargetId);
            }
        }

        return writes;
    }

    public static bool Needs(IEnumerable<CookbookRecord> cookbooks, KitchenItemKind kind) =>
        cookbooks.Any(c => c.Entries.Any(e => e.Kind == kind));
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
            CookbookWrites.Needs(list.Cookbooks, KitchenItemKind.SavedMenu),
            CookbookWrites.Needs(list.Cookbooks, KitchenItemKind.KitchenMenu),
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
            cookbook.Entries.Any(e => e.Kind == KitchenItemKind.SavedMenu),
            cookbook.Entries.Any(e => e.Kind == KitchenItemKind.KitchenMenu),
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
    CatalogueIndex index,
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
            userId, request.Entries, new HashSet<(KitchenItemKind, Guid)>(), targetReader, index.Current, cancellationToken);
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
    CatalogueIndex index,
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
        var entries = await CookbookWrites.CheckAsync(userId, command.Body.Entries, kept, targetReader, index.Current, cancellationToken);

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
