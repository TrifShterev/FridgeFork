using System.Globalization;

namespace FridgeFork.Importer.Nutrition;

/// <summary>extract-ncpha: the one-off PDF to CSV extraction with its validation gates.</summary>
internal static class NcphaExtractCommand
{
    public static async Task<int> RunAsync(string pdfPath, string outPath, string? pdftotext, TextWriter log, CancellationToken ct)
    {
        pdfPath = Path.GetFullPath(pdfPath);
        if (!File.Exists(pdfPath))
        {
            await Console.Error.WriteLineAsync($"PDF not found: {pdfPath}");
            return 2;
        }

        var exe = NcphaExtractor.ResolvePdftotext(pdftotext);
        log.WriteLine($"Reading word positions with {exe} ...");
        var pages = await NcphaExtractor.ReadPagesAsync(pdfPath, exe, ct);
        log.WriteLine($"{pages.Count} pages, {pages.Sum(p => p.Count):N0} words.");

        var extraction = NcphaExtractor.Extract(pages);
        log.WriteLine($"Table pages: {extraction.TablePages}; rows read: {extraction.Rows.Count}.");

        var validation = NcphaValidator.Validate(extraction.Rows, extraction.Problems);
        foreach (var note in validation.Notes)
        {
            log.WriteLine(note);
        }

        NcphaTable.Write(outPath, extraction.Rows);
        log.WriteLine($"Wrote {Path.GetFullPath(outPath)}");

        if (validation.Passed)
        {
            log.WriteLine("All validation gates passed.");
            return 0;
        }

        log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VALIDATION FAILED: {validation.Failures.Count} problem(s). Fix the rows below by hand in the CSV (compare with the PDF), then re-run import-nutrition-source."));
        foreach (var failure in validation.Failures)
        {
            log.WriteLine("  " + failure);
        }

        return 1;
    }
}
