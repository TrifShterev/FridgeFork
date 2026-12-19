using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace FridgeFork.Importer.Nutrition;

/// <summary>A word of the PDF with its position (points, origin top-left).</summary>
internal readonly record struct PdfWord(double X0, double Y0, double X1, double Y1, string Text)
{
    public double Yc => (Y0 + Y1) / 2;
}

/// <summary>The outcome of reading the PDF: the rows and everything a person must look at.</summary>
internal sealed class NcphaExtraction
{
    public List<NcphaRow> Rows { get; } = [];

    /// <summary>Problems found while reading (stray words, unparsable cells, missing anchors). Each names the page and food code.</summary>
    public List<string> Problems { get; } = [];

    public int TablePages { get; set; }
}

/// <summary>
/// One-off extraction of the НЦОЗА 09.2021 table from the PDF (nutrition plan section 3.6). Text lines of the PDF are
/// unreliable (names wrap, columns shift), so this reads word positions from <c>pdftotext -bbox-layout</c>:
/// a food starts at its OrigFdCd cell; every numeric cell of the food shares that cell's baseline; wrapped name lines
/// sit above it (cells are bottom-aligned); columns come from the x position of the cells.
/// </summary>
internal static partial class NcphaExtractor
{
    /// <summary>Anchor tolerance in points: cells of one food share a baseline within this.</summary>
    private const double RowTolerance = 0.8;

    private const double ColumnTolerance = 2.0;

    public static string ResolvePdftotext(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return explicitPath;
        }

        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(packages))
        {
            foreach (var dir in Directory.EnumerateDirectories(packages, "oschwartz10612.Poppler*"))
            {
                var found = Directory.EnumerateFiles(dir, "pdftotext.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return "pdftotext";
    }

    /// <summary>Runs pdftotext -bbox-layout over the whole PDF and returns the words per page.</summary>
    public static async Task<List<List<PdfWord>>> ReadPagesAsync(string pdfPath, string pdftotext, CancellationToken ct)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "ncpha-" + Guid.NewGuid().ToString("N") + ".html");
        try
        {
            var psi = new ProcessStartInfo(pdftotext)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in new[] { "-enc", "UTF-8", "-bbox-layout", pdfPath, tmp })
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Cannot start {pdftotext}.");
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0 || !File.Exists(tmp))
            {
                throw new InvalidOperationException($"pdftotext failed (exit {process.ExitCode}): {await stderr}");
            }

            return ParsePages(tmp);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
        }
    }

    public static List<List<PdfWord>> ParsePages(string htmlPath)
    {
        var pages = new List<List<PdfWord>>();
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(htmlPath, settings);
        List<PdfWord>? current = null;
        var advance = true;
        while (!advance || reader.Read())
        {
            advance = true;
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.LocalName == "page")
            {
                current = [];
                pages.Add(current);
            }
            else if (reader.LocalName == "word" && current is not null)
            {
                var x0 = double.Parse(reader.GetAttribute("xMin")!, CultureInfo.InvariantCulture);
                var y0 = double.Parse(reader.GetAttribute("yMin")!, CultureInfo.InvariantCulture);
                var x1 = double.Parse(reader.GetAttribute("xMax")!, CultureInfo.InvariantCulture);
                var y1 = double.Parse(reader.GetAttribute("yMax")!, CultureInfo.InvariantCulture);
                var text = reader.ReadElementContentAsString();
                current.Add(new PdfWord(x0, y0, x1, y1, text));
                advance = false; // ReadElementContentAsString already moved to the next node
            }
        }

        return pages;
    }

    private sealed record Header(double Y, double GroupX, double CodeX, double BgX, double EnX, double NumericX);

    private static Header? FindHeader(List<PdfWord> page)
    {
        var name = page.FirstOrDefault(w => w.Text == "OrigFdNm");
        if (name.Text is null)
        {
            return null;
        }

        PdfWord? Same(string text) => page.Where(w => w.Text == text && Math.Abs(w.Yc - name.Yc) < 1.0).Select(w => (PdfWord?)w).FirstOrDefault();
        var group = Same("OrigGpCd");
        var code = Same("OrigFdCd");
        var en = Same("EngFdNam");
        var protein = Same("Protein,%");
        if (group is null || code is null || en is null || protein is null)
        {
            return null;
        }

        return new Header(name.Yc, group.Value.X0, code.Value.X0, name.X0, en.Value.X0, protein.Value.X0);
    }

    [GeneratedRegex(@"^\d{1,4}$")]
    private static partial Regex DigitsRegex();

    public static NcphaExtraction Extract(List<List<PdfWord>> pages)
    {
        var result = new NcphaExtraction();

        // 1. The table is the run of consecutive pages that carry the header line (the later sheets of the PDF look different).
        var tablePages = new List<(int Number, List<PdfWord> Words, Header Header)>();
        for (var i = 0; i < pages.Count; i++)
        {
            var header = FindHeader(pages[i]);
            if (header is null)
            {
                if (tablePages.Count > 0)
                {
                    break;
                }

                continue;
            }

            tablePages.Add((i + 1, pages[i], header));
        }

        result.TablePages = tablePages.Count;
        if (tablePages.Count == 0)
        {
            throw new InvalidDataException("No page with the OrigGpCd / OrigFdCd / OrigFdNm / EngFdNam / Protein,% header was found. Is this the НЦОЗА PDF, and was pdftotext run with -enc UTF-8?");
        }

        // 2. Anchors: the OrigFdCd cell of each food. All cells of the food share its baseline.
        var anchorsByPage = new List<List<PdfWord>>();
        foreach (var (_, words, header) in tablePages)
        {
            anchorsByPage.Add(words
                .Where(w => Math.Abs(w.X0 - header.CodeX) <= ColumnTolerance && w.Yc > header.Y + 1 && DigitsRegex().IsMatch(w.Text))
                .OrderBy(w => w.Yc)
                .ToList());
        }

        // 3. Numeric columns: cluster the left edges of every numeric-area word on an anchor line, across all pages.
        var edges = new List<double>();
        for (var p = 0; p < tablePages.Count; p++)
        {
            var header = tablePages[p].Header;
            foreach (var anchor in anchorsByPage[p])
            {
                edges.AddRange(tablePages[p].Words
                    .Where(w => Math.Abs(w.Yc - anchor.Yc) <= RowTolerance && w.X0 >= header.NumericX - 0.5)
                    .Select(w => w.X0));
            }
        }

        edges.Sort();
        var columnLeft = new List<double>();
        foreach (var edge in edges)
        {
            if (columnLeft.Count == 0 || edge - columnLeft[^1] > 4.0)
            {
                columnLeft.Add(edge);
            }
        }

        if (columnLeft.Count != NcphaTable.ComponentColumns.Count)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                $"Found {columnLeft.Count} numeric columns by cell position, expected {NcphaTable.ComponentColumns.Count}: {string.Join(", ", columnLeft.Select(x => x.ToString("0.0", CultureInfo.InvariantCulture)))}"));
        }

        int ColumnOf(double x)
        {
            var index = -1;
            for (var c = 0; c < columnLeft.Count; c++)
            {
                if (columnLeft[c] <= x + ColumnTolerance)
                {
                    index = c;
                }
            }

            return index;
        }

        // 4. One record per anchor.
        for (var p = 0; p < tablePages.Count; p++)
        {
            var (number, words, header) = tablePages[p];
            var anchors = anchorsByPage[p];
            var records = anchors.Select(_ => new Record()).ToList();

            foreach (var word in words)
            {
                if (word.Yc <= header.Y + 1)
                {
                    continue; // the header block
                }

                var isAnchorCell = anchors.Contains(word);
                if (isAnchorCell)
                {
                    continue;
                }

                var onLine = anchors.FindIndex(a => Math.Abs(a.Yc - word.Yc) <= RowTolerance);
                if (word.X0 >= header.NumericX - 0.5)
                {
                    if (onLine < 0)
                    {
                        result.Problems.Add(Page(number, $"stray numeric-area word '{word.Text}' at y={word.Yc:0.0}"));
                    }
                    else
                    {
                        var column = ColumnOf(word.X0);
                        if (column < 0)
                        {
                            result.Problems.Add(Page(number, $"word '{word.Text}' left of the first numeric column"));
                        }
                        else
                        {
                            records[onLine].Cells[column].Add(word.Text);
                        }
                    }
                }
                else if (Math.Abs(word.X0 - header.GroupX) <= ColumnTolerance)
                {
                    if (onLine < 0)
                    {
                        result.Problems.Add(Page(number, $"stray group-column word '{word.Text}' at y={word.Yc:0.0}"));
                    }
                    else
                    {
                        records[onLine].GroupWords.Add(word.Text);
                    }
                }
                else if (word.X0 >= header.BgX - ColumnTolerance)
                {
                    // Name cells are bottom-aligned: a wrapped line belongs to the first anchor at or below it.
                    var owner = anchors.FindIndex(a => a.Yc >= word.Yc - RowTolerance);
                    if (owner < 0)
                    {
                        result.Problems.Add(Page(number, $"name word '{word.Text}' below the last food of the page (y={word.Yc:0.0})"));
                    }
                    else if (word.X0 < header.EnX - ColumnTolerance)
                    {
                        records[owner].Bg.Add(word);
                    }
                    else
                    {
                        records[owner].En.Add(word);
                    }
                }
                else
                {
                    result.Problems.Add(Page(number, $"unplaced word '{word.Text}' at x={word.X0:0.0}, y={word.Yc:0.0}"));
                }
            }

            for (var a = 0; a < anchors.Count; a++)
            {
                var record = records[a];
                var code = int.Parse(anchors[a].Text, CultureInfo.InvariantCulture);
                var row = new NcphaRow { Code = code, NameBg = JoinName(record.Bg), NameEn = JoinName(record.En) };

                if (record.GroupWords.Count == 1 && int.TryParse(record.GroupWords[0], NumberStyles.None, CultureInfo.InvariantCulture, out var group))
                {
                    row.Group = group;
                }
                else
                {
                    result.Problems.Add(Page(number, $"food {code}: group cell is '{string.Join(' ', record.GroupWords)}'"));
                }

                for (var c = 0; c < NcphaTable.ComponentColumns.Count; c++)
                {
                    var tokens = record.Cells[c];
                    var name = NcphaTable.ComponentColumns[c];
                    if (tokens.Count == 0)
                    {
                        row.Values[name] = null;
                    }
                    else if (tokens.Count > 1)
                    {
                        row.Values[name] = null;
                        result.Problems.Add(Page(number, $"food {code}: {name} has several tokens: '{string.Join(' ', tokens)}'"));
                    }
                    else if (decimal.TryParse(tokens[0].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    {
                        row.Values[name] = value;
                    }
                    else
                    {
                        row.Values[name] = null;
                        result.Problems.Add(Page(number, $"food {code}: {name} does not parse: '{tokens[0]}'"));
                    }
                }

                result.Rows.Add(row);
            }
        }

        return result;
    }

    private static string Page(int number, string message) => $"page {number}: {message}";

    private static string JoinName(List<PdfWord> words)
    {
        var lines = new List<List<PdfWord>>();
        foreach (var word in words.OrderBy(w => w.Yc).ThenBy(w => w.X0))
        {
            if (lines.Count > 0 && Math.Abs(lines[^1][0].Yc - word.Yc) <= 1.5)
            {
                lines[^1].Add(word);
            }
            else
            {
                lines.Add([word]);
            }
        }

        var text = string.Join(' ', lines.SelectMany(l => l.OrderBy(w => w.X0)).Select(w => w.Text));
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    private sealed class Record
    {
        public List<string> GroupWords { get; } = [];

        public List<PdfWord> Bg { get; } = [];

        public List<PdfWord> En { get; } = [];

        public List<string>[] Cells { get; } = Enumerable.Range(0, NcphaTable.ComponentColumns.Count).Select(_ => new List<string>()).ToArray();
    }
}

/// <summary>The validation gates of the НЦОЗА extract (nutrition plan section 3.6).</summary>
internal static class NcphaValidator
{
    public const int ExpectedFoods = 828;

    /// <summary>Row counts per group as the plan listed them from a rough text copy of the PDF (13 groups).</summary>
    public static readonly int[] PlanGroupCounts = [125, 14, 48, 122, 210, 242, 112, 87, 44, 210, 70, 174, 190];

    /// <summary>The key components that must have a value in every row.</summary>
    public static readonly string[] KeyColumns = ["Protein_g", "Fat_g", "Cho_g", "Fibre_g", "Na_mg", "AddedSugar_g", "AlcoholVol_pct"];

    public sealed record Result(List<string> Failures, List<string> Notes, SortedDictionary<int, int> GroupCounts)
    {
        public bool Passed => Failures.Count == 0;
    }

    public static Result Validate(IReadOnlyList<NcphaRow> rows, IEnumerable<string>? readProblems = null)
    {
        var failures = new List<string>();
        var notes = new List<string>();

        foreach (var problem in readProblems ?? [])
        {
            failures.Add("read: " + problem);
        }

        var unique = rows.Select(r => r.Code).Distinct().Count();
        if (unique != ExpectedFoods || rows.Count != ExpectedFoods)
        {
            failures.Add($"food codes: {rows.Count} rows, {unique} unique, expected exactly {ExpectedFoods}.");
        }

        foreach (var duplicate in rows.GroupBy(r => r.Code).Where(g => g.Count() > 1))
        {
            failures.Add($"food code {duplicate.Key} appears {duplicate.Count()} times.");
        }

        var groups = new SortedDictionary<int, int>(rows.GroupBy(r => r.Group).ToDictionary(g => g.Key, g => g.Count()));
        notes.Add("groups (rows per group): " + string.Join(", ", groups.Select(g => $"{g.Key}={g.Value}")));
        notes.Add("plan group counts: " + string.Join("/", PlanGroupCounts) + " (they sum to " + PlanGroupCounts.Sum() + ", about twice the 828 foods: the rough text copy counted the table twice, so each is compared with twice the extracted count)");
        for (var g = 1; g <= PlanGroupCounts.Length; g++)
        {
            var extracted = groups.TryGetValue(g, out var n) ? n : 0;
            if (Math.Abs(extracted * 2 - PlanGroupCounts[g - 1]) > 6)
            {
                failures.Add($"group {g}: {extracted} rows, twice that is {extracted * 2}, the plan lists {PlanGroupCounts[g - 1]}.");
            }
        }

        foreach (var row in rows.OrderBy(r => r.Code))
        {
            if (row.Group is < 1 or > 13)
            {
                failures.Add($"food {row.Code}: group {row.Group} is not 1-13.");
            }

            if (row.NameBg.Length == 0 || row.NameEn.Length == 0)
            {
                failures.Add($"food {row.Code}: empty name (BG '{row.NameBg}', EN '{row.NameEn}').");
            }

            foreach (var column in KeyColumns.Where(c => row[c] is null))
            {
                failures.Add($"food {row.Code} ({row.NameEn}): {column} is empty.");
            }

            foreach (var column in NcphaTable.ComponentColumns.Where(c => row[c] is < 0))
            {
                failures.Add($"food {row.Code} ({row.NameEn}): {column} is negative.");
            }

            if (row["Protein_g"] is { } protein && row["Fat_g"] is { } fat && row["Cho_g"] is { } cho && row["Fibre_g"] is { } fibre
                && protein + fat + cho + fibre > 100m)
            {
                var kind = protein + fat + cho > 100m
                    ? "protein + fat + CHO alone exceed 100 g: check the PDF, likely a source or transcription error"
                    : "protein + fat + CHO is within 100 g, so only the fibre pushes it over: CHO includes fibre (by difference)";
                failures.Add($"food {row.Code} ({row.NameEn}): protein {protein} + fat {fat} + CHO {cho} + fibre {fibre} = {protein + fat + cho + fibre} g > 100 [{kind}].");
            }
        }

        return new Result(failures, notes, groups);
    }
}
