using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>A caller: a guest, or a signed-in user holding the stored roles of a level.</summary>
internal sealed class TestCaller(Guid? userId, IReadOnlyCollection<string> roles, bool multiFactor = false) : ICurrentUser
{
    public static readonly Guid DefaultUserId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static TestCaller Guest { get; } = new(null, []);

    /// <summary>Signed in with the Identity roles an account of <paramref name="level"/> stores (Pro: Pro + User).</summary>
    public static TestCaller At(RoleLevel level, Guid? userId = null) =>
        new(userId ?? DefaultUserId, [.. Roles.StoredRolesFor(level)]);

    /// <summary>A SuperAdmin signed in with TOTP (the check every SuperAdmin handler runs).</summary>
    public static TestCaller SuperAdmin(Guid? userId = null) =>
        new(userId ?? DefaultUserId, [.. Roles.StoredRolesFor(RoleLevel.SuperAdmin)], multiFactor: true);

    /// <summary>Signed in, but holding no ladder role at all (a half-created or downgraded account).</summary>
    public static TestCaller WithoutRoles() => new(DefaultUserId, []);

    public bool IsAuthenticated => userId is not null;

    public Guid? UserId => userId;

    public Guid? SessionId => null;

    public bool IsInRole(string role) => roles.Contains(role);

    public bool HasMultiFactor => multiFactor;

    public bool HasOpsKey => false;

    public string? IpAddress => null;
}

/// <summary>
/// An in-memory <see cref="IShoppingListStore"/> that records what the handlers pass in and answers what the test
/// configures. It implements none of the merge rules (those belong to the store and are tested against SQL Server).
/// </summary>
internal sealed class FakeShoppingListStore : IShoppingListStore
{
    public List<ShoppingListItemRecord> Records { get; } = [];

    /// <summary>What <see cref="AddAsync"/> answers; null builds "all added".</summary>
    public AddShoppingListOutcome? AddOutcome { get; set; }

    public bool SetCheckedResult { get; set; } = true;

    public int RemoveManyResult { get; set; }

    public List<(Guid UserId, IReadOnlyList<ShoppingListAddition> Additions, int Limit)> AddCalls { get; } = [];

    public List<(Guid UserId, Guid ProductId, bool IsChecked)> SetCheckedCalls { get; } = [];

    public List<(Guid UserId, Guid ProductId)> RemoveCalls { get; } = [];

    public List<(Guid UserId, IReadOnlyCollection<Guid> ProductIds)> RemoveManyCalls { get; } = [];

    public List<Guid> ClearCalls { get; } = [];

    public List<Guid> ListCalls { get; } = [];

    public Task<IReadOnlyList<ShoppingListItemRecord>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        ListCalls.Add(userId);
        return Task.FromResult<IReadOnlyList<ShoppingListItemRecord>>([.. Records]);
    }

    /// <summary>What <see cref="SetServingsAsync"/> answers.</summary>
    public bool SetServingsResult { get; set; } = true;

    /// <summary>What <see cref="ListRecipeServingsAsync"/> answers.</summary>
    public List<(Guid RecipeId, int Servings, int BaseServings)> RecipeServingRows { get; } = [];

    public List<(Guid UserId, IReadOnlyDictionary<Guid, int>? ServingsByRecipe)> AddServingsCalls { get; } = [];

    public List<(Guid UserId, Guid RecipeId, int Servings)> SetServingsCalls { get; } = [];

    public List<Guid> ListServingsCalls { get; } = [];

    public Task<AddShoppingListOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<ShoppingListAddition> additions,
        int limit,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        CancellationToken cancellationToken)
    {
        AddCalls.Add((userId, additions, limit));
        AddServingsCalls.Add((userId, servingsByRecipe));
        return Task.FromResult(AddOutcome ?? new AddShoppingListOutcome(false, additions.Count, 0, 0, additions.Count));
    }

    public Task<bool> SetServingsAsync(Guid userId, Guid recipeId, int servings, CancellationToken cancellationToken)
    {
        SetServingsCalls.Add((userId, recipeId, servings));
        return Task.FromResult(SetServingsResult);
    }

    public Task<IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)>> ListRecipeServingsAsync(Guid userId, CancellationToken cancellationToken)
    {
        ListServingsCalls.Add(userId);
        return Task.FromResult<IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)>>([.. RecipeServingRows]);
    }

    public Task<bool> SetCheckedAsync(Guid userId, Guid productId, bool isChecked, CancellationToken cancellationToken)
    {
        SetCheckedCalls.Add((userId, productId, isChecked));
        return Task.FromResult(SetCheckedResult);
    }

    public Task<bool> RemoveAsync(Guid userId, Guid productId, CancellationToken cancellationToken)
    {
        RemoveCalls.Add((userId, productId));
        return Task.FromResult(true);
    }

    public Task<int> RemoveManyAsync(Guid userId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        RemoveManyCalls.Add((userId, productIds));
        return Task.FromResult(RemoveManyResult);
    }

    public Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken)
    {
        ClearCalls.Add(userId);
        return Task.FromResult(0);
    }
}

/// <summary>
/// An <see cref="IRecipeIngredientReader"/> over a fixed list of lines. It keeps the port's contract (only lines whose
/// recipe AND product were asked for, ordered by recipe then position) unless <see cref="ReturnEverything"/> is set.
/// </summary>
internal sealed class FakeIngredientReader(params RecipeIngredientLineRow[] rows) : IRecipeIngredientReader
{
    /// <summary>Ignore the id filters, to prove the handler does not trust the reader for them.</summary>
    public bool ReturnEverything { get; set; }

    public int Calls { get; private set; }

    public IReadOnlyCollection<Guid>? LastRecipeIds { get; private set; }

    public IReadOnlyCollection<Guid>? LastProductIds { get; private set; }

    public Task<IReadOnlyList<RecipeIngredientLineRow>> ReadLinesAsync(
        IReadOnlyCollection<Guid> recipeIds,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
    {
        Calls++;
        LastRecipeIds = recipeIds;
        LastProductIds = productIds;
        IEnumerable<RecipeIngredientLineRow> result = rows;
        if (!ReturnEverything)
        {
            result = rows.Where(r => recipeIds.Contains(r.RecipeId) && productIds.Contains(r.ProductId));
        }

        return Task.FromResult<IReadOnlyList<RecipeIngredientLineRow>>([.. result.OrderBy(r => r.RecipeId).ThenBy(r => r.Position)]);
    }
}
