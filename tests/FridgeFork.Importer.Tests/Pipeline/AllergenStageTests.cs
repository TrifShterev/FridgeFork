using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Allergens;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>The draft-allergens stage against a real SQL Server and the offline fake AI (zero real calls).</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class AllergenStageTests(ImporterDatabaseFixture database) : IAsyncLifetime, IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly TempDirectory _dir = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _dir.Dispose();

    private sealed class HoldableBatchClient(FakeAiBatchClient inner) : IAiBatchClient
    {
        public bool HoldPending { get; set; }

        public Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default) =>
            inner.SubmitAsync(requests, cancellationToken);

        public Task<string> SubmitAsync(string featureKey, IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default) =>
            inner.SubmitAsync(featureKey, requests, cancellationToken);

        public async Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default)
        {
            var status = await inner.GetStatusAsync(batchId, cancellationToken);
            return HoldPending && status.State == AiBatchState.Completed ? status with { State = AiBatchState.Pending, Completed = 0 } : status;
        }

        public Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default) => inner.GetResultsAsync(batchId, cancellationToken);

        public Task DeleteAsync(string batchId, CancellationToken cancellationToken = default) => inner.DeleteAsync(batchId, cancellationToken);
    }

    private sealed class Rig
    {
        public Rig(string stagingRoot)
        {
            var gemini = new FakeGeminiClient(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(new AiOptions()));
            Batch = new HoldableBatchClient(new FakeAiBatchClient(gemini));
            Drafter = new ProductAllergenDrafter(gemini, Batch, NullLogger<ProductAllergenDrafter>.Instance);
            Staging = new Staging(stagingRoot);
        }

        public HoldableBatchClient Batch { get; }

        public IProductAllergenDrafter Drafter { get; }

        public Staging Staging { get; }

        public string StateFile => Path.Combine(Staging.Root, "allergens-batch.json");
    }

    private sealed class BudgetDrafter : IProductAllergenDrafter
    {
        public Task<AiBatchResult<ProductAllergenDraft>> DraftAsync(IReadOnlyList<ProductAllergenInput> products, CancellationToken cancellationToken = default) =>
            throw new AiBudgetExceededException("budget used up");

        public Task<BatchTranslationTicket> SubmitAsync(ProductAllergenBatchRequest request, CancellationToken cancellationToken = default) =>
            throw new AiBudgetExceededException("budget used up");

        public Task<BatchTranslationPoll<ProductAllergenDraft>> PollAsync(string batchId, ProductAllergenBatchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private async Task<Dictionary<string, Product>> SeedAsync()
    {
        await using var db = database.CreateDbContext();
        var now = DateTime.UtcNow;
        Product Make(string ext, string bg, string? en, ClassificationStatus status = ClassificationStatus.Unclassified, Allergen allergens = Allergen.None)
        {
            var p = new Product { Id = Guid.NewGuid(), ExternalId = ext, Category = ProductCategory.DairyAndEggs, Status = ProductStatus.Active, CreatedAt = now, UpdatedAt = now };
            p.Translations.Add(new ProductTranslation { Lang = Language.Bg, Name = bg, Status = TranslationStatus.Source, UpdatedAt = now });
            if (en is not null)
            {
                p.Translations.Add(new ProductTranslation { Lang = Language.En, Name = en, Status = TranslationStatus.Reviewed, UpdatedAt = now });
            }

            if (status == ClassificationStatus.Confirmed)
            {
                p.ConfirmAllergens(allergens, null, now);
            }
            else if (status == ClassificationStatus.Suggested)
            {
                p.SuggestAllergens(allergens, "high", "earlier draft");
            }

            return p;
        }

        var products = new[]
        {
            Make("s:cheese", "сирене", "cheese"),
            Make("s:tomato", "домат", "tomato"),
            Make("s:pesto", "песто", "pesto"),
            Make("s:locked", "мляко", "milk", ClassificationStatus.Confirmed, Allergen.Eggs),
            Make("s:earlier", "бадем", "almond", ClassificationStatus.Suggested, Allergen.Fish),
        };
        db.Products.AddRange(products);
        await db.SaveChangesAsync(Token);
        return products.ToDictionary(p => p.ExternalId!, StringComparer.Ordinal);
    }

    private async Task<Product> LoadAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await db.Products.AsNoTracking().SingleAsync(p => p.Id == id, Token);
    }

    private async Task<AllergenSummary> RunAsync(Rig rig, int top = 100, bool onlyMissing = false, bool batch = false, IProductAllergenDrafter? drafter = null)
    {
        await using var db = database.CreateDbContext();
        return await new AllergenStage(rig.Staging, drafter ?? rig.Drafter, TextWriter.Null).RunAsync(db, top, onlyMissing, batch, Token);
    }

    [Fact]
    public async Task Sync_StoresSuggested_WithNote_CountsLow_AndLeavesConfirmedAlone()
    {
        var products = await SeedAsync();
        var rig = new Rig(_dir.Path);

        var summary = await RunAsync(rig);

        summary.Selected.ShouldBe(4);
        summary.Drafted.ShouldBe(4);
        summary.LowConfidence.ShouldBe(1, "pesto");
        summary.SkippedConfirmed.ShouldBe(1);
        summary.Stopped.ShouldBeFalse();
        var cheese = await LoadAsync(products["s:cheese"].Id);
        cheese.AllergenStatus.ShouldBe(ClassificationStatus.Suggested);
        cheese.Allergens.ShouldBe(Allergen.Milk);
        cheese.AllergenDraftConfidence.ShouldBe("high");
        cheese.AllergenDraftReason.ShouldNotBeNullOrWhiteSpace();
        (await LoadAsync(products["s:tomato"].Id)).Allergens.ShouldBe(Allergen.None);
        (await LoadAsync(products["s:pesto"].Id)).AllergenDraftConfidence.ShouldBe("low");
        var locked = await LoadAsync(products["s:locked"].Id);
        locked.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        locked.Allergens.ShouldBe(Allergen.Eggs);
        (await LoadAsync(products["s:earlier"].Id)).Allergens.ShouldBe(Allergen.Nuts | Allergen.Almond, "an earlier draft is redrafted");
    }

    [Fact]
    public async Task OnlyMissing_SkipsEarlierDrafts()
    {
        var products = await SeedAsync();

        var summary = await RunAsync(new Rig(_dir.Path), onlyMissing: true);

        summary.Selected.ShouldBe(3);
        (await LoadAsync(products["s:earlier"].Id)).Allergens.ShouldBe(Allergen.Fish, "untouched");
        (await LoadAsync(products["s:earlier"].Id)).AllergenDraftReason.ShouldBe("earlier draft");
    }

    [Fact]
    public async Task Top_LimitsToTheMostUsed()
    {
        await SeedAsync();

        var summary = await RunAsync(new Rig(_dir.Path), top: 2);

        summary.Selected.ShouldBe(2);
        summary.Drafted.ShouldBe(2);
    }

    [Fact]
    public async Task Batch_ResumesAfterAPendingRun_StoresOnce_AndClearsTheState()
    {
        var products = await SeedAsync();
        var rig = new Rig(_dir.Path);
        rig.Batch.HoldPending = true;

        var first = await RunAsync(rig, batch: true);

        first.Pending.ShouldBeGreaterThan(0);
        first.Drafted.ShouldBe(0);
        File.Exists(rig.StateFile).ShouldBeTrue();
        (await LoadAsync(products["s:cheese"].Id)).AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);

        rig.Batch.HoldPending = false;
        var second = await RunAsync(rig, batch: true);

        second.Drafted.ShouldBe(4);
        File.Exists(rig.StateFile).ShouldBeFalse();
        (await LoadAsync(products["s:cheese"].Id)).Allergens.ShouldBe(Allergen.Milk);

        var third = await RunAsync(rig, batch: true, onlyMissing: true);
        third.Drafted.ShouldBe(0, "nothing left to draft once everything is Suggested or Confirmed");
    }

    [Fact]
    public async Task ABudgetException_StopsTheRun_AndWritesNothing_ExitCodeOneIsMappedFromStopped()
    {
        var products = await SeedAsync();

        var summary = await RunAsync(new Rig(_dir.Path), drafter: new BudgetDrafter());

        summary.Stopped.ShouldBeTrue();
        summary.StopReason!.ShouldContain("budget");
        summary.Drafted.ShouldBe(0);
        (await LoadAsync(products["s:cheese"].Id)).AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
    }
}
