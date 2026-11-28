using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Comments;

/// <summary>The comment-email preference and the reply e-mails (captured in memory by <see cref="CapturingEmailSender"/>).</summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class CommentNotificationTests(SqlServerFixture database) : CommentTestBase(database)
{
    private const string BaseUrl = "https://fridgefork.test";

    private Task StartWithMailAsync() => StartCommentsAsync(("App:PublicWebBaseUrl", BaseUrl));

    private async Task SetCommentEmailsAsync(Actor who, bool enabled)
    {
        using var response = await App.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", new { commentEmails = enabled }, who.Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- preferences

    [Fact]
    public async Task Preferences_RoundTrip_ThroughGetMe()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        using (var before = await App.GetAsync("/api/v1/me", ann.Token))
        {
            (await TestApp.JsonAsync(before)).GetProperty("commentEmails").GetBoolean().ShouldBeTrue("the default is on");
        }

        using var put = await App.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", new { commentEmails = false }, ann.Token);
        using var me = await App.GetAsync("/api/v1/me", ann.Token);

        put.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(put)).GetProperty("commentEmails").GetBoolean().ShouldBeFalse();
        (await TestApp.JsonAsync(me)).GetProperty("commentEmails").GetBoolean().ShouldBeFalse();

        await SetCommentEmailsAsync(ann, true);
        using var again = await App.GetAsync("/api/v1/me", ann.Token);
        (await TestApp.JsonAsync(again)).GetProperty("commentEmails").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Preferences_Guest_Is401()
    {
        await StartWithMailAsync();

        using var response = await App.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", new { commentEmails = false });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Preferences_MissingValue_IsAValidationProblem()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();

        using var response = await App.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", new { }, ann.Token);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("commentEmails");
    }

    [Fact]
    public async Task Preferences_OnlyChangeTheCallersOwnAccount()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();

        await SetCommentEmailsAsync(ann, false);

        (await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == bob.Id, Token))).CommentEmails.ShouldBeTrue();
        (await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == ann.Id, Token))).CommentEmails.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- reply e-mails

    [Fact]
    public async Task Reply_MailsTheParentAuthor_WithAnExcerptAndALinkToTheComment()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync(displayName: "Ann");
        var bob = await SignInAsync(displayName: "Bob");
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == ann.Id, Token)).PreferredLanguage = Language.En;
            await db.SaveChangesAsync(Token);
        });
        var root = await PostIdAsync(ann, Soup, "my question");

        var reply = await PostIdAsync(bob, Soup, "my answer");
        App.Emails.Sent.ShouldBeEmpty("a new top-level comment on a catalogue recipe mails nobody");
        var answer = await PostIdAsync(bob, Soup, "the answer you wanted", root);

        var message = App.Emails.Sent.ShouldHaveSingleItem();
        message.To.ShouldBe(ann.User.Email);
        message.Subject.ShouldBe("New reply to your comment on FridgeFork");
        message.TextBody.ShouldContain("Bob replied to your comment:");
        message.TextBody.ShouldContain("the answer you wanted");
        message.TextBody.ShouldContain($"{BaseUrl}/en/recipes/tomato-soup#comment-{answer:D}");
        reply.ShouldNotBe(answer);
    }

    [Fact]
    public async Task Reply_MailIsInTheRecipientsLanguage()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == ann.Id, Token)).PreferredLanguage = Language.Fi;
            await db.SaveChangesAsync(Token);
        });
        var root = await PostIdAsync(ann, Soup, "kysymys");

        await PostIdAsync(bob, Soup, "vastaus", root);

        var message = App.Emails.Sent.ShouldHaveSingleItem();
        message.Subject.ShouldBe("Uusi vastaus kommenttiisi FridgeForkissa");
        message.TextBody.ShouldContain("/fi/recipes/tomato-soup#comment-");
    }

    [Fact]
    public async Task ReplyAfterOptOut_SendsNothing()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        await SetCommentEmailsAsync(ann, false);
        var root = await PostIdAsync(ann, Soup, "do not mail me");

        using var reply = await PostAsync(bob, Soup, "answer", root);

        reply.StatusCode.ShouldBe(HttpStatusCode.Created);
        App.Emails.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task SelfReply_SendsNothing()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "talking to myself");

        await PostIdAsync(ann, Soup, "still me", root);

        App.Emails.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Comment_OnAUserRecipe_MailsItsAuthor_OnceEvenWhenTheyAreAlsoTheParent()
    {
        await StartWithMailAsync();
        var author = await SignInAsync(displayName: "Cook");
        var reader = await SignInAsync(displayName: "Reader");
        var recipe = await AddUserRecipeAsync(author.Id);
        var own = await PostIdAsync(author, recipe, "my note");

        await PostIdAsync(reader, recipe, "nice pie");
        var afterTopLevel = App.Emails.Sent.ToList();
        await PostIdAsync(reader, recipe, "a question for you", own);

        var topLevel = afterTopLevel.ShouldHaveSingleItem();
        topLevel.To.ShouldBe(author.User.Email);
        topLevel.Subject.ShouldBe("Нов коментар на Ваша рецепта във FridgeFork");
        App.Emails.Sent.Count.ShouldBe(2, "a reply to the author on their own recipe is one mail, not two");
        App.Emails.Sent[1].Subject.ShouldContain("отговор");
    }

    [Fact]
    public async Task Reply_OnAUserRecipe_MailsBothTheParentAuthorAndTheRecipeAuthor()
    {
        await StartWithMailAsync();
        var author = await SignInAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var recipe = await AddUserRecipeAsync(author.Id);
        var root = await PostIdAsync(ann, recipe, "question");

        var before = App.Emails.Sent.Count;
        await PostIdAsync(bob, recipe, "answer", root);

        App.Emails.Sent.Skip(before).Select(m => m.To).Order()
            .ShouldBe(new[] { ann.User.Email, author.User.Email }.Order());
    }

    [Fact]
    public async Task WithoutABaseUrl_NoMailIsSent_AndThePostStillSucceeds()
    {
        await StartCommentsAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "question");

        using var reply = await PostAsync(bob, Soup, "answer", root);

        reply.StatusCode.ShouldBe(HttpStatusCode.Created);
        App.Emails.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailingMailTransport_NeverFailsThePost()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "question");
        App.Emails.Fail = true;

        using var reply = await PostAsync(bob, Soup, "answer", root);

        reply.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CommentCountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Mail_ContainsPlainTextOnly_AndNeverTheRecipientsAddressInTheBody()
    {
        await StartWithMailAsync();
        var ann = await SignInAsync();
        var bob = await SignInAsync();
        var root = await PostIdAsync(ann, Soup, "question");

        await PostIdAsync(bob, Soup, "<script>alert(1)</script>", root);

        var message = App.Emails.Sent.ShouldHaveSingleItem();
        message.HtmlBody.ShouldBeNull();
        message.TextBody.ShouldContain("<script>alert(1)</script>", Case.Sensitive);
        message.TextBody.ShouldNotContain(ann.User.Email);
    }
}
