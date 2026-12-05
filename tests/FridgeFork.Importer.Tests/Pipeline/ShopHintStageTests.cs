using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.ShopHints;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Retailers;
using FridgeFork.Domain.Users;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>
/// The draft-shop-hints stage against a real SQL Server (Testcontainers; the native instance through
/// FRIDGEFORK_TESTS_SQLSERVER) and the offline fake AI. The state file lives in a throwaway folder, never in .local/importer.
/// Zero real AI calls.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class ShopHintStageTests(ImporterDatabaseFixture database) : IAsyncLifetime, IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TranslationLanguage[] Fi = [TranslationLanguage.Fi];
    private static readonly TranslationLanguage[] FiEn = [TranslationLanguage.Fi, TranslationLanguage.En];

    private readonly TempDirectory _dir = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _dir.Dispose();

    // ------------------------------------------------------------------ rig

    private sealed class ControllableBatchClient(FakeAiBatchClient inner) : IAiBatchClient
    {
        public bool HoldPending { get; set; }

        public int Submits { get; private set; }

        public async Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
        {
            Submits++;
            return await inner.SubmitAsync(requests, cancellationToken);
        }

        public async Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default)
        {
            var status = await inner.GetStatusAsync(batchId, cancellationToken);
            return HoldPending && status.State == AiBatchState.Completed ? status with { State = AiBatchState.Pending, Completed = 0 } : status;
        }

        public Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default) =>
            inner.GetResultsAsync(batchId, cancellationToken);

        public Task DeleteAsync(string batchId, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(batchId, cancellationToken);
    }

    private sealed class RecordingDrafter(IShopHintDrafter inner) : IShopHintDrafter
    {
        public List<ShopHintBatchRequest> Submitted { get; } = [];

        public List<(string BatchId, ShopHintBatchRequest Request)> Polled { get; } = [];

        public List<string> Deleted { get; } = [];

        public Task<BatchTranslationTicket> SubmitAsync(ShopHintBatchRequest request, CancellationToken cancellationToken = default)
        {
            Submitted.Add(request);
            return inner.SubmitAsync(request, cancellationToken);
        }

        public Task<BatchTranslationPoll<ShopHint>> PollAsync(string batchId, ShopHintBatchRequest request, CancellationToken cancellationToken = default)
        {
            Polled.Add((batchId, request));
            return inner.PollAsync(batchId, request, cancellationToken);
        }

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
        {
            Deleted.Add(batchId);
            return inner.DeleteBatchAsync(batchId, cancellationToken);
        }
    }

    /// <summary>One "process": a fresh fake AI (batches live in its memory only) over the shared state folder.</summary>
    private sealed class Process
    {
        public Process(string stagingRoot, FakePrimaryFailure failure = FakePrimaryFailure.None)
        {
            var options = new AiOptions();
            options.Fake.PrimaryFailure = failure;
            Gemini = new FakeGeminiClient(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(options));
            Batch = new ControllableBatchClient(new FakeAiBatchClient(Gemini));
            Drafter = new RecordingDrafter(new ShopHintDrafter(Batch, TranslationGlossary.Default));
            Staging = new Staging(stagingRoot);
        }

        public FakeGeminiClient Gemini { get; }

        public ControllableBatchClient Batch { get; }

        public RecordingDrafter Drafter { get; }

        public Staging Staging { get; }

        public string StateFile => ShopHintStage.StateFile(Staging);
    }

    private Process NewProcess(FakePrimaryFailure failure = FakePrimaryFailure.None) => new(_dir.Path, failure);

    private async Task<ShopHintSummary> RunAsync(Process process, IReadOnlyList<TranslationLanguage>? targets = null, int top = 500, bool onlyMissing = false)
    {
        await using var db = database.CreateDbContext();
        return await new ShopHintStage(process.Staging, process.Drafter, TextWriter.Null).RunAsync(db, targets ?? Fi, top, onlyMissing, Token);
    }

    // ------------------------------------------------------------------ data

    private static Guid Id(int n) => new(n, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]);

    private static string Key(int n) => Id(n).ToString("N");

    private sealed record Seed(
        int Id,
        ProductCategory Category = ProductCategory.Vegetables,
        bool Staple = false,
        string? Bg = "Продукт",
        string? En = null,
        string? FiName = null,
        ProductStatus Status = ProductStatus.Active)
    {
        public string? FiTerm { get; init; }

        public ShopHintStatus? FiTermStatus { get; init; }

        public string? EnTerm { get; init; }

        public ShopHintStatus? EnTermStatus { get; init; }

        public Quantity? Pack { get; init; }

        public ShopHintStatus? PackStatus { get; init; }
    }

    private async Task AddProductsAsync(params Seed[] seeds)
    {
        await using var db = database.CreateDbContext();
        var now = DateTime.UtcNow;
        foreach (var s in seeds)
        {
            var product = new Product
            {
                Id = Id(s.Id),
                Category = s.Category,
                IsPantryStaple = s.Staple,
                Status = s.Status,
                CreatedAt = now,
                UpdatedAt = now,
                TypicalPack = s.Pack,
                TypicalPackStatus = s.PackStatus,
            };
            if (s.Bg is not null)
            {
                product.Translations.Add(new ProductTranslation { Lang = Language.Bg, Name = s.Bg, Status = TranslationStatus.Source, UpdatedAt = now });
            }

            if (s.En is not null)
            {
                product.Translations.Add(new ProductTranslation
                {
                    Lang = Language.En,
                    Name = s.En,
                    Status = TranslationStatus.Draft,
                    UpdatedAt = now,
                    ShopSearchTerm = s.EnTerm,
                    ShopSearchTermStatus = s.EnTermStatus,
                });
            }

            if (s.FiName is not null)
            {
                product.Translations.Add(new ProductTranslation
                {
                    Lang = Language.Fi,
                    Name = s.FiName,
                    Status = TranslationStatus.Draft,
                    UpdatedAt = now,
                    ShopSearchTerm = s.FiTerm,
                    ShopSearchTermStatus = s.FiTermStatus,
                });
            }

            db.Products.Add(product);
        }

        await db.SaveChangesAsync(Token);
    }

    private async Task<Product> ProductAsync(int n)
    {
        await using var db = database.CreateDbContext();
        return await db.Products.AsNoTracking().Include(p => p.Translations).SingleAsync(p => p.Id == Id(n), Token);
    }

    private static ProductTranslation Row(Product p, Language lang) => p.Translations.Single(t => t.Lang == lang);

    // ------------------------------------------------------------------ end to end

    [Fact]
    public async Task AFakeRun_WritesDraftTermsAndPacks_DeletesTheBatch_AndClearsTheStateFile()
    {
        await AddProductsAsync(
            new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito"),
            new Seed(2, ProductCategory.Vegetables, FiName: "Porkkana"),
            new Seed(3, ProductCategory.Pantry, Staple: true, FiName: "Suola"));
        var process = NewProcess();

        var summary = await RunAsync(process);

        summary.Submitted.ShouldBe(3);
        summary.DraftedTerms.ShouldBe(3);
        summary.DraftedPacks.ShouldBe(2, "the pantry staple gets no pack");
        summary.Pending.ShouldBe(0);
        summary.Failures.ShouldBeEmpty();
        File.Exists(process.StateFile).ShouldBeFalse();
        process.Drafter.Deleted.Count.ShouldBe(1);

        var milk = await ProductAsync(1);
        Row(milk, Language.Fi).ShopSearchTerm.ShouldBe("maito");
        Row(milk, Language.Fi).ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
        milk.TypicalPack.ShouldBe(Quantity.Of(1m, Unit.Litre));
        milk.TypicalPack!.AmountMax.ShouldBeNull();
        milk.TypicalPackStatus.ShouldBe(ShopHintStatus.Draft);

        var carrot = await ProductAsync(2);
        carrot.TypicalPack.ShouldBe(Quantity.Of(500m, Unit.Gram));

        var salt = await ProductAsync(3);
        Row(salt, Language.Fi).ShopSearchTerm.ShouldBe("suola");
        salt.TypicalPack.ShouldBeNull();
        salt.TypicalPackStatus.ShouldBeNull();
    }

    [Fact]
    public async Task TwoTargets_DraftBothTerms_ButTheProductPackOnce()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.MeatAndFish, En: "Mince", FiName: "Jauheliha"));

        var summary = await RunAsync(NewProcess(), FiEn);

        summary.DraftedTerms.ShouldBe(2);
        summary.DraftedPacks.ShouldBe(1);
        var p = await ProductAsync(1);
        Row(p, Language.Fi).ShopSearchTerm.ShouldBe("jauheliha");
        Row(p, Language.En).ShopSearchTerm.ShouldBe("mince");
        p.TypicalPack.ShouldBe(Quantity.Of(400m, Unit.Gram));
    }

    [Fact]
    public async Task AnInactiveProduct_OrOneWithoutAnyName_IsNotSelected()
    {
        await AddProductsAsync(
            new Seed(1, FiName: "Maito"),
            new Seed(2, FiName: "Odottaa", Status: ProductStatus.PendingReview),
            new Seed(3, Bg: null, FiName: null));
        var process = NewProcess();

        var summary = await RunAsync(process);

        summary.Submitted.ShouldBe(1);
        process.Drafter.Submitted.Single().Products.Select(p => p.Key).ShouldBe([Key(1)]);
    }

    [Fact]
    public async Task AnEmptyCatalogue_SubmitsNothing_AndLeavesNoStateFile()
    {
        var process = NewProcess();

        var summary = await RunAsync(process);

        summary.Submitted.ShouldBe(0);
        process.Drafter.Submitted.ShouldBeEmpty();
        File.Exists(process.StateFile).ShouldBeFalse();
    }

    // ------------------------------------------------------------------ Reviewed is never overwritten

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReviewedPack_IsNeverOverwritten_WithOrWithoutOnlyMissing(bool onlyMissing)
    {
        // The term is missing, so the product is selected even with --only-missing; the Reviewed pack must stay.
        var reviewedPack = Quantity.Of(250m, Unit.Packet);
        await AddProductsAsync(new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito") { Pack = reviewedPack, PackStatus = ShopHintStatus.Reviewed });

        var summary = await RunAsync(NewProcess(), onlyMissing: onlyMissing);

        var p = await ProductAsync(1);
        p.TypicalPack.ShouldBe(reviewedPack);
        p.TypicalPackStatus.ShouldBe(ShopHintStatus.Reviewed);
        summary.SkippedReviewed.ShouldBe(1);
        summary.DraftedPacks.ShouldBe(0);
        Row(p, Language.Fi).ShopSearchTerm.ShouldBe("maito", "the missing term is still drafted");
    }

    [Fact]
    public async Task AReviewedTerm_IsNeverOverwritten_WithoutOnlyMissing_AndThePackIsStillDrafted()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito") { FiTerm = "kevytmaito", FiTermStatus = ShopHintStatus.Reviewed });

        var summary = await RunAsync(NewProcess());

        var p = await ProductAsync(1);
        Row(p, Language.Fi).ShopSearchTerm.ShouldBe("kevytmaito");
        Row(p, Language.Fi).ShopSearchTermStatus.ShouldBe(ShopHintStatus.Reviewed);
        summary.SkippedReviewed.ShouldBe(1);
        summary.DraftedTerms.ShouldBe(0);
        p.TypicalPack.ShouldBe(Quantity.Of(1m, Unit.Litre));
        p.TypicalPackStatus.ShouldBe(ShopHintStatus.Draft);
    }

    [Fact]
    public async Task AReviewedTerm_WithOnlyMissing_IsNotEvenSelected_AndStaysUntouched()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito") { FiTerm = "kevytmaito", FiTermStatus = ShopHintStatus.Reviewed });
        var process = NewProcess();

        var summary = await RunAsync(process, onlyMissing: true);

        summary.Submitted.ShouldBe(0);
        process.Drafter.Submitted.ShouldBeEmpty();
        var p = await ProductAsync(1);
        Row(p, Language.Fi).ShopSearchTerm.ShouldBe("kevytmaito");
        p.TypicalPack.ShouldBeNull();
    }

    [Fact]
    public async Task ADraftTerm_IsReplacedByANewDraft_WithoutOnlyMissing()
    {
        await AddProductsAsync(new Seed(1, FiName: "Porkkana") { FiTerm = "old draft", FiTermStatus = ShopHintStatus.Draft });

        await RunAsync(NewProcess());

        var row = Row(await ProductAsync(1), Language.Fi);
        row.ShopSearchTerm.ShouldBe("porkkana");
        row.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
    }

    // ------------------------------------------------------------------ --only-missing

    [Fact]
    public async Task OnlyMissing_SelectsOnlyProductsLackingATermInATarget_AndKeepsExistingOfAnyStatus()
    {
        await AddProductsAsync(
            new Seed(1, FiName: "Draft") { FiTerm = "draft term", FiTermStatus = ShopHintStatus.Draft },
            new Seed(2, FiName: "Legacy") { FiTerm = "legacy term" }, // text but no status
            new Seed(3, FiName: "Reviewed") { FiTerm = "reviewed term", FiTermStatus = ShopHintStatus.Reviewed },
            new Seed(4, FiName: "Missing"));
        var process = NewProcess();

        var summary = await RunAsync(process, onlyMissing: true);

        process.Drafter.Submitted.Single().Products.Select(p => p.Key).ShouldBe([Key(4)]);
        summary.DraftedTerms.ShouldBe(1);
        (await ProductAsync(1)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldBe("draft term");
        (await ProductAsync(2)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldBe("legacy term");
        (await ProductAsync(3)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldBe("reviewed term");
        Row(await ProductAsync(4), Language.Fi).ShopSearchTerm.ShouldBe("missing");
    }

    [Fact]
    public async Task OnlyMissing_WithTwoTargets_KeepsTheExistingTermAndDraftsTheOtherOne()
    {
        await AddProductsAsync(new Seed(1, En: "Milk", FiName: "Maito") { FiTerm = "have it", FiTermStatus = ShopHintStatus.Draft });

        var summary = await RunAsync(NewProcess(), FiEn, onlyMissing: true);

        summary.SkippedExisting.ShouldBe(1);
        summary.DraftedTerms.ShouldBe(1);
        var p = await ProductAsync(1);
        Row(p, Language.Fi).ShopSearchTerm.ShouldBe("have it");
        Row(p, Language.En).ShopSearchTerm.ShouldBe("milk");
    }

    [Fact]
    public async Task OnlyMissing_KeepsAnExistingDraftPack()
    {
        var existing = Quantity.Of(2m, Unit.Litre);
        await AddProductsAsync(new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito") { Pack = existing, PackStatus = ShopHintStatus.Draft });

        var summary = await RunAsync(NewProcess(), onlyMissing: true);

        (await ProductAsync(1)).TypicalPack.ShouldBe(existing);
        summary.DraftedPacks.ShouldBe(0);
    }

    // ------------------------------------------------------------------ --top ordering

    private async Task SeedUsageAsync()
    {
        // p5: on 2 lists. p4: on 1 list. p2 and p3: 2 recipe lines each (tie, so id decides). p1: unused.
        await using var db = database.CreateDbContext();
        var now = DateTime.UtcNow;
        var users = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in users)
        {
            db.Users.Add(new ApplicationUser
            {
                Id = id,
                UserName = id + "@example.test",
                NormalizedUserName = (id + "@example.test").ToUpperInvariant(),
                Email = id + "@example.test",
                NormalizedEmail = (id + "@example.test").ToUpperInvariant(),
                CreatedAt = now,
            });
        }

        var recipe = new Recipe { Slug = "usage-recipe", BaseServings = 2, CreatedAt = now, UpdatedAt = now };
        var position = 1;
        foreach (var productId in new[] { 3, 2, 3, 2 })
        {
            recipe.Ingredients.Add(new RecipeIngredient { ProductId = Id(productId), Position = position++, Quantity = Quantity.Of(100, Unit.Gram) });
        }

        db.Recipes.Add(recipe);
        db.ShoppingListItems.Add(new ShoppingListItem { UserId = users[0], ProductId = Id(5), AddedAt = now, UpdatedAt = now });
        db.ShoppingListItems.Add(new ShoppingListItem { UserId = users[1], ProductId = Id(5), AddedAt = now, UpdatedAt = now });
        db.ShoppingListItems.Add(new ShoppingListItem { UserId = users[0], ProductId = Id(4), AddedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync(Token);
    }

    private async Task AddFiveProductsAsync() =>
        await AddProductsAsync(Enumerable.Range(1, 5).Select(i => new Seed(i, FiName: "Tuote" + i)).ToArray());

    [Fact]
    public async Task Top_OrdersByListCount_ThenRecipeUsage_ThenId()
    {
        await AddFiveProductsAsync();
        await SeedUsageAsync();
        var process = NewProcess();

        await RunAsync(process, top: 5);

        process.Drafter.Submitted.Single().Products.Select(p => p.Key).ShouldBe([Key(5), Key(4), Key(2), Key(3), Key(1)]);
    }

    [Fact]
    public async Task Top_KeepsOnlyTheFirstN()
    {
        await AddFiveProductsAsync();
        await SeedUsageAsync();
        var process = NewProcess();

        var summary = await RunAsync(process, top: 3);

        summary.Submitted.ShouldBe(3);
        process.Drafter.Submitted.Single().Products.Select(p => p.Key).ShouldBe([Key(5), Key(4), Key(2)]);
        (await ProductAsync(1)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldBeNull();
        (await ProductAsync(5)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldNotBeNull();
    }

    // ------------------------------------------------------------------ missing translation row

    [Fact]
    public async Task AMissingTargetRow_IsCountedAndSkipped_WhilstThePackIsStillDrafted()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.Vegetables, En: "Carrot")); // no Finnish row

        var summary = await RunAsync(NewProcess());

        summary.MissingTranslation.ShouldBe(1);
        summary.DraftedTerms.ShouldBe(0);
        summary.DraftedPacks.ShouldBe(1);
        var p = await ProductAsync(1);
        p.Translations.Any(t => t.Lang == Language.Fi).ShouldBeFalse("no row is invented");
        p.TypicalPack.ShouldBe(Quantity.Of(500m, Unit.Gram));
    }

    // ------------------------------------------------------------------ pending, resume, resubmit

    [Fact]
    public async Task APendingBatch_IsPersisted_AndTheNextRunPollsItWithTheIdenticalRequest()
    {
        await AddProductsAsync(
            new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito"),
            new Seed(2, ProductCategory.Vegetables, FiName: "Porkkana"));
        var first = NewProcess();
        first.Batch.HoldPending = true;

        var pending = await RunAsync(first);

        pending.Pending.ShouldBe(2);
        pending.DraftedTerms.ShouldBe(0);
        File.Exists(first.StateFile).ShouldBeTrue();
        (await ProductAsync(1)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldBeNull();
        var submitted = first.Drafter.Submitted.Single();
        var batchId = first.Drafter.Polled.Single().BatchId;

        // A second run in the same process: still pending, and it did not submit again.
        var again = await RunAsync(first);
        again.Pending.ShouldBe(2);
        first.Batch.Submits.ShouldBe(1);

        first.Batch.HoldPending = false;
        var done = await RunAsync(first);

        first.Batch.Submits.ShouldBe(1, "a pending batch is resumed, never resubmitted");
        done.DraftedTerms.ShouldBe(2);
        done.Resubmitted.ShouldBe(0);
        File.Exists(first.StateFile).ShouldBeFalse();
        first.Drafter.Polled.ShouldAllBe(p => p.BatchId == batchId);
        foreach (var (_, request) in first.Drafter.Polled)
        {
            request.Products.Select(p => p.Key).ShouldBe(submitted.Products.Select(p => p.Key));
            request.Targets.ShouldBe(submitted.Targets);
        }

        (await ProductAsync(2)).TypicalPack.ShouldBe(Quantity.Of(500m, Unit.Gram));
    }

    [Fact]
    public async Task TheStateFile_RecordsTheBatchKeysTargetsAndAttempt()
    {
        await AddProductsAsync(new Seed(1, FiName: "Maito"), new Seed(2, FiName: "Porkkana"));
        var process = NewProcess();
        process.Batch.HoldPending = true;

        await RunAsync(process, FiEn, onlyMissing: true);

        var json = await File.ReadAllTextAsync(process.StateFile, Token);
        json.ShouldContain(Key(1));
        json.ShouldContain(Key(2));
        json.ShouldContain("Fi");
        json.ShouldContain("En");
        File.Exists(process.StateFile + ".tmp").ShouldBeFalse();
        Directory.GetFiles(_dir.Path).Select(Path.GetFileName).ShouldBe(["shop-hints-batch.json"]);
    }

    [Fact]
    public async Task AnOpenBatchFromAnotherProcess_ReadsAsFailed_AndIsResubmitted()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito"));
        var old = NewProcess();
        old.Batch.HoldPending = true;
        await RunAsync(old);
        File.Exists(old.StateFile).ShouldBeTrue();

        var fresh = NewProcess(); // a fresh fake does not know the old batch id: it reads as Failed
        var summary = await RunAsync(fresh);

        summary.Resubmitted.ShouldBe(1);
        summary.DraftedTerms.ShouldBe(1);
        fresh.Batch.Submits.ShouldBe(1);
        File.Exists(fresh.StateFile).ShouldBeFalse();
        Row(await ProductAsync(1), Language.Fi).ShopSearchTerm.ShouldBe("maito");
    }

    [Fact]
    public async Task AChangedProductList_DropsTheOpenBatch_AndTheNextRunStartsFresh()
    {
        await AddProductsAsync(new Seed(1, FiName: "Maito"), new Seed(2, FiName: "Porkkana"));
        var process = NewProcess();
        process.Batch.HoldPending = true;
        await RunAsync(process);
        await using (var db = database.CreateDbContext())
        {
            db.Products.Remove(await db.Products.SingleAsync(p => p.Id == Id(2), Token));
            await db.SaveChangesAsync(Token);
        }

        process.Batch.HoldPending = false;
        var dropped = await RunAsync(process);

        dropped.DraftedTerms.ShouldBe(0);
        File.Exists(process.StateFile).ShouldBeFalse();
        process.Drafter.Deleted.Count.ShouldBe(1);

        var fresh = await RunAsync(process);
        fresh.DraftedTerms.ShouldBe(1);
    }

    [Fact]
    public async Task ACorruptStateFile_IsTreatedAsNoOpenBatch()
    {
        await AddProductsAsync(new Seed(1, FiName: "Maito"));
        var process = NewProcess();
        await File.WriteAllTextAsync(process.StateFile, "{ not json", Token);

        var summary = await RunAsync(process);

        summary.DraftedTerms.ShouldBe(1);
        File.Exists(process.StateFile).ShouldBeFalse();
    }

    // ------------------------------------------------------------------ retries

    [Fact]
    public async Task FailedItems_AreResubmittedOnTheNextRuns_AndStopAfterThreeAttempts()
    {
        await AddProductsAsync(new Seed(1, FiName: "Maito"), new Seed(2, FiName: "Porkkana"));
        var process = NewProcess(FakePrimaryFailure.Truncated);

        // Attempt 1 completes with every item Truncated, so attempt 2 is submitted and left open.
        var run1 = await RunAsync(process);
        run1.Failures["Truncated"].ShouldBe(2);
        run1.DraftedTerms.ShouldBe(0);
        File.Exists(process.StateFile).ShouldBeTrue();
        process.Batch.Submits.ShouldBe(2);
        (await File.ReadAllTextAsync(process.StateFile, Token)).ShouldContain("\"attempt\":2", Case.Insensitive);

        // Attempt 2 fails the same way: attempt 3 is submitted.
        var run2 = await RunAsync(process);
        run2.Failures["Truncated"].ShouldBe(2);
        process.Batch.Submits.ShouldBe(3);
        (await File.ReadAllTextAsync(process.StateFile, Token)).ShouldContain("\"attempt\":3", Case.Insensitive);

        // Attempt 3 fails: no fourth attempt, the state file is gone.
        var run3 = await RunAsync(process);
        run3.Failures["Truncated"].ShouldBe(2);
        process.Batch.Submits.ShouldBe(3, "the retry stops after 3 attempts");
        File.Exists(process.StateFile).ShouldBeFalse();
        (await ProductAsync(1)).Translations.Single(t => t.Lang == Language.Fi).ShopSearchTerm.ShouldBeNull();
    }

    [Fact]
    public async Task ARetry_ResubmitsOnlyTheFailedProducts_AndOnlyTheirTargets()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.DairyAndEggs, FiName: "Maito"));
        var process = NewProcess(FakePrimaryFailure.Truncated);
        await RunAsync(process);
        process.Gemini.PrimaryFailure = FakePrimaryFailure.None;

        // The open attempt-2 batch was answered while the model was still failing; it fails again and attempt 3 is healthy.
        await RunAsync(process);
        var healed = await RunAsync(process);

        healed.DraftedTerms.ShouldBe(1);
        process.Drafter.Submitted.Count.ShouldBe(3);
        process.Drafter.Submitted[1].Products.Select(p => p.Key).ShouldBe([Key(1)]);
        process.Drafter.Submitted[2].Products.Select(p => p.Key).ShouldBe([Key(1)]);
        process.Drafter.Submitted[2].Targets.ShouldBe(Fi);
        File.Exists(process.StateFile).ShouldBeFalse();
    }

    [Fact]
    public async Task AnInputRejectedProduct_IsNotRetried()
    {
        // A control character in a name is rejected by the drafter for good.
        await AddProductsAsync(new Seed(1, FiName: "bad\u0007name"), new Seed(2, FiName: "Porkkana"));
        var process = NewProcess();

        var summary = await RunAsync(process);

        summary.Failures["InputRejected"].ShouldBeGreaterThan(0);
        summary.DraftedTerms.ShouldBe(1);
        process.Batch.Submits.ShouldBe(1, "InputRejected is final");
        File.Exists(process.StateFile).ShouldBeFalse();
    }

    [Fact]
    public async Task AnInputRejectedProduct_IsCountedOnce_PerTarget()
    {
        // The rejection is reported at submit and again when the completed batch is read back (the poll re-plans the same request).
        await AddProductsAsync(new Seed(1, FiName: "bad\u0007name"), new Seed(2, FiName: "Porkkana"));

        var summary = await RunAsync(NewProcess());

        summary.Failures["InputRejected"].ShouldBe(1);
    }

    [Fact]
    public async Task AnUnclassifiedProduct_IsSentAsPantry()
    {
        await AddProductsAsync(new Seed(1, ProductCategory.Unclassified, FiName: "Tuote"));
        var process = NewProcess();

        await RunAsync(process);

        process.Drafter.Submitted.Single().Products.Single().Category.ShouldBe("Pantry");
        (await ProductAsync(1)).TypicalPack.ShouldBe(Quantity.Of(1m, Unit.Kilogram));
    }
}
