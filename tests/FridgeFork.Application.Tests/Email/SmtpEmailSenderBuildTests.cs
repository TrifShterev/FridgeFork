using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Infrastructure.Email;
using MimeKit;

namespace FridgeFork.Application.Tests.Email;

/// <summary>
/// The MailKit message the SMTP transport sends (<see cref="SmtpEmailSender.Build"/>): From, To, Reply-To, Subject, body and
/// the header-injection guard. Pure: <c>Build</c> never opens a connection, and these tests never call <c>SendAsync</c>.
/// </summary>
public sealed class SmtpEmailSenderBuildTests
{
    private const string SiteFrom = "FridgeFork <info@fridgefork.com>";

    [Fact]
    public void From_IsTheSiteAddress_WithItsDisplayName()
    {
        var mime = SmtpEmailSender.Build(new EmailMessage("partners@fridgefork.com", "Hi", "Body", HtmlBody: null), SiteFrom);

        var from = mime.From.Mailboxes.ShouldHaveSingleItem();
        from.Address.ShouldBe("info@fridgefork.com");
        from.Name.ShouldBe("FridgeFork");
    }

    [Fact]
    public void To_Subject_AndTextBody_AreCarriedAcross()
    {
        var message = new EmailMessage("partners@fridgefork.com", "[FridgeFork contact] Producer or food brand — Ana", "Hello body.", HtmlBody: null);

        var mime = SmtpEmailSender.Build(message, SiteFrom);

        mime.To.Mailboxes.ShouldHaveSingleItem().Address.ShouldBe("partners@fridgefork.com");
        mime.Subject.ShouldBe("[FridgeFork contact] Producer or food brand — Ana");
        mime.TextBody.ShouldNotBeNull().ShouldContain("Hello body.");
    }

    [Fact]
    public void ReplyTo_IsTheVisitor_WhenSet()
    {
        var message = new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null, ReplyTo: "ana@example.com");

        var mime = SmtpEmailSender.Build(message, SiteFrom);

        mime.ReplyTo.Mailboxes.ShouldHaveSingleItem().Address.ShouldBe("ana@example.com");
    }

    [Fact]
    public void ReplyTo_IsAbsent_WhenNull()
    {
        var mime = SmtpEmailSender.Build(new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null), SiteFrom);

        mime.ReplyTo.Count.ShouldBe(0);
    }

    [Fact]
    public void NoCopy_IsAddressedToTheVisitor()
    {
        var message = new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null, ReplyTo: "ana@example.com");

        var mime = SmtpEmailSender.Build(message, SiteFrom);

        mime.To.Mailboxes.Select(m => m.Address).ShouldNotContain("ana@example.com");
        mime.Cc.Count.ShouldBe(0);
        mime.Bcc.Count.ShouldBe(0);
    }

    public static TheoryData<string, string> InjectedValues => new()
    {
        { "from", "FridgeFork <info@fridgefork.com>\r\nBcc: spy@example.com" },
        { "To", "info@fridgefork.com\r\nBcc: spy@example.com" },
        { "Subject", "Hi\nBcc: spy@example.com" },
        { "ReplyTo", "ana@example.com\r\nBcc: spy@example.com" },
    };

    [Theory]
    [MemberData(nameof(InjectedValues))]
    public void A_LineBreakInAHeaderValue_IsRejected(string field, string value)
    {
        var message = field switch
        {
            "To" => new EmailMessage(value, "Subject", "Body", HtmlBody: null),
            "Subject" => new EmailMessage("info@fridgefork.com", value, "Body", HtmlBody: null),
            "ReplyTo" => new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null, ReplyTo: value),
            _ => new EmailMessage("info@fridgefork.com", "Subject", "Body", HtmlBody: null),
        };
        var from = field == "from" ? value : SiteFrom;

        var error = Should.Throw<ArgumentException>(() => SmtpEmailSender.Build(message, from));

        error.ParamName.ShouldBe(field == "from" ? "from" : field);
    }

    [Fact]
    public void Build_NullMessage_Throws() =>
        Should.Throw<ArgumentNullException>(() => SmtpEmailSender.Build(null!, SiteFrom));
}
