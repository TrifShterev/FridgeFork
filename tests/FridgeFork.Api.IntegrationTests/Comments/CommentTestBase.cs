using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Comments;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Comments;

/// <summary>
/// The shared plumbing of the comment integration tests: the API runs on <see cref="ShoppingSeed"/> (listed catalogue
/// recipes; <see cref="ShoppingSeed.Soup"/> and <see cref="ShoppingSeed.Pasta"/> are used here), users sign in, and the
/// comment routes are called with small helpers. Each test class carries a <c>[Collection(DatabaseCollection.X)]</c> + <c>[Trait("DbGroup", "X")]</c> pair (X = A, B, C, D or Serial) and
/// <c>[Trait("Category", "Database")]</c> itself.
/// </summary>
public abstract class CommentTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    protected static readonly Guid Soup = ShoppingSeed.Soup;
    protected static readonly Guid Pasta = ShoppingSeed.Pasta;

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected static string CommentsUrl(Guid recipeId, int? page = null) =>
        $"/api/v1/recipes/{recipeId}/comments" + (page is { } p ? $"?page={p}" : string.Empty);

    /// <summary>Starts the API on the shopping seed. <paramref name="settings"/> adds configuration (rate limit, base URL).</summary>
    protected Task StartCommentsAsync(params (string Key, string Value)[] settings) =>
        StartAsync(
            ShoppingSeed.SeedAsync,
            settings.Length == 0 ? null : settings.ToDictionary(s => s.Key, s => (string?)s.Value));

    /// <summary>A fresh account of <paramref name="role"/> with a display name, signed in (an Admin completes 2FA).</summary>
    protected async Task<Actor> SignInAsync(string role = Roles.User, string? displayName = null)
    {
        var user = await App.CreateUserAsync(role);
        if (displayName is not null)
        {
            await WithDbAsync(async db =>
            {
                var row = await db.Users.SingleAsync(u => u.Id == user.Id, Token);
                row.DisplayName = displayName;
                await db.SaveChangesAsync(Token);
            });
        }

        var session = role == Roles.Admin ? await App.LoginAdminAsync(user) : await App.LoginAsync(user);
        return new Actor(user, session);
    }

    // ---------------------------------------------------------------- the routes

    protected Task<HttpResponseMessage> PostAsync(Actor? who, Guid recipeId, string body, Guid? replyToId = null) =>
        App.PostAsync(CommentsUrl(recipeId), new { body, replyToId }, who?.Token);

    protected Task<HttpResponseMessage> EditAsync(Actor? who, Guid commentId, string body) =>
        App.SendAsync(HttpMethod.Put, $"/api/v1/me/comments/{commentId}", new { body }, who?.Token);

    protected Task<HttpResponseMessage> DeleteAsync(Actor? who, Guid commentId) =>
        App.SendAsync(HttpMethod.Delete, $"/api/v1/me/comments/{commentId}", bearer: who?.Token);

    protected Task<HttpResponseMessage> GetAsync(Actor? who, Guid recipeId, int? page = null) =>
        App.GetAsync(CommentsUrl(recipeId, page), who?.Token);

    // ---------------------------------------------------------------- the admin routes

    protected Task<HttpResponseMessage> AdminListAsync(Actor? who, string? query = null) =>
        App.GetAsync("/api/v1/admin/comments" + (query is null ? string.Empty : "?" + query), who?.Token);

    protected Task<HttpResponseMessage> AdminActAsync(Actor? who, string verb, Guid commentId, object? body = null) => verb switch
    {
        "edit" => App.SendAsync(HttpMethod.Put, $"/api/v1/admin/comments/{commentId}", body ?? new { body = "edited by admin" }, who?.Token),
        "delete" => App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/comments/{commentId}", bearer: who?.Token),
        _ => App.SendAsync(HttpMethod.Post, $"/api/v1/admin/comments/{commentId}/{verb}", new { }, who?.Token),
    };

    protected async Task AdminOkAsync(Actor who, string verb, Guid commentId, object? body = null)
    {
        using var response = await AdminActAsync(who, verb, commentId, body);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- answers

    /// <summary>Posts and returns the new comment (asserts 201).</summary>
    protected async Task<JsonElement> PostOkAsync(Actor who, Guid recipeId, string body, Guid? replyToId = null)
    {
        using var response = await PostAsync(who, recipeId, body, replyToId);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>Posts and returns only the new id.</summary>
    protected async Task<Guid> PostIdAsync(Actor who, Guid recipeId, string body, Guid? replyToId = null) =>
        (await PostOkAsync(who, recipeId, body, replyToId)).GetProperty("id").GetGuid();

    /// <summary>The public list for <paramref name="recipeId"/> (asserts 200).</summary>
    protected async Task<JsonElement> ListAsync(Actor? who, Guid recipeId, int? page = null)
    {
        using var response = await GetAsync(who, recipeId, page);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>The raw JSON text of the public list, for "this text must never appear" assertions.</summary>
    protected async Task<string> ListTextAsync(Actor? who, Guid recipeId)
    {
        using var response = await GetAsync(who, recipeId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync(Token);
    }

    protected static JsonElement[] Threads(JsonElement list) => [.. list.GetProperty("threads").EnumerateArray()];

    /// <summary>Every comment of the page, roots first then replies, flattened in display order.</summary>
    protected static JsonElement[] Flat(JsonElement list) =>
        [.. Threads(list).SelectMany(t => new[] { t.GetProperty("root") }.Concat(t.GetProperty("replies").EnumerateArray()))];

    protected static JsonElement ById(JsonElement list, Guid id) => Flat(list).Single(c => c.GetProperty("id").GetGuid() == id);

    protected static Guid[] IdsOf(JsonElement[] comments) => [.. comments.Select(c => c.GetProperty("id").GetGuid())];

    protected static async Task<JsonElement> JsonOf(HttpResponseMessage response) => await TestApp.JsonAsync(response);

    // ---------------------------------------------------------------- the database

    protected async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    protected Task WithDbAsync(Func<FridgeForkDbContext, Task> action) =>
        WithDbAsync(async db =>
        {
            await action(db);
            return 0;
        });

    protected Task<Comment> RowAsync(Guid commentId) =>
        WithDbAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == commentId, Token));

    protected Task<int> CommentCountAsync() => WithDbAsync(db => db.Comments.CountAsync(Token));

    /// <summary>Adds a public User recipe written by <paramref name="authorId"/> (so its author gets the Author badge).</summary>
    protected async Task<Guid> AddUserRecipeAsync(Guid authorId, string slug = "my-own-recipe", Visibility visibility = Visibility.Public)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await WithDbAsync(async db =>
        {
            db.Recipes.Add(new Recipe
            {
                Id = id,
                Slug = slug,
                Minutes = 20,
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
                    new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = "Granny's secret pie", Description = "Mine.", Status = TranslationStatus.Source, UpdatedAt = now },
                ],
            });
            await db.SaveChangesAsync(Token);
        });
        return id;
    }
}

/// <summary>A signed-in test user.</summary>
public sealed record Actor(TestUser User, ApiSession Session)
{
    public Guid Id => User.Id;

    public string Token => Session.AccessToken;
}
