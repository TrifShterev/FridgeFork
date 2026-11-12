using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.MyFridge;

/// <summary>
/// An in-memory <see cref="IUserFridgeStore"/> that records what the handlers pass in and answers what the test
/// configures. It implements none of the merge or cap rules: those belong to the store and are tested against SQL Server.
/// </summary>
internal sealed class FakeUserFridgeStore : IUserFridgeStore
{
    public List<FridgeItemRecord> Records { get; } = [];

    /// <summary>What <see cref="AddAsync"/> answers; null builds "all added".</summary>
    public AddFridgeOutcome? AddOutcome { get; set; }

    public bool UpdateResult { get; set; } = true;

    public bool RemoveResult { get; set; }

    public int ClearResult { get; set; }

    public List<(Guid UserId, IReadOnlyList<FridgeAddition> Additions, int Limit, FridgeMergeMode Mode)> AddCalls { get; } = [];

    public List<(Guid UserId, Guid ProductId, FridgeItemPatch Patch)> UpdateCalls { get; } = [];

    public List<(Guid UserId, Guid ProductId)> RemoveCalls { get; } = [];

    public List<Guid> ClearCalls { get; } = [];

    public Task<IReadOnlyList<FridgeItemRecord>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FridgeItemRecord>>([.. Records]);

    public Task<AddFridgeOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        FridgeMergeMode mode,
        CancellationToken cancellationToken)
    {
        AddCalls.Add((userId, additions, limit, mode));
        return Task.FromResult(AddOutcome ?? new AddFridgeOutcome(false, additions.Count, 0, 0, additions.Count));
    }

    public Task<bool> UpdateAsync(Guid userId, Guid productId, FridgeItemPatch patch, CancellationToken cancellationToken)
    {
        UpdateCalls.Add((userId, productId, patch));
        return Task.FromResult(UpdateResult);
    }

    public Task<bool> RemoveAsync(Guid userId, Guid productId, CancellationToken cancellationToken)
    {
        RemoveCalls.Add((userId, productId));
        return Task.FromResult(RemoveResult);
    }

    public Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken)
    {
        ClearCalls.Add(userId);
        return Task.FromResult(ClearResult);
    }
}

/// <summary>A clock that always answers the same instant.</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>The fixed "today" of the fridge tests: 2026-11-12, UTC.</summary>
internal static class FridgeClock
{
    public static readonly TimeProvider Today = new FixedClock(new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero));
}
