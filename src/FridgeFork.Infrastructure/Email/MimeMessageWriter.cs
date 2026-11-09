using System.Globalization;
using System.Net.Mail;
using System.Text;
using FridgeFork.Application.Abstractions.Email;

namespace FridgeFork.Infrastructure.Email;

/// <summary>
/// Serializes an <see cref="EmailMessage"/> as an RFC 5322 message with MIME parts: UTF-8 bodies in base64 (76-char
/// lines), non-ASCII header text as RFC 2047 encoded words, CRLF line ends. The output is pure ASCII. A text-only
/// message is a single <c>text/plain</c> part; with an HTML body it is <c>multipart/alternative</c>. A
/// <see cref="EmailMessage.ReplyTo"/> becomes a <c>Reply-To</c> header. Header values with CR or LF are rejected.
/// </summary>
public static class MimeMessageWriter
{
    private const string Crlf = "\r\n";

    /// <summary>The encoding for the file (the content is ASCII; no BOM).</summary>
    public static Encoding FileEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static string Write(EmailMessage message, string from, DateTimeOffset date)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        RequireSingleLine(message.To, nameof(message.To));
        RequireSingleLine(message.Subject, nameof(message.Subject));
        RequireSingleLine(from, nameof(from));
        if (message.ReplyTo is not null)
        {
            RequireSingleLine(message.ReplyTo, nameof(message.ReplyTo));
        }

        var sender = new MailAddress(from);
        var recipient = new MailAddress(message.To);
        var replyTo = message.ReplyTo is null ? null : new MailAddress(message.ReplyTo);
        var builder = new StringBuilder();
        Header(builder, "Date", date.ToUniversalTime().ToString("ddd, dd MMM yyyy HH:mm:ss '+0000'", CultureInfo.InvariantCulture));
        Header(builder, "From", Address(sender));
        Header(builder, "To", Address(recipient));
        if (replyTo is not null)
        {
            Header(builder, "Reply-To", Address(replyTo));
        }

        Header(builder, "Subject", EncodeText(message.Subject));
        Header(builder, "Message-ID", $"<{Guid.NewGuid():N}@{sender.Host}>");
        Header(builder, "MIME-Version", "1.0");

        if (message.HtmlBody is null)
        {
            Part(builder, "text/plain", message.TextBody);
            return builder.ToString();
        }

        var boundary = "=_ff_" + Guid.NewGuid().ToString("N");
        Header(builder, "Content-Type", $"multipart/alternative; boundary=\"{boundary}\"");
        builder.Append(Crlf);
        builder.Append("--").Append(boundary).Append(Crlf);
        Part(builder, "text/plain", message.TextBody);
        builder.Append("--").Append(boundary).Append(Crlf);
        Part(builder, "text/html", message.HtmlBody);
        builder.Append("--").Append(boundary).Append("--").Append(Crlf);
        return builder.ToString();
    }

    private static void Part(StringBuilder builder, string mediaType, string body)
    {
        Header(builder, "Content-Type", mediaType + "; charset=utf-8");
        Header(builder, "Content-Transfer-Encoding", "base64");
        builder.Append(Crlf);

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(body.ReplaceLineEndings(Crlf)));
        for (var i = 0; i < encoded.Length; i += 76)
        {
            builder.Append(encoded, i, Math.Min(76, encoded.Length - i)).Append(Crlf);
        }
    }

    private static void Header(StringBuilder builder, string name, string value) =>
        builder.Append(name).Append(": ").Append(value).Append(Crlf);

    private static string Address(MailAddress address) =>
        string.IsNullOrEmpty(address.DisplayName)
            ? $"<{address.Address}>"
            : $"{EncodePhrase(address.DisplayName)} <{address.Address}>";

    /// <summary>A display name: quoted when ASCII, else encoded words.</summary>
    private static string EncodePhrase(string text) =>
        IsPlainAscii(text)
            ? "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : EncodedWords(text);

    /// <summary>Unstructured header text (the subject): as is when short ASCII, else encoded words.</summary>
    private static string EncodeText(string text) =>
        IsPlainAscii(text) && text.Length <= 900 ? text : EncodedWords(text);

    /// <summary>RFC 2047 <c>=?utf-8?B?...?=</c> words of at most 75 chars, split on character boundaries, folded.</summary>
    private static string EncodedWords(string text)
    {
        const int maxBytes = 45; // 60 base64 chars + 12 for "=?utf-8?B?" and "?=" stays under 75.
        var words = new List<string>();
        var chunk = new List<byte>(maxBytes);
        Span<byte> buffer = stackalloc byte[4];
        foreach (var rune in text.EnumerateRunes())
        {
            var length = rune.EncodeToUtf8(buffer);
            if (chunk.Count + length > maxBytes)
            {
                words.Add(Word(chunk));
                chunk.Clear();
            }

            for (var i = 0; i < length; i++)
            {
                chunk.Add(buffer[i]);
            }
        }

        if (chunk.Count > 0)
        {
            words.Add(Word(chunk));
        }

        return string.Join(Crlf + " ", words);

        static string Word(List<byte> bytes) => "=?utf-8?B?" + Convert.ToBase64String([.. bytes]) + "?=";
    }

    private static bool IsPlainAscii(string text)
    {
        foreach (var c in text)
        {
            if (c is < ' ' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Throws <see cref="ArgumentException"/> when a header value is empty or contains CR or LF (header injection).</summary>
    internal static void RequireSingleLine(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            throw new ArgumentException("The header value is empty or contains a line break.", name);
        }
    }
}
