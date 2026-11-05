using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;
using static FridgeFork.Application.Tests.Comments.CommentMake;

namespace FridgeFork.Application.Tests.Comments;

/// <summary>Who gets a comment e-mail, and when nothing is sent.</summary>
public sealed class CommentNotifierTests
{
    private static readonly Guid RecipeAuthor = User(900);
    private static readonly Guid Parent = User(1);
    private static readonly Guid Poster = User(2);

    private static CommentRecord ParentComment(Guid? author = null, bool erased = false) => Comment(1, authorId: author ?? Parent, authorErased: erased);

    private static CommentRecord NewReply(Guid? author = null) => Comment(10, authorId: author ?? Poster, authorName: "Poster", threadId: 1, replyToId: 1, body: "my reply");

    private static CommentRecipient Account(Guid id, bool emails = true, Language? language = Language.En, string? email = null) =>
        new(id, email ?? $"{id:N}@example.test", language, emails);

    // ---------------------------------------------------------------- RecipientsOf

    [Fact]
    public void RecipientsOf_TopLevelComment_OnAUserRecipe_NotifiesTheRecipeAuthor()
    {
        var result = CommentNotifier.RecipientsOf(Comment(10, authorId: Poster), Recipe(Origin.User, RecipeAuthor), null);

        result.ShouldBe([(RecipeAuthor, CommentNotificationKind.RecipeComment)]);
    }

    [Fact]
    public void RecipientsOf_Reply_NotifiesTheParentAuthorAndTheRecipeAuthor()
    {
        var result = CommentNotifier.RecipientsOf(NewReply(), Recipe(Origin.User, RecipeAuthor), ParentComment());

        result.ShouldBe([(Parent, CommentNotificationKind.Reply), (RecipeAuthor, CommentNotificationKind.RecipeComment)]);
    }

    [Fact]
    public void RecipientsOf_ParentAuthorIsTheRecipeAuthor_IsNotifiedOnce_AsAReply()
    {
        var result = CommentNotifier.RecipientsOf(NewReply(), Recipe(Origin.User, RecipeAuthor), ParentComment(RecipeAuthor));

        result.ShouldBe([(RecipeAuthor, CommentNotificationKind.Reply)]);
    }

    [Fact]
    public void RecipientsOf_NeverThePoster_WhenReplyingToThemselves()
    {
        var result = CommentNotifier.RecipientsOf(NewReply(Parent), Recipe(Origin.User, RecipeAuthor), ParentComment());

        result.ShouldBe([(RecipeAuthor, CommentNotificationKind.RecipeComment)]);
    }

    [Fact]
    public void RecipientsOf_NeverThePoster_WhenThePosterIsTheRecipeAuthor()
    {
        var result = CommentNotifier.RecipientsOf(NewReply(RecipeAuthor), Recipe(Origin.User, RecipeAuthor), ParentComment());

        result.ShouldBe([(Parent, CommentNotificationKind.Reply)]);
    }

    [Fact]
    public void RecipientsOf_SelfReplyOnOwnRecipe_NotifiesNobody()
    {
        var reply = NewReply(RecipeAuthor);

        CommentNotifier.RecipientsOf(reply, Recipe(Origin.User, RecipeAuthor), ParentComment(RecipeAuthor)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Origin.Catalogue)]
    [InlineData(Origin.Web)]
    public void RecipientsOf_NonUserRecipe_NeverNotifiesARecipeAuthor(Origin origin)
    {
        var result = CommentNotifier.RecipientsOf(NewReply(), Recipe(origin, RecipeAuthor), ParentComment());

        result.ShouldBe([(Parent, CommentNotificationKind.Reply)]);
    }

    [Fact]
    public void RecipientsOf_TopLevelComment_OnANonUserRecipe_NotifiesNobody()
    {
        CommentNotifier.RecipientsOf(Comment(10, authorId: Poster), Recipe(Origin.Catalogue, RecipeAuthor), null).ShouldBeEmpty();
    }

    [Fact]
    public void RecipientsOf_ErasedParentAuthor_IsSkipped()
    {
        var result = CommentNotifier.RecipientsOf(NewReply(), Recipe(Origin.User, authorId: null), ParentComment(erased: true));

        result.ShouldBeEmpty();
    }

    [Fact]
    public void RecipientsOf_RecipeWithoutAuthor_IsSkipped()
    {
        var result = CommentNotifier.RecipientsOf(Comment(10, authorId: Poster), Recipe(Origin.User, authorId: null), null);

        result.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- NotifyAsync

    private static (CommentNotifier Notifier, RecordingEmailSender Sender, FakeRecipientsReader Reader) Create(
        string? baseUrl,
        params CommentRecipient[] accounts)
    {
        var sender = new RecordingEmailSender();
        var reader = new FakeRecipientsReader(accounts);
        var notifier = new CommentNotifier(reader, sender, new AppOptions { PublicWebBaseUrl = baseUrl }, NullLogger<CommentNotifier>.Instance);
        return (notifier, sender, reader);
    }

    [Fact]
    public async Task NotifyAsync_SendsOneMessage_InTheRecipientsLanguage_WithTheLink()
    {
        var (notifier, sender, _) = Create("https://fridgefork.test/", Account(Parent, language: Language.Fi));
        var reply = NewReply();

        await notifier.NotifyAsync(reply, Recipe(Origin.Catalogue, null, "tarte"), ParentComment(), TestContext.Current.CancellationToken);

        var message = sender.Sent.ShouldHaveSingleItem();
        message.To.ShouldBe($"{Parent:N}@example.test");
        message.Subject.ShouldBe("Uusi vastaus kommenttiisi FridgeForkissa");
        message.TextBody.ShouldContain($"https://fridgefork.test/fi/recipes/tarte#comment-{reply.Id:D}");
        message.TextBody.ShouldContain("my reply");
    }

    [Fact]
    public async Task NotifyAsync_AccountWithoutALanguage_GetsBulgarian()
    {
        var (notifier, sender, _) = Create("https://fridgefork.test", Account(Parent, language: null));

        await notifier.NotifyAsync(NewReply(), Recipe(Origin.Catalogue), ParentComment(), TestContext.Current.CancellationToken);

        sender.Sent.ShouldHaveSingleItem().TextBody.ShouldContain("/bg/recipes/");
    }

    [Fact]
    public async Task NotifyAsync_SkipsAnAccountThatTurnedEmailsOff_ButStillMailsTheOthers()
    {
        var (notifier, sender, _) = Create("https://fridgefork.test", Account(Parent, emails: false), Account(RecipeAuthor));

        await notifier.NotifyAsync(NewReply(), Recipe(Origin.User, RecipeAuthor), ParentComment(), TestContext.Current.CancellationToken);

        sender.Sent.ShouldHaveSingleItem().To.ShouldBe($"{RecipeAuthor:N}@example.test");
    }

    [Fact]
    public async Task NotifyAsync_SkipsUnknownAccountsAndBlankAddresses()
    {
        var (notifier, sender, _) = Create("https://fridgefork.test", Account(RecipeAuthor, email: "  "));

        await notifier.NotifyAsync(NewReply(), Recipe(Origin.User, RecipeAuthor), ParentComment(), TestContext.Current.CancellationToken);

        sender.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("https://fridgefork.test/?x=1")]
    public async Task NotifyAsync_WithoutAUsableBaseUrl_SendsNothing_AndDoesNotEvenLookUpAccounts(string? baseUrl)
    {
        var (notifier, sender, reader) = Create(baseUrl, Account(Parent));

        await notifier.NotifyAsync(NewReply(), Recipe(Origin.Catalogue), ParentComment(), TestContext.Current.CancellationToken);

        sender.Attempts.ShouldBe(0);
        reader.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task NotifyAsync_NoRecipients_DoesNotLookUpAnyAccount()
    {
        var (notifier, sender, reader) = Create("https://fridgefork.test", Account(Parent));

        await notifier.NotifyAsync(Comment(10, authorId: Poster), Recipe(Origin.Catalogue), null, TestContext.Current.CancellationToken);

        reader.Calls.ShouldBe(0);
        sender.Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task NotifyAsync_SenderThrows_IsSwallowed_AndTheNextRecipientIsStillTried()
    {
        var (notifier, sender, _) = Create("https://fridgefork.test", Account(Parent), Account(RecipeAuthor));
        sender.Throws = new InvalidOperationException("smtp down");

        await Should.NotThrowAsync(() => notifier.NotifyAsync(NewReply(), Recipe(Origin.User, RecipeAuthor), ParentComment(), TestContext.Current.CancellationToken));

        sender.Attempts.ShouldBe(2);
    }

    [Fact]
    public async Task NotifyAsync_RecipientLookupThrows_IsSwallowed()
    {
        var (notifier, sender, reader) = Create("https://fridgefork.test", Account(Parent));
        reader.Throws = new InvalidOperationException("db down");

        await Should.NotThrowAsync(() => notifier.NotifyAsync(NewReply(), Recipe(Origin.Catalogue), ParentComment(), TestContext.Current.CancellationToken));

        sender.Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task NotifyAsync_Cancellation_IsNotSwallowed()
    {
        var (notifier, sender, _) = Create("https://fridgefork.test", Account(Parent));
        sender.Throws = new OperationCanceledException();

        await Should.ThrowAsync<OperationCanceledException>(
            () => notifier.NotifyAsync(NewReply(), Recipe(Origin.Catalogue), ParentComment(), TestContext.Current.CancellationToken));
    }
}
