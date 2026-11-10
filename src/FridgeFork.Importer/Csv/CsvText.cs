using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Validation;

namespace FridgeFork.Importer.Csv;

/// <summary>Text clean-up for the English CSV source: plain single-line text within the AI input limits.</summary>
internal static class CsvText
{
    /// <summary>Control and bidirectional characters become spaces / vanish; runs of spaces collapse; ends are trimmed.</summary>
    public static string CleanLine(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is ' ' or ' ' or ' ' || char.IsControl(c))
            {
                builder.Append(' ');
            }
            else if (c is (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩') or '‎' or '‏' or '؜' or '​' or '﻿')
            {
                // dropped
            }
            else
            {
                builder.Append(c);
            }
        }

        return PlainTextRules.NormalizeLine(builder.ToString());
    }

    public static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max].TrimEnd();

    /// <summary>
    /// The recipe steps from the instructions text: one per non-empty line, each within the translation step limit
    /// (longer ones are split at a sentence or word boundary), at most <see cref="TranslationLimits.MaxSteps"/> (the
    /// shortest neighbours are merged).
    /// </summary>
    public static List<string> NormalizeSteps(string? instructions)
    {
        var steps = new List<string>();
        foreach (var line in (instructions ?? string.Empty).Split('\n'))
        {
            var clean = CleanLine(line);
            if (clean.Length == 0)
            {
                continue;
            }

            steps.AddRange(SplitLong(clean));
        }

        while (steps.Count > TranslationLimits.MaxSteps)
        {
            var best = -1;
            var bestLength = int.MaxValue;
            for (var i = 0; i < steps.Count - 1; i++)
            {
                var combined = steps[i].Length + 1 + steps[i + 1].Length;
                if (combined < bestLength)
                {
                    bestLength = combined;
                    best = i;
                }
            }

            if (best < 0 || bestLength > TranslationLimits.MaxStepLength)
            {
                steps.RemoveRange(TranslationLimits.MaxSteps, steps.Count - TranslationLimits.MaxSteps);
                break;
            }

            steps[best] = steps[best] + " " + steps[best + 1];
            steps.RemoveAt(best + 1);
        }

        return steps;
    }

    private static IEnumerable<string> SplitLong(string text)
    {
        const int max = TranslationLimits.MaxStepLength;
        while (text.Length > max)
        {
            var cut = text.LastIndexOf(". ", max - 1, StringComparison.Ordinal);
            var take = cut >= max / 2 ? cut + 1 : -1;
            if (take < 0)
            {
                var space = text.LastIndexOf(' ', max - 1);
                take = space >= max / 2 ? space : max;
            }

            yield return text[..take].TrimEnd();
            text = text[take..].TrimStart();
        }

        if (text.Length > 0)
        {
            yield return text;
        }
    }

    /// <summary>
    /// Parses a Python list literal of strings: <c>['a', "b 1\" c", 'it\'s']</c>. Returns null when the text is not such a list.
    /// </summary>
    public static List<string>? ParsePythonStringList(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        if (i >= text.Length || text[i] != '[')
        {
            return null;
        }

        i++;
        var items = new List<string>();
        while (true)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ','))
            {
                i++;
            }

            if (i >= text.Length)
            {
                return null;
            }

            if (text[i] == ']')
            {
                return items;
            }

            var quote = text[i];
            if (quote is not ('\'' or '"'))
            {
                return null;
            }

            i++;
            var builder = new StringBuilder();
            var closed = false;
            while (i < text.Length)
            {
                var c = text[i++];
                if (c == quote)
                {
                    closed = true;
                    break;
                }

                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                if (i >= text.Length)
                {
                    return null;
                }

                var escape = text[i++];
                switch (escape)
                {
                    case 'n': builder.Append('\n'); break;
                    case 't': builder.Append('\t'); break;
                    case 'r': builder.Append('\r'); break;
                    case '\\' or '\'' or '"': builder.Append(escape); break;
                    case 'x' or 'u' or 'U':
                        var digits = escape == 'x' ? 2 : escape == 'u' ? 4 : 8;
                        if (i + digits > text.Length
                            || !int.TryParse(text.AsSpan(i, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)
                            || code is < 0 or > 0x10FFFF || (code is >= 0xD800 and <= 0xDFFF))
                        {
                            return null;
                        }

                        builder.Append(char.ConvertFromUtf32(code));
                        i += digits;
                        break;
                    default: builder.Append('\\').Append(escape); break;
                }
            }

            if (!closed)
            {
                return null;
            }

            items.Add(builder.ToString());
        }
    }

    /// <summary>A short stable hash of the given parts (hex, 32 characters).</summary>
    public static string Hash(params IEnumerable<string?>[] parts)
    {
        var builder = new StringBuilder();
        foreach (var part in parts)
        {
            foreach (var value in part)
            {
                builder.Append(value).Append('\u001f');
            }

            builder.Append('\u001e');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..32].ToLowerInvariant();
    }
}
