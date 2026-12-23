using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition.Review;

internal sealed class AdminCaller : ICurrentUser
{
    public bool IsAuthenticated => true;

    public Guid? UserId { get; } = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    public Guid? SessionId => null;

    public bool IsInRole(string role) => role is Roles.Admin or Roles.Premium or Roles.Pro or Roles.User;

    public bool HasMultiFactor => true;

    public bool HasOpsKey => false;

    public string? IpAddress => "10.0.0.1";
}

/// <summary>An in-memory review store: versions are a counter, a stale expected version throws, every write is kept with its audit row.</summary>
internal sealed class InMemoryReviewStore : INutritionReviewStore
{
    private readonly Dictionary<Guid, NutritionReviewProduct> _products = [];
    private int _version;

    public Dictionary<Guid, FoodDetailRecord> Foods { get; } = [];

    public List<NutritionReviewWrite> Writes { get; } = [];

    public NutritionReviewProduct Add(NutritionReviewProduct product)
    {
        _products[product.ProductId] = product;
        return product;
    }

    public NutritionReviewProduct Current(Guid id) => _products[id];

    public byte[] NextVersion() => BitConverter.GetBytes(++_version);

    public Task<NutritionReviewPage> ListAsync(NutritionReviewQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(new NutritionReviewPage([], 0));

    public Task<NutritionReviewProduct?> GetAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(_products.GetValueOrDefault(productId));

    public Task<NutritionProductUsage> GetUsageAsync(Guid productId, Language lang, int maxRecipes, CancellationToken cancellationToken) =>
        Task.FromResult(NutritionProductUsage.Empty);

    public Task<NutritionReviewSaveResult> SaveAsync(NutritionReviewWrite write, CancellationToken cancellationToken)
    {
        if (!_products.TryGetValue(write.ProductId, out var product))
        {
            return Task.FromResult(new NutritionReviewSaveResult(NutritionReviewSaveOutcome.NotFound, null));
        }

        var stored = product.Profile?.RowVersion;
        var matches = stored is null ? write.ExpectedRowVersion is null : write.ExpectedRowVersion is not null && stored.AsSpan().SequenceEqual(write.ExpectedRowVersion);
        if (!matches)
        {
            throw new ConcurrencyConflictException("stale");
        }

        Writes.Add(write);
        var version = NextVersion();
        var p = write.Profile;
        var profile = new NutritionProfileRecord(
            p.FoodNutritionId, p.MatchStatus, p.MatchMethod, p.MatchScore, p.AiConfidence, p.AiReason, p.IsNegligible,
            p.DensityGPerMl, p.DensitySource, p.ReviewedBy, p.ReviewedAt, write.NowUtc, version, p.DefaultAmountGrams, p.PortionGramsPerServing,
            product.Profile?.YieldGroup, product.Profile?.YieldGroupSource, product.Profile?.YieldGroupConfidence);
        var weights = write.UnitWeights is null
            ? product.UnitWeights
            : [.. write.UnitWeights.Select(w => new UnitWeightRecord(w.Unit, w.GramsPerUnit, w.Source, w.Status, w.FoodPortionId, null))];
        var food = p.FoodNutritionId is { } id && Foods.TryGetValue(id, out var f) ? f : null;
        _products[write.ProductId] = product with { Profile = profile, Food = food, UnitWeights = weights };
        return Task.FromResult(new NutritionReviewSaveResult(NutritionReviewSaveOutcome.Saved, version));
    }

    public List<NutritionYieldGroupChange> YieldGroupChanges { get; } = [];

    public Task<NutritionYieldGroupOutcome> SetYieldGroupAsync(NutritionYieldGroupChange change, CancellationToken cancellationToken)
    {
        if (!_products.TryGetValue(change.ProductId, out var product))
        {
            return Task.FromResult(NutritionYieldGroupOutcome.NotFound);
        }

        if (product.Profile is not { } profile)
        {
            return Task.FromResult(NutritionYieldGroupOutcome.NoProfile);
        }

        YieldGroupChanges.Add(change);
        var changed = profile.YieldGroup != change.YieldGroup
            || profile.YieldGroupSource != change.Source
            || profile.YieldGroupConfidence != change.Confidence;
        _products[change.ProductId] = product with
        {
            Profile = profile with
            {
                YieldGroup = change.YieldGroup,
                YieldGroupSource = change.Source,
                YieldGroupConfidence = change.Confidence,
                RowVersion = NextVersion(),
            },
        };
        return Task.FromResult(changed ? NutritionYieldGroupOutcome.Changed : NutritionYieldGroupOutcome.Unchanged);
    }

    public Task<NutritionCoverageSnapshot> ReadCoverageAsync(int top, CancellationToken cancellationToken) =>
        Task.FromResult(new NutritionCoverageSnapshot(0, 0, []));
}

internal sealed class FakeFoodSearch(InMemoryReviewStore store) : IFoodNutritionSearch
{
    public Task<FoodSearchPage> SearchAsync(FoodSearchQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<FoodCandidateRecord>> CandidatesForProductAsync(Guid productId, int max, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FoodCandidateRecord>>([]);

    public Task<FoodDetailRecord?> GetFoodAsync(Guid foodId, CancellationToken cancellationToken) =>
        Task.FromResult(store.Foods.GetValueOrDefault(foodId));

    public Task<IReadOnlyList<NutritionSourceRecord>> ListSourcesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeRecipeNutrition : IRecipeNutritionStore
{
    public List<IReadOnlyCollection<Guid>> Marked { get; } = [];

    public bool Throw { get; set; }

    public Task UpsertAsync(IReadOnlyList<RecipeNutritionWrite> writes, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> MarkStaleByProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        if (Throw)
        {
            throw new InvalidOperationException("db down");
        }

        Marked.Add(productIds);
        return Task.FromResult(7);
    }

    public List<IReadOnlyCollection<Guid>> MarkedWithDishType { get; } = [];

    public Task<int> MarkStaleByProductsWithDishTypeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        if (Throw)
        {
            throw new InvalidOperationException("db down");
        }

        MarkedWithDishType.Add(productIds);
        return Task.FromResult(3);
    }

    public Task<IReadOnlyList<Guid>> ReadRecalculationQueueAsync(int currentVersion, int take, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal static class NutritionReviewData
{
    public static FoodDetailRecord Food(Guid? id = null, bool retired = false, bool flagged = false, decimal? kcal = 50m) => new(
        new FoodSummaryRecord(id ?? Guid.NewGuid(), "fineli", "1", FoodState.Raw, false, flagged, retired, null, "Apple", null,
            new NutrientValues(kcal, 1, 2, 3, null, null, null)),
        "Fineli", null, null, null, [], DateTime.UtcNow);

    public static NutritionProfileRecord Profile(
        Guid? foodId,
        NutritionMatchStatus status,
        NutritionMatchMethod? method = NutritionMatchMethod.Fuzzy,
        bool negligible = false,
        decimal? density = null,
        DensitySource? densitySource = null,
        DateTime? reviewedAt = null,
        byte[]? version = null) => new(
        foodId, status, method, 55, "low", "because", negligible, density, densitySource, reviewedAt is null ? null : Guid.NewGuid(), reviewedAt,
        DateTime.UtcNow, version ?? [1, 0, 0, 0]);

    public static NutritionReviewProduct Product(
        Guid id,
        NutritionProfileRecord? profile,
        FoodDetailRecord? food = null,
        params UnitWeightRecord[] weights) => new(id, "ext", "Ябълка", "Apple", "Omena", 10, null, profile, food, weights);
}
