using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Servings;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Servings;

/// <summary><c>verify-servings</c> (nutrition plan section 5.6): the candidate scope, the model input and the batch resume.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class ServingsStageTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Old = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory _temp = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private static string KaggleCsv() =>
        Path.Combine(ImporterSettings.RepositoryRoot(), "DataInit", "Recipes and pictures", "Food Ingredients and Recipe Dataset with Image Name Mapping.csv");

    private static async Task AddRecipeAsync(
        FridgeForkDbContext db, string key, int servings, ServingsSource source = ServingsSource.AiEstimated, bool adminEdited = false, ContentSource content = ContentSource.Kaggle)
    {
        db.Recipes.Add(new Recipe
        {
            Slug = "r-" + key.Replace(':', '-'),
            ExternalId = key,
            BaseServings = servings,
            ServingsSource = source,
            ContentSource = content,
            AdminEditedAt = adminEdited ? Old : null,
            CreatedAt = Old,
            UpdatedAt = Old,
        });
        await db.SaveChangesAsync(Token);
    }

    // ---------------------------------------------------------------- scope

    [Fact]
    public void TheGotvachScope_IsSourcePortionsOutsideOneToFifty() =>
        ServingsCandidates.MaxSourcePortions.ShouldBe(50);

    [Fact]
    public void TheModelInput_HasNoPropertyForTheCurrentServings()
    {
        var names = typeof(RecipeServingsInput).GetProperties().Select(p => p.Name).ToList();

        names.ShouldBe(["Key", "Title", "Course", "Cuisine", "IngredientLines", "Steps", "TotalKcal", "TotalMassGrams"], ignoreOrder: true);
        names.ShouldNotContain("Current");
        names.ShouldNotContain("Servings");
        names.ShouldNotContain("BaseServings");
        typeof(RecipeServingsItemPayload).GetProperties().Select(p => p.Name).ShouldNotContain("Servings");
    }

    [Fact]
    public async Task Kaggle_ScopeIsAiEstimated_NotAdminEdited_NotDeleted_AndTheCurrentValueIsStagedButNeverSent()
    {
        if (!File.Exists(KaggleCsv()))
        {
            Assert.Skip("The Kaggle CSV (DataInit, git-ignored) is not on this machine.");
        }

        var rows = CsvRecipeReader.Read(KaggleCsv(), Path.Combine(Path.GetDirectoryName(KaggleCsv())!, "Food Images", "Food Images"), 6).Rows;
        var k = rows.Select(r => r.Key).ToList();
        k.Count.ShouldBeGreaterThanOrEqualTo(5);
        const int distinctive = 37; // the stored servings: it must not reach the model
        await using (var db = database.CreateDbContext())
        {
            await AddRecipeAsync(db, k[0], distinctive);                                     // in scope
            await AddRecipeAsync(db, k[1], 4, adminEdited: true);                            // admin-edited: out
            await AddRecipeAsync(db, k[2], 4, ServingsSource.Source);                        // not AiEstimated: out
            await AddRecipeAsync(db, k[3], 4, ServingsSource.AiVerified);                    // already applied: out
            await AddRecipeAsync(db, k[4], 4, content: ContentSource.User);                  // not Kaggle: out
        }

        await using var read = database.CreateDbContext();
        var (candidates, counts) = await ServingsCandidates.LoadAsync(read, ImporterSettings.Load(), ServingsScope.Kaggle, TextWriter.Null, Token);

        candidates.Select(c => c.Key).ShouldBe([k[0]]);
        counts.Kaggle.ShouldBe(1);
        candidates[0].Current.ShouldBe(distinctive);

        // The stage hands the model only the RecipeServingsInput.
        var verifier = new ScriptedVerifier();
        var staging = new ServingsStaging(new Staging(_temp.Path));
        var stage = new ServingsVerifyStage(staging, verifier, new NutritionInputReader(read), ImporterSettings.Load(), TextWriter.Null);
        await stage.RunAsync(read, ServingsScope.Kaggle, batch: false, dryRun: false, limit: null, Token);

        var sent = verifier.Verified.SelectMany(p => p).ToList();
        sent.Count.ShouldBeLessThanOrEqualTo(1);
        foreach (var input in sent)
        {
            System.Text.Json.JsonSerializer.Serialize(input).ShouldNotContain("37");
        }

        staging.Inputs.LoadAll().Values.ShouldAllBe(i => i.Current == distinctive);
    }

    // ---------------------------------------------------------------- batch resume

    private sealed class ScriptedVerifier : IRecipeServingsVerifier
    {
        public int Submits { get; private set; }

        public List<IReadOnlyList<RecipeServingsInput>> Verified { get; } = [];

        public List<(string Id, RecipeServingsBatchRequest Request)> Polls { get; } = [];

        public List<string> Deleted { get; } = [];

        public AiBatchState State { get; set; } = AiBatchState.Pending;

        public Task<AiBatchResult<RecipeServingsVerdict>> VerifyAsync(IReadOnlyList<RecipeServingsInput> recipes, CancellationToken cancellationToken = default)
        {
            Verified.Add(recipes);
            return Task.FromResult(new AiBatchResult<RecipeServingsVerdict>([], [], AiUsage.Zero));
        }

        public Task<BatchTranslationTicket> SubmitAsync(RecipeServingsBatchRequest request, CancellationToken cancellationToken = default)
        {
            Submits++;
            return Task.FromResult(new BatchTranslationTicket("new-batch", request.Recipes.Count, []));
        }

        public Task<BatchTranslationPoll<RecipeServingsVerdict>> PollAsync(string batchId, RecipeServingsBatchRequest request, CancellationToken cancellationToken = default)
        {
            Polls.Add((batchId, request));
            var status = new AiBatchStatus(batchId, State, request.Recipes.Count, State == AiBatchState.Completed ? request.Recipes.Count : 0, 0, null);
            var result = State == AiBatchState.Completed
                ? new AiBatchResult<RecipeServingsVerdict>([.. request.Recipes.Select(r => new RecipeServingsVerdict(r.Key, 4, "typical", "medium", "ok"))], [], AiUsage.Zero)
                : null;
            return Task.FromResult(new BatchTranslationPoll<RecipeServingsVerdict>(status, result));
        }

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
        {
            Deleted.Add(batchId);
            return Task.CompletedTask;
        }
    }

    private static RecipeServingsInput Input(string key) =>
        new(key, "Soup " + key, "main", "italian", ["1 onion", "2 cups water"], ["Boil.", "Serve."], 800, 900);

    [Fact]
    public async Task AReRun_PollsTheOpenBatchWithTheIdenticalRequest_AndNeverSubmitsWhileOneIsOpen()
    {
        var staging = new ServingsStaging(new Staging(_temp.Path));
        var inputs = new[] { Input("epi:1"), Input("epi:2") };
        staging.Inputs.Append([.. inputs.Select(i => new ServingsStagedInput(i, 4, ServingsScope.Kaggle, i.Title))]);
        staging.SaveBatches(new ServingsBatchFile([new ServingsBatchState("open-1", ["epi:1", "epi:2"], DateTimeOffset.UtcNow)]));
        var verifier = new ScriptedVerifier();
        await using var db = database.CreateDbContext();
        var stage = new ServingsVerifyStage(staging, verifier, new NutritionInputReader(db), ImporterSettings.Load(), TextWriter.Null);

        // Still pending: polled, the batch stays open, nothing is submitted, nothing is answered.
        var first = await stage.RunAsync(db, ServingsScope.Kaggle, batch: true, dryRun: false, limit: null, Token);
        var second = await stage.RunAsync(db, ServingsScope.Kaggle, batch: true, dryRun: false, limit: null, Token);

        verifier.Submits.ShouldBe(0);
        verifier.Polls.Count.ShouldBe(2);
        verifier.Polls.ShouldAllBe(p => p.Id == "open-1");
        foreach (var poll in verifier.Polls)
        {
            // Records hold lists, so compare the serialized request: it must be the identical one that was staged.
            System.Text.Json.JsonSerializer.Serialize(poll.Request.Recipes).ShouldBe(System.Text.Json.JsonSerializer.Serialize(inputs));
        }

        first.Pending.ShouldBe(2);
        second.Pending.ShouldBe(2);
        staging.LoadBatches().Open.Select(b => b.BatchId).ShouldBe(["open-1"]);
        staging.Answers.LoadAll().ShouldBeEmpty();
    }

    [Fact]
    public async Task ACompletedBatch_StoresItsAnswers_DeletesTheBatch_AndClosesIt()
    {
        var staging = new ServingsStaging(new Staging(_temp.Path));
        staging.Inputs.Append([new ServingsStagedInput(Input("epi:1"), 6, ServingsScope.Kaggle, "Soup epi:1")]);
        staging.SaveBatches(new ServingsBatchFile([new ServingsBatchState("open-1", ["epi:1"], DateTimeOffset.UtcNow)]));
        var verifier = new ScriptedVerifier { State = AiBatchState.Completed };
        await using var db = database.CreateDbContext();
        var stage = new ServingsVerifyStage(staging, verifier, new NutritionInputReader(db), ImporterSettings.Load(), TextWriter.Null);

        var summary = await stage.RunAsync(db, ServingsScope.Kaggle, batch: true, dryRun: false, limit: null, Token);

        summary.Answered.ShouldBe(1);
        verifier.Deleted.ShouldBe(["open-1"]);
        verifier.Submits.ShouldBe(0);
        staging.LoadBatches().Open.ShouldBeEmpty();
        var answer = staging.Answers.LoadAll().Values.ShouldHaveSingleItem();
        (answer.Key, answer.Servings, answer.Current, answer.Origin).ShouldBe(("epi:1", 4, 6, ServingsAnswer.OriginAi));
    }

    [Fact]
    public async Task AFailedBatch_IsDropped_AndCountedForAResubmit()
    {
        var staging = new ServingsStaging(new Staging(_temp.Path));
        staging.Inputs.Append([new ServingsStagedInput(Input("epi:1"), 6, ServingsScope.Kaggle, "Soup epi:1")]);
        staging.SaveBatches(new ServingsBatchFile([new ServingsBatchState("open-1", ["epi:1"], DateTimeOffset.UtcNow)]));
        var verifier = new ScriptedVerifier { State = AiBatchState.Expired };
        await using var db = database.CreateDbContext();
        var stage = new ServingsVerifyStage(staging, verifier, new NutritionInputReader(db), ImporterSettings.Load(), TextWriter.Null);

        var summary = await stage.RunAsync(db, ServingsScope.Kaggle, batch: true, dryRun: false, limit: null, Token);

        summary.Failures.ShouldContainKey("BatchExpired");
        staging.LoadBatches().Open.ShouldBeEmpty();
        staging.Answers.LoadAll().ShouldBeEmpty();
    }
}
