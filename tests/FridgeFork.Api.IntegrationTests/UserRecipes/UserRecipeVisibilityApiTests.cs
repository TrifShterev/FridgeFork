using System.Net;
using System.Net.Http.Headers;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.UserRecipes;

/// <summary>
/// "My recipes" visibility end to end against SQL Server (the real handlers, the real store, the real EF Core rows): a
/// submission chooses Private or Public; an approval makes it so and puts it in the author's My Kitchen; a private recipe is
/// 404 for everyone but its author and an admin; a visibility change waits for an admin and is not counted against the daily
/// submission limit; a decline keeps the recipe in My Kitchen; own recipes do not count against the saved-recipe cap; account
/// self-deletion. Each test starts its own host on a freshly seeded database.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class UserRecipeVisibilityApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private const string MeRecipes = "/api/v1/me/recipes";
    private const string AdminSubmissions = "/api/v1/admin/submissions";
    private const string AdminRecipes = "/api/v1/admin/recipes";
    private const string SavedRecipes = "/api/v1/me/saved-recipes";
    private const string Dashboard = "/api/v1/me/dashboard?lang=en";

    /// <summary>A valid one-ingredient English recipe; `visibility` is "private" or "public".</summary>
    private static object Body(string title, string visibility) => new
    {
        lang = "en",
        title,
        description = (string?)null,
        baseServings = 2,
        minutes = 20,
        prepMinutes = (int?)null,
        cookMinutes = (int?)null,
        difficulty = (string?)null,
        course = "starter",
        cuisine = (string?)null,
        ingredients = new[]
        {
            new { productId = ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300 }, isOptional = false, note = (string?)null },
        },
        steps = new[] { "Cook it." },
        visibility,
    };

    /// <summary>Submits a recipe as <paramref name="bearer"/> and returns its id, slug and etag (asserts 201).</summary>
    private async Task<(string Id, string Slug)> SubmitAsync(string bearer, string title, string visibility)
    {
        using var response = await App.PostAsync(MeRecipes, Body(title, visibility), bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        return (json.GetProperty("id").GetString()!, json.GetProperty("slug").GetString()!);
    }

    /// <summary>The recipe's current etag as the admin sees it (the approve and decline endpoints need it in If-Match).</summary>
    private async Task<string> AdminEtagAsync(string adminBearer, string id)
    {
        using var response = await App.GetAsync($"{AdminRecipes}/{id}", adminBearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("etag").GetString()!;
    }

    /// <summary>Approves a pending submission or a visibility change; asserts 200 and returns the recipe.</summary>
    private async Task<System.Text.Json.JsonElement> ApproveAsync(string adminBearer, string id)
    {
        var etag = await AdminEtagAsync(adminBearer, id);
        using var response = await App.SendAsync(
            HttpMethod.Post,
            $"{AdminSubmissions}/{id}/approve",
            bearer: adminBearer,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>The author's list entry for one recipe id (the list carries the current etag and status).</summary>
    private async Task<System.Text.Json.JsonElement> MineAsync(string bearer, string id)
    {
        using var response = await App.GetAsync(MeRecipes, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        return json.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);
    }

    private static bool HasSlug(System.Text.Json.JsonElement list, string slug) =>
        list.EnumerateArray().Any(item => item.GetProperty("slug").GetString() == slug);

    private async Task<System.Text.Json.JsonElement> DashboardCardAsync(string bearer, string slug)
    {
        using var response = await App.GetAsync(Dashboard, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        return json.GetProperty("recipes").EnumerateArray().Single(card => card.GetProperty("recipe").GetProperty("slug").GetString() == slug);
    }

    [Fact]
    public async Task APrivateApprovedRecipe_IsFor404ToGuestsAndOtherUsers_AndShownToItsAuthor_WithTheCacheHeaders()
    {
        await StartSeededAsync();
        var (author, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, otherSession) = await SignedInAsync(RoleLevel.User);
        var (admin, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, slug) = await SubmitAsync(authorSession.AccessToken, "Lemon soup private", "private");
        await ApproveAsync(adminSession.AccessToken, id);

        using (var guest = await App.GetAsync($"/api/v1/recipes/{slug}"))
        {
            guest.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            AssertPrivateCacheHeaders(guest);
        }

        using (var other = await App.GetAsync($"/api/v1/recipes/{slug}", otherSession.AccessToken))
        {
            other.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            AssertPrivateCacheHeaders(other);
        }

        using (var own = await App.GetAsync($"/api/v1/recipes/{slug}", authorSession.AccessToken))
        {
            own.StatusCode.ShouldBe(HttpStatusCode.OK);
            AssertPrivateCacheHeaders(own);
            var json = await TestApp.JsonAsync(own);
            json.GetProperty("visibility").GetString().ShouldBe("private");
            json.GetProperty("isMine").GetBoolean().ShouldBeTrue();
        }

        using (var reviewer = await App.GetAsync($"/api/v1/recipes/{slug}", adminSession.AccessToken))
        {
            reviewer.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await TestApp.JsonAsync(reviewer)).GetProperty("isMine").GetBoolean().ShouldBeFalse();
        }

        // Not listed: the search does not find it, for anyone.
        using (var search = await App.GetAsync($"/api/v1/recipes/search?q={Uri.EscapeDataString("Lemon soup private")}&lang=en", authorSession.AccessToken))
        {
            search.StatusCode.ShouldBe(HttpStatusCode.OK);
            HasSlug((await TestApp.JsonAsync(search)).GetProperty("items"), slug).ShouldBeFalse();
        }

        // Approved into the author's My Kitchen, marked as their own.
        var card = await DashboardCardAsync(authorSession.AccessToken, slug);
        card.GetProperty("isMine").GetBoolean().ShouldBeTrue();
        (await MineAsync(authorSession.AccessToken, id)).GetProperty("inKitchen").GetBoolean().ShouldBeTrue();
        (await MineAsync(authorSession.AccessToken, id)).GetProperty("status").GetString().ShouldBe("private");
        author.Id.ShouldNotBe(Guid.Empty);
        admin.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task APublicApprovedRecipe_IsListed_AndShowsTheAuthorsName()
    {
        await StartSeededAsync();
        var (author, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, slug) = await SubmitAsync(authorSession.AccessToken, "Public lemon soup", "public");
        await ApproveAsync(adminSession.AccessToken, id);

        using var page = await App.GetAsync($"/api/v1/recipes/{slug}");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(page);
        json.GetProperty("visibility").GetString().ShouldBe("public");
        json.GetProperty("authorName").GetString().ShouldNotBeNullOrWhiteSpace();

        using var search = await App.GetAsync($"/api/v1/recipes/search?q={Uri.EscapeDataString("Public lemon soup")}&lang=en", authorSession.AccessToken);
        HasSlug((await TestApp.JsonAsync(search)).GetProperty("items"), slug).ShouldBeTrue();
        author.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task AVisibilityRequest_WaitsForAnAdmin_AndIsNotCountedAgainstTheDailyLimit()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Request lemon soup", "private");
        await ApproveAsync(adminSession.AccessToken, id);
        var before = (await TestApp.JsonAsync(await App.GetAsync(MeRecipes, authorSession.AccessToken))).GetProperty("submissionsLast24Hours").GetInt32();

        var etag = (await MineAsync(authorSession.AccessToken, id)).GetProperty("etag").GetString()!;
        using (var request = await App.SendAsync(
                   HttpMethod.Post,
                   $"{MeRecipes}/{id}/visibility-request",
                   new { visibility = "public" },
                   authorSession.AccessToken,
                   headers: new Dictionary<string, string> { ["If-Match"] = etag }))
        {
            request.StatusCode.ShouldBe(HttpStatusCode.OK, await request.Content.ReadAsStringAsync(Token));
            (await TestApp.JsonAsync(request)).GetProperty("requestedVisibility").GetString().ShouldBe("public");
        }

        var after = await MineAsync(authorSession.AccessToken, id);
        after.GetProperty("status").GetString().ShouldBe("private");
        after.GetProperty("requestedVisibility").GetString().ShouldBe("public");
        after.GetProperty("canRequestVisibilityChange").GetBoolean().ShouldBeFalse();
        (await TestApp.JsonAsync(await App.GetAsync(MeRecipes, authorSession.AccessToken))).GetProperty("submissionsLast24Hours").GetInt32().ShouldBe(before);

        using var queue = await App.GetAsync(AdminSubmissions, adminSession.AccessToken);
        var item = (await TestApp.JsonAsync(queue)).GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("recipeId").GetString() == id);
        item.GetProperty("kind").GetString().ShouldBe("visibilityChange");
    }

    [Fact]
    public async Task AVisibilityRequest_IsRefusedOnAPendingRecipe_AndForTheVisibilityItAlreadyHas()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Pending lemon soup", "private");

        using (var pending = await App.SendAsync(
                   HttpMethod.Post,
                   $"{MeRecipes}/{id}/visibility-request",
                   new { visibility = "public" },
                   authorSession.AccessToken,
                   headers: new Dictionary<string, string> { ["If-Match"] = (await MineAsync(authorSession.AccessToken, id)).GetProperty("etag").GetString()! }))
        {
            await AssertCodeAsync(pending, HttpStatusCode.Conflict, "conflict", "recipe-not-approved");
        }

        await ApproveAsync(adminSession.AccessToken, id);
        using var same = await App.SendAsync(
            HttpMethod.Post,
            $"{MeRecipes}/{id}/visibility-request",
            new { visibility = "private" },
            authorSession.AccessToken,
            headers: new Dictionary<string, string> { ["If-Match"] = (await MineAsync(authorSession.AccessToken, id)).GetProperty("etag").GetString()! });
        await AssertCodeAsync(same, HttpStatusCode.Conflict, "conflict", "visibility-unchanged");
    }

    [Fact]
    public async Task ADeclinedVisibilityChange_KeepsTheRecipeInMyKitchen_AndShowsTheAdminsNote()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Declined lemon soup", "private");
        await ApproveAsync(adminSession.AccessToken, id);
        using (var request = await App.SendAsync(
                   HttpMethod.Post,
                   $"{MeRecipes}/{id}/visibility-request",
                   new { visibility = "public" },
                   authorSession.AccessToken,
                   headers: new Dictionary<string, string> { ["If-Match"] = (await MineAsync(authorSession.AccessToken, id)).GetProperty("etag").GetString()! }))
        {
            request.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var etag = await AdminEtagAsync(adminSession.AccessToken, id);
        using var decline = await App.SendAsync(
            HttpMethod.Post,
            $"{AdminSubmissions}/{id}/decline-visibility",
            new { note = "Keep it private for now." },
            adminSession.AccessToken,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        decline.StatusCode.ShouldBe(HttpStatusCode.OK, await decline.Content.ReadAsStringAsync(Token));

        var mine = await MineAsync(authorSession.AccessToken, id);
        mine.GetProperty("status").GetString().ShouldBe("private");
        mine.GetProperty("requestedVisibility").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        mine.GetProperty("moderationNote").GetString().ShouldBe("Keep it private for now.");
        mine.GetProperty("inKitchen").GetBoolean().ShouldBeTrue();
    }

    /// <summary>Rejects a pending submission with a note; asserts 200.</summary>
    private async Task RejectAsync(string adminBearer, string id, string note)
    {
        var etag = await AdminEtagAsync(adminBearer, id);
        using var response = await App.SendAsync(
            HttpMethod.Post,
            $"{AdminSubmissions}/{id}/reject",
            new { note },
            adminBearer,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task APrivateSubmission_IsRejected_KeepsThePrivateChoice_AndApprovingItMakesItPrivate()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, slug) = await SubmitAsync(authorSession.AccessToken, "Rejected private soup", "private");

        await RejectAsync(adminSession.AccessToken, id, "Needs more detail.");

        // Rejected: the note and the author's Private choice are kept (what the recipe gets when approved), and there is
        // no open change request to make.
        var rejected = await MineAsync(authorSession.AccessToken, id);
        rejected.GetProperty("status").GetString().ShouldBe("rejected");
        rejected.GetProperty("moderationNote").GetString().ShouldBe("Needs more detail.");
        rejected.GetProperty("requestedVisibility").GetString().ShouldBe("private");
        rejected.GetProperty("canRequestVisibilityChange").GetBoolean().ShouldBeFalse();

        await ApproveAsync(adminSession.AccessToken, id);

        // Approved directly from the rejection: Private (not Public), no note, still in My Kitchen.
        using (var guest = await App.GetAsync($"/api/v1/recipes/{slug}"))
        {
            guest.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using (var own = await App.GetAsync($"/api/v1/recipes/{slug}", authorSession.AccessToken))
        {
            own.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await TestApp.JsonAsync(own)).GetProperty("visibility").GetString().ShouldBe("private");
        }

        var approved = await MineAsync(authorSession.AccessToken, id);
        approved.GetProperty("status").GetString().ShouldBe("private");
        approved.GetProperty("requestedVisibility").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        approved.GetProperty("moderationNote").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        approved.GetProperty("inKitchen").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ARejectedRecipeWithAStoredRequest_IsNotInTheQueue_AndTheVisibilityDecisionsAreRefused()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Queue-less soup", "private");
        await RejectAsync(adminSession.AccessToken, id, "Not yet.");

        using (var queue = await App.GetAsync(AdminSubmissions, adminSession.AccessToken))
        {
            queue.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await TestApp.JsonAsync(queue)).GetProperty("items").EnumerateArray()
                .Any(entry => entry.GetProperty("recipeId").GetString() == id)
                .ShouldBeFalse("a rejected recipe waits for the author, not for a decision");
        }

        // There is no open visibility change to decline, although the rejected recipe keeps its requested visibility.
        using (var decline = await App.SendAsync(
                   HttpMethod.Post,
                   $"{AdminSubmissions}/{id}/decline-visibility",
                   new { note = "No." },
                   adminSession.AccessToken,
                   headers: new Dictionary<string, string> { ["If-Match"] = await AdminEtagAsync(adminSession.AccessToken, id) }))
        {
            await AssertCodeAsync(decline, HttpStatusCode.Conflict, "conflict", "no-visibility-request");
        }

        using (var request = await App.SendAsync(
                   HttpMethod.Post,
                   $"{MeRecipes}/{id}/visibility-request",
                   new { visibility = "public" },
                   authorSession.AccessToken,
                   headers: new Dictionary<string, string> { ["If-Match"] = (await MineAsync(authorSession.AccessToken, id)).GetProperty("etag").GetString()! }))
        {
            await AssertCodeAsync(request, HttpStatusCode.Conflict, "conflict", "recipe-not-approved");
        }
    }

    [Fact]
    public async Task AnApprovedVisibilityChange_SwitchesTheRecipe_AndLeavesMyKitchenAlone()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, slug) = await SubmitAsync(authorSession.AccessToken, "Switching lemon soup", "private");
        await ApproveAsync(adminSession.AccessToken, id);
        using (var request = await App.SendAsync(
                   HttpMethod.Post,
                   $"{MeRecipes}/{id}/visibility-request",
                   new { visibility = "public" },
                   authorSession.AccessToken,
                   headers: new Dictionary<string, string> { ["If-Match"] = (await MineAsync(authorSession.AccessToken, id)).GetProperty("etag").GetString()! }))
        {
            request.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await ApproveAsync(adminSession.AccessToken, id);

        using var page = await App.GetAsync($"/api/v1/recipes/{slug}");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(page)).GetProperty("visibility").GetString().ShouldBe("public");
        var mine = await MineAsync(authorSession.AccessToken, id);
        mine.GetProperty("status").GetString().ShouldBe("public");
        mine.GetProperty("requestedVisibility").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        mine.GetProperty("inKitchen").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ARecipeRemovedFromMyKitchen_StaysInMyRecipes_AndCanBeAddedBack()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Removable lemon soup", "private");
        await ApproveAsync(adminSession.AccessToken, id);

        using (var removed = await App.SendAsync(HttpMethod.Delete, $"{SavedRecipes}/{id}", bearer: authorSession.AccessToken))
        {
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var afterRemove = await MineAsync(authorSession.AccessToken, id);
        afterRemove.GetProperty("inKitchen").GetBoolean().ShouldBeFalse();
        afterRemove.GetProperty("status").GetString().ShouldBe("private");

        using (var added = await App.SendAsync(HttpMethod.Put, $"{SavedRecipes}/{id}", bearer: authorSession.AccessToken))
        {
            added.StatusCode.ShouldBe(HttpStatusCode.NoContent, await added.Content.ReadAsStringAsync(Token));
        }

        (await MineAsync(authorSession.AccessToken, id)).GetProperty("inKitchen").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task OwnRecipes_DoNotCountAgainstTheSavedRecipeCap_OfAFreeAccount()
    {
        // A Free account may save one catalogue recipe. Its own approved recipe is in My Kitchen and does not use up that one.
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Cap lemon soup", "private");
        await ApproveAsync(adminSession.AccessToken, id);

        using (var catalogue = await App.SendAsync(HttpMethod.Put, $"{SavedRecipes}/{ShoppingSeed.Soup}", bearer: authorSession.AccessToken))
        {
            catalogue.StatusCode.ShouldBe(HttpStatusCode.NoContent, await catalogue.Content.ReadAsStringAsync(Token));
        }

        using var second = await App.SendAsync(HttpMethod.Put, $"{SavedRecipes}/{ShoppingSeed.Pasta}", bearer: authorSession.AccessToken);
        await AssertCodeAsync(second, HttpStatusCode.Conflict, "conflict", "saved-limit-reached");
    }

    [Fact]
    public async Task AnotherUsersPrivateRecipe_CannotBeSaved_AndLooksUnknown()
    {
        await StartSeededAsync();
        var (_, authorSession) = await SignedInAsync(RoleLevel.User);
        var (_, otherSession) = await SignedInAsync(RoleLevel.User);
        var (_, adminSession) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await SubmitAsync(authorSession.AccessToken, "Hidden lemon soup", "private");
        await ApproveAsync(adminSession.AccessToken, id);

        using var response = await App.SendAsync(HttpMethod.Put, $"{SavedRecipes}/{id}", bearer: otherSession.AccessToken);
        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task DeletingMyAccount_NeedsThePassword_EndsEverySession_AndIsAudited()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.User);
        var refresh = session.RefreshToken;

        using (var wrong = await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { password = "Not-the-right-passw0rd!" }, session.AccessToken))
        {
            await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-password");
        }

        using (var deleted = await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { password = user.Password }, session.AccessToken))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Token));
        }

        using (var me = await App.GetAsync("/api/v1/me", session.AccessToken))
        {
            me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var renewed = await App.RefreshAsync(refresh))
        {
            renewed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await App.AuditAsync("users.self-delete")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task AnAdmin_CannotDeleteTheirOwnAccount_Through_Self_Service()
    {
        await StartSeededAsync();
        var (admin, session) = await SignedInAsync(RoleLevel.Admin);

        using var response = await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { password = admin.Password }, session.AccessToken);

        await AssertCodeAsync(response, HttpStatusCode.Forbidden, "forbidden", "account-not-deletable");
    }

    [Fact]
    public async Task AGuest_CannotDeleteAnAccount()
    {
        await StartSeededAsync();

        using var response = await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { password = "anything" });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>An RFC 7807 answer of the given status and type whose 'code' extension is the given business code.</summary>
    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string type, string code)
    {
        var json = await response.ShouldBeProblemAsync(status, type);
        json.GetProperty("code").GetString().ShouldBe(code);
    }

    private static void AssertPrivateCacheHeaders(HttpResponseMessage response)
    {
        response.Headers.GetValues("Vary").SelectMany(value => value.Split(',')).Select(value => value.Trim())
            .Any(value => string.Equals(value, "Authorization", StringComparison.OrdinalIgnoreCase))
            .ShouldBeTrue();
        response.Headers.CacheControl.ShouldNotBeNull();
        response.Headers.CacheControl!.Private.ShouldBeTrue();
        response.Headers.CacheControl.NoCache.ShouldBeTrue();
    }
}
