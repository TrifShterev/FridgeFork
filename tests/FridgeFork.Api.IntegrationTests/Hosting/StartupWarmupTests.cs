using System.Net;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Suggestions.Local;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary><c>StartupWarmup</c>: the three caches load side by side; readiness follows the catalogue index. No database.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class StartupWarmupTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Gates
    {
        public TaskCompletionSource Catalogue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CommentsRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource RatingsTried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class GatedCatalogue(Gates gates) : ICatalogueReader
    {
        public async Task<CatalogueSnapshot> ReadAllAsync(CancellationToken cancellationToken)
        {
            await gates.Catalogue.Task.WaitAsync(cancellationToken);
            return GuestCatalogue.Snapshot();
        }

        public Task<CatalogueSnapshot> ReadRecipesAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            Task.FromResult(GuestCatalogue.Snapshot());
    }

    private sealed class Comments(Gates gates) : IRecipeCommentCountReader
    {
        public Task<IReadOnlyDictionary<Guid, int>> GetAllCountsAsync(CancellationToken cancellationToken)
        {
            gates.CommentsRead.TrySetResult();
            return Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [GuestCatalogue.SoupId] = 2 });
        }

        public Task<int> GetCountAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private sealed class BrokenRatings(Gates gates) : IRecipeRatingStore
    {
        public Task<IReadOnlyDictionary<Guid, RatingTotals>> GetAllTotalsAsync(CancellationToken cancellationToken)
        {
            gates.RatingsTried.TrySetResult();
            throw new InvalidOperationException("ratings are down");
        }

        public Task UpsertAsync(Guid userId, Guid recipeId, byte stars, DateTime nowUtc, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> DeleteAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<byte?> GetMineAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => Task.FromResult<byte?>(null);
        public Task<RatingTotals> GetTotalsAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(RatingTotals.None);
    }

    [Fact]
    public async Task OneFailingCacheDoesNotBlockTheOthers_AndReadinessIs503UntilTheIndexLoads()
    {
        var gates = new Gates();
        using var factory = new TestingApiFactory().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(gates);
            services.RemoveAll<ICatalogueReader>();
            services.AddScoped<ICatalogueReader, GatedCatalogue>();
            services.RemoveAll<IRecipeCommentCountReader>();
            services.AddScoped<IRecipeCommentCountReader, Comments>();
            services.RemoveAll<IRecipeRatingStore>();
            services.AddScoped<IRecipeRatingStore, BrokenRatings>();
            services.RemoveOwnHostedServices(keep: "StartupWarmup");
        }));
        using var client = factory.CreateClient();

        await Task.WhenAll(gates.CommentsRead.Task, gates.RatingsTried.Task).WaitAsync(TimeSpan.FromSeconds(30), Token);
        using (var notReady = await client.GetAsync("/health/ready", Token))
        using (var alive = await client.GetAsync("/health", Token))
        {
            notReady.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            alive.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        gates.Catalogue.SetResult();

        await UntilAsync(async () =>
        {
            using var ready = await client.GetAsync("/health/ready", Token);
            return ready.StatusCode == HttpStatusCode.OK;
        });
        var comments = factory.Services.GetRequiredService<RecipeCommentCountCache>();
        await UntilAsync(() => Task.FromResult(comments.IsLoaded));
        comments.Get(GuestCatalogue.SoupId).ShouldBe(2);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            (DateTime.UtcNow < deadline).ShouldBeTrue("the condition was not met in time");
            await Task.Delay(20, Token);
        }
    }
}
