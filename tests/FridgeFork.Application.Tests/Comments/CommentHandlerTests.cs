using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;
using static FridgeFork.Application.Tests.Comments.CommentMake;

namespace FridgeFork.Application.Tests.Comments;

/// <summary>The comment use cases against in-memory ports: the order of checks, the rate limit and the thread rules.</summary>
public sealed class CommentHandlerTests
{
    private static readonly Guid Me = TestCaller.DefaultUserId;
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Rig
    {
        public Rig(TestCaller? caller = null, CommentsOptions? options = null, CommentRecipe? recipe = null)
        {
            Caller = caller ?? TestCaller.At(RoleLevel.User);
            Reader.Recipe = recipe ?? Recipe(Origin.User, User(900));
            Store = new FakeCommentStore(Reader);
            Options = options ?? new CommentsOptions();
            var notifier = new CommentNotifier(Recipients, Sender, new AppOptions(), NullLogger<CommentNotifier>.Instance);
            Post = new PostCommentHandler(Store, Reader, notifier, Caller, Options, new FixedTime());
            Edit = new EditMyCommentHandler(Store, Reader, Caller, new FixedTime());
            Delete = new DeleteMyCommentHandler(Store, Reader, Caller, new FixedTime());
            List = new ListCommentsHandler(Reader, Caller);
        }

        public TestCaller Caller { get; }

        public FakeCommentReader Reader { get; } = new();

        public FakeCommentStore Store { get; }

        public FakeRecipientsReader Recipients { get; } = new();

        public RecordingEmailSender Sender { get; } = new();

        public CommentsOptions Options { get; }

        public PostCommentHandler Post { get; }

        public EditMyCommentHandler Edit { get; }

        public DeleteMyCommentHandler Delete { get; }

        public ListCommentsHandler List { get; }
    }

    private static PostCommentCommand NewPost(string body = "hello", Guid? replyTo = null) =>
        new(RecipeId, new PostCommentRequest(body, replyTo));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- post: who and where

    [Fact]
    public async Task Post_Guest_IsDeniedAsUnauthenticated()
    {
        var rig = new Rig(TestCaller.Guest);

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => rig.Post.HandleAsync(NewPost(), Ct));

        ex.IsAuthenticated.ShouldBeFalse();
        rig.Store.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SignedInWithoutALadderRole_IsForbidden()
    {
        var rig = new Rig(TestCaller.WithoutRoles());

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => rig.Post.HandleAsync(NewPost(), Ct));

        ex.IsAuthenticated.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public async Task Post_NonPublicRecipe_IsNotFound(Visibility visibility)
    {
        var rig = new Rig(recipe: Recipe(Origin.User, User(9)) with { Visibility = visibility });

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Post.HandleAsync(NewPost(), Ct));

        rig.Store.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_UnknownRecipe_IsNotFound()
    {
        var rig = new Rig();
        rig.Reader.Recipe = null;

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Post.HandleAsync(NewPost(), Ct));
    }

    [Fact]
    public async Task Post_CatalogueRecipeWithDraftTranslations_IsNotFound()
    {
        var draft = Recipe(Origin.Catalogue) with
        {
            Statuses = new Dictionary<Language, TranslationStatus>
            {
                [Language.Bg] = TranslationStatus.Source,
                [Language.En] = TranslationStatus.Draft,
                [Language.Fi] = TranslationStatus.Reviewed,
            },
        };
        var rig = new Rig(recipe: draft);

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Post.HandleAsync(NewPost(), Ct));
    }

    // ---------------------------------------------------------------- post: threads and replies

    [Fact]
    public async Task Post_TopLevel_HasNoThreadAndNoReplyTarget_AndIsTrimmed()
    {
        var rig = new Rig();

        var dto = await rig.Post.HandleAsync(NewPost("  hello  "), Ct);

        var added = rig.Store.Added.ShouldHaveSingleItem();
        added.AuthorId.ShouldBe(Me);
        added.ThreadId.ShouldBeNull();
        added.ReplyToId.ShouldBeNull();
        added.Body.ShouldBe("hello");
        added.CreatedAt.ShouldBe(Now.UtcDateTime);
        dto.Body.ShouldBe("hello");
        dto.CanEdit.ShouldBeTrue();
        dto.CanDelete.ShouldBeTrue();
    }

    [Fact]
    public async Task Post_ReplyToARoot_JoinsThatRootsThread()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorName: "Ann");

        var dto = await rig.Post.HandleAsync(NewPost(replyTo: Id(1)), Ct);

        var added = rig.Store.Added.ShouldHaveSingleItem();
        added.ThreadId.ShouldBe(Id(1));
        added.ReplyToId.ShouldBe(Id(1));
        dto.ReplyToName.ShouldBe("Ann");
    }

    [Fact]
    public async Task Post_ReplyToAReply_JoinsTheRootsThread_NotTheRepliesOwn()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1);
        rig.Reader.Comments[Id(2)] = Comment(2, threadId: 1, replyToId: 1, authorName: "Bob");

        await rig.Post.HandleAsync(NewPost(replyTo: Id(2)), Ct);

        var added = rig.Store.Added.ShouldHaveSingleItem();
        added.ThreadId.ShouldBe(Id(1));
        added.ReplyToId.ShouldBe(Id(2));
    }

    [Fact]
    public async Task Post_ReplyToAnUnknownComment_IsUnavailable()
    {
        var rig = new Rig();

        await Should.ThrowAsync<CommentUnavailableException>(() => rig.Post.HandleAsync(NewPost(replyTo: Id(404)), Ct));

        rig.Store.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Post_ReplyToARemovedComment_IsUnavailable(bool deleted, bool hidden)
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, deleted: deleted, hidden: hidden);

        await Should.ThrowAsync<CommentUnavailableException>(() => rig.Post.HandleAsync(NewPost(replyTo: Id(1)), Ct));

        rig.Store.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_ReplyToACommentOfAnotherRecipe_IsUnavailable()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1) with { RecipeId = Guid.NewGuid() };

        await Should.ThrowAsync<CommentUnavailableException>(() => rig.Post.HandleAsync(NewPost(replyTo: Id(1)), Ct));
    }

    // ---------------------------------------------------------------- post: rate limit

    [Fact]
    public async Task Post_BelowTheLimit_IsAccepted()
    {
        var rig = new Rig(options: new CommentsOptions { MaxPerWindow = 10 });
        rig.Reader.Activity = new CommentActivity(9, Now.UtcDateTime.AddMinutes(-3));

        await rig.Post.HandleAsync(NewPost(), Ct);

        rig.Store.Added.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_AtTheLimit_ThrowsWithRetryAfterUntilTheOldestLeavesTheWindow()
    {
        var rig = new Rig(options: new CommentsOptions { MaxPerWindow = 10, WindowMinutes = 10 });
        rig.Reader.Activity = new CommentActivity(10, Now.UtcDateTime.AddMinutes(-4));

        var ex = await Should.ThrowAsync<CommentLimitException>(() => rig.Post.HandleAsync(NewPost(), Ct));

        ex.Limit.ShouldBe(10);
        ex.WindowMinutes.ShouldBe(10);
        ex.RetryAfter.ShouldBe(TimeSpan.FromMinutes(6));
        rig.Store.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_RateLimit_AsksForActivityInsideTheWindow()
    {
        var rig = new Rig(options: new CommentsOptions { MaxPerWindow = 5, WindowMinutes = 15 });

        await rig.Post.HandleAsync(NewPost(), Ct);

        var call = rig.Reader.ActivityCalls.ShouldHaveSingleItem();
        call.Author.ShouldBe(Me);
        call.Since.ShouldBe(Now.UtcDateTime.AddMinutes(-15));
    }

    [Fact]
    public async Task Post_ZeroLimit_BlocksEveryone()
    {
        var rig = new Rig(options: new CommentsOptions { MaxPerWindow = 0 });

        await Should.ThrowAsync<CommentLimitException>(() => rig.Post.HandleAsync(NewPost(), Ct));
    }

    [Fact]
    public void CommentLimitException_RetryAfter_IsAtLeastOneSecond() =>
        new CommentLimitException(10, 10, TimeSpan.FromMilliseconds(-5)).RetryAfter.ShouldBe(TimeSpan.FromSeconds(1));

    [Fact]
    public void Options_Defaults_AreTenPerTenMinutes()
    {
        var options = new CommentsOptions();

        options.Limit.ShouldBe(10);
        options.Window.ShouldBe(TimeSpan.FromMinutes(10));
        new CommentsOptions { MaxPerWindow = -3, WindowMinutes = 0 }.Limit.ShouldBe(0);
        new CommentsOptions { WindowMinutes = 0 }.Window.ShouldBe(TimeSpan.FromMinutes(1));
    }

    // ---------------------------------------------------------------- edit / delete own

    [Fact]
    public async Task Edit_Own_StoresTheTrimmedBody_AndReturnsItEdited()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorId: Me, body: "old");

        var dto = await rig.Edit.HandleAsync(new EditCommentCommand(Id(1), new EditCommentRequest("  new  ")), Ct);

        rig.Store.Edits.ShouldHaveSingleItem().Body.ShouldBe("new");
        dto.Body.ShouldBe("new");
        dto.EditedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Edit_AnotherUsersComment_LooksLikeAnUnknownId()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorId: User(77));

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Edit.HandleAsync(new EditCommentCommand(Id(1), new EditCommentRequest("x")), Ct));

        rig.Store.Edits.ShouldBeEmpty();
    }

    [Fact]
    public async Task Edit_AnErasedAuthorsComment_IsNotFound()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorErased: true);

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Edit.HandleAsync(new EditCommentCommand(Id(1), new EditCommentRequest("x")), Ct));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Edit_Own_ButRemoved_IsUnavailable(bool deleted, bool hidden)
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorId: Me, deleted: deleted, hidden: hidden);

        await Should.ThrowAsync<CommentUnavailableException>(() => rig.Edit.HandleAsync(new EditCommentCommand(Id(1), new EditCommentRequest("x")), Ct));
    }

    [Fact]
    public async Task Edit_Guest_IsDenied()
    {
        var rig = new Rig(TestCaller.Guest);

        await Should.ThrowAsync<AccessDeniedException>(() => rig.Edit.HandleAsync(new EditCommentCommand(Id(1), new EditCommentRequest("x")), Ct));
    }

    [Fact]
    public async Task Delete_Own_SendsADeleteWithTheCallerAndTheTime()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorId: Me);

        await rig.Delete.HandleAsync(new CommentIdCommand(Id(1)), Ct);

        var call = rig.Store.Deletes.ShouldHaveSingleItem();
        (call.CommentId, call.AuthorId, call.At).ShouldBe((Id(1), Me, Now.UtcDateTime));
    }

    [Fact]
    public async Task Delete_AnotherUsersComment_IsNotFound()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorId: User(77));

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Delete.HandleAsync(new CommentIdCommand(Id(1)), Ct));

        rig.Store.Deletes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Delete_AlreadyDeleted_IsUnavailable()
    {
        var rig = new Rig();
        rig.Reader.Comments[Id(1)] = Comment(1, authorId: Me, deleted: true);

        await Should.ThrowAsync<CommentUnavailableException>(() => rig.Delete.HandleAsync(new CommentIdCommand(Id(1)), Ct));
    }

    // ---------------------------------------------------------------- list

    [Fact]
    public async Task List_Guest_SeesThreadsWithoutActions_AndHasMoreFollowsThePaging()
    {
        var rig = new Rig(TestCaller.Guest);
        rig.Reader.Page = new CommentThreadPage(
            [Thread(Comment(1, authorId: Me)), Thread(Comment(2, deleted: true))],
            TotalThreads: 45);

        var page = await rig.List.HandleAsync(new CommentListQuery(RecipeId, 2), Ct);

        page.Threads.Select(t => t.Root.Id).ShouldBe([Id(1)]);
        page.Threads[0].Root.CanEdit.ShouldBeFalse();
        page.Page.ShouldBe(2);
        page.PageSize.ShouldBe(20);
        page.TotalThreads.ShouldBe(45);
        page.HasMore.ShouldBeTrue();
        rig.Reader.PageCalls.ShouldHaveSingleItem().ShouldBe((RecipeId, 2, 20));
    }

    [Theory]
    [InlineData(1, 20, false)]
    [InlineData(1, 21, true)]
    [InlineData(2, 40, false)]
    [InlineData(2, 41, true)]
    [InlineData(1, 0, false)]
    public async Task List_HasMore_IsTrueOnlyWhenAnotherPageExists(int page, int total, bool expected)
    {
        var rig = new Rig(TestCaller.Guest);
        rig.Reader.Page = new CommentThreadPage([], total);

        (await rig.List.HandleAsync(new CommentListQuery(RecipeId, page), Ct)).HasMore.ShouldBe(expected);
    }

    [Fact]
    public async Task List_SignedIn_GetsActionsOnOwnComments()
    {
        var rig = new Rig();
        rig.Reader.Page = new CommentThreadPage([Thread(Comment(1, authorId: Me))], 1);

        var page = await rig.List.HandleAsync(new CommentListQuery(RecipeId, null), Ct);

        page.Page.ShouldBe(1);
        page.Threads[0].Root.CanEdit.ShouldBeTrue();
        page.Threads[0].Root.CanDelete.ShouldBeTrue();
    }

    [Fact]
    public async Task List_NonPublicRecipe_IsNotFound()
    {
        var rig = new Rig(TestCaller.Guest, recipe: Recipe(Origin.User, User(9)) with { Visibility = Visibility.Pending });

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.List.HandleAsync(new CommentListQuery(RecipeId, 1), Ct));
    }
}
