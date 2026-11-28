using FridgeFork.Api.RecipeImages;
using FridgeFork.Domain.Recipes;
using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Translation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.IntegrationTests.RecipeImages;

/// <summary>
/// The worker with a photo search source (Pixabay's role, a scripted fake named "pixabay"): the candidates it merges, the
/// queries it sends, the throttle waits and pauses, the daily download cap and the decisions it leaves undecided. Fakes
/// only: no database, no network, no Docker, no real time (a scripted clock records each sleep and ends the loop).
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class RecipeImageWorkerSearchTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string Title = "Stuffed Mushrooms with Fillet and Processed Cheese";
    private static readonly TimeSpan Idle = TimeSpan.FromHours(1);

    /// <summary>A search source answered by a script: each call gets its number (1-based), the query and the cap.</summary>
    private sealed class ScriptedSource(Func<int, string, IReadOnlyList<StockPhoto>> answer) : IPhotoSearchSource
    {
        public string Name => "pixabay";

        public List<string> Queries { get; } = [];

        public Task<IReadOnlyList<StockPhoto>> SearchAsync(string query, int max, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(answer(Queries.Count, query));
        }
    }

    /// <summary>The recipes waiting for a photo; a decided one (matched, no match, failed) leaves the list.</summary>
    private sealed class ScenarioQueue(IEnumerable<(Guid Id, string Title)> recipes) : IRecipeImageQueue
    {
        private readonly List<(Guid Id, string Title)> _recipes = [.. recipes];
        private readonly HashSet<Guid> _decided = [];

        public List<(Guid RecipeId, RecipeImageSearchStatus Status)> Marks { get; } = [];

        public List<Guid> Sets { get; } = [];

        public Task<IReadOnlyList<PendingRecipeImage>> GetPendingAsync(int take, DateTimeOffset retryBefore, CancellationToken cancellationToken)
        {
            IReadOnlyList<PendingRecipeImage> rows = _recipes
                .Where(r => !_decided.Contains(r.Id))
                .Take(take)
                .Select(r => new PendingRecipeImage(r.Id, r.Title, null))
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<RecipeImageSwap> SetImageAsync(Guid recipeId, string imageKey, string attribution, string sourceUrl, DateTimeOffset at, CancellationToken cancellationToken)
        {
            Sets.Add(recipeId);
            _decided.Add(recipeId);
            return Task.FromResult(RecipeImageSwap.AppliedOver(null));
        }

        public Task MarkAsync(Guid recipeId, RecipeImageSearchStatus status, DateTimeOffset at, CancellationToken cancellationToken)
        {
            Marks.Add((recipeId, status));
            _decided.Add(recipeId);
            return Task.CompletedTask;
        }
    }

    /// <summary>Picks with <paramref name="answer"/>; records each batch it was sent.</summary>
    private sealed class ScenarioPicker(Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> answer) : IRecipePhotoPicker
    {
        public List<PhotoPickRequest> Seen { get; } = [];

        public Task<IReadOnlyList<PhotoPick>> PickAsync(IReadOnlyList<PhotoPickRequest> batch, CancellationToken cancellationToken = default)
        {
            Seen.AddRange(batch);
            return Task.FromResult(answer(batch));
        }
    }

    private sealed class Catalogue(IReadOnlyList<StockPhoto> photos) : IPhotoCatalogSource
    {
        public async IAsyncEnumerable<StockPhoto> StreamPhotosAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var photo in photos)
            {
                yield return photo;
            }
        }
    }

    private sealed class CountingDownloader : IPhotoDownloader
    {
        public bool Fail { get; set; }

        public List<Uri> Downloads { get; } = [];

        public Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken)
        {
            Downloads.Add(imageUrl);
            if (Fail)
            {
                throw new PhotoDownloadException("The image is not an image.");
            }

            Stream stream = new MemoryStream([1, 2, 3]);
            return Task.FromResult(stream);
        }
    }

    private sealed class AcceptingProcessor : IImageProcessor
    {
        public Task<ImageProcessingResult> ProcessAvatarAsync(Stream upload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ImageProcessingResult> ProcessRecipePhotoAsync(Stream download, CancellationToken cancellationToken) =>
            Task.FromResult(ImageProcessingResult.Accepted([9, 9, 9], "image/webp", "webp"));
    }

    private sealed class KeepingStore : IImageStore
    {
        public Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken) => Task.FromResult<StoredImage?>(null);

        public Task DeleteAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// Records every sleep of the worker (a zero sleep is not recorded, it only runs its callback). The sleep that reaches
    /// <c>stopAfter</c> cancels the worker's token, so the loop ends there.
    /// </summary>
    private sealed class ScenarioClock(int stopAfter, CancellationTokenSource stop) : TimeProvider
    {
        /// <summary>Fixed, so every pause ends exactly its wait later (10:00 UTC: 14 h to the next UTC midnight).</summary>
        private static readonly DateTimeOffset Now = new(2026, 11, 11, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public List<TimeSpan> Sleeps { get; } = [];

        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == TimeSpan.Zero)
            {
                callback(state);
                return new InertTimer();
            }

            Sleeps.Add(dueTime);
            if (Sleeps.Count >= stopAfter)
            {
                stop.Cancel();
                Stopped.TrySetResult();
            }
            else
            {
                callback(state);
            }

            return new InertTimer();
        }

        private sealed class InertTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>What one run of the worker is set up with.</summary>
    private sealed record Setup
    {
        public IReadOnlyList<(Guid Id, string Title)> Recipes { get; init; } = [(Guid.Parse("00000000-0000-0000-0000-000000000001"), "Pizza")];

        /// <summary>One unrelated catalogue photo by default: an empty catalogue is a load failure (the worker would retry it).</summary>
        public IReadOnlyList<StockPhoto> Catalogue { get; init; } = [UnrelatedCatalogued];

        public ScriptedSource? Source { get; init; }

        public Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> Picker { get; init; } = batch => batch.Select(r => new PhotoPick(r.RecipeRef, null)).ToList();

        public int StopAfterSleeps { get; init; } = 1;

        public int DailyCap { get; init; } = 1500;

        public bool DownloadFails { get; init; }

        public int ShortlistSize { get; init; } = 5;
    }

    private sealed record Run(
        IReadOnlyList<TimeSpan> Sleeps,
        ScenarioQueue Queue,
        ScenarioPicker Picker,
        CountingDownloader Downloader,
        PhotoSourceBudget Budget,
        ScriptedSource? Source);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<Run> RunAsync(Setup setup)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var clock = new ScenarioClock(setup.StopAfterSleeps, stop);
        var options = new RecipeImageOptions
        {
            Enabled = true,
            BatchSize = 20,
            ThrottleDelay = TimeSpan.Zero,
            MaxRecipesPerRun = 500,
            ShortlistSize = setup.ShortlistSize,
            Search = new PhotoSearchOptions
            {
                Enabled = setup.Source is not null,
                PerSourceMax = 5,
                MinScore = 0.35,
                Pixabay = new PixabayOptions
                {
                    ApiKey = "test-key",
                    MaxDownloadsPerDay = setup.DailyCap,
                    AllowedImageHosts = ["cdn.pixabay.com"],
                },
            },
        };
        options.FoodiesFeed.AllowedImageHosts = [FoodiesHost];

        var queue = new ScenarioQueue(setup.Recipes);
        var picker = new ScenarioPicker(setup.Picker);
        var downloader = new CountingDownloader { Fail = setup.DownloadFails };
        var budget = new PhotoSourceBudget(options, clock);

        var services = new ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IOptions<RecipeImageOptions>>(Options.Create(options));
        services.AddSingleton(options);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IRecipeImageQueue>(queue);
        services.AddSingleton<IRecipePhotoPicker>(picker);
        services.AddSingleton<IPhotoCatalogSource>(new Catalogue(setup.Catalogue));
        services.AddSingleton<IPhotoDownloader>(downloader);
        services.AddSingleton<IImageProcessor>(new AcceptingProcessor());
        services.AddSingleton<IImageStore>(new KeepingStore());
        services.AddSingleton(budget);
        services.AddSingleton<PhotoCatalogCache>();
        services.AddScoped<BackfillRecipeImageHandler>();
        if (setup.Source is not null)
        {
            services.AddSingleton<IPhotoSearchSource>(setup.Source);
        }

        await using var provider = services.BuildServiceProvider();
        var worker = new RecipeImageBackfillWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IServiceProviderIsService>(),
            provider.GetRequiredService<PhotoCatalogCache>(),
            Options.Create(options),
            clock,
            NullLogger<RecipeImageBackfillWorker>.Instance);

        await worker.StartAsync(stop.Token);
        await clock.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
        await worker.StopAsync(CancellationToken.None);
        return new Run(clock.Sleeps, queue, picker, downloader, budget, setup.Source);
    }


    /// <summary>A photo whose title holds every word of the recipe title, so it scores 1 against it.</summary>
    private static StockPhoto FullMatch(int n, string title = Title) => new(
        "pixabay-" + n,
        title,
        new Uri("https://pixabay.com/photos/x-" + n + "/"),
        new Uri("https://cdn.pixabay.com/photo/" + n + ".jpg"),
        "jane / Pixabay");

    private static StockPhoto Unrelated(int n) => new(
        "pixabay-" + n,
        "salad leaves garden",
        new Uri("https://pixabay.com/photos/y-" + n + "/"),
        new Uri("https://cdn.pixabay.com/photo/y" + n + ".jpg"),
        "jane / Pixabay");

    /// <summary>A catalogue photo that shares no word with the test titles, so the catalogue never shortlists it.</summary>
    private static readonly StockPhoto UnrelatedCatalogued = new(
        "bowl-1",
        "white bowl",
        new Uri("https://www.foodiesfeed.com/free-food-photo/bowl-1"),
        new Uri("https://" + FoodiesHost + "/legacy/masters/bowl1.jpg"));

    private static StockPhoto Catalogued(int n) => new(
        "pizza-" + n,
        "pizza photo " + n,
        new Uri("https://www.foodiesfeed.com/free-food-photo/pizza-" + n),
        new Uri("https://" + FoodiesHost + "/legacy/masters/pizza" + n + ".jpg"));

    private static List<string> SlugsSeen(ScenarioPicker picker) =>
        picker.Seen.SelectMany(r => r.Candidates).Select(c => c.Slug).ToList();

    [Fact]
    public async Task SearchHits_AreMergedAfterTheCatalogueShortlist_DedupedBySlug_AndCappedAtTen()
    {
        var catalogue = Enumerable.Range(1, 6).Select(Catalogued).ToList();
        var source = new ScriptedSource((_, _) =>
        [
            // A slug the catalogue already has: it must not be counted twice.
            new StockPhoto("pizza-1", "pizza photo 1", new Uri("https://www.foodiesfeed.com/free-food-photo/pizza-1"), new Uri("https://" + FoodiesHost + "/legacy/masters/pizza1.jpg")),
            FullMatch(101, "pizza one"),
            FullMatch(102, "pizza two"),
            FullMatch(103, "pizza three"),
            FullMatch(104, "pizza four"),
            FullMatch(105, "pizza five"),
            FullMatch(106, "pizza six"),
        ]);

        var run = await RunAsync(new Setup
        {
            Recipes = [(Guid.Parse("00000000-0000-0000-0000-00000000000a"), "Pizza")],
            Catalogue = catalogue,
            Source = source,
            ShortlistSize = 6,
        });

        var slugs = SlugsSeen(run.Picker);
        slugs.Count.ShouldBe(PhotoPickLimits.MaxCandidates);
        slugs.Distinct(StringComparer.Ordinal).Count().ShouldBe(slugs.Count, "a slug is listed once");
        slugs.Take(6).ShouldBe(["pizza-1", "pizza-2", "pizza-3", "pizza-4", "pizza-5", "pizza-6"]);
        slugs.Skip(6).ShouldAllBe(s => s.StartsWith("pixabay-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchHitsBelowTheMinimumScore_AreDropped()
    {
        var source = new ScriptedSource((_, _) =>
        [
            new StockPhoto("pixabay-1", "salad leaves garden", new Uri("https://pixabay.com/photos/a-1/"), new Uri("https://cdn.pixabay.com/photo/a1.jpg")),
            new StockPhoto("pixabay-2", "pizza close up", new Uri("https://pixabay.com/photos/a-2/"), new Uri("https://cdn.pixabay.com/photo/a2.jpg")),
        ]);

        var run = await RunAsync(new Setup { Source = source });

        SlugsSeen(run.Picker).ShouldBe(["pixabay-2"]);
    }

    [Fact]
    public async Task TheCoreQuery_RunsOnlyWhenTheFullTitleKeptFewerThanThree()
    {
        var source = new ScriptedSource((_, _) => [FullMatch(1), FullMatch(2), FullMatch(3)]);

        var run = await RunAsync(new Setup { Recipes = [(Guid.Parse("00000000-0000-0000-0000-00000000000b"), Title)], Source = source });

        source.Queries.ShouldBe([Title]);
        run.Sleeps.ShouldBe([Idle]);
    }

    [Fact]
    public async Task TheCoreQuery_RunsWhenTheFullTitleKeptFewer()
    {
        var source = new ScriptedSource((call, _) => call == 1 ? [FullMatch(1), Unrelated(2), Unrelated(3)] : []);

        await RunAsync(new Setup { Recipes = [(Guid.Parse("00000000-0000-0000-0000-00000000000c"), Title)], Source = source });

        source.Queries.ShouldBe([Title, "Stuffed Mushrooms"]);
    }

    [Fact]
    public async Task AShortThrottle_IsWaitedOutOnce_ThenTheSearchContinues_AndTheDownloadIsCounted()
    {
        var source = new ScriptedSource((call, _) => call == 1
            ? throw new PhotoSourceThrottledException("throttled", TimeSpan.FromSeconds(30))
            : [FullMatch(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Source = source,
            StopAfterSleeps = 2,
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "pixabay-1")).ToList(),
        });

        run.Sleeps.ShouldBe([TimeSpan.FromSeconds(30), Idle]);
        source.Queries.Count.ShouldBe(2);
        run.Queue.Sets.Count.ShouldBe(1);
        run.Budget.UsedToday("pixabay").ShouldBe(1);
    }

    [Fact]
    public async Task AShortThrottleThatRepeats_PausesTheSource_AndTheRunSleepsTheOneMinuteFloor()
    {
        var source = new ScriptedSource((_, _) => throw new PhotoSourceThrottledException("throttled", TimeSpan.FromSeconds(30)));

        var run = await RunAsync(new Setup { Source = source, StopAfterSleeps = 2 });

        run.Sleeps.ShouldBe([TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)]);
        source.Queries.Count.ShouldBe(2, "the source is not asked a third time after its pause starts");
        run.Queue.Marks.ShouldBeEmpty();
    }

    [Fact]
    public async Task ALongThrottle_PausesTheSource_AndNoRecipeIsAskedUntilItResumes()
    {
        var source = new ScriptedSource((_, _) => throw new PhotoSourceThrottledException("throttled", TimeSpan.FromMinutes(10)));

        var run = await RunAsync(new Setup
        {
            Recipes =
            [
                (Guid.Parse("00000000-0000-0000-0000-00000000000d"), "Pizza"),
                (Guid.Parse("00000000-0000-0000-0000-00000000000e"), "Apple Pie"),
            ],
            Source = source,
        });

        run.Sleeps.ShouldBe([TimeSpan.FromMinutes(10)]);
        source.Queries.Count.ShouldBe(1, "the second recipe must not reach a paused source");
    }

    [Fact]
    public async Task ZeroCandidatesWithAPausedSource_StaysUndecided_AndIsNeverMarked()
    {
        var source = new ScriptedSource((_, _) => throw new PhotoSourceThrottledException("throttled", TimeSpan.FromMinutes(10)));

        var run = await RunAsync(new Setup { Source = source });

        run.Queue.Marks.ShouldBeEmpty();
        run.Sleeps.ShouldBe([TimeSpan.FromMinutes(10)]);
    }

    [Fact]
    public async Task ZeroCandidatesAfterEverySourceRan_BecomesNoMatch()
    {
        var source = new ScriptedSource((_, _) => []);

        var run = await RunAsync(new Setup { Source = source });

        run.Queue.Marks.ShouldHaveSingleItem().Status.ShouldBe(RecipeImageSearchStatus.NoMatch);
        run.Sleeps.ShouldBe([Idle]);
    }

    [Fact]
    public async Task APickerNoneWhileASourceIsPaused_StaysUndecided_AndIsNotMarked()
    {
        // The full title keeps one photo, so the core query runs; the core query is throttled for ten minutes.
        var source = new ScriptedSource((call, _) => call == 1
            ? [FullMatch(1), Unrelated(2), Unrelated(3)]
            : throw new PhotoSourceThrottledException("throttled", TimeSpan.FromMinutes(10)));

        var run = await RunAsync(new Setup
        {
            Recipes = [(Guid.Parse("00000000-0000-0000-0000-00000000000f"), Title)],
            Source = source,
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, null)).ToList(),
        });

        run.Picker.Seen.ShouldNotBeEmpty("the one candidate reaches the picker");
        run.Queue.Marks.ShouldBeEmpty();
        run.Sleeps.ShouldBe([TimeSpan.FromMinutes(10)]);
    }

    [Fact]
    public async Task AFullDownloadCap_LeavesThePickUndecided_AndDownloadsNothing()
    {
        var source = new ScriptedSource((_, _) => [FullMatch(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Source = source,
            DailyCap = 0,
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "pixabay-1")).ToList(),
        });

        run.Downloader.Downloads.ShouldBeEmpty();
        run.Queue.Marks.ShouldBeEmpty();
        run.Queue.Sets.ShouldBeEmpty();
        // Paused until the next UTC day (14 h from 10:00 UTC), so the run sleeps the idle interval (the cap).
        run.Sleeps.ShouldBe([Idle]);
    }

    [Theory]
    [InlineData(false, false, 1)] // matched: the download counts
    [InlineData(false, true, 1)]  // failed: the download was attempted, it still counts
    [InlineData(true, false, 0)]  // no match: nothing was downloaded
    public async Task ADownloadIsCounted_ForMatchedAndFailed_ButNotForNoMatch(bool pickNone, bool downloadFails, int counted)
    {
        var source = new ScriptedSource((_, _) => [FullMatch(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Source = source,
            DownloadFails = downloadFails,
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, pickNone ? null : "pixabay-1")).ToList(),
        });

        run.Budget.UsedToday("pixabay").ShouldBe(counted);
    }

    [Fact]
    public async Task AGenericSourceFailure_DoesNotCrashTheWorker_AndPausesTheSourceForFiveMinutes()
    {
        var source = new ScriptedSource((_, _) => throw new InvalidOperationException("The search service broke."));

        var run = await RunAsync(new Setup { Source = source });

        run.Sleeps.ShouldBe([TimeSpan.FromMinutes(5)]);
        source.Queries.Count.ShouldBe(1);
        run.Queue.Marks.ShouldBeEmpty();
    }

    [Fact]
    public async Task NoSearchSourceConfigured_RunsOnlyTheCatalogue_AsBefore()
    {
        var run = await RunAsync(new Setup { Recipes = [(Guid.Parse("00000000-0000-0000-0000-000000000010"), "Pizza")] });

        run.Picker.Seen.ShouldBeEmpty();
        run.Queue.Marks.ShouldHaveSingleItem().Status.ShouldBe(RecipeImageSearchStatus.NoMatch);
        run.Sleeps.ShouldBe([Idle]);
    }
}
