using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.RecipeImages;

/// <summary>
/// The photo work list and its writes against real SQL Server (Testcontainers): which recipes are pending, the retry
/// window for NoMatch and Failed, the photo columns written by SetImageAsync, and MarkAsync never overwriting a photo.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class RecipeImageQueueTests(SqlServerFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string OldKey = "recipes/0123456789abcdef0123456789abcdef.webp";
    private const string NewKey = "recipes/fedcba9876543210fedcba9876543210.webp";

    public async ValueTask InitializeAsync() => await database.ResetAsync(Token);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A public catalogue recipe with an EN and a BG title, no photo, status NotSearched; <paramref name="mutate"/> adjusts it.</summary>
    private async Task<Guid> SeedAsync(string slug, Action<Recipe>? mutate = null, bool dropEnglish = false)
    {
        await using var db = database.CreateDbContext();
        var seeded = await CatalogueSeed.AddRecipeAsync(db, slug, en: TranslationStatus.Reviewed, fi: TranslationStatus.Reviewed);
        var recipe = await db.Recipes.SingleAsync(r => r.Id == seeded.Id, Token);
        mutate?.Invoke(recipe);
        if (dropEnglish)
        {
            await db.RecipeTranslations.Where(t => t.RecipeId == seeded.Id && t.Lang == Language.En).ExecuteDeleteAsync(Token);
        }

        await db.SaveChangesAsync(Token);
        return seeded.Id;
    }

    private async Task<Recipe> ReadAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.AsNoTracking().SingleAsync(r => r.Id == id, Token);
    }

    private static RecipeImageQueue Queue(FridgeForkDbContext db) => new(db);

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    private async Task<IReadOnlyList<PendingRecipeImage>> PendingAsync(int take = 100, DateTimeOffset? retryBefore = null)
    {
        await using var db = database.CreateDbContext();
        return await Queue(db).GetPendingAsync(take, retryBefore ?? Now.AddDays(-30), Token);
    }

    // ---------------------------------------------------------------- GetPendingAsync: who is in the list

    [Fact]
    public async Task GetPending_ReturnsOnlyPublicUndeletedRecipesWithoutAPhoto_AndAnEnglishTitle()
    {
        var pending = await SeedAsync("pending-one");
        var withPhoto = await SeedAsync("has-photo", r => { r.ImageKey = OldKey; r.ImageSearchStatus = RecipeImageSearchStatus.Matched; });
        var deleted = await SeedAsync("deleted", r => r.DeletedAt = DateTime.UtcNow);
        var hiddenPrivate = await SeedAsync("private-user-recipe", r => r.Visibility = Visibility.Private);
        var pendingReview = await SeedAsync("pending-review", r => r.Visibility = Visibility.Pending);
        var rejected = await SeedAsync("rejected", r => r.Visibility = Visibility.Rejected);
        var noEnglish = await SeedAsync("no-english", dropEnglish: true);

        var ids = (await PendingAsync()).Select(p => p.RecipeId).ToList();

        ids.ShouldBe([pending], ignoreOrder: true);
        ids.ShouldNotContain(withPhoto);
        ids.ShouldNotContain(deleted);
        ids.ShouldNotContain(hiddenPrivate);
        ids.ShouldNotContain(pendingReview);
        ids.ShouldNotContain(rejected);
        ids.ShouldNotContain(noEnglish);
    }

    [Fact]
    public async Task GetPending_CarriesTheEnglishTitle_AndTheCourse_ForMatching()
    {
        var id = await SeedAsync("tomato-soup");

        var row = (await PendingAsync()).Single(p => p.RecipeId == id);

        row.TitleEn.ShouldBe("Recipe tomato-soup");
        row.Course.ShouldBe(Course.Main);
    }

    [Fact]
    public async Task GetPending_TakesOnlyTheRequestedNumber()
    {
        for (var i = 0; i < 5; i++)
        {
            await SeedAsync($"batch-{i}");
        }

        (await PendingAsync(take: 2)).Count.ShouldBe(2);
        (await PendingAsync(take: 100)).Count.ShouldBe(5);
    }

    [Fact]
    public async Task GetPending_IsInAStableOrder_WhileTheSetIsUnchanged()
    {
        for (var i = 0; i < 6; i++)
        {
            await SeedAsync($"stable-{i}");
        }

        var first = (await PendingAsync()).Select(p => p.RecipeId).ToList();
        var second = (await PendingAsync()).Select(p => p.RecipeId).ToList();

        first.Count.ShouldBe(6);
        second.ShouldBe(first);
    }

    // ---------------------------------------------------------------- retry window for NoMatch and Failed

    [Theory]
    [InlineData(RecipeImageSearchStatus.NotSearched, -1, true)]
    [InlineData(RecipeImageSearchStatus.NoMatch, -1, false)]     // searched a day ago: inside the 30-day window
    [InlineData(RecipeImageSearchStatus.NoMatch, -40, true)]     // searched 40 days ago: due again
    [InlineData(RecipeImageSearchStatus.Failed, -1, false)]
    [InlineData(RecipeImageSearchStatus.Failed, -40, true)]
    public async Task NoMatchAndFailed_ComeBackOnlyAfterTheRetryWindow(RecipeImageSearchStatus status, int daysAgo, bool due)
    {
        var id = await SeedAsync($"retry-{status}-{daysAgo}", r =>
        {
            r.ImageSearchStatus = status;
            r.ImageSearchedAt = Now.AddDays(daysAgo);
        });

        var ids = (await PendingAsync(retryBefore: Now.AddDays(-30))).Select(p => p.RecipeId).ToList();

        ids.Contains(id).ShouldBe(due);
    }

    [Fact]
    public async Task NotSearched_IsPendingEvenWithoutATimestamp()
    {
        var id = await SeedAsync("never-searched");

        (await PendingAsync()).Select(p => p.RecipeId).ShouldContain(id);
    }

    // ---------------------------------------------------------------- SetImageAsync

    [Fact]
    public async Task SetImage_WritesTheFiveColumns_AndReturnsNoPreviousKey_WhenThereWasNone()
    {
        var id = await SeedAsync("set-first");
        var at = Now;

        await using (var db = database.CreateDbContext())
        {
            var previous = await Queue(db).SetImageAsync(id, NewKey, "FoodiesFeed", "https://www.foodiesfeed.com/free-food-photo/x", at, Token);
            previous.Applied.ShouldBeTrue();
            previous.Previous.ShouldBeNull();
        }

        var recipe = await ReadAsync(id);
        recipe.ImageKey.ShouldBe(NewKey);
        recipe.ImageAttribution.ShouldBe("FoodiesFeed");
        recipe.ImageSourceUrl.ShouldBe("https://www.foodiesfeed.com/free-food-photo/x");
        recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Matched);
        recipe.ImageSearchedAt.ShouldBe(at);
    }

    [Fact]
    public async Task SetImage_ReturnsThePreviousKey_SoTheCallerCanDeleteThatFile()
    {
        var id = await SeedAsync("set-replace", r => r.ImageKey = OldKey);

        await using var db = database.CreateDbContext();
        var previous = await Queue(db).SetImageAsync(id, NewKey, "FoodiesFeed", "https://www.foodiesfeed.com/free-food-photo/y", Now, Token);

        previous.Applied.ShouldBeTrue();
        previous.Previous.ShouldBe(OldKey);
        (await ReadAsync(id)).ImageKey.ShouldBe(NewKey);
    }

    [Fact]
    public async Task SetImage_ForAMissingRecipe_ReturnsNull_AndWritesNothing()
    {
        await using var db = database.CreateDbContext();

        var previous = await Queue(db).SetImageAsync(Guid.NewGuid(), NewKey, "FoodiesFeed", "https://www.foodiesfeed.com/free-food-photo/z", Now, Token);

        previous.ShouldBe(RecipeImageSwap.NotApplied);
    }

    [Fact]
    public async Task SetImage_ForADeletedRecipe_WritesNothing()
    {
        var id = await SeedAsync("set-deleted", r => r.DeletedAt = DateTime.UtcNow);

        await using (var db = database.CreateDbContext())
        {
            (await Queue(db).SetImageAsync(id, NewKey, "FoodiesFeed", "https://www.foodiesfeed.com/free-food-photo/w", Now, Token)).Applied.ShouldBeFalse();
        }

        (await ReadAsync(id)).ImageKey.ShouldBeNull();
    }

    [Fact]
    public async Task SetImage_ForAnUploadedPhoto_IsNotApplied_AndLeavesEveryPhotoColumnAlone()
    {
        var at = Now.AddDays(-1);
        var id = await SeedAsync("set-uploaded", r =>
        {
            r.ImageKey = OldKey;
            r.ImageAttribution = "Ana";
            r.ImageSourceUrl = "https://example.test/ana";
            r.ImageSearchStatus = RecipeImageSearchStatus.Uploaded;
            r.ImageSearchedAt = at;
        });

        await using (var db = database.CreateDbContext())
        {
            var swap = await Queue(db).SetImageAsync(id, NewKey, "FoodiesFeed", "https://www.foodiesfeed.com/free-food-photo/u", Now, Token);

            swap.ShouldBe(RecipeImageSwap.NotApplied);
        }

        var recipe = await ReadAsync(id);
        recipe.ImageKey.ShouldBe(OldKey);
        recipe.ImageAttribution.ShouldBe("Ana");
        recipe.ImageSourceUrl.ShouldBe("https://example.test/ana");
        recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Uploaded);
        recipe.ImageSearchedAt.ShouldBe(at);
    }

    [Fact]
    public async Task SetImage_OverAStockPhoto_IsAppliedAndReturnsThePreviousKey()
    {
        var id = await SeedAsync("set-over-stock", r =>
        {
            r.ImageKey = OldKey;
            r.ImageSearchStatus = RecipeImageSearchStatus.Matched;
        });
        await using var db = database.CreateDbContext();

        var swap = await Queue(db).SetImageAsync(id, NewKey, "FoodiesFeed", "https://www.foodiesfeed.com/free-food-photo/s", Now, Token);

        swap.ShouldBe(RecipeImageSwap.AppliedOver(OldKey));
    }

    // ---------------------------------------------------------------- an admin upload and the work list

    [Fact]
    public async Task GetPending_NeverListsAnUploadedRecipe_EvenWithoutAKey()
    {
        var withKey = await SeedAsync("uploaded-with-key", r =>
        {
            r.ImageKey = OldKey;
            r.ImageSearchStatus = RecipeImageSearchStatus.Uploaded;
        });
        var withoutKey = await SeedAsync("uploaded-no-key", r => r.ImageSearchStatus = RecipeImageSearchStatus.Uploaded);

        var ids = (await PendingAsync()).Select(p => p.RecipeId).ToList();

        ids.ShouldNotContain(withKey);
        ids.ShouldNotContain(withoutKey);
    }

    [Fact]
    public async Task GetPending_ListsTheRecipeAgain_AfterThePhotoWasCleared()
    {
        var id = await SeedAsync("cleared-photo", r =>
        {
            r.ImageKey = OldKey;
            r.ImageSearchStatus = RecipeImageSearchStatus.Uploaded;
            r.ImageSearchedAt = Now;
        });
        (await PendingAsync()).Select(p => p.RecipeId).ShouldNotContain(id);

        await using (var db = database.CreateDbContext())
        {
            await db.Recipes.Where(r => r.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ImageKey, (string?)null)
                .SetProperty(r => r.ImageAttribution, (string?)null)
                .SetProperty(r => r.ImageSourceUrl, (string?)null)
                .SetProperty(r => r.ImageSearchStatus, RecipeImageSearchStatus.NotSearched)
                .SetProperty(r => r.ImageSearchedAt, (DateTimeOffset?)null), Token);
        }

        (await PendingAsync()).Select(p => p.RecipeId).ShouldContain(id);
    }

    // ---------------------------------------------------------------- MarkAsync

    [Fact]
    public async Task Mark_SkipsAnUploadedRecipe()
    {
        var at = Now.AddDays(-3);
        var withKey = await SeedAsync("mark-uploaded", r =>
        {
            r.ImageKey = OldKey;
            r.ImageSearchStatus = RecipeImageSearchStatus.Uploaded;
            r.ImageSearchedAt = at;
        });
        var withoutKey = await SeedAsync("mark-uploaded-no-key", r =>
        {
            r.ImageSearchStatus = RecipeImageSearchStatus.Uploaded;
            r.ImageSearchedAt = at;
        });

        await using (var db = database.CreateDbContext())
        {
            await Queue(db).MarkAsync(withKey, RecipeImageSearchStatus.NoMatch, Now, Token);
            await Queue(db).MarkAsync(withoutKey, RecipeImageSearchStatus.Failed, Now, Token);
        }

        foreach (var id in new[] { withKey, withoutKey })
        {
            var recipe = await ReadAsync(id);
            recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Uploaded);
            recipe.ImageSearchedAt.ShouldBe(at);
        }
    }

    [Fact]
    public async Task Mark_NoMatch_StampsTheRecipe_AndLeavesTheKeyEmpty()
    {
        var id = await SeedAsync("mark-no-match");
        var at = Now;

        await using (var db = database.CreateDbContext())
        {
            await Queue(db).MarkAsync(id, RecipeImageSearchStatus.NoMatch, at, Token);
        }

        var recipe = await ReadAsync(id);
        recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.NoMatch);
        recipe.ImageSearchedAt.ShouldBe(at);
        recipe.ImageKey.ShouldBeNull();
    }

    [Fact]
    public async Task Mark_NeverOverwritesARecipeThatAlreadyHasAPhoto()
    {
        var at = Now.AddDays(-2);
        var id = await SeedAsync("mark-keeps-photo", r =>
        {
            r.ImageKey = OldKey;
            r.ImageSearchStatus = RecipeImageSearchStatus.Matched;
            r.ImageSearchedAt = at;
        });

        await using (var db = database.CreateDbContext())
        {
            await Queue(db).MarkAsync(id, RecipeImageSearchStatus.Failed, Now, Token);
        }

        var recipe = await ReadAsync(id);
        recipe.ImageKey.ShouldBe(OldKey);
        recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Matched);
        recipe.ImageSearchedAt.ShouldBe(at);
    }

    [Fact]
    public async Task Mark_Matched_IsRefused_BecauseOnlySetImageMayRecordAFoundPhoto()
    {
        var id = await SeedAsync("mark-matched-refused");
        await using var db = database.CreateDbContext();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            Queue(db).MarkAsync(id, RecipeImageSearchStatus.Matched, Now, Token));
    }

    [Fact]
    public async Task Mark_ForAMissingRecipe_IsNotAnError()
    {
        await using var db = database.CreateDbContext();

        await Queue(db).MarkAsync(Guid.NewGuid(), RecipeImageSearchStatus.Failed, Now, Token);
    }
}
