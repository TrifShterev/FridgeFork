using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FridgeFork.Domain.Common;

namespace FridgeFork.Importer.Parsing;

/// <summary>
/// Parses the free-text Bulgarian quantity strings of the source ("200 г", "2 с.л.", "1 ч.ч.", "на вкус",
/// "1/2 ч.л.", "1 1/2 ч.ч.", "2 - 3 бр.", "1,5 кг", "една щипка", "2 х 200 г", "1 бр. разбит").
/// Pure and stateless: safe to share and to unit-test.
/// </summary>
/// <remarks>
/// Shape: [amount [range]] [unit] [free text], where free text may precede the unit ("1 по-малка глава").
/// Parenthesised text goes to the note. "по желание" anywhere marks the line optional.
/// Matching is case-insensitive; the note keeps the original case.
/// </remarks>
public sealed partial class BulgarianQuantityParser
{
    /// <summary>Longest note kept; longer text is cut and the line counts as unparsed.</summary>
    public const int MaxNoteLength = 400;

    private const decimal MaxAmount = 100_000m;

    /// <summary>Digit-free text up to this length is a descriptive note ("нарязан"), not a failure.</summary>
    private const int MaxDescriptiveLength = 60;

    /// <summary>Longest word prefix allowed before the number ("сок и кора от 1 бр.").</summary>
    private const int MaxPrefixLength = 25;

    /// <summary>How many words may sit between the number and the unit ("1 по-малка глава").</summary>
    private const int MaxWordsBeforeUnit = 2;

    private static readonly CultureInfo Bulgarian = CultureInfo.GetCultureInfo("bg-BG");

    /// <summary>Unit spellings, longest first. "Plural" marks forms that imply no amount on their own.</summary>
    private static readonly (string Text, Unit Unit, bool Plural)[] Units = BuildUnits();

    private static readonly Dictionary<string, decimal> NumberWords = new(StringComparer.Ordinal)
    {
        ["един"] = 1, ["една"] = 1, ["едно"] = 1, ["два"] = 2, ["две"] = 2, ["три"] = 3, ["четири"] = 4,
        ["пет"] = 5, ["шест"] = 6, ["седем"] = 7, ["осем"] = 8, ["девет"] = 9, ["десет"] = 10,
        ["половин"] = 0.5m, ["половинка"] = 0.5m, ["половина"] = 0.5m, ["четвърт"] = 0.25m,
    };

    /// <summary>Words meaning an unknown count ("няколко стръка"): the unit stays, the amount is null.</summary>
    private static readonly HashSet<string> VagueWords = new(StringComparer.Ordinal)
    {
        "няколко", "малко", "още", "повече", "доста",
    };

    private static readonly string[] ToTastePhrases = ["на вкус", "по вкус", "по ваш вкус", "според вкуса"];

    private static readonly string[] OptionalPhrases = ["по желание", "по избор", "незадължително"];

    /// <summary>Amount-less phrases kept as a note. Any text starting with "за " also counts ("за пържене").</summary>
    private static readonly string[] AmountlessPhrases =
    [
        "колкото поеме", "колкото е необходимо", "колкото е нужно", "колкото трябва", "колкото е достатъчно",
        "на око", "достатъчно", "необходимото количество", "необходимо количество", "по преценка", "по усмотрение",
    ];

    /// <summary>Parses one quantity string. Never throws.</summary>
    public QuantityParseResult Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new QuantityParseResult(Quantity.Unspecified, null, false, QuantityParseKind.Empty);
        }

        var text = Normalise(raw);
        var notes = new List<string>();

        // Parenthesised remarks: "1/2 ч.ч. (50 г)" -> note "(50 г)".
        text = Parenthesised().Replace(text, m =>
        {
            var inner = m.Groups[1].Value.Trim();
            if (inner.Length > 0)
            {
                notes.Add("(" + inner + ")");
            }

            return " ";
        });
        text = Collapse(text);

        var isOptional = false;
        foreach (var phrase in OptionalPhrases)
        {
            if (RemovePhrase(ref text, phrase))
            {
                isOptional = true;
            }
        }

        var lower = text.ToLower(Bulgarian);

        if (text.Length == 0)
        {
            return isOptional
                ? Build(Quantity.Unspecified, notes, isOptional, QuantityParseKind.Phrase)
                : Build(Quantity.Unspecified, notes, false, notes.Count > 0 ? QuantityParseKind.Unparsed : QuantityParseKind.Empty);
        }

        // "на вкус" at the start (or the whole string).
        foreach (var phrase in ToTastePhrases)
        {
            if (lower.StartsWith(phrase, StringComparison.Ordinal) && IsBoundary(lower, phrase.Length))
            {
                notes.Insert(0, text[phrase.Length..]);
                return Build(Quantity.ToTaste, notes, isOptional, QuantityParseKind.ToTaste);
            }
        }

        // A short word prefix before the number goes to the note: "около 1 кг", "от 1/2 лимон", "сок от 1 бр.".
        var position = 0;
        var prefix = string.Empty;
        var firstDigit = IndexOfFirstAmount(lower);
        if (firstDigit > 0 && firstDigit <= MaxPrefixLength && lower[..firstDigit].All(c => char.IsLetter(c) || c is ' ' or '.' or ','))
        {
            prefix = text[..firstDigit].Trim();
            position = firstDigit;
        }

        if (TryReadAmountExpression(lower, ref position, out var amount, out var amountMax))
        {
            SkipSpaces(lower, ref position);
            if (TryReadUnitNear(text, lower, ref position, out var unit, out var wordsBefore))
            {
                notes.Insert(0, Join(prefix, Join(wordsBefore, text[position..])));
                var measured = unit == Unit.ToTaste ? Quantity.ToTaste : new Quantity(amount, amountMax, unit);
                return Build(measured, notes, isOptional, QuantityParseKind.Measured);
            }

            // A bare number counts pieces: "2" eggs, "1 сухо чушле".
            notes.Insert(0, Join(prefix, text[position..]));
            return Build(new Quantity(amount, amountMax, Unit.Piece), notes, isOptional, QuantityParseKind.ImpliedPiece);
        }

        // No number. "няколко стръка", "щипка", "глава".
        position = 0;
        var vague = TryReadWord(lower, ref position, VagueWords, out _);
        if (!vague)
        {
            position = 0;
        }
        else
        {
            SkipSpaces(lower, ref position);
        }

        var unitStart = position;
        if (TryReadUnitAt(lower, ref position, out var bareUnit, out var plural))
        {
            var leading = vague ? text[..unitStart].Trim() : string.Empty;
            notes.Insert(0, Join(leading, text[position..]));
            decimal? bareAmount = vague || plural ? null : 1m;
            var quantity = bareUnit is Unit.ToTaste or Unit.Unspecified
                ? new Quantity(null, null, bareUnit)
                : new Quantity(bareAmount, null, bareUnit);
            return Build(quantity, notes, isOptional, QuantityParseKind.UnitOnly);
        }

        if (lower.StartsWith("за ", StringComparison.Ordinal) || AmountlessPhrases.Any(p => lower.StartsWith(p, StringComparison.Ordinal)))
        {
            notes.Insert(0, text);
            return Build(Quantity.Unspecified, notes, isOptional, QuantityParseKind.Phrase);
        }

        // "сол на вкус" or "черен пипер - на вкус": to taste somewhere later in the text.
        foreach (var phrase in ToTastePhrases)
        {
            var index = lower.IndexOf(phrase, StringComparison.Ordinal);
            if (index > 0 && IsBoundary(lower, index + phrase.Length) && !char.IsLetterOrDigit(lower[index - 1]))
            {
                notes.Insert(0, Join(text[..index], text[(index + phrase.Length)..]));
                return Build(Quantity.ToTaste, notes, isOptional, QuantityParseKind.ToTaste);
            }
        }

        // Short descriptive text without digits ("нарязан", "натрошено"): no amount, kept as the note.
        // Anything with digits, or long, was not understood.
        notes.Insert(0, text);
        var descriptive = text.Length <= MaxDescriptiveLength && !text.Any(char.IsDigit);
        return Build(Quantity.Unspecified, notes, isOptional, descriptive ? QuantityParseKind.Phrase : QuantityParseKind.Unparsed);
    }

    // ------------------------------------------------------------------ amounts

    /// <summary>Amount, then optional range ("2 - 3", "2 до 3", "2 или 3") or multiplier ("2 х 200").</summary>
    private static bool TryReadAmountExpression(string lower, ref int position, out decimal? amount, out decimal? amountMax)
    {
        amount = null;
        amountMax = null;

        var start = position;
        if (!TryReadAmount(lower, ref position, out var first))
        {
            position = start;
            return false;
        }

        var afterFirst = position;
        SkipSpaces(lower, ref position);

        // Range: "2 - 3", "2-3", "2 до 3", "2 или 3".
        var separatorEnd = position;
        if (separatorEnd < lower.Length && lower[separatorEnd] == '-')
        {
            separatorEnd++;
        }
        else if (StartsWithWord(lower, separatorEnd, "до"))
        {
            separatorEnd += 2;
        }
        else if (StartsWithWord(lower, separatorEnd, "или"))
        {
            separatorEnd += 3;
        }

        if (separatorEnd > position)
        {
            var rangePosition = separatorEnd;
            SkipSpaces(lower, ref rangePosition);
            if (TryReadAmount(lower, ref rangePosition, out var second) && second >= first)
            {
                amount = first;
                amountMax = second;
                position = rangePosition;
                return Valid(amount, amountMax);
            }
        }

        // Multiplier: "2 х 200 г" (Cyrillic or Latin x).
        if (position < lower.Length && lower[position] is 'х' or 'x' && IsBoundary(lower, position + 1))
        {
            var multiplyPosition = position + 1;
            SkipSpaces(lower, ref multiplyPosition);
            if (TryReadAmount(lower, ref multiplyPosition, out var factor))
            {
                amount = first * factor;
                position = multiplyPosition;
                return Valid(amount, null);
            }
        }

        amount = first;
        position = afterFirst;
        return Valid(amount, null);
    }

    /// <summary>Index of the first digit or vulgar fraction, or -1.</summary>
    private static int IndexOfFirstAmount(string lower)
    {
        for (var i = 0; i < lower.Length; i++)
        {
            if (char.IsAsciiDigit(lower[i]) || lower[i] is '½' or '¼' or '¾' or '⅓' or '⅔' or '⅛')
            {
                return i;
            }
        }

        return -1;
    }

    private static bool Valid(decimal? amount, decimal? amountMax) =>
        amount is > 0 and <= MaxAmount && amountMax is null or (> 0 and <= MaxAmount);

    /// <summary>"1", "1,5", "1.5", "1/2", "1 1/2", "½", "1½", or a number word ("две", "половин").</summary>
    private static bool TryReadAmount(string lower, ref int position, out decimal value)
    {
        value = 0;
        if (position >= lower.Length)
        {
            return false;
        }

        if (TryReadVulgarFraction(lower, ref position, out var vulgar))
        {
            value = vulgar;
            return true;
        }

        var match = NumberPattern().Match(lower, position);
        if (match.Success && match.Index == position)
        {
            if (match.Groups["whole"].Success && match.Groups["num"].Success)
            {
                var whole = ParseDecimal(match.Groups["whole"].Value);
                var fraction = Fraction(match.Groups["num"].Value, match.Groups["den"].Value);
                if (fraction is null)
                {
                    return false;
                }

                value = whole + fraction.Value;
            }
            else if (match.Groups["num"].Success)
            {
                var fraction = Fraction(match.Groups["num"].Value, match.Groups["den"].Value);
                if (fraction is null)
                {
                    return false;
                }

                value = fraction.Value;
            }
            else
            {
                value = ParseDecimal(match.Groups["dec"].Value);
            }

            position = match.Index + match.Length;

            // "1½"
            if (TryReadVulgarFraction(lower, ref position, out var trailing))
            {
                value += trailing;
            }

            value = Math.Round(value, 3);
            return value > 0;
        }

        var wordPosition = position;
        if (TryReadWord(lower, ref wordPosition, NumberWords.Keys, out var word))
        {
            value = NumberWords[word];
            position = wordPosition;
            return true;
        }

        return false;
    }

    private static bool TryReadVulgarFraction(string lower, ref int position, out decimal value)
    {
        value = position < lower.Length ? lower[position] switch
        {
            '½' => 0.5m,
            '¼' => 0.25m,
            '¾' => 0.75m,
            '⅓' => 0.333m,
            '⅔' => 0.667m,
            '⅛' => 0.125m,
            _ => 0m,
        } : 0m;

        if (value == 0)
        {
            return false;
        }

        position++;
        return true;
    }

    private static decimal? Fraction(string numerator, string denominator)
    {
        var den = ParseDecimal(denominator);
        return den == 0 ? null : Math.Round(ParseDecimal(numerator) / den, 3);
    }

    private static decimal ParseDecimal(string text) =>
        decimal.Parse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ units

    /// <summary>A unit at <paramref name="position"/>, or after up to two words ("1 по-малка глава").</summary>
    private static bool TryReadUnitNear(string text, string lower, ref int position, out Unit unit, out string wordsBefore)
    {
        var start = position;
        if (TryReadUnitAt(lower, ref position, out unit, out _))
        {
            wordsBefore = string.Empty;
            return true;
        }

        var scan = position;
        for (var words = 0; words < MaxWordsBeforeUnit; words++)
        {
            while (scan < lower.Length && !char.IsWhiteSpace(lower[scan]))
            {
                scan++;
            }

            SkipSpaces(lower, ref scan);
            if (scan >= lower.Length)
            {
                break;
            }

            var unitPosition = scan;
            if (TryReadUnitAt(lower, ref unitPosition, out unit, out _))
            {
                wordsBefore = text[start..scan].Trim();
                position = unitPosition;
                return true;
            }
        }

        position = start;
        wordsBefore = string.Empty;
        unit = Unit.Unspecified;
        return false;
    }

    private static bool TryReadUnitAt(string lower, ref int position, out Unit unit, out bool plural)
    {
        foreach (var (spelling, candidate, isPlural) in Units)
        {
            if (string.CompareOrdinal(lower, position, spelling, 0, spelling.Length) != 0)
            {
                continue;
            }

            var end = position + spelling.Length;
            if (end < lower.Length && lower[end] == '.')
            {
                end++;
            }

            // Abbreviations ending in "." need no boundary ("ч.л.разбит"); words do.
            if (!spelling.EndsWith('.') && !IsBoundary(lower, end) && lower[end - 1] != '.')
            {
                continue;
            }

            unit = candidate;
            plural = isPlural;
            position = end;
            return true;
        }

        unit = Unit.Unspecified;
        plural = false;
        return false;
    }

    private static (string, Unit, bool)[] BuildUnits()
    {
        var units = new List<(string, Unit, bool)>();

        void Add(Unit unit, bool plural, params string[] spellings)
        {
            foreach (var spelling in spellings)
            {
                units.Add((spelling, unit, plural));
            }
        }

        Add(Unit.Gram, false, "г", "гр", "грама", "грам", "g", "gr");
        Add(Unit.Kilogram, false, "кг", "килограм", "килограма", "килограми", "kg");
        Add(Unit.Millilitre, false, "мл", "милилитра", "милилитър", "ml");
        Add(Unit.Litre, false, "л", "литър", "литра", "литри", "l");
        Add(Unit.Piece, false, "бр", "брой", "броя", "броика", "бройка", "бройки", "парче", "парчета");
        Add(Unit.Teaspoon, false, "ч.л", "чл", "чаена лъжичка", "чаени лъжички", "чаена лъжица", "чаени лъжици", "лъжичка", "лъжички");
        Add(Unit.Tablespoon, false, "с.л", "сл", "супена лъжица", "супени лъжици", "лъжица", "лъжици");
        Add(Unit.CoffeeSpoon, false, "к.л", "кл", "кафена лъжичка", "кафени лъжички", "кафена лъжица", "кафени лъжици");
        Add(Unit.TeaCup, false, "ч.ч", "чч", "чаена чаша", "чаени чаши");
        Add(Unit.CoffeeCup, false, "к.ч", "кч", "кафена чаша", "кафени чаши", "кафеена чаша");
        Add(Unit.Glass, false, "водна чаша", "водни чаши", "чаша", "чаши", "чашка", "чашки");
        Add(Unit.Pinch, false, "щипка", "щипки", "щипчица");
        Add(Unit.Clove, false, "скилидка", "скилидки", "скилидчица", "зъбче", "зъбчета");
        Add(Unit.Head, false, "глава", "глави", "главичка", "главички");
        Add(Unit.Bunch, false, "връзка", "връзки", "връзчица");
        Add(Unit.Sprig, false, "стрък", "стръка", "стръкове", "стръкчета", "клонка", "клонки", "клонче", "клончета");
        Add(Unit.Leaf, false, "лист", "листа", "листо", "листенца", "листенце");
        Add(Unit.Packet, false, "пакет", "пакета", "пакети", "пакетче", "пакетчета", "опаковка", "опаковки", "пликче", "пликчета", "саше");
        Add(Unit.Can, false, "консерва", "консерви", "кутия", "кутии", "кутийка", "кутийки", "кенче");
        Add(Unit.Jar, false, "буркан", "буркана", "буркани", "бурканче", "бурканчета");
        Add(Unit.Cube, false, "кубче", "кубчета");
        Add(Unit.Slice, false, "филия", "филии", "филийка", "филийки", "резен", "резена", "резенчета", "резенче");
        Add(Unit.Drop, false, "капка", "капки", "капчица", "капчици");
        Add(Unit.Handful, false, "шепа", "шепи", "шепичка");
        Add(Unit.Bottle, false, "бутилка", "бутилки", "шише", "шишета");
        Add(Unit.ToTaste, false, "на вкус", "по вкус");

        // Plural spellings: "щипки" alone gives no amount, "щипка" alone means one.
        var pluralForms = new HashSet<string>(StringComparer.Ordinal)
        {
            "щипки", "скилидки", "зъбчета", "глави", "главички", "връзки", "стръка", "стръкове", "стръкчета", "клонки",
            "клончета", "листа", "листенца", "пакета", "пакети", "пакетчета", "опаковки", "пликчета", "консерви", "кутии",
            "кутийки", "буркана", "буркани", "бурканчета", "кубчета", "филии", "филийки", "резена", "резенчета",
            "капки", "капчици", "шепи", "бутилки", "шишета", "чаши", "чашки", "водни чаши", "лъжички", "лъжици",
            "чаени лъжички", "чаени лъжици", "супени лъжици", "кафени лъжички", "кафени лъжици", "чаени чаши", "кафени чаши",
            "парчета", "бройки", "броя", "литра", "литри", "грама", "килограма", "килограми", "милилитра",
        };

        return [.. units
            .Select(u => (u.Item1, u.Item2, pluralForms.Contains(u.Item1)))
            .OrderByDescending(u => u.Item1.Length)];
    }

    // ------------------------------------------------------------------ text helpers

    /// <summary>Whitespace, dashes and abbreviation dots: "с. л." -> "с.л.", "2–3" -> "2-3", NBSP -> space.</summary>
    private static string Normalise(string raw)
    {
        var builder = new StringBuilder(raw.Length);
        foreach (var c in raw.Normalize(NormalizationForm.FormC))
        {
            builder.Append(c switch
            {
                '–' or '—' or '−' or '‒' => '-',
                ' ' or '\t' or '\r' or '\n' => ' ',
                _ => c,
            });
        }

        var text = Collapse(builder.ToString()).TrimStart('-', ' ');

        // The whole string in parentheses: "(30 г)", "(по желание)".
        if (text.Length > 2 && text[0] == '(' && text[^1] == ')' && text.IndexOf(')', StringComparison.Ordinal) == text.Length - 1)
        {
            text = text[1..^1].Trim();
        }

        text = SpacedAbbreviation().Replace(text, "$1.$2.");
        text = SpacedHyphenWord().Replace(text, "$1-");
        text = SpacedDecimal().Replace(text, "$1.$2");
        return text.Trim().TrimEnd(',', ';', ':').Trim();
    }

    private static string Collapse(string text) => Whitespace().Replace(text, " ").Trim();

    private static bool RemovePhrase(ref string text, string phrase)
    {
        var index = text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return false;
        }

        text = Collapse(text.Remove(index, phrase.Length)).Trim(',', ';', '-', ' ');
        return true;
    }

    private static bool TryReadWord(string lower, ref int position, IEnumerable<string> words, out string word)
    {
        foreach (var candidate in words.OrderByDescending(w => w.Length))
        {
            if (StartsWithWord(lower, position, candidate))
            {
                word = candidate;
                position += candidate.Length;
                return true;
            }
        }

        word = string.Empty;
        return false;
    }

    private static bool StartsWithWord(string lower, int position, string word) =>
        string.CompareOrdinal(lower, position, word, 0, word.Length) == 0 && IsBoundary(lower, position + word.Length);

    private static bool IsBoundary(string text, int index) => index >= text.Length || !char.IsLetterOrDigit(text[index]);

    private static void SkipSpaces(string text, ref int position)
    {
        while (position < text.Length && text[position] == ' ')
        {
            position++;
        }
    }

    private static string Join(string first, string second) => Collapse(first + " " + second);

    private static QuantityParseResult Build(Quantity quantity, List<string> notes, bool isOptional, QuantityParseKind kind)
    {
        var note = string.Join(' ', notes.Select(n => n.Trim().Trim(',', ';', ':', '-', ' ', '.').Trim()).Where(n => n.Length > 0));
        note = Collapse(note);

        if (note.Length > MaxNoteLength)
        {
            note = note[..(MaxNoteLength - 1)].TrimEnd() + "…";
            kind = QuantityParseKind.Unparsed;
        }

        return new QuantityParseResult(quantity, note.Length == 0 ? null : note, isOptional, kind);
    }

    [GeneratedRegex(@"\(([^()]*)\)")]
    private static partial Regex Parenthesised();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>"с. л.", "ч .ч", "к. л" -> "с.л." (only the Bulgarian spoon and cup abbreviations).</summary>
    [GeneratedRegex(@"(?<![\p{L}])([счк])\s*\.\s*([лч])(?:\s*\.)?(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex SpacedAbbreviation();

    /// <summary>"по - малка" -> "по-малка", "най - голяма" -> "най-голяма".</summary>
    [GeneratedRegex(@"(?<![\p{L}])(по|най)\s*-\s*(?=\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex SpacedHyphenWord();

    /// <summary>"0. 5" -> "0.5" (a typing slip in the source). Only a leading zero, so "1. 5 яйца" is left alone.</summary>
    [GeneratedRegex(@"(?<!\d)(0)[.,]\s+(\d)")]
    private static partial Regex SpacedDecimal();

    /// <summary>"1 1/2", "1/2", "1,5", "200".</summary>
    [GeneratedRegex(@"(?:(?<whole>\d+)\s+(?<num>\d+)\s*/\s*(?<den>\d+)|(?<num>\d+)\s*/\s*(?<den>\d+)|(?<dec>\d+(?:[.,]\d+)?))")]
    private static partial Regex NumberPattern();
}
