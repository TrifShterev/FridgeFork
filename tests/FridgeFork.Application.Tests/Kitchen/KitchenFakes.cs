using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Kitchen;

/// <summary>
/// In-memory kitchen stores for the unit tests: each one keeps its rows in a list and answers the reads the handler under
/// test needs. Members the tests never reach throw <see cref="NotSupportedException"/>, so a handler that starts reading
/// something new fails loudly instead of passing by accident. None of this replaces the SQL Server tests of the stores.
/// </summary>
internal sealed class FakeSavedStore : ISavedItemsStore
{
    public List<SavedRecipeRecord> Recipes { get; } = [];

    public List<SavedMenuRecord> Menus { get; } = [];

    public int SyncCalls { get; private set; }

    public Task<SaveOutcome> SaveRecipeAsync(Guid userId, Guid recipeId, int? limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> RemoveRecipeAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> CountRecipesAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<SaveOutcome> SaveMenuAsync(SavedMenuEntry entry, int? limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> RemoveMenuAsync(Guid userId, Guid menuId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> CountMenusAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> RenameMenuAsync(Guid userId, Guid menuId, string? name, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<HiddenSavedCount> HiddenCountAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<SavedItems> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(new SavedItems([.. Recipes], [.. Menus]));

    public Task<PlanSyncResult> SyncPlanAsync(Guid userId, RoleLevel level, DateTime nowUtc, CancellationToken cancellationToken)
    {
        SyncCalls++;
        return Task.FromResult(PlanSyncResult.Unchanged);
    }
}

/// <summary>An <see cref="IKitchenMenuStore"/> over a list. Creates answer <see cref="KitchenWriteOutcome.LimitReached"/> at the given limit.</summary>
internal sealed class FakeKitchenMenus : IKitchenMenuStore
{
    public List<KitchenMenuRecord> Menus { get; } = [];

    public int HiddenCount { get; set; }

    public Task<KitchenWriteOutcome> CreateAsync(Guid userId, KitchenMenuWrite menu, int? limit, CancellationToken cancellationToken)
    {
        if (limit is { } cap && Menus.Count >= cap)
        {
            return Task.FromResult(KitchenWriteOutcome.LimitReached);
        }

        Menus.Add(new KitchenMenuRecord(
            menu.Id,
            menu.Name,
            DateTime.UtcNow,
            DateTime.UtcNow,
            [.. menu.Items.Select((item, i) => new KitchenMenuItemRecord(i, item.RecipeId, item.Course))]));
        return Task.FromResult(KitchenWriteOutcome.Created);
    }

    public Task<KitchenWriteOutcome> UpdateAsync(Guid userId, KitchenMenuWrite menu, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> DeleteAsync(Guid userId, Guid menuId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<KitchenMenuRecord?> GetAsync(Guid userId, Guid menuId, CancellationToken cancellationToken) =>
        Task.FromResult(Menus.FirstOrDefault(m => m.Id == menuId));

    public Task<KitchenMenuList> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(new KitchenMenuList([.. Menus], HiddenCount));
}

/// <summary>An <see cref="ICookbookStore"/> over a list.</summary>
internal sealed class FakeCookbooks : ICookbookStore
{
    public List<CookbookRecord> Books { get; } = [];

    public int HiddenCount { get; set; }

    public Task<KitchenWriteOutcome> CreateAsync(Guid userId, CookbookWrite cookbook, int? limit, CancellationToken cancellationToken)
    {
        if (limit is { } cap && Books.Count >= cap)
        {
            return Task.FromResult(KitchenWriteOutcome.LimitReached);
        }

        Books.Add(new CookbookRecord(
            cookbook.Id,
            cookbook.Name,
            cookbook.Description,
            DateTime.UtcNow,
            DateTime.UtcNow,
            [.. cookbook.Entries.Select((e, i) => new CookbookEntryRecord(i, e.Kind, e.TargetId))]));
        return Task.FromResult(KitchenWriteOutcome.Created);
    }

    public Task<KitchenWriteOutcome> UpdateAsync(Guid userId, CookbookWrite cookbook, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> DeleteAsync(Guid userId, Guid cookbookId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CookbookRecord?> GetAsync(Guid userId, Guid cookbookId, CancellationToken cancellationToken) =>
        Task.FromResult(Books.FirstOrDefault(b => b.Id == cookbookId));

    public Task<CookbookList> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(new CookbookList([.. Books], HiddenCount));
}

/// <summary>An <see cref="IMealPlanStore"/> over a list, with the day cap applied on add.</summary>
internal sealed class FakeMealPlan : IMealPlanStore
{
    public List<MealPlanEntryRecord> Entries { get; } = [];

    public Task<IReadOnlyList<MealPlanEntryRecord>> ListAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MealPlanEntryRecord>>(
            [.. Entries.Where(e => e.Date >= from && e.Date <= to).OrderBy(e => e.Date).ThenBy(e => e.Slot).ThenBy(e => e.Position)]);

    public Task<MealPlanEntryRecord?> GetAsync(Guid userId, Guid entryId, CancellationToken cancellationToken) =>
        Task.FromResult(Entries.FirstOrDefault(e => e.Id == entryId));

    public Task<KitchenWriteOutcome> AddAsync(Guid userId, MealPlanEntryWrite entry, int maxPerDay, CancellationToken cancellationToken)
    {
        if (Entries.Count(e => e.Date == entry.Date) >= maxPerDay)
        {
            return Task.FromResult(KitchenWriteOutcome.LimitReached);
        }

        var position = entry.Position ?? (Entries.Where(e => e.Date == entry.Date && e.Slot == entry.Slot).Select(e => e.Position).DefaultIfEmpty(-1).Max() + 1);
        Entries.Add(new MealPlanEntryRecord(entry.Id, entry.Date, entry.Slot, position, entry.Kind, entry.TargetId, entry.Servings, DateTime.UtcNow));
        return Task.FromResult(KitchenWriteOutcome.Created);
    }

    public Task<KitchenWriteOutcome> UpdateAsync(Guid userId, Guid entryId, MealPlanEntryChange change, int maxPerDay, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> DeleteAsync(Guid userId, Guid entryId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>An <see cref="IKitchenTargetReader"/> over fixed sets of ids.</summary>
internal sealed class FakeTargets : IKitchenTargetReader
{
    private IEnumerable<Guid> _savedRecipes = [];
    private IEnumerable<Guid> _authoredRecipes = [];
    private IEnumerable<Guid> _savedMenus = [];
    private IEnumerable<Guid> _customMenus = [];

    /// <summary>Replaces the ids the caller may point an entry at (only the sets given are changed).</summary>
    public void Set(
        IEnumerable<Guid>? saved = null,
        IEnumerable<Guid>? authored = null,
        IEnumerable<Guid>? savedMenus = null,
        IEnumerable<Guid>? customMenus = null)
    {
        _savedRecipes = saved ?? _savedRecipes;
        _authoredRecipes = authored ?? _authoredRecipes;
        _savedMenus = savedMenus ?? _savedMenus;
        _customMenus = customMenus ?? _customMenus;
    }

    public Task<KitchenTargets> ReadAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(new KitchenTargets(
        _savedRecipes.ToHashSet(),
        _authoredRecipes.ToHashSet(),
        _savedMenus.ToHashSet(),
        _customMenus.ToHashSet()));
}
