using FluentValidation.Results;
using FridgeFork.Application.Contact;
using FridgeFork.Application.Users.Auth;

namespace FridgeFork.Application.Tests.Contact;

/// <summary>The contact form's field rules (FluentValidation, no I/O). Property names are the C# names; the API camel-cases them.</summary>
public sealed class SendContactMessageRequestValidatorTests
{
    private static SendContactMessageRequest Valid() => new(
        Name: "Ana Petrova",
        Email: "ana@example.com",
        Company: "Bakery Ltd",
        Subject: ContactSubject.Question,
        Message: "Hello there.",
        Consent: true,
        TurnstileToken: "token");

    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static string[] Failures(SendContactMessageRequest request) =>
        Properties(new SendContactMessageRequestValidator().Validate(request));

    [Fact]
    public void AValidRequest_Passes() =>
        new SendContactMessageRequestValidator().Validate(Valid()).IsValid.ShouldBeTrue();

    [Fact]
    public void ANullCompany_IsAllowed() =>
        Failures(Valid() with { Company = null }).ShouldBeEmpty();

    // ---------------------------------------------------------------- name

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_EmptyOrBlank_Fails(string name) =>
        Failures(Valid() with { Name = name }).ShouldBe(["Name"]);

    [Fact]
    public void Name_100Characters_Passes() =>
        Failures(Valid() with { Name = new string('n', SendContactMessageRequestValidator.MaxNameLength) }).ShouldBeEmpty();

    [Fact]
    public void Name_101Characters_Fails() =>
        Failures(Valid() with { Name = new string('n', SendContactMessageRequestValidator.MaxNameLength + 1) }).ShouldBe(["Name"]);

    [Theory]
    [InlineData("Ana\rPetrova")]
    [InlineData("Ana\nPetrova")]
    [InlineData("Ana\n")] // a trailing line feed: a regex `$` would otherwise let it through
    [InlineData("Ana\r\nBcc: x@y.z")]
    [InlineData("Ana\tPetrova")]
    [InlineData("Ana\u0000Petrova")]
    [InlineData("Ana‮Petrova")] // right-to-left override (bidi)
    public void Name_WithLineBreaksTabsControlsOrBidi_Fails(string name) =>
        Failures(Valid() with { Name = name }).ShouldBe(["Name"]);

    // ---------------------------------------------------------------- email

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Email_EmptyOrBlank_Fails(string email) =>
        Failures(Valid() with { Email = email }).ShouldContain("Email");

    [Fact]
    public void Email_255Characters_Fails()
    {
        var email = new string('a', 246) + "@example.com"; // 258 characters

        Failures(Valid() with { Email = email }).ShouldBe(["Email"]);
    }

    [Theory]
    [InlineData("a@b@c")]
    [InlineData("x <a@b.c>")]
    [InlineData("ana@example.com\r\nBcc: someone@example.com")]
    [InlineData("ana@example.com\n")]
    [InlineData("not-an-address")]
    public void Email_NotOnePlainAddress_Fails(string email) =>
        Failures(Valid() with { Email = email }).ShouldBe(["Email"]);

    [Fact]
    public void Email_WithSurroundingSpaces_IsTrimmedAndAccepted() =>
        Failures(Valid() with { Email = "  ana@example.com  " }).ShouldBeEmpty();

    // ---------------------------------------------------------------- company

    [Fact]
    public void Company_100Characters_Passes() =>
        Failures(Valid() with { Company = new string('c', SendContactMessageRequestValidator.MaxCompanyLength) }).ShouldBeEmpty();

    [Fact]
    public void Company_101Characters_Fails() =>
        Failures(Valid() with { Company = new string('c', SendContactMessageRequestValidator.MaxCompanyLength + 1) }).ShouldBe(["Company"]);

    [Theory]
    [InlineData("Bakery\r\nBcc: x@y.z")]
    [InlineData("Bakery\nLtd")]
    [InlineData("Bakery\rLtd")]
    [InlineData("Bakery\n")] // a trailing line feed: a regex `$` would otherwise let it through
    public void Company_WithLineBreaks_Fails(string company) =>
        Failures(Valid() with { Company = company }).ShouldBe(["Company"]);

    // ---------------------------------------------------------------- subject

    [Theory]
    [InlineData(ContactSubject.Question)]
    [InlineData(ContactSubject.Suggestion)]
    [InlineData(ContactSubject.Store)]
    [InlineData(ContactSubject.Restaurant)]
    [InlineData(ContactSubject.Producer)]
    [InlineData(ContactSubject.Tech)]
    [InlineData(ContactSubject.Other)]
    public void Subject_EveryDefinedValue_Passes(ContactSubject subject) =>
        Failures(Valid() with { Subject = subject }).ShouldBeEmpty();

    [Fact]
    public void Subject_Default_Zero_IsRejected_NotSilentlyAQuestion() =>
        Failures(Valid() with { Subject = default }).ShouldBe(["Subject"]);

    [Fact]
    public void Subject_OutOfRange_Fails() =>
        Failures(Valid() with { Subject = (ContactSubject)99 }).ShouldBe(["Subject"]);

    // ---------------------------------------------------------------- message

    [Fact]
    public void Message_Empty_Fails() =>
        Failures(Valid() with { Message = "" }).ShouldBe(["Message"]);

    [Fact]
    public void Message_4000Characters_Passes() =>
        Failures(Valid() with { Message = new string('m', SendContactMessageRequestValidator.MaxMessageLength) }).ShouldBeEmpty();

    [Fact]
    public void Message_4001Characters_Fails() =>
        Failures(Valid() with { Message = new string('m', SendContactMessageRequestValidator.MaxMessageLength + 1) }).ShouldBe(["Message"]);

    [Fact]
    public void Message_WithLineBreaksAndTabs_Passes() =>
        Failures(Valid() with { Message = "Line one\r\nLine two\n\tIndented\tcolumn" }).ShouldBeEmpty();

    [Theory]
    [InlineData("bad\u0000char")]
    [InlineData("bell\u0007here")]
    [InlineData("escape\u001Bhere")]
    [InlineData("delete\u007Fhere")]
    public void Message_WithControlCharacters_Fails(string message) =>
        Failures(Valid() with { Message = message }).ShouldBe(["Message"]);

    // ---------------------------------------------------------------- consent and bot check

    [Fact]
    public void Consent_False_Fails() =>
        Failures(Valid() with { Consent = false }).ShouldBe(["Consent"]);

    [Fact]
    public void TurnstileToken_Empty_Fails() =>
        Failures(Valid() with { TurnstileToken = "" }).ShouldBe(["TurnstileToken"]);

    [Fact]
    public void TurnstileToken_AtTheLimit_Passes() =>
        Failures(Valid() with { TurnstileToken = new string('t', LoginRequestValidator.MaxTurnstileTokenLength) }).ShouldBeEmpty();

    [Fact]
    public void TurnstileToken_OverTheLimit_Fails() =>
        Failures(Valid() with { TurnstileToken = new string('t', LoginRequestValidator.MaxTurnstileTokenLength + 1) }).ShouldBe(["TurnstileToken"]);
}
