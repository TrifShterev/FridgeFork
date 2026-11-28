using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Ratings;

/// <summary>
/// The Fork-o-meter over HTTP: <c>PUT</c> and <c>DELETE /me/recipe-ratings/{id}</c> and what the recipe page and the
/// GDPR export show. The API runs on <see cref="ShoppingSeed"/> (listed catalogue recipes <c>tomato-soup</c> and
/// <c>creamy-pasta</c>).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class RecipeRatingApiTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string SoupSlug = "tomato-soup";
    private const string LegalRequired = "legal-acceptance-required";

    private static readonly Guid Soup = ShoppingSeed.Soup;
    private static readonly Guid Pasta = ShoppingSeed.Pasta;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- helpers

    private Task StartRatingsAsync(params (string Key, string Value)[] settings) =>
        StartAsync(
            ShoppingSeed.SeedAsync,
            settings.Length == 0 ? null : settings.ToDictionary(s => s.Key, s => (string?)s.Value));

    private async Task<(TestUser User, string Token)> VoterAsync(string role = Roles.User)
    {
        var user = await App.CreateUserAsync(role);
        return (user, (await App.LoginAsync(user)).AccessToken);
    }

    private static string RatingUrl(Guid recipeId, string? lang = null) =>
        $"/api/v1/me/recipe-ratings/{recipeId}" + (lang is null ? string.Empty : "?lang=" + lang);

    private Task<HttpResponseMessage> PutAsync(string? bearer, Guid recipeId, int stars, string? lang = null) =>
        App.SendAsync(HttpMethod.Put, RatingUrl(recipeId, lang), new { stars }, bearer);

    private Task<HttpResponseMessage> RemoveAsync(string? bearer, Guid recipeId) =>
        App.SendAsync(HttpMethod.Delete, RatingUrl(recipeId), bearer: bearer);

    /// <summary>A vote that must succeed; returns the answer's rating.</summary>
    private async Task<JsonElement> VoteAsync(string bearer, Guid recipeId, int stars)
    {
        using var response = await PutAsync(bearer, recipeId, stars);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>The <c>rating</c> object of the recipe page.</summary>
    private async Task<JsonElement> PageRatingAsync(string? bearer, string slug = SoupSlug)
    {
        using var response = await App.GetAsync($"/api/v1/recipes/{slug}?lang=en", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("rating");
    }

    private async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    private Task<int> RowCountAsync() => WithDbAsync(db => db.RecipeRatings.CountAsync(Token));

    private async Task<Guid> AddUserRecipeAsync(Guid authorId, string slug, Visibility visibility)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await WithDbAsync(async db =>
        {
            db.Recipes.Add(new Recipe
            {
                Id = id,
                Slug = slug,
                Minutes = 15,
                BaseServings = 2,
                Difficulty = Difficulty.Easy,
                Course = Course.Main,
                Cuisine = "bulgarian",
                ClassificationStatus = ClassificationStatus.Confirmed,
                Origin = Origin.User,
                AuthorId = authorId,
                Visibility = visibility,
                CreatedAt = now,
                UpdatedAt = now,
                Translations =
                [
                    new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = slug, Description = "Own.", Status = TranslationStatus.Source, UpdatedAt = now },
                ],
            });
            db.RecipeIngredients.Add(new RecipeIngredient
            {
                Id = Guid.NewGuid(),
                RecipeId = id,
                Position = 0,
                ProductId = ShoppingSeed.Tomato,
                Quantity = Quantity.Of(200, Unit.Gram),
                IsOptional = false,
            });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        return id;
    }

    private async Task ReloadCatalogueAsync()
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogueIndexRefresher>().ReloadAsync(Token);
    }

    private async Task ReloadRatingsAsync()
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RecipeRatingCacheRefresher>().ReloadAsync(Token);
    }

    // ---------------------------------------------------------------- guests

    [Fact]
    public async Task Guest_PutAndDelete_Are401()
    {
        await StartRatingsAsync();

        using var put = await PutAsync(null, Soup, 5);
        using var delete = await RemoveAsync(null, Soup);

        await put.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        await delete.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        (await RowCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Guest_SeesAnEmptyRating_OfAnUnratedRecipe()
    {
        await StartRatingsAsync();

        var rating = await PageRatingAsync(null);

        rating.GetProperty("count").GetInt32().ShouldBe(0);
        rating.GetProperty("average").ValueKind.ShouldBe(JsonValueKind.Null);
        rating.GetProperty("myStars").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    // ---------------------------------------------------------------- voting

    [Fact]
    public async Task AVote_ThenGetRecipe_ShowsAverageCountAndMyStars_ToTheVoterOnly()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();
        var (_, bob) = await VoterAsync();

        var answer = await VoteAsync(ann, Soup, 4);
        await VoteAsync(bob, Soup, 5);

        answer.GetProperty("average").GetDouble().ShouldBe(4.0);
        answer.GetProperty("count").GetInt32().ShouldBe(1);
        answer.GetProperty("myStars").GetInt32().ShouldBe(4);

        var asAnn = await PageRatingAsync(ann);
        asAnn.GetProperty("average").GetDouble().ShouldBe(4.5);
        asAnn.GetProperty("count").GetInt32().ShouldBe(2);
        asAnn.GetProperty("myStars").GetInt32().ShouldBe(4);

        var asGuest = await PageRatingAsync(null);
        asGuest.GetProperty("average").GetDouble().ShouldBe(4.5);
        asGuest.GetProperty("count").GetInt32().ShouldBe(2);
        asGuest.GetProperty("myStars").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AReVote_Updates_AndNeverDuplicates()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();
        await VoteAsync(ann, Soup, 5);

        var answer = await VoteAsync(ann, Soup, 2);

        answer.GetProperty("average").GetDouble().ShouldBe(2.0);
        answer.GetProperty("count").GetInt32().ShouldBe(1);
        answer.GetProperty("myStars").GetInt32().ShouldBe(2);
        (await RowCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Delete_RemovesTheVote_AndMyStarsIsNull_AndIsIdempotent()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();
        await VoteAsync(ann, Soup, 5);

        using var first = await RemoveAsync(ann, Soup);
        using var second = await RemoveAsync(ann, Soup);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await TestApp.JsonAsync(first);
        body.GetProperty("count").GetInt32().ShouldBe(0);
        body.GetProperty("myStars").ValueKind.ShouldBe(JsonValueKind.Null);
        var page = await PageRatingAsync(ann);
        page.GetProperty("myStars").ValueKind.ShouldBe(JsonValueKind.Null);
        page.GetProperty("count").GetInt32().ShouldBe(0);
        (await RowCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Votes_AreScopedToTheCaller_OneUserCannotTouchAnothersVote()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();
        var (_, bob) = await VoterAsync();
        await VoteAsync(ann, Soup, 5);

        using var bobDeletes = await RemoveAsync(bob, Soup);

        bobDeletes.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageRatingAsync(ann)).GetProperty("myStars").GetInt32().ShouldBe(5);
        (await RowCountAsync()).ShouldBe(1);
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task OwnPublicRecipe_Is409_WithTheCode_AndATitleInEveryLanguage()
    {
        await StartRatingsAsync();
        var (author, token) = await VoterAsync();
        var recipe = await AddUserRecipeAsync(author.Id, "granny-pie", Visibility.Public);
        await ReloadCatalogueAsync();

        foreach (var (lang, fragment) in new[] { ("en", "rate your own recipe"), ("bg", "собствената си рецепта"), ("fi", "omaa reseptiäsi") })
        {
            using var response = await PutAsync(token, recipe, 5, lang);

            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            problem.GetProperty("code").GetString().ShouldBe("rating-own-recipe");
            problem.GetProperty("title").GetString().ShouldNotBeNull().ShouldContain(fragment);
        }

        (await RowCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AnotherUsersPublicRecipe_CanBeRated()
    {
        await StartRatingsAsync();
        var (author, _) = await VoterAsync();
        var (_, voter) = await VoterAsync();
        var recipe = await AddUserRecipeAsync(author.Id, "granny-pie", Visibility.Public);
        await ReloadCatalogueAsync();

        var answer = await VoteAsync(voter, recipe, 5);

        answer.GetProperty("count").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task APrivateRecipe_Is404()
    {
        await StartRatingsAsync();
        var (author, token) = await VoterAsync();
        var (_, stranger) = await VoterAsync();
        var recipe = await AddUserRecipeAsync(author.Id, "secret-pie", Visibility.Private);
        await ReloadCatalogueAsync();

        using var asAuthor = await PutAsync(token, recipe, 5);
        using var asStranger = await PutAsync(stranger, recipe, 5);

        await asAuthor.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await asStranger.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await RowCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AnUnknownRecipe_Is404()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();

        using var response = await PutAsync(ann, Guid.NewGuid(), 3);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task StarsOutsideOneToFive_Are400(int stars)
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();

        using var response = await PutAsync(ann, Soup, stars);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(n => n.Equals("stars", StringComparison.OrdinalIgnoreCase));
        (await RowCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task APendingLegalAcceptance_Blocks_BothRoutes_With403()
    {
        await StartRatingsAsync();
        var user = await App.CreateUserAsync(consented: false);
        var token = (await App.LoginAsync(user)).AccessToken;

        using var put = await PutAsync(token, Soup, 5);
        using var delete = await RemoveAsync(token, Soup);

        foreach (var response in new[] { put, delete })
        {
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
            problem.GetProperty("code").GetString().ShouldBe(LegalRequired);
        }

        (await RowCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task TheAccountRateLimit_Answers429_OnTheThirdWrite()
    {
        await StartRatingsAsync(("RateLimits:Account:PermitLimit", "2"));
        var (_, ann) = await VoterAsync();

        using var first = await PutAsync(ann, Soup, 5);
        using var second = await PutAsync(ann, Soup, 4);
        using var third = await PutAsync(ann, Soup, 3);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        third.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    // ---------------------------------------------------------------- deleted accounts

    [Fact]
    public async Task ASoftDeletedVoter_IsExcluded_AfterTheCacheReload()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();
        var (bob, bobToken) = await VoterAsync();
        await VoteAsync(ann, Soup, 5);
        await VoteAsync(bobToken, Soup, 1);
        (await PageRatingAsync(null)).GetProperty("count").GetInt32().ShouldBe(2);

        await WithDbAsync(db => db.Users.Where(u => u.Id == bob.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, DateTime.UtcNow), Token));
        await ReloadRatingsAsync();

        var rating = await PageRatingAsync(null);
        rating.GetProperty("count").GetInt32().ShouldBe(1);
        rating.GetProperty("average").GetDouble().ShouldBe(5.0);
    }

    // ---------------------------------------------------------------- cards

    [Fact]
    public async Task TheSearchCards_CarryTheRatingFromTheCache()
    {
        await StartRatingsAsync();
        var (_, ann) = await VoterAsync();
        await VoteAsync(ann, Soup, 4);

        using var response = await App.GetAsync("/api/v1/recipes/search?lang=en&q=tomato", ann);
        var text = await response.Content.ReadAsStringAsync(Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var json = JsonDocument.Parse(text);
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToList();
        var soup = items.Single(c => c.GetProperty("slug").GetString() == SoupSlug);
        soup.GetProperty("ratingAverage").GetDouble().ShouldBe(4.0);
        soup.GetProperty("ratingCount").GetInt32().ShouldBe(1);
        var unrated = items.First(c => c.GetProperty("slug").GetString() != SoupSlug);
        unrated.GetProperty("ratingCount").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- GDPR export

    [Fact]
    public async Task Export_ListsOnlyTheRequestersRatings_NewestFirst_WithUnlistedAndDeletedRecipes()
    {
        await StartRatingsAsync();
        var (ann, annToken) = await VoterAsync();
        var (bob, _) = await VoterAsync();
        var privateRecipe = await AddUserRecipeAsync(ann.Id, "my-secret-pie", Visibility.Private);
        var t = new DateTime(2026, 11, 19, 9, 0, 0, DateTimeKind.Utc);
        await WithDbAsync(async db =>
        {
            await db.Recipes.Where(r => r.Id == ShoppingSeed.DeleteMe)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, t), Token);
            db.RecipeRatings.AddRange(
                Row(ann.Id, Soup, 5, t.AddHours(3)),
                Row(ann.Id, privateRecipe, 4, t.AddHours(2)),
                Row(ann.Id, ShoppingSeed.DeleteMe, 2, t.AddHours(1)),
                Row(ann.Id, Pasta, 3, t),
                Row(bob.Id, Soup, 1, t.AddHours(5)));
            await db.SaveChangesAsync(Token);
            return 0;
        });

        using var response = await App.GetAsync("/api/v1/me/export?lang=en", annToken);
        var text = await response.Content.ReadAsStringAsync(Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var json = JsonDocument.Parse(text);
        var ratings = json.RootElement.GetProperty("data").GetProperty("ratings").EnumerateArray().ToList();
        ratings.Select(r => r.GetProperty("recipeId").GetGuid())
            .ShouldBe([Soup, privateRecipe, ShoppingSeed.DeleteMe, Pasta]);
        ratings.Select(r => r.GetProperty("stars").GetInt32()).ShouldBe([5, 4, 2, 3]);
        ratings[0].GetProperty("title").GetString().ShouldBe("Tomato soup");
        ratings[1].GetProperty("title").ValueKind.ShouldNotBe(JsonValueKind.Null);
        ratings[2].GetProperty("title").ValueKind.ShouldBe(JsonValueKind.Null);
        foreach (var rating in ratings)
        {
            rating.TryGetProperty("createdAt", out _).ShouldBeTrue();
            rating.TryGetProperty("updatedAt", out _).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Export_BreaksTiesOfUpdatedAt_ByRecipeId()
    {
        await StartRatingsAsync();
        var (ann, annToken) = await VoterAsync();
        var t = new DateTime(2026, 11, 19, 9, 0, 0, DateTimeKind.Utc);
        await WithDbAsync(async db =>
        {
            db.RecipeRatings.AddRange(Row(ann.Id, Pasta, 3, t), Row(ann.Id, Soup, 4, t));
            await db.SaveChangesAsync(Token);
            return 0;
        });

        using var response = await App.GetAsync("/api/v1/me/export?lang=en", annToken);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        var ids = json.RootElement.GetProperty("data").GetProperty("ratings").EnumerateArray()
            .Select(r => r.GetProperty("recipeId").GetGuid()).ToList();
        ids.ShouldBe([.. new[] { Soup, Pasta }.Order()]);
    }

    [Fact]
    public async Task Export_OfAUserWithoutVotes_HasAnEmptyRatingsList()
    {
        await StartRatingsAsync();
        var (_, token) = await VoterAsync();
        var (_, other) = await VoterAsync();
        await VoteAsync(other, Soup, 5);

        using var response = await App.GetAsync("/api/v1/me/export?lang=en", token);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        json.RootElement.GetProperty("data").GetProperty("ratings").GetArrayLength().ShouldBe(0);
    }

    private static RecipeRating Row(Guid user, Guid recipe, byte stars, DateTime at) => new()
    {
        UserId = user,
        RecipeId = recipe,
        Stars = stars,
        CreatedAt = at,
        UpdatedAt = at,
    };
}
