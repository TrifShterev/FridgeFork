using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>match-nutrition over a throwaway database and the offline fake AI (zero real calls).</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class NutritionMatchStageTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static (FakeGeminiClient Gemini, FakeAiBatchClient Batch) Fakes()
    {
        var gemini = new FakeGeminiClient(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(new AiOptions()));
        return (gemini, new FakeAiBatchClient(gemini));
    }

    private static ProductNutritionMatcher FakeMatcher()
    {
        var (gemini, batch) = Fakes();
        return new ProductNutritionMatcher(gemini, batch);
    }

    private sealed record Ids(Guid Tomato, Guid Cream, Guid Apples, Guid Pepper, Guid Confirmed, Guid AdminNone, Guid Reviewed, Guid Lonely);

    /// <summary>Foods and products that hit every branch: exact, AI pick, AI none, no candidate and three protected profiles.</summary>
    private async Task<Ids> SeedAsync()
    {
        await using var db = database.CreateDbContext();
        var s = await SourcesAsync(db, Token);
        var apple1 = Food(s["fineli"], "a1", en: "Apple");
        db.FoodNutrition.AddRange(
            Food(s["fineli"], "tomato", en: "Tomato"),
            Food(s["fineli"], "cream1", en: "Cream, whipping"),
            Food(s["fineli"], "cream2", en: "Cream, sour"),
            apple1,
            Food(s["fineli"], "a2", en: "Apple"),
            Food(s["fineli"], "pepper", en: "Pepper, black"));
        var products = new[]
        {
            Product("p:tomato", en: "Tomato"),
            Product("p:cream", en: "Cream"),
            Product("p:apples", en: "Apples"),
            Product("p:pepper", en: "Sweet pepper"),
            Product("p:confirmed", en: "Tomato"),
            Product("p:adminnone", en: "Tomato"),
            Product("p:reviewed", en: "Tomato"),
            Product("p:lonely", en: "Saffron"),
        };
        db.Products.AddRange(products);
        await db.SaveChangesAsync(Token);
        db.ProductNutritionProfiles.AddRange(
            Profile(products[4].Id, apple1.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Fuzzy, Now),
            Profile(products[5].Id, null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin),
            Profile(products[6].Id, apple1.Id, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy, Now));
        await db.SaveChangesAsync(Token);
        return new Ids(products[0].Id, products[1].Id, products[2].Id, products[3].Id, products[4].Id, products[5].Id, products[6].Id, products[7].Id);
    }

    private static MatchOptions Opts(bool ai = true, bool batch = false, bool onlyUnmatched = false, bool dryRun = false) =>
        new(1000, ai, batch, onlyUnmatched, dryRun);

    private async Task<MatchSummary> RunAsync(IProductNutritionMatcher? matcher, MatchOptions options, Staging staging)
    {
        await using var db = database.CreateDbContext();
        return await new NutritionMatchStage(staging, matcher, TextWriter.Null).RunAsync(db, options, Token);
    }

    private async Task<Dictionary<Guid, ProductNutritionProfile>> ProfilesAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.ProductNutritionProfiles.AsNoTracking().ToDictionaryAsync(p => p.ProductId, Token);
    }

    [Fact]
    public async Task Run_DeterministicExact_AiPick_AiNone_AndNoCandidate()
    {
        var ids = await SeedAsync();
        using var temp = new TempDirectory();

        var summary = await RunAsync(FakeMatcher(), Opts(), new Staging(temp.Path));
        var profiles = await ProfilesAsync();

        summary.Exact.ShouldBe(1);
        summary.NoCandidate.ShouldBe(1);
        summary.ForAi.ShouldBe(3);
        summary.AiPicked.ShouldBe(2);
        summary.AiNone.ShouldBe(1);
        summary.Failed.ShouldBe(0);
        summary.SkippedProtected.ShouldBe(3);

        var tomato = profiles[ids.Tomato];
        (tomato.MatchStatus, tomato.MatchMethod, tomato.MatchScore).ShouldBe((NutritionMatchStatus.Suggested, NutritionMatchMethod.Exact, 100));
        tomato.FoodNutritionId.ShouldNotBeNull();

        var cream = profiles[ids.Cream];
        (cream.MatchStatus, cream.MatchMethod).ShouldBe((NutritionMatchStatus.Suggested, NutritionMatchMethod.Ai));
        cream.AiConfidence.ShouldBe("low");
        cream.AiReason.ShouldNotBeNullOrEmpty();

        var apples = profiles[ids.Apples];
        (apples.MatchStatus, apples.MatchMethod, apples.FoodNutritionId).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai, null));
        apples.ReviewedAt.ShouldBeNull();

        profiles.ContainsKey(ids.Lonely).ShouldBeFalse();
    }

    [Fact]
    public async Task Run_NeverTouchesConfirmedAdminOrReviewedProfiles()
    {
        var ids = await SeedAsync();
        var before = await ProfilesAsync();
        using var temp = new TempDirectory();

        await RunAsync(FakeMatcher(), Opts(), new Staging(temp.Path));
        var after = await ProfilesAsync();

        foreach (var id in new[] { ids.Confirmed, ids.AdminNone, ids.Reviewed })
        {
            after[id].MatchStatus.ShouldBe(before[id].MatchStatus);
            after[id].FoodNutritionId.ShouldBe(before[id].FoodNutritionId);
            after[id].MatchMethod.ShouldBe(before[id].MatchMethod);
            after[id].RowVersion.ShouldBe(before[id].RowVersion);
        }
    }

    [Fact]
    public async Task Run_ASecondRun_MakesNoDuplicates_AndChangesNothing()
    {
        await SeedAsync();
        using var temp = new TempDirectory();
        var staging = new Staging(temp.Path);
        await RunAsync(FakeMatcher(), Opts(), staging);
        var first = await ProfilesAsync();

        await RunAsync(FakeMatcher(), Opts(), staging);
        var second = await ProfilesAsync();

        second.Count.ShouldBe(first.Count);
        foreach (var (id, row) in first)
        {
            (second[id].MatchStatus, second[id].MatchMethod, second[id].FoodNutritionId, second[id].AiReason)
                .ShouldBe((row.MatchStatus, row.MatchMethod, row.FoodNutritionId, row.AiReason));
        }
    }

    [Fact]
    public async Task Run_OnlyUnmatched_SkipsProductsThatAlreadyHaveAMachineDecision()
    {
        var ids = await SeedAsync();
        using var temp = new TempDirectory();
        var staging = new Staging(temp.Path);
        await RunAsync(null, Opts(ai: false), staging);
        await using (var db = database.CreateDbContext())
        {
            var other = await db.FoodNutrition.AsNoTracking().FirstAsync(f => f.SourceFoodId == "pepper", Token);
            await db.ProductNutritionProfiles.Where(p => p.ProductId == ids.Tomato).ExecuteUpdateAsync(s => s.SetProperty(p => p.FoodNutritionId, other.Id), Token);
        }

        var summary = await RunAsync(null, Opts(ai: false, onlyUnmatched: true), staging);

        summary.SkippedHandled.ShouldBe(1);
        (await ProfilesAsync())[ids.Tomato].FoodNutritionId.ShouldNotBeNull();
        (await ProfilesAsync())[ids.Tomato].FoodNutritionId.ShouldNotBe((await ProfilesAsync())[ids.Reviewed].FoodNutritionId);

        // without the flag the exact match is written again
        await RunAsync(null, Opts(ai: false), staging);
        await using var check = database.CreateDbContext();
        var tomatoFood = await check.FoodNutrition.AsNoTracking().SingleAsync(f => f.SourceFoodId == "tomato", Token);
        (await ProfilesAsync())[ids.Tomato].FoodNutritionId.ShouldBe(tomatoFood.Id);
    }

    [Fact]
    public async Task Run_DryRun_WritesNothing_AndCallsNoAi()
    {
        await SeedAsync();
        var before = await ProfilesAsync();
        var counting = new CountingMatcher();
        using var temp = new TempDirectory();

        var summary = await RunAsync(counting, Opts(dryRun: true), new Staging(temp.Path));

        (await ProfilesAsync()).Count.ShouldBe(before.Count);
        summary.Exact.ShouldBe(1);
        summary.ForAi.ShouldBe(3);
        summary.AiPicked.ShouldBe(0);
        counting.Calls.ShouldBe(0);
        File.Exists(Path.Combine(temp.Path, "nutrition", "match-batch.json")).ShouldBeFalse();
    }

    [Fact]
    public async Task Run_WithoutAi_LeavesTheUndecidedProductsUnwritten()
    {
        var ids = await SeedAsync();
        using var temp = new TempDirectory();

        var summary = await RunAsync(null, Opts(ai: false), new Staging(temp.Path));

        summary.ForAi.ShouldBe(3);
        var profiles = await ProfilesAsync();
        profiles.ContainsKey(ids.Cream).ShouldBeFalse();
        profiles.ContainsKey(ids.Tomato).ShouldBeTrue();
    }

    [Fact]
    public async Task Run_AnUnknownCandidateKeyFromTheModel_IsAFailure_NothingStored()
    {
        var ids = await SeedAsync();
        using var temp = new TempDirectory();

        var summary = await RunAsync(new CountingMatcher { Choose = "c9" }, Opts(), new Staging(temp.Path));

        summary.Failures["UnknownCandidate"].ShouldBe(3);
        summary.AiPicked.ShouldBe(0);
        // an empty Unmatched row may be left behind (observation for domain-data), but never a suggestion
        (await ProfilesAsync()).TryGetValue(ids.Cream, out var row).ShouldBeTrue();
        (row!.MatchStatus, row.FoodNutritionId).ShouldBe((NutritionMatchStatus.Unmatched, null));
    }

    [Fact]
    public async Task Batch_StateIsSaved_ThenResumedFromTheSameFolder_AndCleared()
    {
        var ids = await SeedAsync();
        using var temp = new TempDirectory();
        var staging = new Staging(temp.Path);
        var statePath = Path.Combine(temp.Path, "nutrition", "match-batch.json");
        var (gemini, fake) = Fakes();
        var pendingOnce = new PendingOnceMatcher(new ProductNutritionMatcher(gemini, fake));

        var first = await RunAsync(pendingOnce, Opts(batch: true), staging);

        first.Pending.ShouldBe(3);
        File.Exists(statePath).ShouldBeTrue();
        (await ProfilesAsync()).ContainsKey(ids.Cream).ShouldBeFalse();

        // a later process: a new stage and matcher object over the same state folder and the same (in-memory) batch
        var second = await RunAsync(pendingOnce, Opts(batch: true), staging);

        File.Exists(statePath).ShouldBeFalse();
        second.AiPicked.ShouldBe(2);
        second.AiNone.ShouldBe(1);
        var profiles = await ProfilesAsync();
        profiles[ids.Cream].MatchMethod.ShouldBe(NutritionMatchMethod.Ai);
        pendingOnce.Deleted.ShouldBeTrue();
    }

    private sealed class CountingMatcher : IProductNutritionMatcher
    {
        public int Calls { get; private set; }

        public string? Choose { get; init; }

        public Task<AiBatchResult<ProductNutritionPick>> MatchAsync(IReadOnlyList<ProductNutritionInput> products, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new AiBatchResult<ProductNutritionPick>(
                [.. products.Select(p => new ProductNutritionPick(p.Key, Choose, "raw", "low", "test"))], [], AiUsage.Zero));
        }

        public Task<BatchTranslationTicket> SubmitAsync(ProductNutritionBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchTranslationPoll<ProductNutritionPick>> PollAsync(string batchId, ProductNutritionBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>The first poll says Pending, later polls go to the real (fake-backed) matcher: the same request must be sent each time.</summary>
    private sealed class PendingOnceMatcher(ProductNutritionMatcher inner) : IProductNutritionMatcher
    {
        private int _polls;
        private ProductNutritionBatchRequest? _firstRequest;

        public bool Deleted { get; private set; }

        public Task<AiBatchResult<ProductNutritionPick>> MatchAsync(IReadOnlyList<ProductNutritionInput> products, CancellationToken cancellationToken = default) =>
            inner.MatchAsync(products, cancellationToken);

        public Task<BatchTranslationTicket> SubmitAsync(ProductNutritionBatchRequest request, CancellationToken cancellationToken = default) =>
            inner.SubmitAsync(request, cancellationToken);

        public async Task<BatchTranslationPoll<ProductNutritionPick>> PollAsync(string batchId, ProductNutritionBatchRequest request, CancellationToken cancellationToken = default)
        {
            _firstRequest ??= request;
            request.Products.Select(p => p.Key).ShouldBe(_firstRequest.Products.Select(p => p.Key));
            if (Interlocked.Increment(ref _polls) == 1)
            {
                return new BatchTranslationPoll<ProductNutritionPick>(new AiBatchStatus(batchId, AiBatchState.Pending, 0, request.Products.Count, 0, null), null);
            }

            return await inner.PollAsync(batchId, request, cancellationToken);
        }

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
        {
            Deleted = true;
            return inner.DeleteBatchAsync(batchId, cancellationToken);
        }
    }
}
