using FridgeFork.Api.RecipeImages;
using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.IntegrationTests.RecipeImages;

/// <summary>
/// The worker with two photo search sources at once (scripted fakes named "pixabay" and "wikimedia"): both are asked, the
/// merge order of their hits (shortlist, then each source's rank in turns, deduplicated, capped at 10), the core query of
/// each source, the undecided and paused cases, and the download budget of each source. Fakes only: no database, no network,
/// no Docker, no real time (a scripted clock records each sleep and ends the loop).
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class RecipeImageWorkerTwoSourcesTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string Title = "Stuffed Mushrooms with Fillet and Processed Cheese";
    private static readonly TimeSpan Idle = TimeSpan.FromHours(1);

    /// <summary>A search source answered by a script: each call gets its number (1-based), the query and the cap.</summary>
    private sealed class ScriptedSource(string name, Func<int, string, IReadOnlyList<StockPhoto>> answer) : IPhotoSearchSource
    {
        public string Name => name;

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

    /// <summary>Records every download attempt; <paramref name="throttle"/> answers a 429 with its wait for the URLs it names.</summary>
    private sealed class CountingDownloader(Func<Uri, TimeSpan?>? throttle = null) : IPhotoDownloader
    {
        public List<Uri> Downloads { get; } = [];

        public Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken)
        {
            Downloads.Add(imageUrl);
            if (throttle?.Invoke(imageUrl) is { } wait)
            {
                throw new PhotoSourceThrottledException("The image host answered 429 Too Many Requests.", wait);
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

        public IReadOnlyList<ScriptedSource> Sources { get; init; } = [];

        /// <summary>The configured <c>RecipeImages:Search:Order</c>; the default order is pixabay, then wikimedia.</summary>
        public string[] Order { get; init; } = ["pixabay", "wikimedia"];

        public Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> Picker { get; init; } = batch => batch.Select(r => new PhotoPick(r.RecipeRef, null)).ToList();

        public int StopAfterSleeps { get; init; } = 1;

        public int PixabayCap { get; init; } = 1500;

        public int WikimediaCap { get; init; } = 2000;

        public int ShortlistSize { get; init; } = 5;

        /// <summary>The image host's 429 wait for a download URL (null: the download succeeds).</summary>
        public Func<Uri, TimeSpan?>? Throttle { get; init; }
    }

    private sealed record Run(
        IReadOnlyList<TimeSpan> Sleeps,
        ScenarioQueue Queue,
        ScenarioPicker Picker,
        CountingDownloader Downloader,
        PhotoSourceBudget Budget);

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
                Enabled = setup.Sources.Count > 0,
                PerSourceMax = 5,
                MinScore = 0.35,
                Order = setup.Order,
                Pixabay = new PixabayOptions
                {
                    ApiKey = "test-key",
                    MaxDownloadsPerDay = setup.PixabayCap,
                    AllowedImageHosts = ["cdn.pixabay.com"],
                },
                Wikimedia = new WikimediaOptions
                {
                    Enabled = true,
                    MaxDownloadsPerDay = setup.WikimediaCap,
                    AllowedImageHosts = ["upload.wikimedia.org"],
                },
            },
        };
        options.FoodiesFeed.AllowedImageHosts = [FoodiesHost];

        var queue = new ScenarioQueue(setup.Recipes);
        var picker = new ScenarioPicker(setup.Picker);
        var downloader = new CountingDownloader(setup.Throttle);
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
        foreach (var source in setup.Sources)
        {
            services.AddSingleton<IPhotoSearchSource>(source);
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
        return new Run(clock.Sleeps, queue, picker, downloader, budget);
    }

    /// <summary>A photo with a title that holds the recipe's word, so it scores 1 against "Pizza".</summary>
    private static StockPhoto Photo(string slug, string title) => new(
        slug,
        title,
        new Uri("https://example.test/page/" + slug),
        new Uri("https://example.test/image/" + slug + ".jpg"));

    private static StockPhoto P(int n, string? title = null) => Photo("pixabay-" + n, title ?? "pizza pixabay " + n);

    private static StockPhoto W(int n, string? title = null) => Photo("wikimedia-" + n, title ?? "pizza wikimedia " + n);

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
    public async Task BothSourcesAreAsked_EvenWhenTheFirstAlreadyReturnedFiveOrMore()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1), P(2), P(3), P(4), P(5), P(6)]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1), W(2)]);

        var run = await RunAsync(new Setup { Sources = [pixabay, wikimedia] });

        pixabay.Queries.ShouldBe(["Pizza"]);
        wikimedia.Queries.ShouldBe(["Pizza"]);
        var slugs = SlugsSeen(run.Picker);
        slugs.Count(s => s.StartsWith("pixabay-", StringComparison.Ordinal)).ShouldBe(5, "the first source keeps at most PerSourceMax");
        slugs.ShouldContain("wikimedia-1");
        slugs.ShouldContain("wikimedia-2");
    }

    [Fact]
    public async Task TheMerge_IsTheShortlistThenEachSourceByRankInTurns_DedupedAndCappedAtTen()
    {
        var catalogue = new[] { Catalogued(1), Catalogued(2) };
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1), P(2), P(3), P(4), P(5), P(6)]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1), W(2), W(3), W(4), W(5), W(6)]);

        var run = await RunAsync(new Setup
        {
            Catalogue = catalogue,
            Sources = [pixabay, wikimedia],
            Order = ["wikimedia", "pixabay"],
            ShortlistSize = 6,
        });

        SlugsSeen(run.Picker).ShouldBe(
        [
            "pizza-1", "pizza-2",
            "wikimedia-1", "pixabay-1",
            "wikimedia-2", "pixabay-2",
            "wikimedia-3", "pixabay-3",
            "wikimedia-4", "pixabay-4",
        ]);
    }

    [Fact]
    public async Task ASlugAlreadyListed_IsNotListedAgain_EvenFromAnotherSource()
    {
        var catalogue = new[] { Catalogued(1), Catalogued(2) };
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1), W(2)]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [Photo("pizza-1", "pizza photo 1"), W(2)]);

        var run = await RunAsync(new Setup { Catalogue = catalogue, Sources = [pixabay, wikimedia] });

        SlugsSeen(run.Picker).ShouldBe(["pizza-1", "pizza-2", "pixabay-1", "wikimedia-2"]);
    }

    [Fact]
    public async Task EachSource_RunsItsOwnCoreQuery()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => []);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => []);

        var run = await RunAsync(new Setup
        {
            Recipes = [(Guid.Parse("00000000-0000-0000-0000-00000000000a"), Title)],
            Sources = [pixabay, wikimedia],
        });

        pixabay.Queries.ShouldBe([Title, "Stuffed Mushrooms"]);
        wikimedia.Queries.ShouldBe([Title, "Stuffed Mushrooms"]);
        run.Queue.Marks.ShouldHaveSingleItem().Status.ShouldBe(RecipeImageSearchStatus.NoMatch);
    }

    [Fact]
    public async Task ANoMatch_WhileTheSecondSourceIsThrottled_StaysUndecided_AndIsNeverMarked()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => []);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => throw new PhotoSourceThrottledException("throttled", TimeSpan.FromMinutes(10)));

        var run = await RunAsync(new Setup { Sources = [pixabay, wikimedia] });

        run.Queue.Marks.ShouldBeEmpty();
        run.Picker.Seen.ShouldBeEmpty();
        pixabay.Queries.Count.ShouldBe(1);
        wikimedia.Queries.Count.ShouldBe(1, "a paused source is not asked again in this run");
        run.Sleeps.ShouldBe([Idle]);
    }

    [Fact]
    public async Task AThrottledFirstSource_DoesNotStopTheSecond_WhichStillFillsTheRecipe()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => throw new PhotoSourceThrottledException("throttled", TimeSpan.FromMinutes(10)));
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [pixabay, wikimedia],
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "wikimedia-1")).ToList(),
        });

        run.Queue.Sets.ShouldHaveSingleItem();
        run.Budget.UsedToday("wikimedia").ShouldBe(1);
        run.Budget.UsedToday("pixabay").ShouldBe(0);
        pixabay.Queries.Count.ShouldBe(1);
        run.Sleeps.ShouldBe([Idle]);
    }

    [Theory]
    [InlineData("pixabay-1", "pixabay", "wikimedia")]
    [InlineData("wikimedia-1", "wikimedia", "pixabay")]
    public async Task ADownload_IsCountedAgainstOnlyTheSourceThatPickedIt(string pick, string source, string other)
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1, "pizza one")]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [pixabay, wikimedia],
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, pick)).ToList(),
        });

        run.Downloader.Downloads.ShouldHaveSingleItem();
        run.Budget.UsedToday(source).ShouldBe(1);
        run.Budget.UsedToday(other).ShouldBe(0);
    }

    [Fact]
    public async Task AWikimediaPick_WaitsWhenTheWikimediaDailyCapIsFull()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => []);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [pixabay, wikimedia],
            WikimediaCap = 0,
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "wikimedia-1")).ToList(),
        });

        run.Downloader.Downloads.ShouldBeEmpty();
        run.Queue.Sets.ShouldBeEmpty();
        run.Queue.Marks.ShouldBeEmpty();
        run.Budget.UsedToday("wikimedia").ShouldBe(0);
        run.Sleeps.ShouldBe([Idle]);
    }

    [Fact]
    public async Task AFullWikimediaCap_DoesNotStopAPixabayPick()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1, "pizza one")]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [pixabay, wikimedia],
            WikimediaCap = 0,
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "pixabay-1")).ToList(),
        });

        run.Queue.Sets.ShouldHaveSingleItem();
        run.Budget.UsedToday("pixabay").ShouldBe(1);
    }

    private static Guid RecipeN(int n) => Guid.Parse($"00000000-0000-0000-0000-00000000000{n}");

    /// <summary>The image host throttles every wikimedia file (its image URL names one) and no other.</summary>
    private static Func<Uri, TimeSpan?> ThrottleWikimedia(TimeSpan wait) =>
        uri => uri.AbsolutePath.Contains("wikimedia-", StringComparison.Ordinal) ? wait : null;

    [Fact]
    public async Task AThrottledWikimediaDownload_LeavesTheRecipeUndecided_AndIsNeitherMarkedNorCounted()
    {
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [wikimedia],
            Order = ["wikimedia"],
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "wikimedia-1")).ToList(),
            Throttle = ThrottleWikimedia(TimeSpan.FromMinutes(10)),
        });

        run.Downloader.Downloads.ShouldHaveSingleItem().AbsolutePath.ShouldBe("/image/wikimedia-1.jpg");
        run.Queue.Marks.ShouldBeEmpty("a 429 from the image host is not the recipe's fault: no NoMatch, no Failed");
        run.Queue.Sets.ShouldBeEmpty();
        run.Budget.UsedToday("wikimedia").ShouldBe(0, "a throttled download is not counted against the daily cap");
    }

    [Fact]
    public async Task AThrottledWikimediaDownload_PausesTheSource_AndTheRunSleepsForRetryAfter()
    {
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [wikimedia],
            Order = ["wikimedia"],
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "wikimedia-1")).ToList(),
            Throttle = ThrottleWikimedia(TimeSpan.FromMinutes(10)),
        });

        // The only source is paused, so the run ends and sleeps until it resumes: no crash, no busy loop.
        run.Sleeps.ShouldBe([TimeSpan.FromMinutes(10)]);
        wikimedia.Queries.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(600, 10)]
    [InlineData(7200, 60)]
    public async Task TheSleepAfterAThrottle_FollowsRetryAfter_BetweenOneMinuteAndTheIdleInterval(int retryAfterSeconds, int expectedMinutes)
    {
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one")]);

        var run = await RunAsync(new Setup
        {
            Sources = [wikimedia],
            Order = ["wikimedia"],
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, "wikimedia-1")).ToList(),
            Throttle = ThrottleWikimedia(TimeSpan.FromSeconds(retryAfterSeconds)),
        });

        // 30 s is raised to the one-minute floor; 2 h is capped at the one-hour idle interval.
        run.Sleeps.ShouldBe([TimeSpan.FromMinutes(expectedMinutes)]);
    }

    [Fact]
    public async Task AfterAWikimediaThrottle_ASecondWikimediaPickInTheBatch_IsNotDownloaded_ButAPixabayPickIs()
    {
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1, "pizza one")]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1, "pizza one"), W(2, "pizza two")]);
        var picks = new Dictionary<string, string>
        {
            [RecipeN(1).ToString("D")] = "wikimedia-1",
            [RecipeN(2).ToString("D")] = "wikimedia-2",
            [RecipeN(3).ToString("D")] = "pixabay-1",
        };

        var run = await RunAsync(new Setup
        {
            Recipes = [(RecipeN(1), "Pizza"), (RecipeN(2), "Pizza"), (RecipeN(3), "Pizza")],
            Sources = [pixabay, wikimedia],
            Picker = batch => batch.Select(r => new PhotoPick(r.RecipeRef, picks[r.RecipeRef])).ToList(),
            Throttle = ThrottleWikimedia(TimeSpan.FromMinutes(10)),
        });

        // The first wikimedia pick is refused and pauses the source; the second is left alone (never downloaded); the pixabay
        // pick still goes through.
        run.Downloader.Downloads.Select(u => u.AbsolutePath).ShouldBe(["/image/wikimedia-1.jpg", "/image/pixabay-1.jpg"]);
        run.Queue.Sets.ShouldHaveSingleItem().ShouldBe(RecipeN(3));
        run.Queue.Marks.ShouldBeEmpty("the two wikimedia recipes stay undecided, the pixabay one is stored");
        run.Budget.UsedToday("wikimedia").ShouldBe(0);
        run.Budget.UsedToday("pixabay").ShouldBe(1);
    }

    [Fact]
    public async Task NoSearchIsMade_WhenTheShortlistAlreadyFillsTheCap()
    {
        var catalogue = Enumerable.Range(1, PhotoPickLimits.MaxCandidates).Select(Catalogued).ToList();
        var pixabay = new ScriptedSource("pixabay", (_, _) => [P(1)]);
        var wikimedia = new ScriptedSource("wikimedia", (_, _) => [W(1)]);

        var run = await RunAsync(new Setup
        {
            Catalogue = catalogue,
            ShortlistSize = PhotoPickLimits.MaxCandidates,
            Sources = [pixabay, wikimedia],
        });

        pixabay.Queries.ShouldBeEmpty();
        wikimedia.Queries.ShouldBeEmpty();
        SlugsSeen(run.Picker).Count.ShouldBe(PhotoPickLimits.MaxCandidates);
    }
}
