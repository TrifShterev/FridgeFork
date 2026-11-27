using System.Globalization;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Contact;

/// <summary>
/// <c>POST /api/v1/contact</c> end to end: anonymous, Turnstile first, one plain-text e-mail to the inbox of the subject
/// with the visitor in Reply-To, the field rules, 503 when the mail transport fails, the per-IP limit, the launch switch,
/// and <c>no-store</c>. The mail is read from the in-memory sender (<see cref="CapturingEmailSender"/>); no SMTP.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ContactEndpointTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string ContactPath = "/api/v1/contact";

    private static Dictionary<string, object?> ValidBody() => new()
    {
        ["name"] = "Ana Petrova",
        ["email"] = "ana@example.com",
        ["company"] = null,
        ["subject"] = "question",
        ["message"] = "Hello there.",
        ["consent"] = true,
        ["turnstileToken"] = TestApp.TurnstileToken,
    };

    private Task<HttpResponseMessage> PostAsync(object body, string? query = null, IReadOnlyDictionary<string, string>? headers = null) =>
        App.SendAsync(HttpMethod.Post, ContactPath + (query ?? string.Empty), body, headers: headers);

    /// <summary>A Turnstile verifier that always says the check failed (the bot check of the form).</summary>
    private sealed class RejectingTurnstile : ITurnstileVerifier
    {
        public Task<bool> VerifyAsync(string token, string? remoteIp, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private static string Repeat(char c, int count) => new(c, count);

    // ---------------------------------------------------------------- the happy path and the mail

    [Fact]
    public async Task AGuest_CanSendAMessage_Anonymously_And_GetsAccepted()
    {
        await StartAsync();

        using var response = await PostAsync(ValidBody());

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        App.Emails.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Success_IsSentOnce_WithTheVisitorInReplyTo_AndNoCopyToTheVisitor()
    {
        await StartAsync();
        var body = ValidBody();
        body["email"] = "  ana@example.com  ";

        using var response = await PostAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var mail = App.Emails.Sent.ShouldHaveSingleItem();
        mail.ReplyTo.ShouldBe("ana@example.com", "the trimmed visitor address");
        mail.To.ShouldNotBe("ana@example.com");
    }

    [Fact]
    public async Task TheSubjectLine_NamesTheSubjectAndTheVisitor()
    {
        await StartAsync();
        var body = ValidBody();
        body["subject"] = "suggestion";

        using var response = await PostAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem().Subject.ShouldBe("[FridgeFork contact] Suggestion or feedback — Ana Petrova");
    }

    [Fact]
    public async Task TheBody_HoldsTheFields_TheLanguageAndTheTimeInUtc()
    {
        await StartAsync();
        var body = ValidBody();
        body["company"] = "Bakery Ltd";

        using var response = await PostAsync(body, "?lang=fi");

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var text = App.Emails.Sent.ShouldHaveSingleItem().TextBody;
        text.ShouldContain("Name: Ana Petrova");
        text.ShouldContain("E-mail: ana@example.com");
        text.ShouldContain("Company: Bakery Ltd");
        text.ShouldContain("Subject: Question or app issue (question)");
        text.ShouldContain("Language: fi");
        text.ShouldContain("Received: ");
        text.ShouldContain("UTC");
        text.ShouldContain("Hello there.");
    }

    [Fact]
    public async Task ANullCompany_ShowsADash()
    {
        await StartAsync();

        using var response = await PostAsync(ValidBody());

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem().TextBody.ShouldContain("Company: -");
    }

    [Fact]
    public async Task TheLanguage_FallsBackToAcceptLanguage_WhenNoLangQuery()
    {
        await StartAsync();

        using var response = await PostAsync(ValidBody(), headers: new Dictionary<string, string> { ["Accept-Language"] = "en-GB,en;q=0.9" });

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem().TextBody.ShouldContain("Language: en");
    }

    [Fact]
    public async Task AMessageWithLineBreaksAndTabs_IsAccepted_AndKeepsItsLines()
    {
        await StartAsync();
        var body = ValidBody();
        body["message"] = "Line one\r\nLine two\n\tIndented\tcolumn";

        using var response = await PostAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem().TextBody.ShouldContain("Line one\r\nLine two");
    }

    // ---------------------------------------------------------------- routing

    public static TheoryData<string, string> Routes => new()
    {
        { "question", "info@fridgefork.com" },
        { "suggestion", "info@fridgefork.com" },
        { "other", "info@fridgefork.com" },
        { "store", "partners@fridgefork.com" },
        { "restaurant", "partners@fridgefork.com" },
        { "producer", "partners@fridgefork.com" },
        { "tech", "partners@fridgefork.com" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task EachSubject_GoesToItsInbox(string subject, string inbox)
    {
        await StartAsync();
        var body = ValidBody();
        body["subject"] = subject;

        using var response = await PostAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem().To.ShouldBe(inbox);
    }

    [Fact]
    public async Task ThePartnersInbox_IsTheConfiguredOne()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["Contact:PartnersInbox"] = "biz@partners.test" });
        var body = ValidBody();
        body["subject"] = "store";

        using var response = await PostAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem().To.ShouldBe("biz@partners.test");
    }

    [Fact]
    public async Task AnUnknownSubject_Is400BadRequest_AndNothingIsSent()
    {
        await StartAsync();
        var body = ValidBody();
        body["subject"] = "bogus";

        using var response = await PostAsync(body);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "bad-request");
        App.Emails.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMissingSubject_IsAValidationErrorOnSubject_NotAQuestion()
    {
        await StartAsync();
        var body = ValidBody();
        body.Remove("subject");

        using var response = await PostAsync(body);

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldContain("subject");
        App.Emails.Sent.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- field rules

    public static TheoryData<string, object?, string> InvalidFields => new()
    {
        { "name", "", "name" },
        { "name", "   ", "name" },
        { "name", Repeat('n', 101), "name" },
        { "name", "Ana\rPetrova", "name" },
        { "name", "Ana\nPetrova", "name" },
        { "name", "Ana\tPetrova", "name" },
        { "name", "Ana\r\nBcc: spy@example.com", "name" },
        { "name", "Ana‮Petrova", "name" },
        { "name", "Ana\n", "name" },
        { "email", "", "email" },
        { "email", Repeat('a', 246) + "@example.com", "email" },
        { "email", "a@b@c", "email" },
        { "email", "x <a@b.c>", "email" },
        { "email", "ana@example.com\r\nBcc: spy@example.com", "email" },
        { "email", "ana@example.com\n", "email" },
        { "company", Repeat('c', 101), "company" },
        { "company", "Bakery\r\nBcc: spy@example.com", "company" },
        { "company", "Bakery\n", "company" },
        { "message", "", "message" },
        { "message", Repeat('m', 4001), "message" },
        { "message", "bad\u0000char", "message" },
        { "consent", false, "consent" },
        { "turnstileToken", "", "turnstileToken" },
        { "turnstileToken", Repeat('t', 2049), "turnstileToken" },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task AnInvalidField_Is400Validation_NamingTheField_AndSendsNothing(string field, object? value, string expectedField)
    {
        await StartAsync();
        var body = ValidBody();
        body[field] = value;

        using var response = await PostAsync(body);

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldContain(expectedField);
        App.Emails.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(4000)]
    [InlineData(1)]
    public async Task TheLimits_AreInclusive_ForTheMessage(int length)
    {
        await StartAsync();
        var body = ValidBody();
        body["message"] = Repeat('m', length);

        using var response = await PostAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    // ---------------------------------------------------------------- Turnstile

    [Fact]
    public async Task TurnstileFailed_Is400TurnstileFailed_AndNothingIsSent()
    {
        await StartAsync(configureServices: services =>
        {
            services.RemoveAll<ITurnstileVerifier>();
            services.AddSingleton<ITurnstileVerifier>(new RejectingTurnstile());
        });

        using var response = await PostAsync(ValidBody());

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "turnstile-failed");
        App.Emails.Sent.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- mail transport failure

    [Theory]
    [InlineData("en", "Your message could not be sent.")]
    [InlineData("bg", "Съобщението ви не можа да бъде изпратено.")]
    [InlineData("fi", "Viestiäsi ei voitu lähettää.")]
    public async Task AFailedSend_Is503EmailUnavailable_LocalizedAndWithoutDetails(string language, string title)
    {
        await StartAsync();
        App.Emails.Fail = true;

        using var response = await PostAsync(ValidBody(), $"?lang={language}");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "email-unavailable");
        problem.GetProperty("title").GetString().ShouldBe(title);
        problem.GetProperty("detail").GetString().ShouldNotBeNullOrWhiteSpace();
        response.Header("Content-Language").ShouldBe(language);
        App.Emails.Sent.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- rate limit

    [Fact]
    public async Task TheSixthMessageFromOneIp_InAnHour_Is429_WithRetryAfter()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["RateLimits:Contact:PermitLimit"] = "5" });

        for (var i = 1; i <= 5; i++)
        {
            using var allowed = await PostAsync(ValidBody());
            allowed.StatusCode.ShouldBe(HttpStatusCode.Accepted, $"message {i}");
        }

        using var limited = await PostAsync(ValidBody());

        await limited.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        var retryAfter = int.Parse(limited.Header("Retry-After").ShouldNotBeNull(), CultureInfo.InvariantCulture);
        retryAfter.ShouldBeInRange(1, 3600);
        App.Emails.Sent.Count.ShouldBe(5, "the limited request is never sent");
    }

    [Fact]
    public async Task ARejectedBotCheck_StillCountsAgainstTheLimit()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["RateLimits:Contact:PermitLimit"] = "1" }, configureServices: services =>
        {
            services.RemoveAll<ITurnstileVerifier>();
            services.AddSingleton<ITurnstileVerifier>(new RejectingTurnstile());
        });

        using var first = await PostAsync(ValidBody());
        using var second = await PostAsync(ValidBody());

        await first.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "turnstile-failed");
        await second.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
    }

    // ---------------------------------------------------------------- launch switch

    [Fact]
    public async Task WorksBeforeLaunch_WhileTheGuestEndpointsAreClosed()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["Launch:Public"] = "false" });

        using var guest = await App.GetAsync("/api/v1/products?search=tom");
        using var contact = await PostAsync(ValidBody());

        guest.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "the launch switch is really on");
        contact.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem();
    }

    // ---------------------------------------------------------------- caching

    [Fact]
    public async Task EveryAnswer_IsNoStore()
    {
        await StartAsync();
        var invalid = ValidBody();
        invalid["name"] = "";

        using var accepted = await PostAsync(ValidBody());
        using var rejected = await PostAsync(invalid);

        accepted.Header("Cache-Control").ShouldBe("no-store");
        rejected.Header("Cache-Control").ShouldBe("no-store");
    }
}
