using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FridgeFork.Importer.Parsing;

/// <summary>
/// Splits a source recipe's single free-text instructions field into numbered steps.
/// The source writes one paragraph per line, so each non-empty line is a step. Leading numbering
/// ("1.", "2)", "Стъпка 3:") and bullets are removed. A line longer than <see cref="MaxStepLength"/> is split
/// at sentence ends; a recipe written as one long paragraph is split into steps of about
/// <see cref="TargetStepLength"/> characters. Output is plain text (HTML entities decoded, tags removed).
/// </summary>
public sealed partial class InstructionSplitter
{
    /// <summary>The longest step produced (the user-recipe limit is the same).</summary>
    public const int MaxStepLength = 1000;

    /// <summary>Target step size when a whole recipe is one paragraph.</summary>
    public const int TargetStepLength = 400;

    public IReadOnlyList<string> Split(string? instructions)
    {
        if (string.IsNullOrWhiteSpace(instructions))
        {
            return [];
        }

        var text = Clean(instructions);
        var lines = text.Split('\n')
            .Select(StripNumbering)
            .Where(line => line.Any(char.IsLetterOrDigit))
            .ToList();

        if (lines.Count == 1 && lines[0].Length > TargetStepLength)
        {
            return Pack(Sentences(lines[0]), TargetStepLength);
        }

        var steps = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (line.Length <= MaxStepLength)
            {
                steps.Add(line);
            }
            else
            {
                steps.AddRange(Pack(Sentences(line), MaxStepLength));
            }
        }

        return steps;
    }

    private static string Clean(string raw)
    {
        var decoded = WebUtility.HtmlDecode(raw);
        decoded = Tag().Replace(decoded, " ");
        decoded = decoded.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        var builder = new StringBuilder(decoded.Length);
        foreach (var c in decoded.Normalize(NormalizationForm.FormC))
        {
            if (IsBidirectionalControl(c))
            {
                // Invisible direction marks in the source text; the AI input rules reject them and they carry no meaning here.
                continue;
            }

            if (c == '\n')
            {
                builder.Append(c);
            }
            else if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(c);
            }
        }

        return Spaces().Replace(builder.ToString(), " ");
    }

    private static bool IsBidirectionalControl(char c) =>
        c is (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩') or '‎' or '‏' or '؜';

    private static string StripNumbering(string line)
    {
        var trimmed = line.Trim();
        var stripped = Numbering().Replace(trimmed, string.Empty, 1).Trim();
        return stripped.Length > 0 ? stripped : trimmed;
    }

    private static List<string> Sentences(string paragraph) =>
        [.. SentenceEnd().Split(paragraph).Select(s => s.Trim()).Where(s => s.Length > 0)];

    /// <summary>Greedily joins sentences into chunks of at most <paramref name="limit"/>; cuts over-long sentences at a space.</summary>
    private static List<string> Pack(List<string> sentences, int limit)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
        }

        foreach (var sentence in sentences)
        {
            var rest = sentence;
            while (rest.Length > limit)
            {
                Flush();
                var cut = rest.LastIndexOf(' ', limit - 1);
                if (cut < limit / 2)
                {
                    cut = limit;
                }

                chunks.Add(rest[..cut].Trim());
                rest = rest[cut..].Trim();
            }

            if (current.Length > 0 && current.Length + 1 + rest.Length > limit)
            {
                Flush();
            }

            if (current.Length > 0)
            {
                current.Append(' ');
            }

            current.Append(rest);
        }

        Flush();
        return chunks;
    }

    [GeneratedRegex(@"<[^<>]{1,200}>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ ]{2,}")]
    private static partial Regex Spaces();

    /// <summary>"1.", "1)", "1 -", "Стъпка 2:", "-", "*", "•" at the start of a line.</summary>
    [GeneratedRegex(@"^(?:(?:стъпка|step)\s*\d{1,2}\s*[.:)-]?|\d{1,2}\s*[.)]|\d{1,2}\s+-|[-*•·–])\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Numbering();

    /// <summary>After ".", "!" or "?" followed by whitespace and a capital letter or digit.</summary>
    [GeneratedRegex(@"(?<=[.!?…])\s+(?=[\p{Lu}\d])")]
    private static partial Regex SentenceEnd();
}
