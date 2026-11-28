using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>
/// The cooking-time filter on the admin recipe list (<c>GET /admin/recipes</c>) and the review queue
/// (<c>GET /admin/review-queue</c>), against a real SQL Server. The seed holds recipes of 0, 10, 15, 16 and 30 minutes.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class CookingTimeListTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string List = "/api/v1/admin/recipes";
    private const string Queue = "/api/v1/admin/review-queue";

    private string _token = null!;

    /// <summary>
    /// t0 (0 min, main), t10 (10, dessert), t15 (15, main, EN already reviewed), t16 (16, dessert), t30 (30, main),
    /// and, with <paramref name="withDeleted"/>, "gone12" (12 min, main, soft-deleted).
    /// </summary>
    private async Task StartSeededAsync(bool withDeleted = false)
    {
        await StartAsync(async db =>
        {
            await CatalogueSeed.AddRecipeAsync(db, "t0", minutes: 0);
            await CatalogueSeed.AddRecipeAsync(db, "t10", minutes: 10, course: Course.Dessert);
            await CatalogueSeed.AddRecipeAsync(db, "t15", en: TranslationStatus.Reviewed, minutes: 15);
            await CatalogueSeed.AddRecipeAsync(db, "t16", minutes: 16, course: Course.Dessert);
            await CatalogueSeed.AddRecipeAsync(db, "t30", minutes: 30);
            if (withDeleted)
            {
                await CatalogueSeed.AddRecipeAsync(db, "gone12", minutes: 12);
                await db.Recipes.Where(r => r.Slug == "gone12").ExecuteUpdateAsync(
                    s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), TestContext.Current.CancellationToken);
            }
        });
        _token = (await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin))).AccessToken;
    }

    private async Task<JsonElement> GetAsync(string path, string query = "")
    {
        using var response = await App.GetAsync(path + query, _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, query);
        return await TestApp.JsonAsync(response);
    }

    private static string[] Slugs(JsonElement json) =>
        [.. json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()!).Order()];

    // ---------------------------------------------------------------- admin recipe list

    [Fact]
    public async Task List_FiltersByMinutes_InclusivelyOnBothBounds_AndNeverReturnsUnknownTimeWhenABoundIsSet()
    {
        await StartSeededAsync();

        // (query, expected slugs)
        (string Query, string[] Slugs)[] table =
        [
            ("?maxMinutes=15", ["t10", "t15"]),
            ("?minMinutes=15", ["t15", "t16", "t30"]),
            ("?minMinutes=10&maxMinutes=16", ["t10", "t15", "t16"]),
            ("?minMinutes=15&maxMinutes=15", ["t15"]),
            ("?minMinutes=1&maxMinutes=1440", ["t10", "t15", "t16", "t30"]),
            ("?maxMinutes=9", []),
            ("?minMinutes=31", []),
            ("", ["t0", "t10", "t15", "t16", "t30"]),
        ];

        foreach (var (query, expected) in table)
        {
            Slugs(await GetAsync(List, query)).ShouldBe(expected, query);
        }
    }

    [Fact]
    public async Task List_CombinedWithCourse_BothApply()
    {
        await StartSeededAsync();

        Slugs(await GetAsync(List, "?course=dessert&maxMinutes=15")).ShouldBe(["t10"]);
        Slugs(await GetAsync(List, "?course=dessert&minMinutes=15")).ShouldBe(["t16"]);
        Slugs(await GetAsync(List, "?course=main&maxMinutes=15")).ShouldBe(["t15"], "the 0-minute main is out when a bound is set");
        Slugs(await GetAsync(List, "?course=main")).ShouldBe(["t0", "t15", "t30"]);
    }

    [Fact]
    public async Task List_CombinedWithDeleted_BothApply()
    {
        await StartSeededAsync(withDeleted: true);

        Slugs(await GetAsync(List, "?maxMinutes=15")).ShouldBe(["t10", "t15"], "deleted recipes are excluded by default");
        Slugs(await GetAsync(List, "?deleted=only&maxMinutes=15")).ShouldBe(["gone12"]);
        Slugs(await GetAsync(List, "?deleted=only&minMinutes=13")).ShouldBeEmpty();
        Slugs(await GetAsync(List, "?deleted=include&maxMinutes=15")).ShouldBe(["gone12", "t10", "t15"]);
        Slugs(await GetAsync(List, "?deleted=include")).Length.ShouldBe(6);
    }

    [Fact]
    public async Task List_CombinedWithTheTextSearch_BothApply()
    {
        await StartSeededAsync();

        Slugs(await GetAsync(List, "?q=t1&maxMinutes=15")).ShouldBe(["t10", "t15"]);
        Slugs(await GetAsync(List, "?q=t16&maxMinutes=15")).ShouldBeEmpty();
        Slugs(await GetAsync(List, "?q=t30&minMinutes=30")).ShouldBe(["t30"]);
    }

    [Fact]
    public async Task List_TotalAndPaging_ReflectTheFilter()
    {
        await StartSeededAsync();

        var first = await GetAsync(List, "?maxMinutes=30&pageSize=3&page=1&sort=minutesAsc");
        var second = await GetAsync(List, "?maxMinutes=30&pageSize=3&page=2&sort=minutesAsc");
        var beyond = await GetAsync(List, "?maxMinutes=30&pageSize=3&page=3&sort=minutesAsc");

        first.GetProperty("totalCount").GetInt32().ShouldBe(4, "0, 10, 15, 16, 30 minus the 0-minute recipe, with max=30 -> 4");
        second.GetProperty("totalCount").GetInt32().ShouldBe(4);
        first.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()).ShouldBe(["t10", "t15", "t16"]);
        second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()).ShouldBe(["t30"]);
        second.GetProperty("page").GetInt32().ShouldBe(2);
        beyond.GetProperty("items").GetArrayLength().ShouldBe(0);
        beyond.GetProperty("totalCount").GetInt32().ShouldBe(4);
    }

    [Fact]
    public async Task List_ReturnedRowsCarryTheirMinutes_WithinTheRange()
    {
        await StartSeededAsync();

        var json = await GetAsync(List, "?minMinutes=10&maxMinutes=16");

        json.GetProperty("items").EnumerateArray().ShouldAllBe(i => i.GetProperty("minutes").GetInt32() >= 10 && i.GetProperty("minutes").GetInt32() <= 16);
    }

    // ---------------------------------------------------------------- review queue

    [Fact]
    public async Task Queue_RowsTotalAndCounts_AllReflectTheFilter()
    {
        await StartSeededAsync();

        var all = await GetAsync(Queue);
        var upTo15 = await GetAsync(Queue, "?maxMinutes=15");
        var from16 = await GetAsync(Queue, "?minMinutes=16");
        var exactly15 = await GetAsync(Queue, "?minMinutes=15&maxMinutes=15");

        all.GetProperty("totalCount").GetInt32().ShouldBe(5);
        all.GetProperty("counts").GetProperty("draft").GetInt32().ShouldBe(9);
        all.GetProperty("counts").GetProperty("reviewed").GetInt32().ShouldBe(1);

        Slugs(upTo15).ShouldBe(["t10", "t15"]);
        upTo15.GetProperty("totalCount").GetInt32().ShouldBe(2);
        upTo15.GetProperty("counts").GetProperty("draft").GetInt32().ShouldBe(3);
        upTo15.GetProperty("counts").GetProperty("reviewed").GetInt32().ShouldBe(1);

        Slugs(from16).ShouldBe(["t16", "t30"]);
        from16.GetProperty("totalCount").GetInt32().ShouldBe(2);
        from16.GetProperty("counts").GetProperty("draft").GetInt32().ShouldBe(4);
        from16.GetProperty("counts").GetProperty("reviewed").GetInt32().ShouldBe(0);

        Slugs(exactly15).ShouldBe(["t15"]);
        exactly15.GetProperty("totalCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Queue_CountsFollowTheTimeFilter_ButNotTheStatusFilter()
    {
        await StartSeededAsync();

        var json = await GetAsync(Queue, "?reviewLang=en&status=draft&maxMinutes=15");

        Slugs(json).ShouldBe(["t10"]);
        json.GetProperty("totalCount").GetInt32().ShouldBe(1);
        json.GetProperty("counts").GetProperty("draft").GetInt32().ShouldBe(1);
        json.GetProperty("counts").GetProperty("reviewed").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Queue_CombinedWithCourse_AndSearch_BothApply()
    {
        await StartSeededAsync();

        Slugs(await GetAsync(Queue, "?course=dessert&maxMinutes=15")).ShouldBe(["t10"]);
        Slugs(await GetAsync(Queue, "?course=main&minMinutes=16")).ShouldBe(["t30"]);
        Slugs(await GetAsync(Queue, "?search=t1&maxMinutes=15")).ShouldBe(["t10", "t15"]);
    }

    [Fact]
    public async Task Queue_Pages_WithTheFilter()
    {
        await StartSeededAsync();

        var first = await GetAsync(Queue, "?minMinutes=10&pageSize=2&page=1");
        var second = await GetAsync(Queue, "?minMinutes=10&pageSize=2&page=2");
        var third = await GetAsync(Queue, "?minMinutes=10&pageSize=2&page=3");

        first.GetProperty("totalCount").GetInt32().ShouldBe(4);
        first.GetProperty("items").GetArrayLength().ShouldBe(2);
        second.GetProperty("items").GetArrayLength().ShouldBe(2);
        third.GetProperty("items").GetArrayLength().ShouldBe(0);
        Slugs(first).Concat(Slugs(second)).Order().ShouldBe(["t10", "t15", "t16", "t30"]);
    }

    // ---------------------------------------------------------------- invalid

    [Theory]
    [InlineData(List)]
    [InlineData(Queue)]
    public async Task BadBounds_Are400_WithCamelCaseKeys(string path)
    {
        await StartSeededAsync();

        (string Query, string Key)[] bad =
        [
            ("?minMinutes=0", "minMinutes"),
            ("?minMinutes=-1", "minMinutes"),
            ("?minMinutes=1441", "minMinutes"),
            ("?maxMinutes=0", "maxMinutes"),
            ("?maxMinutes=1441", "maxMinutes"),
            ("?minMinutes=30&maxMinutes=15", "maxMinutes"),
        ];

        foreach (var (query, key) in bad)
        {
            using var response = await App.GetAsync(path + query, _token);
            (await response.ShouldBeValidationProblemAsync()).ShouldBe([key], query);
        }
    }

    [Theory]
    [InlineData(List, "minMinutes")]
    [InlineData(List, "maxMinutes")]
    [InlineData(Queue, "minMinutes")]
    [InlineData(Queue, "maxMinutes")]
    public async Task ANonNumericBound_BehavesLikeANonNumericPage(string path, string parameter)
    {
        await StartSeededAsync();

        using var badPage = await App.GetAsync($"{path}?page=abc", _token);
        using var badBound = await App.GetAsync($"{path}?{parameter}=abc", _token);

        badBound.StatusCode.ShouldBe(badPage.StatusCode);
        badBound.StatusCode.ShouldNotBe(HttpStatusCode.InternalServerError);
        badBound.Content.Headers.ContentType?.MediaType.ShouldBe(badPage.Content.Headers.ContentType?.MediaType);
        if ((int)badBound.StatusCode >= 400)
        {
            var pageProblem = JsonDocument.Parse(await badPage.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
            var boundProblem = JsonDocument.Parse(await badBound.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
            boundProblem.GetProperty("type").GetString().ShouldBe(pageProblem.GetProperty("type").GetString());
            boundProblem.GetProperty("status").GetInt32().ShouldBe(pageProblem.GetProperty("status").GetInt32());
        }
    }

    [Theory]
    [InlineData(List)]
    [InlineData(Queue)]
    public async Task TheBoundsNeedASession(string path)
    {
        await StartSeededAsync();

        using var response = await App.GetAsync(path + "?maxMinutes=15");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
