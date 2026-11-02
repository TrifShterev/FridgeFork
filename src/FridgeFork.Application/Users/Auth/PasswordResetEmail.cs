using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Auth;

/// <summary>
/// The password-reset e-mail in bg, en and fi: short, plain text, one link. The texts promise what
/// <see cref="PasswordResetPolicy"/> enforces (the link works for 1 hour, once).
/// </summary>
public static class PasswordResetEmail
{
    private sealed record Texts(string Subject, string Body);

    private static readonly Texts Bg = new(
        "Нова парола за FridgeFork",
        """
        Здравейте,

        Получихме заявка за нова парола за профила Ви във FridgeFork. Отворете връзката, за да изберете нова парола:

        {0}

        Връзката важи 1 час и може да се използва само веднъж. Ако не сте поискали нова парола, не правете нищо: паролата Ви остава същата.

        FridgeFork
        """);

    private static readonly Texts En = new(
        "Reset your FridgeFork password",
        """
        Hello,

        We received a request to reset the password of your FridgeFork account. Open this link to choose a new password:

        {0}

        The link works for 1 hour and only once. If you did not ask for this, ignore this e-mail: your password stays the same.

        FridgeFork
        """);

    private static readonly Texts Fi = new(
        "Vaihda FridgeFork-salasanasi",
        """
        Hei,

        Saimme pyynnön vaihtaa FridgeFork-tilisi salasanan. Avaa tämä linkki ja valitse uusi salasana:

        {0}

        Linkki on voimassa tunnin ja toimii vain kerran. Jos et pyytänyt tätä, voit jättää viestin huomiotta: salasanasi pysyy ennallaan.

        FridgeFork
        """);

    /// <summary>Builds the e-mail to <paramref name="to"/> with <paramref name="link"/> in <paramref name="language"/>.</summary>
    public static EmailMessage Create(string to, Language language, Uri link)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(link);
        var texts = language switch
        {
            Language.En => En,
            Language.Fi => Fi,
            _ => Bg,
        };

        var body = string.Format(System.Globalization.CultureInfo.InvariantCulture, texts.Body, link.AbsoluteUri);
        return new EmailMessage(to, texts.Subject, body, HtmlBody: null);
    }
}
