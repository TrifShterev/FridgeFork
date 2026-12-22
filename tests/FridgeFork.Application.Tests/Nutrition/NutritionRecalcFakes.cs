using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>A clock a test moves by hand.</summary>
internal sealed class StepClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>An input reader over in-memory recipes; records the order of its calls against the clock and the store.</summary>
internal sealed class FakeInputReader : INutritionInputReader
{
    private readonly Dictionary<Guid, NutritionRecipeInput> _recipes = [];

    public List<int> BatchSizes { get; } = [];

    public List<DateTime> ClockAtRead { get; } = [];

    public Func<DateTime>? Clock { get; set; }

    public Func<IReadOnlyCollection<Guid>, bool>? Throws { get; set; }

    /// <summary>Adds a recipe with one flour line of <paramref name="grams"/>; .</summary>
    public Guid Add(int n, int servings = 4, decimal grams = 100m)
    {
        var id = Id(10_000 + n);
        _recipes[id] = new NutritionRecipeInput(id, servings, null, [new NutritionLineInput(1, Flour().ProductId, Domain.Common.Quantity.Of(grams, Unit.Gram), false)]);
        return id;
    }

    /// <summary>A recipe the calculator cannot handle (no line list): its calculation throws.</summary>
    public Guid AddBroken(int n)
    {
        var id = Id(10_000 + n);
        _recipes[id] = new NutritionRecipeInput(id, 4, null, null!);
        return id;
    }

    public Task<NutritionInputBatch> ReadAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        BatchSizes.Add(recipeIds.Count);
        if (Clock is not null)
        {
            ClockAtRead.Add(Clock());
        }

        if (Throws?.Invoke(recipeIds) == true)
        {
            throw new InvalidOperationException("read failed");
        }

        var recipes = recipeIds.Where(_recipes.ContainsKey).Select(id => _recipes[id]).ToList();
        return Task.FromResult(new NutritionInputBatch(recipes, ProductMap(Flour())));
    }
}

internal sealed class FakeNutritionStore : IRecipeNutritionStore
{
    public List<IReadOnlyList<RecipeNutritionWrite>> Upserts { get; } = [];

    public List<Guid> Queue { get; set; } = [];

    public List<int> QueueTakes { get; } = [];

    public Func<IReadOnlyList<RecipeNutritionWrite>, bool>? Throws { get; set; }

    public Task UpsertAsync(IReadOnlyList<RecipeNutritionWrite> writes, CancellationToken cancellationToken)
    {
        if (Throws?.Invoke(writes) == true)
        {
            throw new InvalidOperationException("store failed");
        }

        Upserts.Add(writes);
        return Task.CompletedTask;
    }

    public Task<int> MarkStaleByProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<int> MarkStaleByProductsWithDishTypeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<IReadOnlyList<Guid>> ReadRecalculationQueueAsync(int currentVersion, int take, CancellationToken cancellationToken)
    {
        QueueTakes.Add(take);
        return Task.FromResult<IReadOnlyList<Guid>>([.. Queue.Take(take)]);
    }
}
