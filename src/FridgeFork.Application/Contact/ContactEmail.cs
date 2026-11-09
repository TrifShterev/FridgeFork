using System.Globalization;
using System.Text;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Contact;

/// <summary>Routing and content of the e-mail a contact-form message becomes (English: it is for the team).</summary>
public static class ContactEmail
{
    /// <summary>The subject line prefix, so inbox rules can file the messages.</summary>
    public const string SubjectPrefix = "[FridgeFork contact]";

    /// <summary>The longest name shown in the subject line (the full name is in the body).</summary>
    public const int MaxSubjectNameLength = 60;

    /// <summary>The inbox for <paramref name="subject"/>: partnerships → partners, everything else → general.</summary>
    public static string InboxFor(ContactSubject subject, ContactOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return subject switch
        {
            ContactSubject.Store or ContactSubject.Restaurant or ContactSubject.Producer or ContactSubject.Tech => options.PartnersInbox,
            _ => options.GeneralInbox,
        };
    }

    /// <summary>The English label of <paramref name="subject"/> (as the web form's English labels).</summary>
    public static string Label(ContactSubject subject) => subject switch
    {
        ContactSubject.Question => "Question or app issue",
        ContactSubject.Suggestion => "Suggestion or feedback",
        ContactSubject.Store => "Business partnership - store or supermarket",
        ContactSubject.Restaurant => "Business partnership - restaurant or kitchen",
        ContactSubject.Producer => "Producer or food brand",
        ContactSubject.Tech => "Technology partnership",
        _ => "Other",
    };

    /// <summary>
    /// The message: to <paramref name="inbox"/>, <c>Reply-To</c> the visitor, subject
    /// <c>[FridgeFork contact] &lt;label&gt; — &lt;name&gt;</c>, and a plain-text body with every field, the language and
    /// the time received (UTC).
    /// </summary>
    public static EmailMessage Create(string inbox, SendContactMessageRequest request, Language language, DateTimeOffset receivedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inbox);
        ArgumentNullException.ThrowIfNull(request);

        var name = request.Name.Trim();
        var visitor = request.Email.Trim();
        var company = string.IsNullOrWhiteSpace(request.Company) ? "-" : request.Company.Trim();
        var label = Label(request.Subject);

        var body = new StringBuilder()
            .AppendLine("New message from the FridgeFork contact form. Reply to this e-mail to answer the sender.")
            .AppendLine()
            .Append("Name: ").AppendLine(name)
            .Append("E-mail: ").AppendLine(visitor)
            .Append("Company: ").AppendLine(company)
            .Append("Subject: ").Append(label).Append(" (").Append(JsonCase(request.Subject)).AppendLine(")")
            .Append("Language: ").AppendLine(language.ToCode())
            .Append("Received: ").AppendLine(receivedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture))
            .AppendLine()
            .AppendLine("Message:")
            .AppendLine(request.Message.Trim())
            .ToString();

        return new EmailMessage(
            inbox,
            $"{SubjectPrefix} {label} — {SubjectName(name)}",
            body,
            HtmlBody: null,
            ReplyTo: visitor);
    }

    /// <summary>The name for the subject line: one line, whitespace collapsed, at most <see cref="MaxSubjectNameLength"/> characters.</summary>
    public static string SubjectName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        var space = false;
        foreach (var c in name)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        var clean = builder.ToString();
        if (clean.Length <= MaxSubjectNameLength)
        {
            return clean;
        }

        // Do not split a surrogate pair.
        var cut = MaxSubjectNameLength - 1;
        if (char.IsHighSurrogate(clean[cut - 1]))
        {
            cut--;
        }

        return clean[..cut] + "…";
    }

    private static string JsonCase(ContactSubject subject)
    {
        var name = subject.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}
