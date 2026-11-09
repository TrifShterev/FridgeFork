using System.Net.Mail;

namespace FridgeFork.Application.Contact;

/// <summary>
/// The <c>Contact</c> configuration section: where contact-form messages go. Bound and validated at start-up by the API
/// (each inbox must be one plain e-mail address, no display name).
/// </summary>
public sealed class ContactOptions
{
    public const string SectionName = "Contact";

    /// <summary>Questions, suggestions and anything else. Default <c>info@fridgefork.com</c>.</summary>
    public string GeneralInbox { get; set; } = "info@fridgefork.com";

    /// <summary>Partnerships: stores, restaurants, producers, technology. Default <c>partners@fridgefork.com</c>.</summary>
    public string PartnersInbox { get; set; } = "partners@fridgefork.com";

    /// <summary>True when <paramref name="value"/> is one plain e-mail address: no display name, spaces or line breaks.</summary>
    public static bool IsValidAddress(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.AsSpan().IndexOfAny('\r', '\n') < 0
        && MailAddress.TryCreate(value, out var address)
        && string.IsNullOrEmpty(address.DisplayName)
        && string.Equals(address.Address, value, StringComparison.Ordinal);
}
