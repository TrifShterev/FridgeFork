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
/// The worker's run ends and its sleep, with fakes only: no database, no network, no Docker (this class is not in the
/// Database collection). A recording <see cref="TimeProvider"/> captures each sleep and ends the loop after a set number
/// of sleeps, so the test is deterministic and never waits in real time. The worker is internal to FridgeFork.Api; the
/// Api grants this assembly InternalsVisibleTo.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class RecipeImageWorkerRunTests
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Idle = TimeSpan.FromHours(1);

    /// <summary>The pending recipes in the queue; decided ones leave the list (as the real NoMatch / Matched status does).</summary>
    private sealed class FakeQueue(IEnumerable<Guid> pending) : IRecipeImageQueue
    {
        private readonly List<Guid> _pending = [.. pending];
        private readonly HashSet<Guid> _decided = [];

        public Task<IReadOnlyList<PendingRecipeImage>> GetPendingAsync(int take, DateTimeOffset retryBefore, CancellationToken cancellationToken)
        {
            IReadOnlyList<PendingRecipeImage> rows = _pending
                .Where(id => !_decided.Contains(id))
                .Take(take)
                .Select(id => new PendingRecipeImage(id, "Pizza", null))
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<RecipeImageSwap> SetImageAsync(Guid recipeId, string imageKey, string attribution, string sourceUrl, DateTimeOffset at, CancellationToken cancellationToken) =>
            throw new NotSupportedException("No photo is picked in these scenarios.");

        public Task MarkAsync(Guid recipeId, RecipeImageSearchStatus status, DateTimeOffset at, CancellationToken cancellationToken)
        {
            _decided.Add(recipeId);
            return Task.CompletedTask;
        }
    }

    /// <summary>Answers each batch with <paramref name="answer"/>.</summary>
    private sealed class FakePicker(Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> answer) : IRecipePhotoPicker
    {
        public Task<IReadOnlyList<PhotoPick>> PickAsync(IReadOnlyList<PhotoPickRequest> batch, CancellationToken cancellationToken = default) =>
            Task.FromResult(answer(batch));
    }

    /// <summary>One photo whose title matches the recipe title "Pizza", so every recipe reaches the picker.</summary>
    private sealed class OnePhotoSource : IPhotoCatalogSource
    {
        public async IAsyncEnumerable<StockPhoto> StreamPhotosAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return new StockPhoto(
                "pizza-one",
                "pizza one",
                new Uri("https://www.foodiesfeed.com/free-food-photo/pizza-one"),
                new Uri("https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/pizza.jpg"));
        }
    }

    /// <summary>
    /// Records every sleep the worker asks for. The first <c>stopAfter - 1</c> sleeps end at once; the last one cancels the
    /// worker's token, so the loop ends there.
    /// </summary>
    private sealed class SleepRecorder(int stopAfter, CancellationTokenSource stop) : TimeProvider
    {
        public List<TimeSpan> Sleeps { get; } = [];

        /// <summary>Set when the last sleep was recorded (the worker has reached its stop point).</summary>
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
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

    private static readonly Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> NoMatchForAll =
        batch => batch.Select(r => new PhotoPick(r.RecipeRef, null)).ToList();

    private static readonly Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> UndecidedForAll =
        _ => [];

    /// <summary>Runs the worker until <paramref name="stopAfter"/> sleeps happened; returns the sleeps.</summary>
    private static async Task<IReadOnlyList<TimeSpan>> RunAsync(
        CancellationToken testToken,
        IEnumerable<Guid> pending,
        Func<IReadOnlyList<PhotoPickRequest>, IReadOnlyList<PhotoPick>> picker,
        int maxRecipesPerRun,
        int stopAfter)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var clock = new SleepRecorder(stopAfter, stop);
        var options = new RecipeImageOptions
        {
            Enabled = true,
            BatchSize = 20,
            ThrottleDelay = TimeSpan.Zero,
            MaxRecipesPerRun = maxRecipesPerRun,
        };
        options.FoodiesFeed.AllowedImageHosts = ["pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev"];

        var services = new ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IOptions<RecipeImageOptions>>(Options.Create(options));
        services.AddSingleton(options);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IRecipeImageQueue>(new FakeQueue(pending));
        services.AddSingleton<IRecipePhotoPicker>(new FakePicker(picker));
        services.AddSingleton<IPhotoCatalogSource>(new OnePhotoSource());
        services.AddSingleton<IPhotoDownloader>(new ThrowingDownloader());
        services.AddSingleton<IImageProcessor>(new ThrowingProcessor());
        services.AddSingleton<IImageStore>(new ThrowingStore());
        services.AddSingleton<PhotoCatalogCache>();
        services.AddScoped<BackfillRecipeImageHandler>();

        await using var provider = services.BuildServiceProvider();
        var worker = new RecipeImageBackfillWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IServiceProviderIsService>(),
            provider.GetRequiredService<PhotoCatalogCache>(),
            Options.Create(options),
            clock,
            NullLogger<RecipeImageBackfillWorker>.Instance);

        await worker.StartAsync(stop.Token);
        // Wait until the worker has asked for its last sleep, then let it finish (bounded, so a broken run fails instead of hanging).
        await clock.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(20), testToken);
        await worker.StopAsync(CancellationToken.None);
        return clock.Sleeps;
    }

    private static IEnumerable<Guid> Ids(int count) => Enumerable.Range(1, count).Select(i => new Guid(i, 0, 0, new byte[8]));

    [Fact(Timeout = 30_000)]
    public async Task CapReachedWithWorkLeft_SleepsTheRunCooldown()
    {
        var sleeps = await RunAsync(TestContext.Current.CancellationToken, Ids(5), NoMatchForAll, maxRecipesPerRun: 2, stopAfter: 1);

        sleeps.ShouldBe([Cooldown]);
    }

    [Fact(Timeout = 30_000)]
    public async Task EmptyQueue_SleepsTheIdleInterval()
    {
        var sleeps = await RunAsync(TestContext.Current.CancellationToken, [], NoMatchForAll, maxRecipesPerRun: 10, stopAfter: 1);

        sleeps.ShouldBe([Idle]);
    }

    [Fact(Timeout = 30_000)]
    public async Task OnlyUndecidedRecipes_SleepTheIdleInterval_NotTheCooldown()
    {
        // The picker skips every recipe: they are undecided, so they do not count as work left.
        var sleeps = await RunAsync(TestContext.Current.CancellationToken, Ids(2), UndecidedForAll, maxRecipesPerRun: 10, stopAfter: 1);

        sleeps.ShouldBe([Idle]);
    }

    [Fact(Timeout = 30_000)]
    public async Task DrainedBelowTheCap_SleepsTheIdleInterval()
    {
        var sleeps = await RunAsync(TestContext.Current.CancellationToken, Ids(3), NoMatchForAll, maxRecipesPerRun: 10, stopAfter: 1);

        sleeps.ShouldBe([Idle]);
    }

    [Fact(Timeout = 30_000)]
    public async Task CapThenEmpty_SleepsTheCooldownThenTheIdleInterval()
    {
        // Two recipes and a cap of two: the first run stops at the cap; the next run finds the queue empty.
        var sleeps = await RunAsync(TestContext.Current.CancellationToken, Ids(2), NoMatchForAll, maxRecipesPerRun: 2, stopAfter: 2);

        sleeps.ShouldBe([Cooldown, Idle]);
    }

    private sealed class ThrowingDownloader : IPhotoDownloader
    {
        public Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException("No photo is downloaded in these scenarios.");
    }

    private sealed class ThrowingProcessor : IImageProcessor
    {
        public Task<ImageProcessingResult> ProcessAvatarAsync(Stream upload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ImageProcessingResult> ProcessRecipePhotoAsync(Stream download, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ThrowingStore : IImageStore
    {
        public Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
