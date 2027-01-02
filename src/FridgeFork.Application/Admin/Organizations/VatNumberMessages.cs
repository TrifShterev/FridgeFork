using System.Globalization;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Organizations;

/// <summary>
/// The <c>vatNumber</c> field errors of the organization form (bg, en, fi), in the language of the request (the UI culture,
/// like the built-in FluentValidation messages).
/// </summary>
internal static class VatNumberMessages
{
    private sealed record Texts(string NeedsEuCountry, string Format, string Refused);

    private static readonly Texts Bg = new(
        "ДДС номер може да има само фирма от държава в ЕС. Изберете държавата на фирмата или оставете ДДС номера празен.",
        "ДДС номерът трябва да отговаря на държавата на фирмата и да започва с нейния код. Очакван вид: {0}.",
        "Доставчикът на плащания не приема този ДДС номер. Проверете го и запазете отново. Нищо не е запазено.");

    private static readonly Texts En = new(
        "Only a company in an EU country can have a VAT number here. Choose the company's country, or leave the VAT number empty.",
        "The VAT number must fit the company's country and start with its code. Expected form: {0}.",
        "The payment provider does not accept this VAT number. Check it and save again. Nothing was saved.");

    private static readonly Texts Fi = new(
        "ALV-tunnus voi olla vain EU-maassa toimivalla yrityksellä. Valitse yrityksen maa tai jätä ALV-tunnus tyhjäksi.",
        "ALV-tunnuksen on vastattava yrityksen maata ja alettava maan tunnuksella. Odotettu muoto: {0}.",
        "Maksupalvelu ei hyväksy tätä ALV-tunnusta. Tarkista se ja tallenna uudelleen. Mitään ei tallennettu.");

    /// <summary>What is wrong with <paramref name="vatNumber"/> for <paramref name="countryCode"/>, or null when it is fine or blank.</summary>
    public static string? Check(string? vatNumber, string? countryCode)
    {
        if (EuVatNumber.Normalize(vatNumber) is not { } normalized)
        {
            return null;
        }

        return EuVatNumber.Example(countryCode) is not { } example
            ? Current.NeedsEuCountry
            : EuVatNumber.IsValid(normalized, countryCode)
                ? null
                : string.Format(CultureInfo.InvariantCulture, Current.Format, example);
    }

    /// <summary>The payment provider refused the number.</summary>
    public static string Refused => Current.Refused;

    private static Texts Current => LanguageCodes.TryParse(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, out var language)
        ? language switch { Language.Bg => Bg, Language.Fi => Fi, _ => En }
        : En;
}
