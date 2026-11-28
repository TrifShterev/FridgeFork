using System.Globalization;
using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Comments;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Comments;

/// <summary>Reading and posting comments: guests, threads, replies, availability and the plain-text rules.</summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class CommentPublicApiTests(SqlServerFixture database) : CommentTestBase(database)
{
    // ---------------------------------------------------------------- guests

    [Fact]
    public async Task Guest_ReadsAnEmptyList_OfAListedRecipe()
    {
        await StartCommentsAsync();

        var list = await ListAsync(null, Soup);

        Threads(list).ShouldBeEmpty();
        list.GetProperty("totalThreads").GetInt32().ShouldBe(0);
        list.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        list.GetProperty("pageSize").GetInt32().ShouldBe(20);
    }

    [Fact]
    public async Task Guest_SeesComments_WithoutActions_AndTheAnswerIsNotCached()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Ann");
        var id = await PostIdAsync(ann, Soup, "Delicious soup");

        using var response = await GetAsync(null, Soup);
        var list = await TestApp.JsonAsync(response);

        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        var comment = ById(list, id);
        comment.GetProperty("body").GetString().ShouldBe("Delicious soup");
        comment.GetProperty("authorName").GetString().ShouldBe("Ann");
        comment.GetProperty("canEdit").GetBoolean().ShouldBeFalse();
        comment.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Guest_Post_Is401()
    {
        await StartCommentsAsync();

        using var response = await PostAsync(null, Soup, "hello");

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        (await CommentCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Guest_EditAndDeleteOwnRoutes_Are401()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "mine");

        using var edit = await EditAsync(null, id, "hijack");
        using var delete = await DeleteAsync(null, id);

        await edit.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        await delete.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        (await RowAsync(id)).Body.ShouldBe("mine");
    }

    [Fact]
    public async Task SignedIn_SeesActionsOnlyOnOwnComments()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Ann");
        var bob = await SignInAsync(displayName: "Bob");
        var annsComment = await PostIdAsync(ann, Soup, "from ann");
        var bobsReply = await PostIdAsync(bob, Soup, "from bob", annsComment);

        var asAnn = await ListAsync(ann, Soup);
        var asBob = await ListAsync(bob, Soup);

        ById(asAnn, annsComment).GetProperty("canEdit").GetBoolean().ShouldBeTrue();
        ById(asAnn, bobsReply).GetProperty("canEdit").GetBoolean().ShouldBeFalse();
        ById(asBob, annsComment).GetProperty("canDelete").GetBoolean().ShouldBeFalse();
        ById(asBob, bobsReply).GetProperty("canDelete").GetBoolean().ShouldBeTrue();
    }

    // ---------------------------------------------------------------- recipe availability

    [Fact]
    public async Task UnknownRecipe_Is404_OnReadAndPost()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var read = await GetAsync(null, Guid.NewGuid());
        using var post = await PostAsync(ann, Guid.NewGuid(), "hello");

        await read.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await post.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public async Task NonPublicUserRecipe_Is404_OnReadAndPost(Visibility visibility)
    {
        await StartCommentsAsync();
        var author = await SignInAsync();
        var recipe = await AddUserRecipeAsync(author.Id, "not-public", visibility);

        using var read = await GetAsync(null, recipe);
        using var post = await PostAsync(author, recipe, "hello");

        await read.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await post.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await CommentCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task SoftDeletedRecipe_Is404()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        await PostIdAsync(ann, Soup, "before the recipe was removed");
        await WithDbAsync(async db =>
        {
            var recipe = await db.Recipes.SingleAsync(r => r.Id == Soup, Token);
            recipe.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Token);
        });

        using var read = await GetAsync(null, Soup);
        using var post = await PostAsync(ann, Soup, "hello");

        await read.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await post.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task CatalogueRecipe_WithAnUnreviewedTranslation_IsNotListed_SoItsCommentsAre404()
    {
        await StartCommentsAsync();
        await WithDbAsync(async db =>
        {
            var fi = await db.Set<RecipeTranslation>().SingleAsync(t => t.RecipeId == Soup && t.Lang == Language.Fi, Token);
            fi.Status = TranslationStatus.Draft;
            await db.SaveChangesAsync(Token);
        });

        using var read = await GetAsync(null, Soup);

        await read.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- threads

    [Fact]
    public async Task Reply_JoinsTheRootsThread_AlsoWhenItAnswersAReply()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Ann");
        var bob = await SignInAsync(displayName: "Bob");
        var cat = await SignInAsync(displayName: "Cat");
        var root = await PostIdAsync(ann, Soup, "root");
        var first = await PostOkAsync(bob, Soup, "first reply", root);
        var firstId = first.GetProperty("id").GetGuid();
        var second = await PostOkAsync(cat, Soup, "reply to the reply", firstId);

        first.GetProperty("threadId").GetGuid().ShouldBe(root);
        first.GetProperty("replyToId").GetGuid().ShouldBe(root);
        first.GetProperty("replyToName").GetString().ShouldBe("Ann");
        second.GetProperty("threadId").GetGuid().ShouldBe(root, "a reply to a reply stays in the root's thread");
        second.GetProperty("replyToId").GetGuid().ShouldBe(firstId);
        second.GetProperty("replyToName").GetString().ShouldBe("Bob");

        var list = await ListAsync(null, Soup);
        var thread = Threads(list).ShouldHaveSingleItem();
        thread.GetProperty("root").GetProperty("id").GetGuid().ShouldBe(root);
        IdsOf([.. thread.GetProperty("replies").EnumerateArray()]).ShouldBe([firstId, second.GetProperty("id").GetGuid()]);
        thread.GetProperty("replyCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Threads_AreNewestFirst_AndRepliesOldestFirst()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var older = await PostIdAsync(ann, Soup, "older thread");
        App.Clock.Advance(TimeSpan.FromMinutes(1));
        var newer = await PostIdAsync(ann, Soup, "newer thread");
        App.Clock.Advance(TimeSpan.FromMinutes(1));
        var replyOne = await PostIdAsync(ann, Soup, "reply one", older);
        App.Clock.Advance(TimeSpan.FromMinutes(1));
        var replyTwo = await PostIdAsync(ann, Soup, "reply two", older);

        var list = await ListAsync(null, Soup);

        Threads(list).Select(t => t.GetProperty("root").GetProperty("id").GetGuid()).ShouldBe([newer, older]);
        IdsOf([.. Threads(list)[1].GetProperty("replies").EnumerateArray()]).ShouldBe([replyOne, replyTwo]);
    }

    [Fact]
    public async Task Threads_ArePagedByTwenty_AndHasMoreDrivesShowMore()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        await WithDbAsync(async db =>
        {
            for (var i = 0; i < 25; i++)
            {
                db.Comments.Add(new Comment { Id = Guid.NewGuid(), RecipeId = Soup, AuthorId = ann.Id, Body = $"thread {i}", CreatedAt = DateTime.UtcNow.AddMinutes(-100 + i) });
            }

            await db.SaveChangesAsync(Token);
        });

        var first = await ListAsync(null, Soup);
        var second = await ListAsync(null, Soup, 2);
        var third = await ListAsync(null, Soup, 3);

        Threads(first).Length.ShouldBe(20);
        first.GetProperty("totalThreads").GetInt32().ShouldBe(25);
        first.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
        Threads(second).Length.ShouldBe(5);
        second.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        Threads(third).ShouldBeEmpty();
        Threads(first)[0].GetProperty("root").GetProperty("body").GetString().ShouldBe("thread 24");
        Threads(second)[^1].GetProperty("root").GetProperty("body").GetString().ShouldBe("thread 0");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10001)]
    public async Task List_PageOutOfRange_IsAValidationProblem(int page)
    {
        await StartCommentsAsync();

        using var response = await GetAsync(null, Soup, page);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("page");
    }

    [Fact]
    public async Task Comments_AreOnlyShownOnTheirOwnRecipe()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        await PostIdAsync(ann, Soup, "soup only");

        var pasta = await ListAsync(null, Pasta);

        Threads(pasta).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- reply targets

    [Fact]
    public async Task ReplyToACommentOfAnotherRecipe_Is409CommentUnavailable()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var onSoup = await PostIdAsync(ann, Soup, "on the soup");

        using var response = await PostAsync(ann, Pasta, "wrong recipe", onSoup);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
        problem.GetProperty("code").GetString().ShouldBe("comment-unavailable");
        (await CommentCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ReplyToAnUnknownComment_Is409CommentUnavailable()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var response = await PostAsync(ann, Soup, "to nobody", Guid.NewGuid());

        await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
    }

    [Fact]
    public async Task ReplyToADeletedComment_Is409CommentUnavailable()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "to be deleted");
        using (var deleted = await DeleteAsync(ann, id))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var response = await PostAsync(bob, Soup, "too late", id);

        await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
    }

    [Fact]
    public async Task ReplyToAHiddenComment_Is409CommentUnavailable()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);
        var id = await PostIdAsync(ann, Soup, "to be hidden");
        await AdminOkAsync(admin, "hide", id);

        using var response = await PostAsync(ann, Soup, "answering a hidden one", id);

        await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "comment-unavailable");
    }

    // ---------------------------------------------------------------- body rules

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    public async Task Post_BlankBody_IsAValidationProblem(string body)
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var response = await PostAsync(ann, Soup, body);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("body");
    }

    [Fact]
    public async Task Post_2001Characters_IsRejected_2000IsAccepted()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var tooLong = await PostAsync(ann, Soup, new string('a', 2001));
        using var maximum = await PostAsync(ann, Soup, new string('b', 2000));

        (await tooLong.ShouldBeValidationProblemAsync()).ShouldContain("body");
        maximum.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("bell \u0007")]
    [InlineData("override ‮ text")]
    public async Task Post_ControlAndBidiCharacters_AreRejected(string body)
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var response = await PostAsync(ann, Soup, body);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("body");
    }

    [Fact]
    public async Task Post_EmptyReplyToGuid_IsAValidationProblem()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();

        using var response = await PostAsync(ann, Soup, "hello", Guid.Empty);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("replyToId");
    }

    [Fact]
    public async Task Body_IsStoredAndReturnedAsPlainText_WithLineBreaksKept_AndTrimmed()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        const string Markup = "<img src=x onerror=alert(1)>\nsecond <b>line</b>";

        var created = await PostOkAsync(ann, Soup, "  " + Markup + "  ");

        created.GetProperty("body").GetString().ShouldBe(Markup);
        var list = await ListAsync(null, Soup);
        Flat(list).Single().GetProperty("body").GetString().ShouldBe(Markup);
    }

    // ---------------------------------------------------------------- Author badge

    [Fact]
    public async Task RecipeAuthor_GetsTheBadge_OnAUserRecipe_OtherCommentersDoNot()
    {
        await StartCommentsAsync();
        var author = await SignInAsync(displayName: "Cook");
        var reader = await SignInAsync(displayName: "Reader");
        var recipe = await AddUserRecipeAsync(author.Id);
        var question = await PostIdAsync(reader, recipe, "How long?");
        var answer = await PostIdAsync(author, recipe, "Forty minutes", question);

        var list = await ListAsync(null, recipe);

        ById(list, answer).GetProperty("isRecipeAuthor").GetBoolean().ShouldBeTrue();
        ById(list, question).GetProperty("isRecipeAuthor").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task NoBadge_OnACatalogueRecipe()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "hello");

        ById(await ListAsync(null, Soup), id).GetProperty("isRecipeAuthor").GetBoolean().ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the rate limit

    [Fact]
    public async Task EleventhComment_InTenMinutes_Is429WithRetryAfter()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        for (var i = 1; i <= 10; i++)
        {
            await PostIdAsync(ann, Soup, $"comment {i}");
            App.Clock.Advance(TimeSpan.FromSeconds(10));
        }

        using var limited = await PostAsync(ann, Soup, "comment 11");

        var problem = await limited.ShouldBeProblemAsync((HttpStatusCode)429, "comment-limit");
        var retryAfter = int.Parse(limited.Header("Retry-After").ShouldNotBeNull(), CultureInfo.InvariantCulture);
        retryAfter.ShouldBeInRange(1, 600);
        problem.GetProperty("limit").GetInt32().ShouldBe(10);
        problem.GetProperty("windowMinutes").GetInt32().ShouldBe(10);
        (await CommentCountAsync()).ShouldBe(10);
    }

    [Fact]
    public async Task RateLimit_CountsDeletedComments_AndIsPerUser_AndEndsWhenTheWindowPasses()
    {
        await StartCommentsAsync(("Comments:MaxPerWindow", "3"));
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        for (var i = 0; i < 3; i++)
        {
            var id = await PostIdAsync(ann, Soup, $"comment {i}");
            using var deleted = await DeleteAsync(ann, id);
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var blocked = await PostAsync(ann, Soup, "one more");
        using var otherUser = await PostAsync(bob, Soup, "bob is fine");
        App.Clock.Advance(TimeSpan.FromMinutes(11));
        using var later = await PostAsync(ann, Soup, "after the window");

        await blocked.ShouldBeProblemAsync((HttpStatusCode)429, "comment-limit");
        otherUser.StatusCode.ShouldBe(HttpStatusCode.Created);
        later.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task RateLimit_AppliesToRepliesToo()
    {
        await StartCommentsAsync(("Comments:MaxPerWindow", "2"));
        var ann = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "root");
        await PostIdAsync(ann, Soup, "reply", root);

        using var limited = await PostAsync(ann, Soup, "another reply", root);

        await limited.ShouldBeProblemAsync((HttpStatusCode)429, "comment-limit");
    }

    // ---------------------------------------------------------------- erased accounts and cascades

    [Fact]
    public async Task DeletingAUser_KeepsTheirComments_AsDeletedUser()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync(displayName: "Ann");
        var bob = await SignInAsync(displayName: "Bob");
        var root = await PostIdAsync(ann, Soup, "ann's words");
        var reply = await PostIdAsync(bob, Soup, "bob's answer", root);
        await WithDbAsync(async db =>
        {
            db.RefreshTokens.RemoveRange(db.RefreshTokens.Where(t => t.UserId == ann.Id));
            db.Users.Remove(db.Users.Single(u => u.Id == ann.Id));
            await db.SaveChangesAsync(Token);
        });

        (await RowAsync(root)).AuthorId.ShouldBeNull();
        var list = await ListAsync(null, Soup);
        var rootDto = ById(list, root);
        rootDto.GetProperty("body").GetString().ShouldBe("ann's words");
        rootDto.GetProperty("authorName").ValueKind.ShouldBe(JsonValueKind.Null);
        rootDto.GetProperty("isAuthorDeleted").GetBoolean().ShouldBeTrue();
        ById(list, reply).GetProperty("replyToName").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task DeletingARecipe_RemovesItsComments()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var onSoup = await PostIdAsync(ann, Soup, "soup");
        await PostIdAsync(ann, Soup, "reply", onSoup);
        var onPasta = await PostIdAsync(ann, Pasta, "pasta");

        await WithDbAsync(async db =>
        {
            var recipe = await db.Recipes.SingleAsync(r => r.Id == Soup, Token);
            db.Recipes.Remove(recipe);
            await db.SaveChangesAsync(Token);
        });

        (await CommentCountAsync()).ShouldBe(1);
        (await RowAsync(onPasta)).RecipeId.ShouldBe(Pasta);
    }

    [Fact]
    public async Task ErasedAuthor_CanNeverBeEditedByAnyone()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var id = await PostIdAsync(ann, Soup, "orphan soon");
        await WithDbAsync(async db =>
        {
            db.RefreshTokens.RemoveRange(db.RefreshTokens.Where(t => t.UserId == ann.Id));
            db.Users.Remove(db.Users.Single(u => u.Id == ann.Id));
            await db.SaveChangesAsync(Token);
        });

        using var edit = await EditAsync(bob, id, "mine now");
        using var delete = await DeleteAsync(bob, id);

        await edit.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await delete.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- the launch switch

    [Fact]
    public async Task BeforeLaunch_TheCommentRoutes_AreClosed_ToGuestsAndNormalUsers_ButOpenToAdmins()
    {
        await StartCommentsAsync(("Launch:Public", "false"));
        var ann = await SignInAsync();
        var admin = await SignInAsync(Roles.Admin);

        using var guestRead = await GetAsync(null, Soup);
        using var userRead = await GetAsync(ann, Soup);
        using var userPost = await PostAsync(ann, Soup, "too early");
        using var adminRead = await GetAsync(admin, Soup);

        await guestRead.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        await userRead.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        await userPost.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        adminRead.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CommentCountAsync()).ShouldBe(0);
    }
}
