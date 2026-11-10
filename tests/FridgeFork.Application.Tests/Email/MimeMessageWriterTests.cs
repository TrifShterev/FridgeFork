using System.Text;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Email;
using MimeKit;

namespace FridgeFork.Application.Tests.Email;

/// <summary>
/// The RFC 5322 text the pickup folder writes (<see cref="MimeMessageWriter.Write"/>): From, Reply-To, the header-injection
/// guard. Parsed back with MimeKit. No socket, no file.
/// </summary>
public sealed class MimeMessageWriterTests
{
    private static readonly DateTimeOffset Date = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private const string SiteFrom = "FridgeFork <info@fridgefork.com>";

    private static string Write(EmailMessage message, string from = SiteFrom) => MimeMessageWriter.Write(message, from, Date);

    private static MimeMessage Parse(string text)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(text));
        return MimeMessage.Load(stream);
    }

    private static EmailMessage Contact(string? replyTo = "ana@example.com") =>
        new("info@fridgefork.com", "[FridgeFork contact] Other — Ana", "Body text.", HtmlBody: null, ReplyTo: replyTo);

    // ---------------------------------------------------------------- From and Reply-To

    [Fact]
    public void From_IsTheSiteAddress_WithTheDisplayName()
    {
        var mime = Parse(Write(Contact()));

        var from = mime.From.ShouldHaveSingleItem().ShouldBeOfType<MailboxAddress>();
        from.Address.ShouldBe("info@fridgefork.com");
        from.Name.ShouldBe("FridgeFork");
    }

    [Fact]
    public void TheDefaultEmailOptionsFrom_IsTheSiteAddress()
    {
        new EmailOptions().From.ShouldBe(SiteFrom);
        var mime = Parse(Write(Contact(), new EmailOptions().From));

        mime.From.Mailboxes.Single().Address.ShouldBe("info@fridgefork.com");
    }

    [Fact]
    public void ReplyTo_IsWritten_WhenSet()
    {
        var text = Write(Contact("ana@example.com"));

        text.ShouldContain("Reply-To: <ana@example.com>\r\n");
        var mime = Parse(text);
        mime.ReplyTo.Mailboxes.Single().Address.ShouldBe("ana@example.com");
    }

    [Fact]
    public void ReplyTo_IsOmitted_WhenNull()
    {
        var text = Write(Contact(replyTo: null));

        text.ShouldNotContain("Reply-To:");
        Parse(text).ReplyTo.Count.ShouldBe(0);
    }

    [Fact]
    public void ThePasswordResetMail_HasNoReplyTo()
    {
        var message = PasswordResetEmail.Create("ana@example.com", Language.En, new Uri("https://fridgefork.test/en/reset?token=x"));

        message.ReplyTo.ShouldBeNull();
        Write(message).ShouldNotContain("Reply-To:");
    }

    [Fact]
    public void TheCommentNotificationMail_HasNoReplyTo()
    {
        var message = CommentNotificationEmail.Create(
            "ana@example.com", Language.En, CommentNotificationKind.Reply, "Bo", "Nice!", new Uri("https://fridgefork.test/en/recipes/x#comment-1"));

        message.ReplyTo.ShouldBeNull();
        Write(message).ShouldNotContain("Reply-To:");
    }

    [Fact]
    public void TheSignUpConfirmationMail_HasNoReplyTo()
    {
        var message = EmailConfirmationEmail.Create("ana@example.com", Language.En, new Uri("https://fridgefork.test/en/confirm-email?uid=1&token=x"));

        message.ReplyTo.ShouldBeNull();
        Write(message).ShouldNotContain("Reply-To:");
    }

    [Fact]
    public void AnEmailMessageWithoutReplyTo_DefaultsToNull()
    {
        var message = new EmailMessage("ana@example.com", "Hi", "Body", HtmlBody: null);

        message.ReplyTo.ShouldBeNull();
    }

    // ---------------------------------------------------------------- body and encoding

    [Fact]
    public void Output_IsPureAscii_AndUsesCrLf()
    {
        var text = Write(Contact());

        text.All(c => c < 128).ShouldBeTrue();
        text.Replace("\r\n", string.Empty).ShouldNotContain("\n");
    }

    [Fact]
    public void A_BulgarianSubject_RoundTripsThroughEncodedWords()
    {
        var subject = "[FridgeFork contact] Other — Ана Петрова";
        var message = new EmailMessage("info@fridgefork.com", subject, "Тяло", HtmlBody: null, ReplyTo: "ana@example.com");

        var mime = Parse(Write(message));

        mime.Subject.ShouldBe(subject);
        mime.TextBody.ShouldNotBeNull().ShouldContain("Тяло");
    }

    // ---------------------------------------------------------------- header injection

    public static TheoryData<string, string> InjectedHeaders => new()
    {
        { "To", "info@fridgefork.com\r\nBcc: spy@example.com" },
        { "To", "info@fridgefork.com\nBcc: spy@example.com" },
        { "Subject", "Hi\r\nBcc: spy@example.com" },
        { "Subject", "Hi\nBcc: spy@example.com" },
        { "ReplyTo", "ana@example.com\r\nBcc: spy@example.com" },
        { "ReplyTo", "ana@example.com\rBcc: spy@example.com" },
        { "From", "FridgeFork <info@fridgefork.com>\r\nBcc: spy@example.com" },
    };

    [Theory]
    [MemberData(nameof(InjectedHeaders))]
    public void A_LineBreakInAHeaderValue_IsRejected(string field, string value)
    {
        var message = field switch
        {
            "To" => new EmailMessage(value, "Subject", "Body", HtmlBody: null),
            "Subject" => new EmailMessage("info@fridgefork.com", value, "Body", HtmlBody: null),
            "ReplyTo" => new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null, ReplyTo: value),
            _ => new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null),
        };
        var from = field == "From" ? value : SiteFrom;

        var error = Should.Throw<ArgumentException>(() => Write(message, from));

        // The writer names its parameters: To, Subject, ReplyTo (message properties) and from (the argument).
        error.ParamName.ShouldBe(field == "From" ? "from" : field);
    }
}
