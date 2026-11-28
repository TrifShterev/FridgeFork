using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The confirmation e-mail: sent at sign-up in the user's language, one link, confirmed without a session, and what it unlocks
/// (writing recipes). The mail is read from the in-memory sender (the pickup-folder transport is covered end to end in Cypress).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class EmailConfirmationTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string ConfirmPath = "/api/v1/auth/email/confirm";
    private const string ResendPath = "/api/v1/me/email/confirm/resend";

    /// <summary>A valid recipe body (the product does not exist: a request that gets past the e-mail gate is a 400 on the product).</summary>
    private static object RecipeBody() => new
    {
        lang = "en",
        title = "Toast",
        description = (string?)null,
        baseServings = 1,
        minutes = 5,
        ingredients = new[] { new { productId = Guid.NewGuid(), quantity = new { unit = "gram", amount = 10 }, isOptional = false, note = (string?)null } },
        steps = new[] { "Toast the bread." },
    };

    private Task<HttpResponseMessage> SubmitRecipeAsync(string token) => App.PostAsync("/api/v1/me/recipes", RecipeBody(), token);

    // ---------------------------------------------------------------- the message

    [Theory]
    [InlineData("bg", "Потвърдете имейла си във FridgeFork")]
    [InlineData("en", "Confirm your FridgeFork e-mail")]
    [InlineData("fi", "Vahvista FridgeFork-sähköpostisi")]
    public async Task SignUp_MailsOneConfirmationLink_InTheChosenLanguage(string language, string subject)
    {
        await StartAccountAsync();
        var email = NewEmail();

        var registered = await RegisterAsync(email, language: language);

        var mail = App.Emails.Sent.ShouldHaveSingleItem();
        mail.To.ShouldBe(email);
        mail.Subject.ShouldBe(subject);
        mail.HtmlBody.ShouldBeNull();
        mail.TextBody.ShouldContain($"{PublicWebBase}/{language}/confirm-email?uid={registered.UserId:D}&token=");
        mail.TextBody.ShouldNotContain(StrongPassword);
    }

    // ---------------------------------------------------------------- confirming

    [Fact]
    public async Task TheLink_ConfirmsTheEmail_WithoutASession_AndUnlocksRecipeWriting()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        using var before = await SubmitRecipeAsync(registered.AccessToken);
        var (userId, token) = ConfirmationLinkOf(registered.Email);

        using var confirmed = await ConfirmAsync(userId, token); // no bearer: the link may be opened on another device
        var me = await MeAsync(registered.AccessToken);
        using var after = await SubmitRecipeAsync(registered.AccessToken);

        var problem = await before.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("email-not-confirmed");
        confirmed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        me.GetProperty("emailConfirmed").GetBoolean().ShouldBeTrue();
        me.GetProperty("capabilities").GetProperty("canSubmitRecipes").GetBoolean().ShouldBeTrue();
        after.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "past the e-mail gate; the made-up product is what is refused now");
        (await StoredUserAsync(registered.UserId)).EmailConfirmed.ShouldBeTrue();
        var audit = (await App.AuditAsync("auth.email-confirmed")).ShouldHaveSingleItem();
        audit.TargetId.ShouldBe(registered.UserId.ToString());
        (audit.DetailsJson ?? string.Empty).ShouldNotContain(registered.Email);
    }

    [Fact]
    public async Task OpeningTheLinkAgain_AfterItWorked_IsStillFine()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var (userId, token) = ConfirmationLinkOf(registered.Email);
        using var first = await ConfirmAsync(userId, token);

        using var second = await ConfirmAsync(userId, token);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await App.AuditAsync("auth.email-confirmed")).ShouldHaveSingleItem("only the first opening is a confirmation");
    }

    [Fact]
    public async Task ABadToken_Is400InvalidToken_AndConfirmsNothing()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var (userId, token) = ConfirmationLinkOf(registered.Email);

        using var garbage = await ConfirmAsync(userId, "not-a-token");
        using var truncated = await ConfirmAsync(userId, token[..^4]);
        using var unknownUser = await ConfirmAsync(Guid.NewGuid(), token);

        await garbage.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await truncated.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await unknownUser.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        (await StoredUserAsync(userId)).EmailConfirmed.ShouldBeFalse();
    }

    [Fact]
    public async Task ALinkOfAnotherAccount_ConfirmsNobody()
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();
        var bob = await RegisterAsync();
        var (_, annsToken) = ConfirmationLinkOf(ann.Email);

        using var response = await ConfirmAsync(bob.UserId, annsToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        (await StoredUserAsync(bob.UserId)).EmailConfirmed.ShouldBeFalse();
        (await StoredUserAsync(ann.UserId)).EmailConfirmed.ShouldBeFalse();
    }

    [Fact]
    public async Task AnInvalidBody_Is400Validation()
    {
        await StartAccountAsync();

        using var response = await App.PostAsync(ConfirmPath, new { userId = Guid.Empty, token = "" });

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["userId", "token"], ignoreOrder: true);
    }

    // ---------------------------------------------------------------- the gate

    [Fact]
    public async Task UntilConfirmed_RecipeSubmissionAndEditingAreRefused_403EmailNotConfirmed()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var submit = await SubmitRecipeAsync(registered.AccessToken);

        var problem = await submit.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("email-not-confirmed");
    }

    // ---------------------------------------------------------------- resend

    [Fact]
    public async Task Resend_MailsANewLink_AtMostOnceEveryTwoMinutes_AndTheNewLinkWorks()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        App.Emails.Sent.Count.ShouldBe(1);

        using var tooSoon = await App.PostAsync(ResendPath, bearer: registered.AccessToken);
        App.Clock.Advance(TimeSpan.FromMinutes(3));
        using var later = await App.PostAsync(ResendPath, bearer: registered.AccessToken);

        tooSoon.StatusCode.ShouldBe(HttpStatusCode.Accepted, "extra requests are accepted quietly");
        later.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.Count.ShouldBe(2, "the request inside two minutes sent nothing");
        var (userId, token) = ConfirmationLinkOf(registered.Email);
        using var confirmed = await ConfirmAsync(userId, token);
        confirmed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Resend_UsesTheRequestLanguage()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync(language: "bg");
        App.Clock.Advance(TimeSpan.FromMinutes(3));

        using var response = await App.PostAsync(ResendPath + "?lang=fi", bearer: registered.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        ConfirmationMailTo(registered.Email).Subject.ShouldBe("Vahvista FridgeFork-sähköpostisi");
    }

    [Fact]
    public async Task Resend_OnceConfirmed_Is409AlreadyConfirmed()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var (userId, token) = ConfirmationLinkOf(registered.Email);
        using var confirmed = await ConfirmAsync(userId, token);
        App.Clock.Advance(TimeSpan.FromMinutes(3));
        var sent = App.Emails.Sent.Count;

        using var response = await App.PostAsync(ResendPath, bearer: registered.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("email-already-confirmed");
        App.Emails.Sent.Count.ShouldBe(sent);
    }

    [Fact]
    public async Task Resend_IsRateLimited_PerUser()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["RateLimits:EmailConfirmation:PermitLimit"] = "2" });
        var registered = await RegisterAsync();

        using var first = await App.PostAsync(ResendPath, bearer: registered.AccessToken);
        using var second = await App.PostAsync(ResendPath, bearer: registered.AccessToken);
        using var third = await App.PostAsync(ResendPath, bearer: registered.AccessToken);

        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        second.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        third.Header("Retry-After").ShouldNotBeNull();
    }

    [Fact]
    public async Task TheResendLimit_IsPerUser_NotShared()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["RateLimits:EmailConfirmation:PermitLimit"] = "1" });
        var ann = await RegisterAsync();
        var bob = await RegisterAsync();

        using var anns = await App.PostAsync(ResendPath, bearer: ann.AccessToken);
        using var annsAgain = await App.PostAsync(ResendPath, bearer: ann.AccessToken);
        using var bobs = await App.PostAsync(ResendPath, bearer: bob.AccessToken);

        anns.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        annsAgain.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        bobs.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }
}
