using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;

namespace FridgeFork.Application.Abstractions.Billing;

/// <summary>
/// EU VAT numbers: the one table of the 27 member states with their prefix and format. The prefix is the country code, except
/// Greece (<c>EL</c>). Only the format is checked, not the check digits and not whether the number exists (the payment provider
/// asks VIES later). The admin form, the payment gateways and the fake provider all use this table.
/// </summary>
public static class EuVatNumber
{
    /// <summary>Finland, where FridgeFork is sold from: a company there always pays VAT, with or without a VAT number.</summary>
    public const string SellerCountry = "FI";

    /// <summary>One country: its prefix, what follows the prefix, and an example in the right form.</summary>
    private sealed record Format(string Prefix, Regex Rest, string Example);

    private static readonly FrozenDictionary<string, Format> Formats = new Dictionary<string, Format>(StringComparer.Ordinal)
    {
        ["AT"] = Of("AT", "U[0-9]{8}", "ATU12345678"),
        ["BE"] = Of("BE", "[01][0-9]{9}", "BE0123456789"),
        ["BG"] = Of("BG", "[0-9]{9,10}", "BG123456789"),
        ["CY"] = Of("CY", "[0-9]{8}[A-Z]", "CY12345678A"),
        ["CZ"] = Of("CZ", "[0-9]{8,10}", "CZ12345678"),
        ["DE"] = Of("DE", "[0-9]{9}", "DE123456789"),
        ["DK"] = Of("DK", "[0-9]{8}", "DK12345678"),
        ["EE"] = Of("EE", "[0-9]{9}", "EE123456789"),
        ["ES"] = Of("ES", "(?:[A-Z][0-9]{7}[A-Z0-9]|[0-9]{8}[A-Z])", "ESA12345678"),
        ["FI"] = Of("FI", "[0-9]{8}", "FI12345678"),
        ["FR"] = Of("FR", "[A-HJ-NP-Z0-9]{2}[0-9]{9}", "FR12345678901"), // two characters (no I, no O), then the SIREN
        ["GR"] = Of("EL", "[0-9]{9}", "EL123456789"),
        ["HR"] = Of("HR", "[0-9]{11}", "HR12345678901"),
        ["HU"] = Of("HU", "[0-9]{8}", "HU12345678"),
        ["IE"] = Of("IE", "(?:[0-9]{7}[A-W][A-IW]?|[0-9][A-Z+*][0-9]{5}[A-W])", "IE1234567WA"), // today's form, or the one before 2013
        ["IT"] = Of("IT", "[0-9]{11}", "IT12345678901"),
        ["LT"] = Of("LT", "(?:[0-9]{9}|[0-9]{12})", "LT123456789"),
        ["LU"] = Of("LU", "[0-9]{8}", "LU12345678"),
        ["LV"] = Of("LV", "[0-9]{11}", "LV12345678901"),
        ["MT"] = Of("MT", "[0-9]{8}", "MT12345678"),
        ["NL"] = Of("NL", "[0-9]{9}B[0-9]{2}", "NL123456789B01"),
        ["PL"] = Of("PL", "[0-9]{10}", "PL1234567890"),
        ["PT"] = Of("PT", "[0-9]{9}", "PT123456789"),
        ["RO"] = Of("RO", "[0-9]{2,10}", "RO1234567890"),
        ["SE"] = Of("SE", "[0-9]{12}", "SE123456789012"),
        ["SI"] = Of("SI", "[0-9]{8}", "SI12345678"),
        ["SK"] = Of("SK", "[0-9]{10}", "SK1234567890"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="value"/> as FridgeFork stores it: upper case, without spaces, dots, hyphens and slashes. Null when
    /// nothing is left (a blank field is "no number"). Does not check the format.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (!char.IsWhiteSpace(c) && c is not ('.' or '-' or '/'))
            {
                builder.Append(char.ToUpperInvariant(c));
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>True for an EU member state (ISO 3166-1 alpha-2, any case; Greece is <c>GR</c>).</summary>
    public static bool IsMemberState(string? countryCode) => Find(countryCode) is not null;

    /// <summary>
    /// True when <paramref name="vatNumber"/> (normalized, see <see cref="Normalize"/>) has the prefix and the format of
    /// <paramref name="countryCode"/>. False for a country outside the EU.
    /// </summary>
    public static bool IsValid(string vatNumber, string? countryCode)
    {
        ArgumentNullException.ThrowIfNull(vatNumber);
        return Find(countryCode) is { } format && Matches(vatNumber, format);
    }

    /// <summary>True when <paramref name="vatNumber"/> (normalized) has the prefix and the format of any member state.</summary>
    public static bool IsValidInAnyMemberState(string vatNumber)
    {
        ArgumentNullException.ThrowIfNull(vatNumber);
        return Formats.Values.Any(format => Matches(vatNumber, format));
    }

    /// <summary>A number in the right form for the country, for an error message (<c>DE123456789</c>); null outside the EU.</summary>
    public static string? Example(string? countryCode) => Find(countryCode)?.Example;

    /// <summary>
    /// True when a company of <paramref name="countryCode"/> that gives its VAT number pays no VAT to FridgeFork (reverse
    /// charge): an EU member state other than <see cref="SellerCountry"/>.
    /// </summary>
    public static bool AllowsReverseCharge(string? countryCode) =>
        IsMemberState(countryCode) && BillingCountry.Normalize(countryCode) != SellerCountry;

    private static Format? Find(string? countryCode) =>
        BillingCountry.Normalize(countryCode) is { } code ? Formats.GetValueOrDefault(code) : null;

    private static bool Matches(string vatNumber, Format format) =>
        vatNumber.StartsWith(format.Prefix, StringComparison.Ordinal) && format.Rest.IsMatch(vatNumber.AsSpan(format.Prefix.Length));

    private static Format Of(string prefix, string rest, string example) =>
        new(prefix, new Regex(@"\A" + rest + @"\z", RegexOptions.CultureInvariant), example);
}
