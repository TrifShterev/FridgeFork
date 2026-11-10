using FridgeFork.Application.Contact;

namespace FridgeFork.Application.Tests.Contact;

/// <summary>The inbox rule behind <c>Contact:GeneralInbox</c> and <c>Contact:PartnersInbox</c> (checked again at start-up by the API).</summary>
public sealed class ContactOptionsTests
{
    [Theory]
    [InlineData("info@fridgefork.com")]
    [InlineData("partners@fridgefork.com")]
    [InlineData("a.b+c@sub.example.co")]
    public void APlainAddress_IsValid(string value) =>
        ContactOptions.IsValidAddress(value).ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("FridgeFork <info@fridgefork.com>")]
    [InlineData("\"FridgeFork\" <info@fridgefork.com>")]
    [InlineData("info@fridgefork.com\r\nBcc: spy@example.com")]
    [InlineData("info@fridgefork.com\n")]
    [InlineData("a@b@c")]
    [InlineData("not an address")]
    [InlineData(" info@fridgefork.com ")]
    public void AnythingElse_IsNotAPlainAddress(string? value) =>
        ContactOptions.IsValidAddress(value).ShouldBeFalse();

    [Fact]
    public void Defaults_AreTheTwoInboxes() =>
        new ContactOptions().ShouldSatisfyAllConditions(
            o => o.GeneralInbox.ShouldBe("info@fridgefork.com"),
            o => o.PartnersInbox.ShouldBe("partners@fridgefork.com"));
}
