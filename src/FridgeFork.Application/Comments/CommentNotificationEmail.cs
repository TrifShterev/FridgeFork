using System.Globalization;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Comments;

/// <summary>Why a user gets a comment e-mail.</summary>
public enum CommentNotificationKind
{
    /// <summary>Someone answered the recipient's comment.</summary>
    Reply = 0,

    /// <summary>Someone commented on the recipient's (user) recipe.</summary>
    RecipeComment = 1,
}

/// <summary>
/// The comment notification e-mail in bg, en and fi: short, plain text (the excerpt is user text and stays plain text), one
/// link to the comment, and how to turn these e-mails off.
/// </summary>
public static class CommentNotificationEmail
{
    /// <summary>The longest excerpt of the comment, in characters.</summary>
    public const int ExcerptLength = 200;

    private sealed record Texts(string ReplySubject, string RecipeSubject, string ReplyLead, string RecipeLead, string Someone, string Body);

    private static readonly Texts Bg = new(
        "Нов отговор на коментара Ви във FridgeFork",
        "Нов коментар на Ваша рецепта във FridgeFork",
        "{0} отговори на Ваш коментар:",
        "{0} коментира Ваша рецепта:",
        "Потребител",
        """
        Здравейте,

        {0}

        „{1}“

        Вижте коментара тук:
        {2}

        Не искате тези имейли? Изключете „Изпращай ми имейл, когато някой отговори“ под коментарите на всяка рецепта.

        FridgeFork
        """);

    private static readonly Texts En = new(
        "New reply to your comment on FridgeFork",
        "New comment on your recipe on FridgeFork",
        "{0} replied to your comment:",
        "{0} commented on your recipe:",
        "Someone",
        """
        Hello,

        {0}

        "{1}"

        See the comment here:
        {2}

        Don't want these e-mails? Turn off "E-mail me when someone replies" under the comments of any recipe.

        FridgeFork
        """);

    private static readonly Texts Fi = new(
        "Uusi vastaus kommenttiisi FridgeForkissa",
        "Uusi kommentti reseptiisi FridgeForkissa",
        "{0} vastasi kommenttiisi:",
        "{0} kommentoi reseptiäsi:",
        "Joku",
        """
        Hei,

        {0}

        ”{1}”

        Katso kommentti täältä:
        {2}

        Etkö halua näitä viestejä? Poista valinta ”Lähetä minulle sähköpostia, kun joku vastaa” minkä tahansa reseptin kommenttien alta.

        FridgeFork
        """);

    /// <summary>Builds the e-mail to <paramref name="to"/> in <paramref name="language"/>.</summary>
    /// <param name="to">Recipient address.</param>
    /// <param name="language">Recipient's language.</param>
    /// <param name="kind">Reply or recipe comment.</param>
    /// <param name="posterName">The poster's display name, or null ("Someone").</param>
    /// <param name="body">The new comment's body (cut to <see cref="ExcerptLength"/>).</param>
    /// <param name="link">The link to the comment.</param>
    public static EmailMessage Create(string to, Language language, CommentNotificationKind kind, string? posterName, string body, Uri link)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(link);
        var texts = language switch
        {
            Language.En => En,
            Language.Fi => Fi,
            _ => Bg,
        };

        var name = string.IsNullOrWhiteSpace(posterName) ? texts.Someone : OneLine(posterName);
        var lead = string.Format(CultureInfo.InvariantCulture, kind == CommentNotificationKind.Reply ? texts.ReplyLead : texts.RecipeLead, name);
        var text = string.Format(CultureInfo.InvariantCulture, texts.Body, lead, Excerpt(body), link.AbsoluteUri);
        return new EmailMessage(to, kind == CommentNotificationKind.Reply ? texts.ReplySubject : texts.RecipeSubject, text, HtmlBody: null);
    }

    /// <summary>The first <see cref="ExcerptLength"/> characters (never splitting a surrogate pair), with "…" when cut.</summary>
    public static string Excerpt(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var text = body.Trim();
        if (text.Length <= ExcerptLength)
        {
            return text;
        }

        var length = char.IsHighSurrogate(text[ExcerptLength - 1]) ? ExcerptLength - 1 : ExcerptLength;
        return string.Concat(text.AsSpan(0, length).TrimEnd(), "…");
    }

    /// <summary>The web link to a comment: <c>{base}/{lang}/recipes/{slug}#comment-{id}</c>.</summary>
    public static Uri Link(string baseUrl, Language language, string slug, Guid commentId)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentNullException.ThrowIfNull(slug);
        return new Uri($"{baseUrl}/{language.ToCode()}/recipes/{Uri.EscapeDataString(slug)}#comment-{commentId:D}", UriKind.Absolute);
    }

    private static string OneLine(string value) =>
        string.Join(' ', value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
