using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>
/// The per-recipe photo use case with fakes for every port: the order of the writes (store, then database, then delete of
/// the old file), the failure paths (Failed, never thrown; the new file cleaned up) and cancellation (propagates).
/// </summary>
public sealed class BackfillRecipeImageHandlerTests
{
    private static readonly Guid RecipeId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly StockPhoto Photo = new(
        "pizza-salami-close-up",
        "pizza salami close up",
        new Uri("https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up"),
        new Uri("https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/pizza.jpg"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (BackfillRecipeImageHandler Handler, Fakes Fakes) Build(Action<Fakes>? configure = null)
    {
        var fakes = new Fakes();
        configure?.Invoke(fakes);
        var handler = new BackfillRecipeImageHandler(
            fakes.Queue,
            fakes.Downloader,
            fakes.Processor,
            fakes.Store,
            new RecipeImageOptions(),
            TimeProvider.System,
            NullLogger<BackfillRecipeImageHandler>.Instance);
        return (handler, fakes);
    }

    [Fact]
    public async Task AMatch_StoresTheFile_UnderARandomRecipeKey_SetsItOnTheRecipe_AndDeletesTheOldFile()
    {
        var (handler, fakes) = Build(f => f.Queue.PreviousKey = "recipes/0123456789abcdef0123456789abcdef.webp");

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Matched);
        var put = fakes.Store.Puts.ShouldHaveSingleItem();
        MediaKeys.IsValid(put.Key).ShouldBeTrue(put.Key);
        put.Key.ShouldStartWith("recipes/");
        put.Key.ShouldEndWith(".webp");
        put.ContentType.ShouldBe("image/webp");
        put.Length.ShouldBe(Fakes.ProcessedBytes.Length);

        var set = fakes.Queue.Sets.ShouldHaveSingleItem();
        set.RecipeId.ShouldBe(RecipeId);
        set.ImageKey.ShouldBe(put.Key);
        set.Attribution.ShouldBe("FoodiesFeed");
        set.SourceUrl.ShouldBe("https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up");

        fakes.Store.Deleted.ShouldBe(["recipes/0123456789abcdef0123456789abcdef.webp"]);
        fakes.Queue.Marks.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMatch_WritesTheFile_ThenTheDatabase_ThenDeletesThePreviousFile()
    {
        var (handler, fakes) = Build(f => f.Queue.PreviousKey = "recipes/0123456789abcdef0123456789abcdef.webp");

        await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        fakes.Events.ShouldBe(["download", "process", "put", "set", "delete"]);
        fakes.Events[^1].ShouldBe("delete");
    }

    [Fact]
    public async Task ASwapThatIsNotApplied_IsSkipped_TheNewFileIsDeleted_AndTheRecipeIsNotMarked()
    {
        var (handler, fakes) = Build(f =>
        {
            f.Queue.NotApplied = true;
            f.Queue.PreviousKey = "recipes/0123456789abcdef0123456789abcdef.webp";
        });

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Skipped);
        var put = fakes.Store.Puts.ShouldHaveSingleItem();
        fakes.Store.Deleted.ShouldBe([put.Key], "only the new file goes; the recipe's own file is not ours to delete");
        fakes.Queue.Sets.ShouldBeEmpty();
        fakes.Queue.Marks.ShouldBeEmpty();
        fakes.Queue.MarkAttempts.ShouldBe(0);
    }

    [Fact]
    public async Task AMatchWithNoPreviousPhoto_DeletesNothing()
    {
        var (handler, fakes) = Build();

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Matched);
        fakes.Store.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task AStockPhotosOwnCredit_IsStoredCleanedAndCutToFifty()
    {
        var credit = "  jane\u0000 " + new string('k', 80) + " / Pixabay  ";
        var (handler, fakes) = Build();

        await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo with { Attribution = credit }), Token);

        var set = fakes.Queue.Sets.ShouldHaveSingleItem();
        set.Attribution.Length.ShouldBeLessThanOrEqualTo(StockPhotoAttribution.MaxLength);
        set.Attribution.ShouldStartWith("jane k");
        set.Attribution.ShouldNotContain("\u0000");
    }

    [Fact]
    public async Task APixabayCredit_IsStoredAsItIs()
    {
        var (handler, fakes) = Build();

        await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo with { Attribution = "jane / Pixabay" }), Token);

        fakes.Queue.Sets.ShouldHaveSingleItem().Attribution.ShouldBe("jane / Pixabay");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankCredit_IsStoredAsFoodiesFeed(string credit)
    {
        var (handler, fakes) = Build();

        await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo with { Attribution = credit }), Token);

        fakes.Queue.Sets.ShouldHaveSingleItem().Attribution.ShouldBe("FoodiesFeed");
    }

    [Fact]
    public async Task ANewKeyIsNeverTheSameAsTheOldOne()
    {
        var old = "recipes/0123456789abcdef0123456789abcdef.webp";
        var (handler, fakes) = Build(f => f.Queue.PreviousKey = old);

        await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        fakes.Store.Puts.ShouldHaveSingleItem().Key.ShouldNotBe(old);
    }

    [Fact]
    public async Task NoPhotoChosen_IsNoMatch_MarksTheRecipe_AndNeverDownloads()
    {
        var (handler, fakes) = Build();

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, null), Token);

        outcome.ShouldBe(BackfillOutcome.NoMatch);
        var mark = fakes.Queue.Marks.ShouldHaveSingleItem();
        mark.RecipeId.ShouldBe(RecipeId);
        mark.Status.ShouldBe(RecipeImageSearchStatus.NoMatch);
        fakes.Downloader.Calls.ShouldBe(0);
        fakes.Store.Puts.ShouldBeEmpty();
        fakes.Queue.Sets.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(FailAt.Download)]
    [InlineData(FailAt.Processor)]
    [InlineData(FailAt.ProcessorRefuses)]
    [InlineData(FailAt.Put)]
    public async Task AFailureBeforeTheDatabase_IsFailed_NotThrown_AndNothingIsSaved(FailAt failAt)
    {
        var (handler, fakes) = Build(f => f.FailAt = failAt);

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Failed);
        var mark = fakes.Queue.Marks.ShouldHaveSingleItem();
        mark.Status.ShouldBe(RecipeImageSearchStatus.Failed);
        mark.RecipeId.ShouldBe(RecipeId);
        fakes.Queue.Sets.ShouldBeEmpty();

        // Only the attempted new key may be cleaned up (a failed put); no previous photo is ever deleted here.
        if (failAt == FailAt.Put)
        {
            fakes.Store.Deleted.Count.ShouldBe(1);
        }
        else
        {
            fakes.Store.Deleted.ShouldBeEmpty("the previous photo must stay until the new one is on the recipe");
        }
    }

    [Fact]
    public async Task ADatabaseFailureAfterTheStore_DeletesTheNewFile_AndMarksFailed()
    {
        var (handler, fakes) = Build(f => f.FailAt = FailAt.SetImage);

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Failed);
        var put = fakes.Store.Puts.ShouldHaveSingleItem();
        fakes.Store.Deleted.ShouldBe([put.Key], "the orphan file of a failed save is removed");
        fakes.Queue.Marks.ShouldHaveSingleItem().Status.ShouldBe(RecipeImageSearchStatus.Failed);
    }

    [Fact]
    public async Task AFailedMarkDoesNotEscape_TheRecipeIsSimplySearchedAgainLater()
    {
        var (handler, fakes) = Build(f =>
        {
            f.FailAt = FailAt.Download;
            f.FailMark = true;
        });

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Failed);
        fakes.Queue.MarkAttempts.ShouldBe(1);
    }

    [Fact]
    public async Task Cancellation_PropagatesAndIsNotMarkedFailed()
    {
        var (handler, fakes) = Build(f => f.FailAt = FailAt.Cancel);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token));

        fakes.Queue.Marks.ShouldBeEmpty();
        fakes.Queue.Sets.ShouldBeEmpty();
    }

    [Fact]
    public async Task CancellationDuringTheDatabaseWrite_DeletesTheOrphanFile_AndPropagates()
    {
        var (handler, fakes) = Build(f => f.FailAt = FailAt.SetImageCancelled);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token));

        fakes.Store.Deleted.ShouldBe([fakes.Store.Puts.ShouldHaveSingleItem().Key]);
        fakes.Queue.Marks.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASaidNoMatchWithNullPhoto_IsNeverAFailure()
    {
        var (handler, _) = Build(f => f.FailAt = FailAt.Download);

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, null), Token);

        outcome.ShouldBe(BackfillOutcome.NoMatch);
    }

    [Theory]
    [InlineData("wikimedia-4242")]
    [InlineData("pixabay-9")]
    public async Task AThrottledSearchSourcePhoto_RethrowsTheThrottle_AndLeavesTheRecipeUnmarked(string slug)
    {
        var (handler, fakes) = Build(f => f.FailAt = FailAt.Throttle);

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo with { Slug = slug }), Token));

        ex.RetryAfter.ShouldBe(TimeSpan.FromMinutes(7));
        fakes.Queue.Marks.ShouldBeEmpty("the recipe stays undecided so the worker can try it later");
        fakes.Queue.MarkAttempts.ShouldBe(0);
        fakes.Queue.Sets.ShouldBeEmpty();
        fakes.Store.Puts.ShouldBeEmpty();
        fakes.Store.Deleted.ShouldBeEmpty("no file was stored, so there is nothing to clean up");
    }

    [Fact]
    public async Task AThrottledFoodiesFeedPhoto_IsFailedAndMarked_NotRethrown()
    {
        var (handler, fakes) = Build(f => f.FailAt = FailAt.Throttle);

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo), Token);

        outcome.ShouldBe(BackfillOutcome.Failed);
        var mark = fakes.Queue.Marks.ShouldHaveSingleItem();
        mark.RecipeId.ShouldBe(RecipeId);
        mark.Status.ShouldBe(RecipeImageSearchStatus.Failed);
        fakes.Queue.Sets.ShouldBeEmpty();
    }

    [Fact]
    public async Task AThrottledPhotoWithNoPrefix_IsFailedAndMarked_NotRethrown()
    {
        // A slug that names no search source is a FoodiesFeed photo, whatever the exception says.
        var (handler, fakes) = Build(f => f.FailAt = FailAt.Throttle);

        var outcome = await handler.HandleAsync(new BackfillRecipeImageCommand(RecipeId, Photo with { Slug = "wikimediafoo-1" }), Token);

        outcome.ShouldBe(BackfillOutcome.Failed);
        fakes.Queue.Marks.ShouldHaveSingleItem().Status.ShouldBe(RecipeImageSearchStatus.Failed);
    }

    public enum FailAt
    {
        None,
        Throttle,
        Download,
        Processor,
        ProcessorRefuses,
        Put,
        SetImage,
        SetImageCancelled,
        Cancel,
    }

    private sealed class Fakes
    {
        public static readonly byte[] ProcessedBytes = [0x52, 0x49, 0x46, 0x46, 1, 2, 3];

        public FailAt FailAt { get; set; }

        public bool FailMark { get; set; }

        public List<string> Events { get; } = [];

        public int Calls => Downloader.Calls;

        public FakeDownloader Downloader { get; }

        public FakeProcessor Processor { get; }

        public FakeStore Store { get; }

        public FakeQueue Queue { get; }

        public Fakes()
        {
            Downloader = new FakeDownloader(this);
            Processor = new FakeProcessor(this);
            Store = new FakeStore(this);
            Queue = new FakeQueue(this);
        }

        public sealed class FakeDownloader(Fakes owner) : IPhotoDownloader
        {
            public int Calls { get; private set; }

            public Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken)
            {
                Calls++;
                owner.Events.Add("download");
                if (owner.FailAt == FailAt.Throttle)
                {
                    throw new PhotoSourceThrottledException("The image host answered 429 Too Many Requests.", TimeSpan.FromMinutes(7));
                }

                if (owner.FailAt == FailAt.Download)
                {
                    throw new PhotoDownloadException("The image is not an image.");
                }

                if (owner.FailAt == FailAt.Cancel)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                Stream stream = new MemoryStream([1, 2, 3]);
                return Task.FromResult(stream);
            }
        }

        public sealed class FakeProcessor(Fakes owner) : IImageProcessor
        {
            public Task<ImageProcessingResult> ProcessAvatarAsync(Stream upload, CancellationToken cancellationToken) =>
                throw new NotSupportedException("Not used by the backfill.");

            public Task<ImageProcessingResult> ProcessRecipePhotoAsync(Stream download, CancellationToken cancellationToken)
            {
                owner.Events.Add("process");
                if (owner.FailAt == FailAt.Processor)
                {
                    throw new InvalidDataException("Corrupt image.");
                }

                if (owner.FailAt == FailAt.ProcessorRefuses)
                {
                    return Task.FromResult(ImageProcessingResult.Rejected(ImageRejection.Invalid));
                }

                return Task.FromResult(ImageProcessingResult.Accepted(ProcessedBytes, "image/webp", "webp"));
            }
        }

        public sealed record Put(string Key, byte[] Content, string ContentType)
        {
            public int Length => Content.Length;
        }

        public sealed class FakeStore(Fakes owner) : IImageStore
        {
            public List<Put> Puts { get; } = [];

            public List<string> Deleted { get; } = [];

            public Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
            {
                owner.Events.Add("put");
                if (owner.FailAt == FailAt.Put)
                {
                    throw new IOException("Disk full.");
                }

                Puts.Add(new Put(key, content.ToArray(), contentType));
                return Task.CompletedTask;
            }

            public Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken) => Task.FromResult<StoredImage?>(null);

            public Task DeleteAsync(string key, CancellationToken cancellationToken)
            {
                owner.Events.Add("delete");
                Deleted.Add(key);
                return Task.CompletedTask;
            }
        }

        public sealed record Set(Guid RecipeId, string ImageKey, string Attribution, string SourceUrl);

        public sealed record Mark(Guid RecipeId, RecipeImageSearchStatus Status);

        public sealed class FakeQueue(Fakes owner) : IRecipeImageQueue
        {
            public string? PreviousKey { get; set; }

            public List<Set> Sets { get; } = [];

            public List<Mark> Marks { get; } = [];

            public int MarkAttempts { get; private set; }

            public Task<IReadOnlyList<PendingRecipeImage>> GetPendingAsync(int take, DateTimeOffset retryBefore, CancellationToken cancellationToken) =>
                throw new NotSupportedException("Not used by the handler.");

            public bool NotApplied { get; set; }

            public Task<RecipeImageSwap> SetImageAsync(Guid recipeId, string imageKey, string attribution, string sourceUrl, DateTimeOffset at, CancellationToken cancellationToken)
            {
                owner.Events.Add("set");
                if (owner.FailAt == FailAt.SetImage)
                {
                    throw new InvalidOperationException("The database is unavailable.");
                }

                if (owner.FailAt == FailAt.SetImageCancelled)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                if (NotApplied)
                {
                    return Task.FromResult(RecipeImageSwap.NotApplied);
                }

                Sets.Add(new Set(recipeId, imageKey, attribution, sourceUrl));
                return Task.FromResult(RecipeImageSwap.AppliedOver(PreviousKey));
            }

            public Task MarkAsync(Guid recipeId, RecipeImageSearchStatus status, DateTimeOffset at, CancellationToken cancellationToken)
            {
                MarkAttempts++;
                if (owner.FailMark)
                {
                    throw new InvalidOperationException("The database is unavailable.");
                }

                Marks.Add(new Mark(recipeId, status));
                return Task.CompletedTask;
            }
        }
    }
}
