using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Comments;

/// <summary>Admin → Comments: access, the audit trail, no-op commands, the status filters and the search.</summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class AdminCommentTests(SqlServerFixture database) : CommentTestBase(database)
{
    private static JsonElement[] Items(JsonElement list) => [.. list.GetProperty("items").EnumerateArray()];

    private async Task<JsonElement> AdminListOkAsync(Actor admin, string? query = null)
    {
        using var response = await AdminListAsync(admin, query);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        return await TestApp.JsonAsync(response);
    }

    private async Task<Guid[]> IdsAsync(Actor admin, string? query = null) =>
        [.. Items(await AdminListOkAsync(admin, query)).Select(i => i.GetProperty("id").GetGuid())];

    // ---------------------------------------------------------------- access

    [Fact]
    public async Task Guest_On_AdminCommentRoutes_Is401()
    {
        await StartCommentsAsync();

        using var list = await AdminListAsync(null);
        using var hide = await AdminActAsync(null, "hide", Guid.NewGuid());

        await list.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        await hide.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("list")]
    [InlineData("edit")]
    [InlineData("hide")]
    [InlineData("unhide")]
    [InlineData("delete")]
    [InlineData("restore")]
    public async Task User_On_EveryAdminCommentRoute_Is403_AndNothingChanges(string route)
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "untouchable");

        using var response = route == "list" ? await AdminListAsync(ann) : await AdminActAsync(ann, route, id);

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        var row = await RowAsync(id);
        (row.Body, row.EditedAt, row.HiddenAt, row.DeletedAt).ShouldBe(("untouchable", null, null, null));
        (await App.AuditAsync()).Where(a => a.Action.StartsWith("comments.", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ProUser_Is403_Too()
    {
        await StartCommentsAsync();
        var pro = await SignInAsync(Roles.Pro);

        using var response = await AdminListAsync(pro);

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task AnAdmin_WithoutASecondFactor_HasNoSessionAtAll()
    {
        // An admin without an authenticator is told to enrol and gets no token, so there is nothing to call with.
        await StartCommentsAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);

        using var login = await App.LoginRawAsync(admin.Email, admin.Password);

        (await TestApp.JsonAsync(login)).GetProperty("status").GetString().ShouldBe("enrolmentRequired");
        using var withoutToken = await AdminListAsync(null);
        await withoutToken.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    // ---------------------------------------------------------------- the moderation actions and their audit rows

    [Theory]
    [InlineData("edit", "comments.edit")]
    [InlineData("hide", "comments.hide")]
    [InlineData("unhide", "comments.unhide")]
    [InlineData("delete", "comments.delete")]
    [InlineData("restore", "comments.restore")]
    public async Task EachAdminAction_WritesExactlyOneAuditRow(string verb, string action)
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "audited text");
        // Put the comment in the state the verb changes: unhide needs a hidden comment, restore a deleted one.
        if (verb == "unhide")
        {
            await AdminOkAsync(admin, "hide", id);
        }

        if (verb == "restore")
        {
            await AdminOkAsync(admin, "delete", id);
        }

        var before = (await App.AuditAsync(action)).Count;

        await AdminOkAsync(admin, verb, id);

        var rows = (await App.AuditAsync(action)).Skip(before).ToList();
        var row = rows.ShouldHaveSingleItem();
        row.ActorId.ShouldBe(admin.Id);
        row.TargetType.ShouldBe("Comment");
        row.TargetId.ShouldBe(id.ToString());
        row.At.ShouldNotBe(default);
        var details = JsonDocument.Parse(row.DetailsJson.ShouldNotBeNull()).RootElement;
        details.GetProperty("recipeId").GetGuid().ShouldBe(Soup);
        details.GetProperty("authorId").GetGuid().ShouldBe(ann.Id);
        if (verb == "edit")
        {
            details.GetProperty("previousBody").GetString().ShouldBe("audited text");
        }
    }

    [Fact]
    public async Task EditAudit_KeepsOnlyTheFirst500CharactersOfThePreviousText()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, new string('x', 1500));

        await AdminOkAsync(admin, "edit", id, new { body = "short" });

        var details = JsonDocument.Parse((await App.AuditAsync("comments.edit")).Single().DetailsJson!).RootElement;
        details.GetProperty("previousBody").GetString()!.Length.ShouldBe(500);
    }

    [Fact]
    public async Task NoOpCommands_ChangeNothing_AndWriteNoAuditRow()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "stable");

        await AdminOkAsync(admin, "unhide", id);
        await AdminOkAsync(admin, "restore", id);
        await AdminOkAsync(admin, "edit", id, new { body = "stable" });
        await AdminOkAsync(admin, "hide", id);
        await AdminOkAsync(admin, "hide", id);
        await AdminOkAsync(admin, "delete", id);
        await AdminOkAsync(admin, "delete", id);

        (await App.AuditAsync("comments.unhide")).ShouldBeEmpty();
        (await App.AuditAsync("comments.restore")).ShouldBeEmpty();
        (await App.AuditAsync("comments.edit")).ShouldBeEmpty();
        (await App.AuditAsync("comments.hide")).ShouldHaveSingleItem();
        (await App.AuditAsync("comments.delete")).ShouldHaveSingleItem();
        (await RowAsync(id)).EditedAt.ShouldBeNull();
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("hide")]
    [InlineData("unhide")]
    [InlineData("delete")]
    [InlineData("restore")]
    public async Task UnknownComment_Is404_AndWritesNoAuditRow(string verb)
    {
        await StartCommentsAsync();
        var admin = await SignInAsync(Roles.Admin);

        using var response = await AdminActAsync(admin, verb, Guid.NewGuid());

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await App.AuditAsync()).Where(a => a.Action.StartsWith("comments.", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AdminEdit_BadBody_IsAValidationProblem()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "keep me");

        using var response = await AdminActAsync(admin, "edit", id, new { body = new string('a', 2001) });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("body");
        (await RowAsync(id)).Body.ShouldBe("keep me");
    }

    [Fact]
    public async Task AdminDeleteThenRestore_BringsTheCommentBack_AlsoOneTheAuthorDeleted()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var byAdmin = await PostIdAsync(ann, Soup, "admin deletes this");
        App.Clock.Advance(TimeSpan.FromSeconds(5));
        var byAuthor = await PostIdAsync(ann, Soup, "author deletes this");
        await AdminOkAsync(admin, "delete", byAdmin);
        using (var response = await DeleteAsync(ann, byAuthor))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        Threads(await ListAsync(null, Soup)).ShouldBeEmpty();
        await AdminOkAsync(admin, "restore", byAdmin);
        await AdminOkAsync(admin, "restore", byAuthor);

        IdsOf(Flat(await ListAsync(null, Soup))).ShouldBe([byAuthor, byAdmin]);
        var row = await RowAsync(byAuthor);
        (row.DeletedAt, row.DeletedBy).ShouldBe((null, null));
    }

    [Fact]
    public async Task UnhideOfADeletedComment_KeepsItDeleted_AndRestoreOfAHiddenOneKeepsItHidden()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "both");
        await AdminOkAsync(admin, "hide", id);
        await AdminOkAsync(admin, "delete", id);

        await AdminOkAsync(admin, "unhide", id);
        var afterUnhide = await RowAsync(id);
        await AdminOkAsync(admin, "hide", id);
        await AdminOkAsync(admin, "restore", id);
        var afterRestore = await RowAsync(id);

        afterUnhide.HiddenAt.ShouldBeNull();
        afterUnhide.DeletedAt.ShouldNotBeNull();
        afterRestore.DeletedAt.ShouldBeNull();
        afterRestore.HiddenAt.ShouldNotBeNull();
        Threads(await ListAsync(null, Soup)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the list

    [Fact]
    public async Task List_IsNewestFirst_WithTheRowFieldsTheAdminNeeds()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Ann");
        var admin = await SignInAsync(Roles.Admin);
        var first = await PostIdAsync(ann, Soup, "first");
        App.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await PostIdAsync(ann, Pasta, "second");

        var list = await AdminListOkAsync(admin, "lang=en");

        Items(list).Select(i => i.GetProperty("id").GetGuid()).ShouldBe([second, first]);
        list.GetProperty("totalCount").GetInt32().ShouldBe(2);
        var row = Items(list)[1];
        row.GetProperty("recipeId").GetGuid().ShouldBe(Soup);
        row.GetProperty("recipeSlug").GetString().ShouldBe("tomato-soup");
        row.GetProperty("recipeTitle").GetString().ShouldBe("Tomato soup");
        row.GetProperty("authorName").GetString().ShouldBe("Ann");
        row.GetProperty("authorEmail").GetString().ShouldBe(ann.User.Email);
        row.GetProperty("body").GetString().ShouldBe("first");
        row.GetProperty("isHidden").GetBoolean().ShouldBeFalse();
        row.GetProperty("isDeleted").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task List_RecipeTitle_FollowsTheRequestLanguage()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        await PostIdAsync(ann, Soup, "titled");

        var bg = Items(await AdminListOkAsync(admin, "lang=bg")).Single().GetProperty("recipeTitle").GetString();
        var fi = Items(await AdminListOkAsync(admin, "lang=fi")).Single().GetProperty("recipeTitle").GetString();

        bg.ShouldBe("Доматена супа");
        fi.ShouldBe("Tomaattikeitto");
    }

    [Fact]
    public async Task List_StatusFilters_SelectVisibleHiddenAndDeleted()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var visible = await PostIdAsync(ann, Soup, "visible");
        var hidden = await PostIdAsync(ann, Soup, "hidden");
        var deleted = await PostIdAsync(ann, Soup, "deleted");
        var both = await PostIdAsync(ann, Soup, "hidden and deleted");
        await AdminOkAsync(admin, "hide", hidden);
        await AdminOkAsync(admin, "delete", deleted);
        await AdminOkAsync(admin, "hide", both);
        await AdminOkAsync(admin, "delete", both);

        var all = await IdsAsync(admin);
        var onlyVisible = await IdsAsync(admin, "status=visible");
        var onlyHidden = await IdsAsync(admin, "status=hidden");
        var onlyDeleted = await IdsAsync(admin, "status=deleted");
        var explicitAll = await IdsAsync(admin, "status=all");

        all.ToHashSet().ShouldBe([visible, hidden, deleted, both], ignoreOrder: true);
        explicitAll.Length.ShouldBe(4);
        onlyVisible.ShouldBe([visible]);
        onlyHidden.ToHashSet().ShouldBe([hidden, both], ignoreOrder: true);
        onlyDeleted.ToHashSet().ShouldBe([deleted, both], ignoreOrder: true);
    }

    [Fact]
    public async Task List_ShowsTheBodyOfRemovedComments_ToTheAdmin()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "moderate this text");
        await AdminOkAsync(admin, "hide", id);
        await AdminOkAsync(admin, "delete", id);

        var row = Items(await AdminListOkAsync(admin)).Single();

        row.GetProperty("body").GetString().ShouldBe("moderate this text");
        row.GetProperty("isHidden").GetBoolean().ShouldBeTrue();
        row.GetProperty("isDeleted").GetBoolean().ShouldBeTrue();
        row.GetProperty("hiddenAt").ValueKind.ShouldBe(JsonValueKind.String);
        row.GetProperty("deletedAt").ValueKind.ShouldBe(JsonValueKind.String);
    }

    [Fact]
    public async Task List_ExcludesCommentsOfSoftDeletedRecipes()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var onSoup = await PostIdAsync(ann, Soup, "on the soup");
        var onPasta = await PostIdAsync(ann, Pasta, "on the pasta");
        await WithDbAsync(async db =>
        {
            var recipe = db.Recipes.Single(r => r.Id == Soup);
            recipe.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Token);
        });

        var ids = await IdsAsync(admin);

        ids.ShouldBe([onPasta]);
        ids.ShouldNotContain(onSoup);
        (await AdminListOkAsync(admin)).GetProperty("totalCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task List_IsPaged()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        await WithDbAsync(async db =>
        {
            for (var i = 0; i < 7; i++)
            {
                db.Comments.Add(new FridgeFork.Domain.Comments.Comment { Id = Guid.NewGuid(), RecipeId = Soup, AuthorId = ann.Id, Body = $"c{i}", CreatedAt = DateTime.UtcNow.AddMinutes(-i) });
            }

            await db.SaveChangesAsync(Token);
        });

        var page1 = await AdminListOkAsync(admin, "pageSize=3&page=1");
        var page3 = await AdminListOkAsync(admin, "pageSize=3&page=3");

        Items(page1).Length.ShouldBe(3);
        page1.GetProperty("totalCount").GetInt32().ShouldBe(7);
        page1.GetProperty("pageSize").GetInt32().ShouldBe(3);
        Items(page1).Select(i => i.GetProperty("body").GetString()).ShouldBe(["c0", "c1", "c2"]);
        Items(page3).Select(i => i.GetProperty("body").GetString()).ShouldBe(["c6"]);
    }

    [Theory]
    [InlineData("status=bogus", "status")]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=101", "pageSize")]
    [InlineData("page=0", "page")]
    public async Task List_BadQuery_IsAValidationProblem(string query, string field)
    {
        await StartCommentsAsync();
        var admin = await SignInAsync(Roles.Admin);

        using var response = await AdminListAsync(admin, query);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(field);
    }

    [Fact]
    public async Task List_SearchLongerThan100Characters_IsAValidationProblem()
    {
        await StartCommentsAsync();
        var admin = await SignInAsync(Roles.Admin);

        using var response = await AdminListAsync(admin, "q=" + new string('q', 101));

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("q");
    }

    // ---------------------------------------------------------------- the search

    [Fact]
    public async Task Search_MatchesBody_DisplayName_Email_AndRecipeTitleInAnyLanguage()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Annabelle Zed");
        var bob = await SignInAsync(displayName: "Bob");
        var admin = await SignInAsync(Roles.Admin);
        var byAnn = await PostIdAsync(ann, Soup, "plain words");
        var byBob = await PostIdAsync(bob, Pasta, "pineapple pizza");

        var byBody = await IdsAsync(admin, "q=PINEAPPLE");
        var byName = await IdsAsync(admin, "q=annabelle");
        var byEmail = await IdsAsync(admin, "q=" + Uri.EscapeDataString(bob.User.Email));
        var byEnglishTitle = await IdsAsync(admin, "q=tomato%20soup");
        var byBulgarianTitle = await IdsAsync(admin, "q=" + Uri.EscapeDataString("паста"));
        var byFinnishTitle = await IdsAsync(admin, "q=kermapasta");
        var nothing = await IdsAsync(admin, "q=zzzz-no-match");

        byBody.ShouldBe([byBob]);
        byName.ShouldBe([byAnn]);
        byEmail.ShouldBe([byBob]);
        byEnglishTitle.ShouldBe([byAnn]);
        byBulgarianTitle.ShouldBe([byBob]);
        byFinnishTitle.ShouldBe([byBob]);
        nothing.ShouldBeEmpty();
    }

    [Fact]
    public async Task Search_IsContains_NotPrefix()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "prefix MIDDLE suffix");

        (await IdsAsync(admin, "q=middle")).ShouldBe([id]);
    }

    [Fact]
    public async Task Search_PercentUnderscoreAndBracket_AreLiteralCharacters()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var percent = await PostIdAsync(ann, Soup, "it was 100% good");
        await PostIdAsync(ann, Soup, "it was 1000 times good");
        var underscore = await PostIdAsync(ann, Soup, "snake_case here");
        await PostIdAsync(ann, Soup, "snakeXcase here");
        var bracket = await PostIdAsync(ann, Soup, "see [ab] for details");
        await PostIdAsync(ann, Soup, "see a for details");

        (await IdsAsync(admin, "q=" + Uri.EscapeDataString("100%"))).ShouldBe([percent]);
        (await IdsAsync(admin, "q=snake_case")).ShouldBe([underscore]);
        (await IdsAsync(admin, "q=" + Uri.EscapeDataString("[ab]"))).ShouldBe([bracket]);
        (await IdsAsync(admin, "q=%25")).ShouldBe([percent]);
        (await IdsAsync(admin, "q=_")).ShouldBe([underscore]);
    }

    [Fact]
    public async Task Search_CombinesWithTheStatusFilter()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var kept = await PostIdAsync(ann, Soup, "needle visible");
        var hidden = await PostIdAsync(ann, Soup, "needle hidden");
        await PostIdAsync(ann, Soup, "haystack");
        await AdminOkAsync(admin, "hide", hidden);

        (await IdsAsync(admin, "q=needle&status=visible")).ShouldBe([kept]);
        (await IdsAsync(admin, "q=needle&status=hidden")).ShouldBe([hidden]);
    }

    [Fact]
    public async Task List_ErasedAuthor_HasNoNameOrEmail()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Gone");
        var admin = await SignInAsync(Roles.Admin);
        await PostIdAsync(ann, Soup, "orphan");
        await WithDbAsync(async db =>
        {
            db.RefreshTokens.RemoveRange(db.RefreshTokens.Where(t => t.UserId == ann.Id));
            db.Users.Remove(db.Users.Single(u => u.Id == ann.Id));
            await db.SaveChangesAsync(Token);
        });

        var row = Items(await AdminListOkAsync(admin)).Single();

        row.GetProperty("authorId").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("authorName").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("authorEmail").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    // ---------------------------------------------------------------- capabilities

    [Theory]
    [InlineData(Roles.User, true, false)]
    [InlineData(Roles.Pro, true, false)]
    [InlineData(Roles.Admin, true, true)]
    public async Task Me_ExposesTheCommentCapabilities(string role, bool canComment, bool canModerate)
    {
        await StartCommentsAsync();
        var who = await SignInAsync(role);

        using var response = await App.GetAsync("/api/v1/me", who.Token);

        var capabilities = (await TestApp.JsonAsync(response)).GetProperty("capabilities");
        capabilities.GetProperty("canComment").GetBoolean().ShouldBe(canComment);
        capabilities.GetProperty("canModerateComments").GetBoolean().ShouldBe(canModerate);
    }
}
