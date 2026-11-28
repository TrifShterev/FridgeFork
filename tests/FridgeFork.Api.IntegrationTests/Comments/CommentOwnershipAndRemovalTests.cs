using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Comments;

/// <summary>
/// Editing and deleting one's own comment, someone else's comment (must fail), placeholders and hidden comments (the body
/// must never reach the public JSON).
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class CommentOwnershipAndRemovalTests(SqlServerFixture database) : CommentTestBase(database)
{
    private const string Secret = "TOP-SECRET-BODY-4711";

    // ---------------------------------------------------------------- edit

    [Fact]
    public async Task Author_Edits_AndTheCommentShowsEdited()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "typo");

        using var response = await EditAsync(ann, id, "  fixed  ");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("body").GetString().ShouldBe("fixed");
        json.GetProperty("editedAt").ValueKind.ShouldBe(JsonValueKind.String);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        var row = await RowAsync(id);
        row.Body.ShouldBe("fixed");
        row.EditedAt.ShouldNotBeNull();
        row.EditedByAdmin.ShouldBeFalse();
        ById(await ListAsync(null, Soup), id).GetProperty("editedAt").ValueKind.ShouldBe(JsonValueKind.String);
    }

    [Fact]
    public async Task EditingSomeoneElsesComment_Is404_AndChangesNothing()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "ann's text");

        using var response = await EditAsync(bob, id, "bob's text");

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        var row = await RowAsync(id);
        row.Body.ShouldBe("ann's text");
        row.EditedAt.ShouldBeNull();
    }

    [Fact]
    public async Task DeletingSomeoneElsesComment_Is404_AndChangesNothing()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "ann's text");

        using var response = await DeleteAsync(bob, id);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await RowAsync(id)).DeletedAt.ShouldBeNull();
    }

    [Fact]
    public async Task AnAdmin_CannotUseTheMeRoutes_OnSomeoneElsesComment()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "ann's text");

        using var edit = await EditAsync(admin, id, "admin was here");
        using var delete = await DeleteAsync(admin, id);

        await edit.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await delete.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await RowAsync(id)).Body.ShouldBe("ann's text");
    }

    [Fact]
    public async Task EditOrDelete_OfAnUnknownComment_Is404()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var edit = await EditAsync(ann, Guid.NewGuid(), "x");
        using var delete = await DeleteAsync(ann, Guid.NewGuid());

        await edit.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await delete.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tab\u0007bell")]
    public async Task Edit_BadBody_IsAValidationProblem(string body)
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "fine");

        using var response = await EditAsync(ann, id, body);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("body");
        (await RowAsync(id)).Body.ShouldBe("fine");
    }

    // ---------------------------------------------------------------- delete

    [Fact]
    public async Task Author_Deletes_AndAGoneCommentWithoutRepliesIsOmitted()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, Secret);

        using var response = await DeleteAsync(ann, id);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var row = await RowAsync(id);
        row.DeletedAt.ShouldNotBeNull();
        row.DeletedBy.ShouldBe(ann.Id);
        row.Body.ShouldBe(Secret, "a soft delete keeps the text so an admin can restore it");
        var text = await ListTextAsync(null, Soup);
        text.ShouldNotContain(Secret);
        Threads(JsonDocument.Parse(text).RootElement).ShouldBeEmpty();
    }

    [Fact]
    public async Task DeletingTwice_Is409CommentUnavailable()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "once");
        using (var first = await DeleteAsync(ann, id))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var second = await DeleteAsync(ann, id);

        await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
    }

    [Fact]
    public async Task EditingADeletedComment_Is409CommentUnavailable()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "once");
        using (var first = await DeleteAsync(ann, id))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var edit = await EditAsync(ann, id, "back from the dead");

        await edit.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
        (await RowAsync(id)).Body.ShouldBe("once");
    }

    [Fact]
    public async Task EditingOrDeletingAHiddenComment_IsStill409ForTheAuthor()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "hide me");
        await AdminOkAsync(admin, "hide", id);

        using var edit = await EditAsync(ann, id, "sneaky");
        using var delete = await DeleteAsync(ann, id);

        await edit.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
        await delete.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
    }

    // ---------------------------------------------------------------- placeholders

    [Fact]
    public async Task DeletedComment_WithReplies_BecomesAPlaceholder_WithoutBodyOrName()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "AnnTheAuthor");
        var bob = await SignInAsync(displayName: "Bob");
        var root = await PostIdAsync(ann, Soup, Secret);
        var reply = await PostIdAsync(bob, Soup, "a visible reply", root);
        using (var deleted = await DeleteAsync(ann, root))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var text = await ListTextAsync(null, Soup);
        var list = JsonDocument.Parse(text).RootElement;

        var placeholder = ById(list, root);
        placeholder.GetProperty("isRemoved").GetBoolean().ShouldBeTrue();
        placeholder.GetProperty("body").ValueKind.ShouldBe(JsonValueKind.Null);
        placeholder.GetProperty("authorName").ValueKind.ShouldBe(JsonValueKind.Null);
        placeholder.GetProperty("canEdit").GetBoolean().ShouldBeFalse();
        text.ShouldNotContain(Secret);
        ById(list, reply).GetProperty("isRemoved").GetBoolean().ShouldBeFalse();
        Threads(list).ShouldHaveSingleItem().GetProperty("replyCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task PlaceholderBody_IsHiddenFromItsOwnAuthorToo()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, Secret);
        await PostIdAsync(bob, Soup, "reply", root);
        using (var deleted = await DeleteAsync(ann, root))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var text = await ListTextAsync(ann, Soup);

        text.ShouldNotContain(Secret);
        ById(JsonDocument.Parse(text).RootElement, root).GetProperty("canDelete").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task DeletedReply_AnsweredByAnotherReply_StaysAsAPlaceholder()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var cat = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "root");
        var middle = await PostIdAsync(bob, Soup, Secret, root);
        var leaf = await PostIdAsync(cat, Soup, "leaf", middle);
        using (var deleted = await DeleteAsync(bob, middle))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var text = await ListTextAsync(null, Soup);
        var list = JsonDocument.Parse(text).RootElement;

        text.ShouldNotContain(Secret);
        ById(list, middle).GetProperty("isRemoved").GetBoolean().ShouldBeTrue();
        ById(list, leaf).GetProperty("replyToId").GetGuid().ShouldBe(middle);
    }

    [Fact]
    public async Task ThreadWhoseEveryCommentIsDeleted_IsOmittedAndNotCounted()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "root");
        var reply = await PostIdAsync(bob, Soup, "reply", root);
        using (var a = await DeleteAsync(bob, reply))
        {
            a.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using (var b = await DeleteAsync(ann, root))
        {
            b.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var list = await ListAsync(null, Soup);

        Threads(list).ShouldBeEmpty();
        list.GetProperty("totalThreads").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- hidden by an admin

    [Fact]
    public async Task HiddenComment_WithoutReplies_IsOmitted_AndItsBodyNeverAppearsInPublicJson()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, Secret);
        await AdminOkAsync(admin, "hide", id);

        var asGuest = await ListTextAsync(null, Soup);
        var asAuthor = await ListTextAsync(ann, Soup);

        asGuest.ShouldNotContain(Secret);
        asAuthor.ShouldNotContain(Secret);
        Threads(JsonDocument.Parse(asGuest).RootElement).ShouldBeEmpty();
    }

    [Fact]
    public async Task HiddenComment_WithReplies_IsAPlaceholder_AndCanBeShownAgain()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "HiddenAuthor");
        var bob = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var root = await PostIdAsync(ann, Soup, Secret);
        await PostIdAsync(bob, Soup, "reply", root);
        await AdminOkAsync(admin, "hide", root);

        var hidden = await ListTextAsync(null, Soup);
        await AdminOkAsync(admin, "unhide", root);
        var shown = await ListTextAsync(null, Soup);

        hidden.ShouldNotContain(Secret);
        ById(JsonDocument.Parse(hidden).RootElement, root).GetProperty("isRemoved").GetBoolean().ShouldBeTrue();
        shown.ShouldContain(Secret);
    }

    [Fact]
    public async Task AdminEdit_ShowsEditedPublicly_AndTheAuthorCanStillEdit()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "rude words");
        await AdminOkAsync(admin, "edit", id, new { body = "[removed by moderator]" });

        var comment = ById(await ListAsync(ann, Soup), id);

        comment.GetProperty("body").GetString().ShouldBe("[removed by moderator]");
        comment.GetProperty("editedAt").ValueKind.ShouldBe(JsonValueKind.String);
        comment.GetProperty("canEdit").GetBoolean().ShouldBeTrue();
        (await RowAsync(id)).EditedByAdmin.ShouldBeTrue();

        using var byAuthor = await EditAsync(ann, id, "polite words");
        byAuthor.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RowAsync(id)).EditedByAdmin.ShouldBeFalse();
    }

    [Fact]
    public async Task DeletedComment_ReplyLabel_IsNull_ForGuests()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "DeletedAuthor");
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, Secret);
        var reply = await PostIdAsync(bob, Soup, "reply", root);
        using (var deleted = await DeleteAsync(ann, root))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var text = await ListTextAsync(null, Soup);

        text.ShouldNotContain("DeletedAuthor");
        ById(JsonDocument.Parse(text).RootElement, reply).GetProperty("replyToName").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task VisibleComment_ReplyLabel_StillCarriesTheAnsweredAuthorsName()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "VisibleAnn");
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "first");
        var reply = await PostIdAsync(bob, Soup, "reply", root);

        var list = await ListAsync(null, Soup);

        ById(list, reply).GetProperty("replyToName").GetString().ShouldBe("VisibleAnn");
    }

    [Fact]
    public async Task HiddenComment_ReplyLabel_DoesNotRevealTheHiddenAuthorsName()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "HiddenAuthor");
        var bob = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var root = await PostIdAsync(ann, Soup, Secret);
        var reply = await PostIdAsync(bob, Soup, "reply", root);
        await AdminOkAsync(admin, "hide", root);

        var text = await ListTextAsync(null, Soup);

        text.ShouldNotContain("HiddenAuthor");
        ById(JsonDocument.Parse(text).RootElement, reply).GetProperty("replyToName").ValueKind.ShouldBe(JsonValueKind.Null);
    }
}
