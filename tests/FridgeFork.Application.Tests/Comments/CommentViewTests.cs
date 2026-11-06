using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Comments;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Comments.CommentMake;

namespace FridgeFork.Application.Tests.Comments;

/// <summary>The public-view rules of comments: placeholders, omission, what never leaves the server, and the per-caller flags.</summary>
public sealed class CommentViewTests
{
    private static readonly CommentRecipe UserRecipe = Recipe(Origin.User, User(900));

    // ---------------------------------------------------------------- placeholders and omission

    [Fact]
    public void Thread_AllVisible_ShowsEverything()
    {
        var thread = Thread(Comment(1), Comment(2, threadId: 1, replyToId: 1, minute: 1), Comment(3, threadId: 1, replyToId: 2, minute: 2));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Root.IsRemoved.ShouldBeFalse();
        dto.Replies.Select(r => r.Id).ShouldBe([Id(2), Id(3)]);
        dto.ReplyCount.ShouldBe(2);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Thread_RemovedRootWithVisibleReply_BecomesAPlaceholder(bool deleted, bool hidden)
    {
        var thread = Thread(Comment(1, deleted: deleted, hidden: hidden, body: "secret"), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Root.IsRemoved.ShouldBeTrue();
        dto.Replies.Single().IsRemoved.ShouldBeFalse();
        dto.ReplyCount.ShouldBe(1);
    }

    [Fact]
    public void Thread_RemovedReplyNobodyAnswers_IsOmitted()
    {
        var thread = Thread(
            Comment(1),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, deleted: true),
            Comment(3, threadId: 1, replyToId: 1, minute: 2));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Replies.Select(r => r.Id).ShouldBe([Id(3)]);
    }

    [Fact]
    public void Thread_RemovedReplyAnsweredByAVisibleReply_BecomesAPlaceholder()
    {
        var thread = Thread(
            Comment(1),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, hidden: true, body: "rude"),
            Comment(3, threadId: 1, replyToId: 2, minute: 2));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Replies.Select(r => (r.Id, r.IsRemoved)).ShouldBe([(Id(2), true), (Id(3), false)]);
        dto.ReplyCount.ShouldBe(1);
    }

    [Fact]
    public void Thread_PlaceholderChains_AreKeptTransitively()
    {
        // 1 (visible) <- 2 (removed) <- 3 (removed) <- 4 (visible): both removed links stay so "replying to" never dangles.
        var thread = Thread(
            Comment(1),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, deleted: true),
            Comment(3, threadId: 1, replyToId: 2, minute: 2, hidden: true),
            Comment(4, threadId: 1, replyToId: 3, minute: 3));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Replies.Select(r => (r.Id, r.IsRemoved)).ShouldBe([(Id(2), true), (Id(3), true), (Id(4), false)]);
        dto.ReplyCount.ShouldBe(1);
    }

    [Fact]
    public void Thread_RemovedReplyWithOnlyARemovedAnswer_IsOmittedAlongWithIt()
    {
        var thread = Thread(
            Comment(1),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, deleted: true),
            Comment(3, threadId: 1, replyToId: 2, minute: 2, deleted: true));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Replies.ShouldBeEmpty();
        dto.ReplyCount.ShouldBe(0);
    }

    [Fact]
    public void Thread_EverythingRemoved_IsNull()
    {
        var thread = Thread(Comment(1, deleted: true), Comment(2, threadId: 1, replyToId: 1, minute: 1, hidden: true));

        CommentView.Thread(thread, UserRecipe, null).ShouldBeNull();
    }

    [Fact]
    public void Thread_RemovedRootAlone_IsNull()
    {
        CommentView.Thread(Thread(Comment(1, hidden: true)), UserRecipe, null).ShouldBeNull();
    }

    [Fact]
    public void Thread_ReplyCount_ExcludesPlaceholders()
    {
        var thread = Thread(
            Comment(1),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, deleted: true),
            Comment(3, threadId: 1, replyToId: 2, minute: 2),
            Comment(4, threadId: 1, replyToId: 1, minute: 3));

        var dto = CommentView.Thread(thread, UserRecipe, null);

        dto.ShouldNotBeNull();
        dto.Replies.Count.ShouldBe(3);
        dto.ReplyCount.ShouldBe(2);
    }

    // ---------------------------------------------------------------- nothing private in a placeholder

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Placeholder_NeverCarriesBodyAuthorOrActions(bool deleted, bool hidden)
    {
        var author = User(5);
        var removed = Comment(1, authorId: author, authorName: "Secret Name", body: "private text", deleted: deleted, hidden: hidden,
            editedAt: T0.AddMinutes(30), editedByAdmin: true);
        var thread = Thread(removed, Comment(2, threadId: 1, replyToId: 1, minute: 1));

        // Even the author themself gets no body, name or actions back for a removed comment.
        var dto = CommentView.Thread(thread, UserRecipe, author)!.Root;

        dto.IsRemoved.ShouldBeTrue();
        dto.Body.ShouldBeNull();
        dto.AuthorName.ShouldBeNull();
        dto.EditedAt.ShouldBeNull();
        dto.IsAuthorDeleted.ShouldBeFalse();
        dto.IsRecipeAuthor.ShouldBeFalse();
        dto.CanEdit.ShouldBeFalse();
        dto.CanDelete.ShouldBeFalse();
    }

    [Fact]
    public void Placeholder_SerialisedJson_ContainsNoBodyOrAuthorText()
    {
        var thread = Thread(Comment(1, hidden: true, body: "do-not-leak-me", authorName: "LeakyName"), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        var json = System.Text.Json.JsonSerializer.Serialize(CommentView.Thread(thread, UserRecipe, null)!.Root);

        json.ShouldNotContain("do-not-leak-me");
        json.ShouldNotContain("LeakyName");
    }

    // ---------------------------------------------------------------- CanEdit / CanDelete

    [Fact]
    public void CanEditAndDelete_OnlyForTheCallersOwnVisibleComment()
    {
        var me = User(7);
        var thread = Thread(
            Comment(1, authorId: me),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, authorId: User(8)));

        var dto = CommentView.Thread(thread, UserRecipe, me)!;

        (dto.Root.CanEdit, dto.Root.CanDelete).ShouldBe((true, true));
        (dto.Replies[0].CanEdit, dto.Replies[0].CanDelete).ShouldBe((false, false));
    }

    [Fact]
    public void CanEditAndDelete_AreFalseForGuests()
    {
        var dto = CommentView.Thread(Thread(Comment(1, authorId: User(7))), UserRecipe, null)!;

        (dto.Root.CanEdit, dto.Root.CanDelete).ShouldBe((false, false));
    }

    [Fact]
    public void CanEditAndDelete_AreFalseForAnotherUser()
    {
        var dto = CommentView.Thread(Thread(Comment(1, authorId: User(7))), UserRecipe, User(8))!;

        (dto.Root.CanEdit, dto.Root.CanDelete).ShouldBe((false, false));
    }

    [Fact]
    public void ErasedAuthor_NeverMatchesAGuestCaller()
    {
        var dto = CommentView.Comment(Comment(1, authorErased: true), new Dictionary<Guid, CommentRecord>(), UserRecipe, null);

        dto.CanEdit.ShouldBeFalse();
        dto.IsAuthorDeleted.ShouldBeTrue();
        dto.AuthorName.ShouldBeNull();
    }

    // ---------------------------------------------------------------- Author badge

    [Fact]
    public void IsRecipeAuthor_OnUserRecipes_WhenTheCommenterIsTheRecipeAuthor()
    {
        var author = User(900);
        var dto = CommentView.Comment(Comment(1, authorId: author), new Dictionary<Guid, CommentRecord>(), UserRecipe, null);

        dto.IsRecipeAuthor.ShouldBeTrue();
    }

    [Fact]
    public void IsRecipeAuthor_IsFalseForOtherCommenters()
    {
        var dto = CommentView.Comment(Comment(1, authorId: User(1)), new Dictionary<Guid, CommentRecord>(), UserRecipe, null);

        dto.IsRecipeAuthor.ShouldBeFalse();
    }

    [Theory]
    [InlineData(Origin.Catalogue)]
    [InlineData(Origin.Web)]
    public void IsRecipeAuthor_IsNeverSetOnNonUserRecipes(Origin origin)
    {
        var recipe = Recipe(origin, User(900));
        var dto = CommentView.Comment(Comment(1, authorId: User(900)), new Dictionary<Guid, CommentRecord>(), recipe, null);

        dto.IsRecipeAuthor.ShouldBeFalse();
    }

    [Fact]
    public void IsRecipeAuthor_IsFalseWhenTheRecipeAuthorIsUnknown()
    {
        var recipe = Recipe(Origin.User, authorId: null);
        var dto = CommentView.Comment(Comment(1, authorErased: true), new Dictionary<Guid, CommentRecord>(), recipe, null);

        dto.IsRecipeAuthor.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- replying-to label

    [Fact]
    public void ReplyToName_IsTheAnsweredAuthorsName()
    {
        var thread = Thread(Comment(1, authorName: "Ann"), Comment(2, threadId: 1, replyToId: 1, minute: 1, authorName: "Bob"));

        var dto = CommentView.Thread(thread, UserRecipe, null)!;

        dto.Root.ReplyToName.ShouldBeNull();
        dto.Replies[0].ReplyToName.ShouldBe("Ann");
    }

    [Fact]
    public void ReplyToName_IsNullWhenTheAnsweredAccountWasErased()
    {
        var thread = Thread(Comment(1, authorErased: true), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        CommentView.Thread(thread, UserRecipe, null)!.Replies[0].ReplyToName.ShouldBeNull();
    }

    [Fact]
    public void Edited_IsMarkedOnlyWhenEditedAtIsSet()
    {
        var thread = Thread(Comment(1, editedAt: T0.AddMinutes(5)), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        var dto = CommentView.Thread(thread, UserRecipe, null)!;

        dto.Root.EditedAt.ShouldNotBeNull();
        dto.Replies[0].EditedAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ReplyToName_IsNull_WhenTheAnsweredCommentIsRemoved(bool deleted, bool hidden)
    {
        var thread = Thread(Comment(1, authorName: "Secret Name", deleted: deleted, hidden: hidden), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        CommentView.Thread(thread, UserRecipe, null)!.Replies[0].ReplyToName.ShouldBeNull();
    }

    [Fact]
    public void ReplyToName_IsNull_WhenTheAnsweredCommentIsRemovedAndItsAuthorErased()
    {
        var thread = Thread(Comment(1, authorName: "Secret Name", authorErased: true, hidden: true), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        CommentView.Thread(thread, UserRecipe, null)!.Replies[0].ReplyToName.ShouldBeNull();
    }

    [Fact]
    public void ReplyToName_IsNull_ForAnErasedAuthorEvenWhenTheParentIsVisible()
    {
        var thread = Thread(Comment(1, authorName: "Secret Name", authorErased: true), Comment(2, threadId: 1, replyToId: 1, minute: 1));

        CommentView.Thread(thread, UserRecipe, null)!.Replies[0].ReplyToName.ShouldBeNull();
    }

    [Fact]
    public void ReplyToName_StaysTheName_WhenTheAnsweredCommentIsVisible_AlsoInAChain()
    {
        // 1 (Ann, visible) <- 2 (Bob, removed) <- 3 (Cy, visible): 3 answers a removed comment, 2 answers a visible one.
        var thread = Thread(
            Comment(1, authorName: "Ann"),
            Comment(2, threadId: 1, replyToId: 1, minute: 1, authorName: "Bob", deleted: true),
            Comment(3, threadId: 1, replyToId: 2, minute: 2, authorName: "Cy"));

        var replies = CommentView.Thread(thread, UserRecipe, null)!.Replies;

        replies.Single(r => r.Id == Id(2)).ReplyToName.ShouldBe("Ann");
        replies.Single(r => r.Id == Id(3)).ReplyToName.ShouldBeNull();
    }
}
