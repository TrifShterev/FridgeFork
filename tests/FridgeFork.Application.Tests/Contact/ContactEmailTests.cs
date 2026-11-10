using FridgeFork.Application.Contact;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Contact;

/// <summary>Routing, subject line and body of a contact-form message (pure, no I/O).</summary>
public sealed class ContactEmailTests
{
    private static readonly DateTimeOffset Received = new(2026, 3, 1, 10, 5, 9, TimeSpan.Zero);

    private static readonly ContactOptions Options = new()
    {
        GeneralInbox = "general@test.example",
        PartnersInbox = "partners@test.example",
    };

    private static SendContactMessageRequest Request(
        string name = "Ana Petrova",
        string email = "ana@example.com",
        string? company = "Bakery Ltd",
        ContactSubject subject = ContactSubject.Question,
        string message = "Hello there.") => new(name, email, company, subject, message, true, "token");

    private static readonly ContactSubject[] PartnershipSubjects =
        [ContactSubject.Store, ContactSubject.Restaurant, ContactSubject.Producer, ContactSubject.Tech];

    private static readonly ContactSubject[] GeneralSubjects =
        [ContactSubject.Question, ContactSubject.Suggestion, ContactSubject.Other];

    public static TheoryData<ContactSubject, bool> Routing
    {
        get
        {
            var data = new TheoryData<ContactSubject, bool>();
            foreach (var subject in PartnershipSubjects)
            {
                data.Add(subject, true);
            }

            foreach (var subject in GeneralSubjects)
            {
                data.Add(subject, false);
            }

            return data;
        }
    }

    // ---------------------------------------------------------------- routing

    [Theory]
    [MemberData(nameof(Routing))]
    public void InboxFor_PartnershipSubjectsGoToPartners_EverythingElseGoesToGeneral(ContactSubject subject, bool partnership)
    {
        var expected = partnership ? Options.PartnersInbox : Options.GeneralInbox;

        ContactEmail.InboxFor(subject, Options).ShouldBe(expected);
    }

    [Fact]
    public void Routing_CoversEverySubjectExactlyOnce()
    {
        var covered = PartnershipSubjects.Concat(GeneralSubjects).ToList();

        covered.Distinct().Count().ShouldBe(Enum.GetValues<ContactSubject>().Length, "no subject is routed twice");
        covered.ShouldBe(Enum.GetValues<ContactSubject>(), ignoreOrder: true);
    }

    [Fact]
    public void InboxFor_UsesTheDefaultAddresses_WhenNothingIsConfigured()
    {
        var defaults = new ContactOptions();

        ContactEmail.InboxFor(ContactSubject.Store, defaults).ShouldBe("partners@fridgefork.com");
        ContactEmail.InboxFor(ContactSubject.Question, defaults).ShouldBe("info@fridgefork.com");
    }

    [Fact]
    public void InboxFor_NullOptions_Throws() =>
        Should.Throw<ArgumentNullException>(() => ContactEmail.InboxFor(ContactSubject.Question, null!));

    // ---------------------------------------------------------------- message

    [Fact]
    public void Create_IsOneMessage_ToTheInbox_WithTheVisitorInReplyTo()
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(), Language.Bg, Received);

        message.To.ShouldBe("general@test.example");
        message.ReplyTo.ShouldBe("ana@example.com", "the visitor's e-mail, trimmed");
        message.HtmlBody.ShouldBeNull();
    }

    [Fact]
    public void Create_TrimsTheVisitorEmail_InReplyTo()
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(email: "  ana@example.com \t"), Language.En, Received);

        message.ReplyTo.ShouldBe("ana@example.com");
    }

    [Theory]
    [InlineData(ContactSubject.Question, "Question or app issue")]
    [InlineData(ContactSubject.Suggestion, "Suggestion or feedback")]
    [InlineData(ContactSubject.Store, "Business partnership - store or supermarket")]
    [InlineData(ContactSubject.Restaurant, "Business partnership - restaurant or kitchen")]
    [InlineData(ContactSubject.Producer, "Producer or food brand")]
    [InlineData(ContactSubject.Tech, "Technology partnership")]
    [InlineData(ContactSubject.Other, "Other")]
    public void Create_SubjectLine_IsPrefixedLabelAndName(ContactSubject subject, string label)
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(subject: subject), Language.En, Received);

        message.Subject.ShouldBe($"[FridgeFork contact] {label} — Ana Petrova");
        message.Subject.ShouldStartWith("[FridgeFork contact] ");
    }

    [Fact]
    public void Create_SubjectLine_TruncatesALongName()
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(name: new string('a', 100)), Language.En, Received);

        var expectedName = new string('a', 59) + "…";
        message.Subject.ShouldBe($"[FridgeFork contact] Question or app issue — {expectedName}");
        expectedName.Length.ShouldBe(60, "the name in the subject line is at most 60 characters, the ellipsis included");
    }

    [Fact]
    public void Create_BodyHoldsEveryField()
    {
        var message = ContactEmail.Create(Options.PartnersInbox, Request(subject: ContactSubject.Store), Language.Bg, Received);
        var body = message.TextBody;

        body.ShouldContain("Name: Ana Petrova");
        body.ShouldContain("E-mail: ana@example.com");
        body.ShouldContain("Company: Bakery Ltd");
        body.ShouldContain("Subject: Business partnership - store or supermarket (store)");
        body.ShouldContain("Language: bg");
        body.ShouldContain("Received: 2026-03-01 10:05:09 UTC");
        body.ShouldContain("Message:");
        body.ShouldContain("Hello there.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BodyCompanyIsADash_WhenMissingOrBlank(string? company)
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(company: company), Language.En, Received);

        message.TextBody.ShouldContain("Company: -" + Environment.NewLine);
    }

    [Theory]
    [InlineData(Language.Bg, "bg")]
    [InlineData(Language.En, "en")]
    [InlineData(Language.Fi, "fi")]
    public void Create_BodyNamesTheLanguageCode(Language language, string code)
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(), language, Received);

        message.TextBody.ShouldContain($"Language: {code}" + Environment.NewLine);
    }

    [Theory]
    [MemberData(nameof(AllSubjects))]
    public void Create_BodyNamesTheSubjectInCamelCase(ContactSubject subject)
    {
        var camel = char.ToLowerInvariant(subject.ToString()[0]) + subject.ToString()[1..];

        var message = ContactEmail.Create(Options.GeneralInbox, Request(subject: subject), Language.En, Received);

        message.TextBody.ShouldContain($"({camel})");
    }

    public static TheoryData<ContactSubject> AllSubjects => [.. Enum.GetValues<ContactSubject>()];

    [Fact]
    public void Create_BodyTimeIsUtc_FromTheGivenClockValue()
    {
        var local = new DateTimeOffset(2026, 3, 1, 12, 30, 0, TimeSpan.FromHours(2));

        var message = ContactEmail.Create(Options.GeneralInbox, Request(), Language.En, local);

        message.TextBody.ShouldContain("Received: 2026-03-01 10:30:00 UTC");
    }

    [Fact]
    public void Create_KeepsLineBreaksInTheMessageBody()
    {
        var text = "First line\r\nSecond line\n\tIndented";

        var message = ContactEmail.Create(Options.GeneralInbox, Request(message: text), Language.En, Received);

        message.TextBody.ShouldContain(text);
    }

    [Fact]
    public void Create_EmailHasNoHtmlAlternative_AndNoCopyIsAddressedToTheVisitor()
    {
        var message = ContactEmail.Create(Options.GeneralInbox, Request(), Language.En, Received);

        message.To.ShouldNotBe("ana@example.com");
        message.HtmlBody.ShouldBeNull();
    }

    [Fact]
    public void Create_RejectsAnEmptyInbox() =>
        Should.Throw<ArgumentException>(() => ContactEmail.Create(" ", Request(), Language.En, Received));

    // ---------------------------------------------------------------- subject name

    [Fact]
    public void SubjectName_CollapsesWhitespaceAndControlCharacters_ToOneLine()
    {
        ContactEmail.SubjectName("Ana\tPetrova\r\nJr").ShouldBe("Ana Petrova Jr");
    }

    [Fact]
    public void SubjectName_DropsLeadingAndTrailingWhitespace()
    {
        ContactEmail.SubjectName("   Ana  \r\n").ShouldBe("Ana");
    }

    [Fact]
    public void SubjectName_ExactlySixtyCharacters_IsNotCut()
    {
        var name = new string('b', 60);

        ContactEmail.SubjectName(name).ShouldBe(name);
    }

    [Fact]
    public void SubjectName_SixtyOneCharacters_IsCutWithAnEllipsis()
    {
        var result = ContactEmail.SubjectName(new string('b', 61));

        result.ShouldBe(new string('b', 59) + "…");
    }

    [Fact]
    public void SubjectName_NeverSplitsASurrogatePair()
    {
        // 58 letters, then an emoji (high surrogate at 58, low at 59): the cut must not leave the high surrogate alone.
        var result = ContactEmail.SubjectName(new string('c', 58) + "😀" + "tail");

        result.ShouldBe(new string('c', 58) + "…");
        result.Any(char.IsSurrogate).ShouldBeFalse();
    }

    [Fact]
    public void SubjectName_KeepsAWholeSurrogatePairInsideTheLimit()
    {
        var result = ContactEmail.SubjectName(new string('c', 57) + "😀" + "tail");

        result.ShouldBe(new string('c', 57) + "😀" + "…");
    }

    // ---------------------------------------------------------------- privacy

    [Fact]
    public void RequestToString_HidesTheVisitorsData()
    {
        var text = Request(name: "Secret Name", email: "secret@example.com", message: "secret body").ToString();

        text.ShouldNotContain("Secret Name");
        text.ShouldNotContain("secret@example.com");
        text.ShouldNotContain("secret body");
    }

    [Fact]
    public void CommandToString_HidesTheVisitorsData()
    {
        var text = new SendContactMessageCommand(Request(name: "Secret Name", email: "secret@example.com"), Language.En).ToString();

        text.ShouldNotContain("Secret Name");
        text.ShouldNotContain("secret@example.com");
    }
}
