using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Contact;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Contact;

/// <summary>The contact use case against in-memory ports: Turnstile first, one e-mail, failures reported without leaking.</summary>
public sealed class SendContactMessageHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private const string VisitorIp = "203.0.113.7";

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A guest with an IP address (the handler passes it to Turnstile).</summary>
    private sealed class Visitor(string? ip) : ICurrentUser
    {
        public bool IsAuthenticated => false;

        public Guid? UserId => null;

        public Guid? SessionId => null;

        public bool IsInRole(string role) => false;

        public bool HasMultiFactor => false;

        public bool HasOpsKey => false;

        public string? IpAddress => ip;
    }

    private sealed class FakeTurnstile(bool pass) : ITurnstileVerifier
    {
        public List<(string Token, string? Ip)> Calls { get; } = [];

        public Task<bool> VerifyAsync(string token, string? remoteIp, CancellationToken cancellationToken)
        {
            Calls.Add((token, remoteIp));
            return Task.FromResult(pass);
        }
    }

    private sealed class RecordingEmail : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public int Attempts { get; private set; }

        public Exception? Throws { get; set; }

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            Attempts++;
            if (Throws is not null)
            {
                throw Throws;
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private static SendContactMessageRequest Request(ContactSubject subject = ContactSubject.Question) =>
        new("Ana Petrova", " ana@example.com ", "Bakery Ltd", subject, "Hello there.", true, "turnstile-token");

    private static SendContactMessageHandler Handler(
        FakeTurnstile turnstile,
        RecordingEmail email,
        ContactOptions? options = null,
        ICurrentUser? caller = null) =>
        new(turnstile, caller ?? new Visitor(VisitorIp), email, options ?? new ContactOptions(), new FixedTime(),
            NullLogger<SendContactMessageHandler>.Instance);

    // ---------------------------------------------------------------- Turnstile

    [Fact]
    public async Task TurnstileFails_NothingIsSent_AndTheOutcomeSaysSo()
    {
        var email = new RecordingEmail();

        var outcome = await Handler(new FakeTurnstile(pass: false), email)
            .HandleAsync(new SendContactMessageCommand(Request(), Language.En), CancellationToken.None);

        outcome.ShouldBe(ContactOutcome.TurnstileFailed);
        email.Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task Turnstile_IsCalledWithTheTokenAndTheVisitorsIp()
    {
        var turnstile = new FakeTurnstile(pass: true);

        await Handler(turnstile, new RecordingEmail())
            .HandleAsync(new SendContactMessageCommand(Request(), Language.En), CancellationToken.None);

        turnstile.Calls.ShouldHaveSingleItem().ShouldBe(("turnstile-token", VisitorIp));
    }

    // ---------------------------------------------------------------- sending

    [Fact]
    public async Task Success_SendsExactlyOneMessage_ToTheGeneralInbox_WithTheVisitorInReplyTo()
    {
        var email = new RecordingEmail();

        var outcome = await Handler(new FakeTurnstile(pass: true), email)
            .HandleAsync(new SendContactMessageCommand(Request(ContactSubject.Question), Language.Fi), CancellationToken.None);

        outcome.ShouldBe(ContactOutcome.Sent);
        var message = email.Sent.ShouldHaveSingleItem();
        message.To.ShouldBe("info@fridgefork.com");
        message.ReplyTo.ShouldBe("ana@example.com");
        message.TextBody.ShouldContain("Language: fi");
        message.TextBody.ShouldContain("Received: 2026-03-01 10:00:00 UTC");
    }

    [Theory]
    [InlineData(ContactSubject.Store)]
    [InlineData(ContactSubject.Restaurant)]
    [InlineData(ContactSubject.Producer)]
    [InlineData(ContactSubject.Tech)]
    public async Task PartnershipSubjects_GoToTheConfiguredPartnersInbox(ContactSubject subject)
    {
        var email = new RecordingEmail();
        var options = new ContactOptions { GeneralInbox = "hello@test.example", PartnersInbox = "biz@test.example" };

        await Handler(new FakeTurnstile(pass: true), email, options)
            .HandleAsync(new SendContactMessageCommand(Request(subject), Language.En), CancellationToken.None);

        email.Sent.ShouldHaveSingleItem().To.ShouldBe("biz@test.example");
    }

    [Theory]
    [InlineData(ContactSubject.Question)]
    [InlineData(ContactSubject.Suggestion)]
    [InlineData(ContactSubject.Other)]
    public async Task GeneralSubjects_GoToTheConfiguredGeneralInbox(ContactSubject subject)
    {
        var email = new RecordingEmail();
        var options = new ContactOptions { GeneralInbox = "hello@test.example", PartnersInbox = "biz@test.example" };

        await Handler(new FakeTurnstile(pass: true), email, options)
            .HandleAsync(new SendContactMessageCommand(Request(subject), Language.En), CancellationToken.None);

        email.Sent.ShouldHaveSingleItem().To.ShouldBe("hello@test.example");
    }

    [Fact]
    public async Task ASendFailure_IsReportedAsSendFailed_AndNeverThrows()
    {
        var email = new RecordingEmail { Throws = new InvalidOperationException("The mail transport is down.") };

        var outcome = await Handler(new FakeTurnstile(pass: true), email)
            .HandleAsync(new SendContactMessageCommand(Request(), Language.En), CancellationToken.None);

        outcome.ShouldBe(ContactOutcome.SendFailed);
        email.Attempts.ShouldBe(1, "one attempt; the visitor is told to try again later, the handler does not retry");
        email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACancelledRequest_PropagatesCancellation_InsteadOfReportingAFailure()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var email = new RecordingEmail { Throws = new OperationCanceledException(cts.Token) };

        await Should.ThrowAsync<OperationCanceledException>(() => Handler(new FakeTurnstile(pass: true), email)
            .HandleAsync(new SendContactMessageCommand(Request(), Language.En), cts.Token));
    }
}
