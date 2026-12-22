using System.Globalization;
using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The НЦОЗА table: the committed CSV, the harmonisation to EU energy, and the PDF word-position extractor.</summary>
public sealed class NcphaTests : IDisposable
{
    private readonly TempDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    private static NcphaRow Row(int code, string nameBg, string nameEn, params (string Column, decimal? Value)[] values)
    {
        var row = new NcphaRow { Group = 1, Code = code, NameBg = nameBg, NameEn = nameEn };
        foreach (var column in NcphaTable.ComponentColumns)
        {
            row.Values[column] = null;
        }

        foreach (var (column, value) in values)
        {
            row.Values[column] = value;
        }

        return row;
    }

    // ---------------------------------------------------------------- CSV

    [Fact]
    public void Csv_QuotedCommasAndQuotes_RoundTrip_AndEmptyCellsStayNull()
    {
        var path = _folder.File("ncpha.csv");
        var rows = new[]
        {
            Row(2, "Хляб, бял \"специален\"", "Bread, white", ("Protein_g", 8.5m), ("Na_mg", 450m)),
            Row(1, "Боб", "Beans", ("Protein_g", 22m)),
        };

        NcphaTable.Write(path, rows);
        var read = NcphaTable.Read(path);

        read.Select(r => r.Code).ShouldBe([1, 2]); // written in code order
        var bread = read.Single(r => r.Code == 2);
        bread.NameBg.ShouldBe("Хляб, бял \"специален\"");
        bread.NameEn.ShouldBe("Bread, white");
        bread["Protein_g"].ShouldBe(8.5m);
        bread["Na_mg"].ShouldBe(450m);
        bread["Fat_g"].ShouldBeNull();
        bread.Values.Count.ShouldBe(NcphaTable.ComponentColumns.Count);
        NcphaTable.ComponentColumns.Count.ShouldBe(37);
    }

    [Fact]
    public void Csv_ReadsHandWrittenText_WithQuotedCommasAndCrLf()
    {
        var cells = new string[NcphaTable.AllColumns.Count];
        Array.Fill(cells, string.Empty);
        cells[0] = "5";
        cells[1] = "43";
        cells[2] = "\"Боб, сух\"";
        cells[3] = "\"Beans, \"\"dried\"\"\"";
        cells[4] = "22.5"; // Protein_g
        cells[6] = "1.6"; // Fat_g
        var text = string.Join(',', NcphaTable.AllColumns) + "\r\n" + string.Join(',', cells) + "\r\n";
        var path = _folder.File("hand.csv");
        File.WriteAllText(path, text, new UTF8Encoding(false));

        var row = NcphaTable.Read(path).ShouldHaveSingleItem();

        row.Group.ShouldBe(5);
        row.Code.ShouldBe(43);
        row.NameBg.ShouldBe("Боб, сух");
        row.NameEn.ShouldBe("Beans, \"dried\"");
        row["Protein_g"].ShouldBe(22.5m);
        row["Fat_g"].ShouldBe(1.6m);
        row["Cho_g"].ShouldBeNull();
    }

    [Fact]
    public void Csv_AWrongHeader_OrCellCount_IsRejected()
    {
        var header = _folder.File("badheader.csv");
        File.WriteAllText(header, "Group,Code\n1,2\n");
        Should.Throw<InvalidDataException>(() => NcphaTable.Read(header));

        var shortRow = _folder.File("short.csv");
        File.WriteAllText(shortRow, string.Join(',', NcphaTable.AllColumns) + "\n1,2,x,y\n");
        Should.Throw<InvalidDataException>(() => NcphaTable.Read(shortRow));
    }

    // ---------------------------------------------------------------- harmonisation

    [Fact]
    public void Salt_IsSodiumTimesTwoPointFive_DividedByAThousand()
    {
        var (foods, _) = NcphaParser.Parse([Row(1, "а", "a", ("Na_mg", 400m)), Row(2, "б", "b")], NcphaCarbMethod.ByDifference);

        foods[0].SaltG.ShouldBe(1m); // 400 mg Na * 2.5 / 1000
        foods[1].SaltG.ShouldBeNull();
    }

    [Fact]
    public void Sugars_AreNull_AddedSugarIsNotTotalSugars()
    {
        var (foods, report) = NcphaParser.Parse([Row(1, "а", "a", ("AddedSugar_g", 12m), ("Protein_g", 1m))], NcphaCarbMethod.ByDifference);

        foods[0].SugarsG.ShouldBeNull();
        report.Notes.ShouldContain(n => n.Contains("Sugars are null"));
    }

    [Fact]
    public void ByDifference_StoresChoMinusFibre_AndEnergyUsesIt()
    {
        var row = Row(1, "а", "Wholemeal", ("Protein_g", 10m), ("Fat_g", 5m), ("Cho_g", 30m), ("Fibre_g", 4m));

        var food = NcphaParser.Parse([row], NcphaCarbMethod.ByDifference).Foods.Single();

        food.CarbohydrateG.ShouldBe(26m);
        food.EnergyKcal.ShouldBe(197m); // 40 + 104 + 45 + 8
    }

    [Fact]
    public void ByDifference_IsFlooredAtZero_AndNullFibreCountsAsZero()
    {
        var floored = NcphaParser.Parse([Row(1, "а", "a", ("Protein_g", 1m), ("Fat_g", 1m), ("Cho_g", 2m), ("Fibre_g", 5m))], NcphaCarbMethod.ByDifference).Foods.Single();
        var noFibre = NcphaParser.Parse([Row(2, "б", "b", ("Protein_g", 1m), ("Fat_g", 1m), ("Cho_g", 20m))], NcphaCarbMethod.ByDifference).Foods.Single();

        floored.CarbohydrateG.ShouldBe(0m);
        noFibre.CarbohydrateG.ShouldBe(20m);
    }

    [Fact]
    public void Available_StoresChoAsIs()
    {
        var food = NcphaParser.Parse([Row(1, "а", "a", ("Protein_g", 10m), ("Fat_g", 5m), ("Cho_g", 30m), ("Fibre_g", 4m))], NcphaCarbMethod.Available).Foods.Single();

        food.CarbohydrateG.ShouldBe(30m);
        food.EnergyKcal.ShouldBe(40m + 120m + 45m + 8m);
    }

    [Fact]
    public void NoMethod_LeavesCarbohydrateAndEnergyNull()
    {
        var (foods, report) = NcphaParser.Parse([Row(1, "а", "a", ("Protein_g", 10m), ("Fat_g", 5m), ("Cho_g", 30m))], NcphaCarbMethod.None);

        foods[0].CarbohydrateG.ShouldBeNull();
        foods[0].EnergyKcal.ShouldBeNull();
        report.WithoutEnergy.ShouldBe(1);
    }

    [Fact]
    public void Alcohol_IsVolumePercentTimesEthanolDensity_AndAddsSevenKcalPerGram()
    {
        var row = Row(1, "в", "Wine", ("Protein_g", 0m), ("Fat_g", 0m), ("Cho_g", 3m), ("Fibre_g", 0m), ("AlcoholVol_pct", 10m));

        var food = NcphaParser.Parse([row], NcphaCarbMethod.Available).Foods.Single();

        food.AlcoholG.ShouldBe(7.89m);
        food.EnergyKcal.ShouldBe(12m + (7.89m * 7m));
    }

    [Fact]
    public void MacronutrientsAddingUpToMoreThan100g_AreFlagged_AsImplausible()
    {
        var bad = Row(1, "а", "Impossible", ("Protein_g", 60m), ("Fat_g", 30m), ("Cho_g", 20m), ("Fibre_g", 0m));
        var fine = Row(2, "б", "Fine", ("Protein_g", 60m), ("Fat_g", 20m), ("Cho_g", 20m), ("Fibre_g", 0m));

        var (foods, report) = NcphaParser.Parse([bad, fine], NcphaCarbMethod.Available);

        foods.Single(f => f.SourceFoodId == "1").IsEnergyFlagged.ShouldBeTrue();
        foods.Single(f => f.SourceFoodId == "2").IsEnergyFlagged.ShouldBeFalse();
        report.EnergyAbove10.ShouldBe(1);
        report.Flagged.ShouldHaveSingleItem().ShouldContain("Impossible");
    }

    [Fact]
    public void Foods_HaveBgAndEnNames_NoSourceEnergy_AndStateFromTheEnglishName()
    {
        var rows = new[]
        {
            Row(30, "сурово", "Beef, raw"),
            Row(20, "варено", "Beef, boiled"),
            Row(10, "друго", "Salt"),
            Row(40, string.Empty, "Egg, fried"),
        };

        var foods = NcphaParser.Parse(rows, NcphaCarbMethod.ByDifference).Foods;

        foods.Select(f => f.SourceFoodId).ShouldBe(["10", "20", "30", "40"]); // ordered by code
        foods.Select(f => f.State).ShouldBe([FoodState.Unknown, FoodState.Cooked, FoodState.Raw, FoodState.Cooked]);
        foods.ShouldAllBe(f => f.SourceEnergyKcal == null && !f.IsDish);
        foods[0].Names.ShouldBe([(Language.Bg, "друго"), (Language.En, "Salt")]);
        foods[3].Names.ShouldBe([(Language.En, "Egg, fried")]);
    }

    // ---------------------------------------------------------------- PDF extractor (synthetic word boxes)

    private const double HeaderYc = 15;

    private static PdfWord W(double x, double yc, string text) => new(x, yc - 5, x + 20, yc + 5, text);

    private static double ColumnX(int column) => 300 + (20 * column);

    private static List<PdfWord> HeaderWords() =>
    [
        W(20, HeaderYc, "OrigGpCd"),
        W(40, HeaderYc, "OrigFdCd"),
        W(80, HeaderYc, "OrigFdNm"),
        W(200, HeaderYc, "EngFdNam"),
        W(ColumnX(0), HeaderYc, "Protein,%"),
    ];

    private static List<PdfWord> FoodA(double yc)
    {
        var words = new List<PdfWord>
        {
            W(20, yc, "5"),
            W(40, yc, "43"),
            W(80, yc - 10, "Боб,"), // a wrapped name line sits above the baseline
            W(80, yc, "сух"),
            W(200, yc - 10, "Beans"),
            W(200, yc, "dried"),
        };
        for (var c = 0; c < NcphaTable.ComponentColumns.Count; c++)
        {
            words.Add(W(ColumnX(c), yc, c == 0 ? "22,5" : (c + 1).ToString(CultureInfo.InvariantCulture)));
        }

        return words;
    }

    private static List<PdfWord> FoodB(double yc) =>
    [
        W(20, yc, "5"),
        W(40, yc, "44"),
        W(80, yc, "Лук"),
        W(200, yc, "Onion"),
        W(ColumnX(0), yc, "1,1"),
        W(ColumnX(29), yc, "n/a"),
    ];

    [Fact]
    public void Extractor_ReadsFoodsFromWordPositions_NamesWrapAboveTheBaseline_ColumnsFromX()
    {
        var page = HeaderWords();
        page.AddRange(FoodA(100));
        page.AddRange(FoodB(130));

        var extraction = NcphaExtractor.Extract([page]);

        extraction.TablePages.ShouldBe(1);
        extraction.Rows.Count.ShouldBe(2);
        var a = extraction.Rows[0];
        a.Code.ShouldBe(43);
        a.Group.ShouldBe(5);
        a.NameBg.ShouldBe("Боб, сух");
        a.NameEn.ShouldBe("Beans dried");
        a["Protein_g"].ShouldBe(22.5m);
        a["Fat_g"].ShouldBe(3m); // column 2
        a["Na_mg"].ShouldBe(10m); // column 9
        a["I_ug"].ShouldBe(37m); // column 36
        a.Values.Count.ShouldBe(37);
    }

    [Fact]
    public void Extractor_AnEmptyCell_IsNull_AndAnUnparsableOneIsNullWithAProblem()
    {
        var page = HeaderWords();
        page.AddRange(FoodA(100));
        page.AddRange(FoodB(130));

        var extraction = NcphaExtractor.Extract([page]);

        var b = extraction.Rows[1];
        b.Code.ShouldBe(44);
        b["Protein_g"].ShouldBe(1.1m);
        b["Fat_g"].ShouldBeNull(); // no word in the column
        b["AlcoholVol_pct"].ShouldBeNull(); // 'n/a' does not parse
        var problem = extraction.Problems.ShouldHaveSingleItem();
        problem.ShouldContain("page 1");
        problem.ShouldContain("food 44");
        problem.ShouldContain("AlcoholVol_pct");
    }

    [Fact]
    public void Extractor_OnlyTheRunOfPagesWithTheHeaderIsTheTable()
    {
        var noise = new List<PdfWord> { W(50, 50, "Cover") };
        var table = HeaderWords();
        table.AddRange(FoodA(100));
        var later = new List<PdfWord> { W(40, 100, "999"), W(300, 100, "7") };

        var extraction = NcphaExtractor.Extract([noise, table, later]);

        extraction.TablePages.ShouldBe(1);
        extraction.Rows.ShouldHaveSingleItem().Code.ShouldBe(43);
    }

    [Fact]
    public void Extractor_NoHeader_Throws() =>
        Should.Throw<InvalidDataException>(() => NcphaExtractor.Extract([[W(50, 50, "Cover")]]));

    [Fact]
    public void Extractor_AWrongNumberOfNumericColumns_Throws()
    {
        var page = HeaderWords();
        page.AddRange([W(20, 100, "5"), W(40, 100, "43"), W(80, 100, "Боб"), W(200, 100, "Beans"), W(ColumnX(0), 100, "1"), W(ColumnX(1), 100, "2")]);

        Should.Throw<InvalidDataException>(() => NcphaExtractor.Extract([page])).Message.ShouldContain("37");
    }

    [Fact]
    public void Extractor_AStrayWordInTheNumericArea_IsReportedNotSilentlyKept()
    {
        var page = HeaderWords();
        page.AddRange(FoodA(100));
        page.Add(W(ColumnX(3), 160, "9,9")); // no food on that line

        var extraction = NcphaExtractor.Extract([page]);

        extraction.Problems.ShouldHaveSingleItem().ShouldContain("stray numeric-area word '9,9'");
        extraction.Rows.ShouldHaveSingleItem()["Mnmk_g"].ShouldBe(5m);
    }

    [Fact]
    public void ParsePages_ReadsWordBoxesFromTheBboxHtml()
    {
        var path = _folder.File("bbox.html");
        File.WriteAllText(
            path,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd\">\n"
            + "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><doc>"
            + "<page width=\"595.0\" height=\"842.0\"><flow><block><line>"
            + "\n        <word xMin=\"10.5\" yMin=\"20.0\" xMax=\"30.5\" yMax=\"30.0\">OrigFdCd</word>"
            + "\n        <word xMin=\"40.0\" yMin=\"20.0\" xMax=\"50.0\" yMax=\"30.0\">Хляб</word>"
            + "</line></block></flow></page>"
            + "<page width=\"595.0\" height=\"842.0\"><flow><block><line>"
            + "\n        <word xMin=\"1.0\" yMin=\"2.0\" xMax=\"3.0\" yMax=\"4.0\">43</word>"
            + "</line></block></flow></page></doc></body></html>",
            new UTF8Encoding(false));

        var pages = NcphaExtractor.ParsePages(path);

        pages.Count.ShouldBe(2);
        pages[0].ShouldBe([new PdfWord(10.5, 20, 30.5, 30, "OrigFdCd"), new PdfWord(40, 20, 50, 30, "Хляб")]);
        pages[1].ShouldHaveSingleItem().Text.ShouldBe("43");
        pages[0][0].Yc.ShouldBe(25);
    }

    private const string WordBox = "xMin=\"1.0\" yMin=\"2.0\" xMax=\"3.0\" yMax=\"4.0\"";

    private List<List<PdfWord>> ParseXml(string body)
    {
        var path = _folder.File("parse-" + Guid.NewGuid().ToString("N") + ".html");
        File.WriteAllText(
            path,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><html xmlns=\"http://www.w3.org/1999/xhtml\"><body><doc>" + body + "</doc></body></html>",
            new UTF8Encoding(false));
        return NcphaExtractor.ParsePages(path);
    }

    [Fact]
    public void ParsePages_CompactAdjacentWords_AreAllRead()
    {
        var pages = ParseXml($"<page><word {WordBox}>a</word><word {WordBox}>b</word><word {WordBox}>c</word></page>");

        pages.ShouldHaveSingleItem().Select(w => w.Text).ShouldBe(["a", "b", "c"]);
    }

    [Fact]
    public void ParsePages_WhitespaceSeparatedWords_GiveTheSameResult()
    {
        var pages = ParseXml($"<page>\n <word {WordBox}>a</word>\n <word {WordBox}>b</word>\n <word {WordBox}>c</word>\n</page>");

        pages.ShouldHaveSingleItem().Select(w => w.Text).ShouldBe(["a", "b", "c"]);
    }

    [Fact]
    public void ParsePages_EmptyWord_GivesEmptyString_AndNextWordIsStillRead()
    {
        var pages = ParseXml($"<page><word {WordBox}/><word {WordBox}>b</word></page>");

        pages.ShouldHaveSingleItem().Select(w => w.Text).ShouldBe(["", "b"]);
    }

    [Fact]
    public void ParsePages_TwoCompactPages_SplitWordsPerPage()
    {
        var pages = ParseXml(
            $"<page><word {WordBox}>a</word><word {WordBox}>b</word></page><page><word {WordBox}>c</word><word {WordBox}>d</word></page>");

        pages.Count.ShouldBe(2);
        pages[0].Select(w => w.Text).ShouldBe(["a", "b"]);
        pages[1].Select(w => w.Text).ShouldBe(["c", "d"]);
    }

    // ---------------------------------------------------------------- validator

    [Fact]
    public void Validator_FlagsDuplicateCodes_NegativeValues_AndImpossibleMacros()
    {
        var rows = new List<NcphaRow>
        {
            Row(1, "а", "a", ("Protein_g", 10m), ("Fat_g", 1m), ("Cho_g", 5m), ("Fibre_g", 1m), ("Na_mg", 1m), ("AddedSugar_g", 0m), ("AlcoholVol_pct", 0m)),
            Row(1, "б", "b", ("Protein_g", 10m), ("Fat_g", 1m), ("Cho_g", 5m), ("Fibre_g", 1m), ("Na_mg", -1m), ("AddedSugar_g", 0m), ("AlcoholVol_pct", 0m)),
            Row(2, "в", "c", ("Protein_g", 70m), ("Fat_g", 30m), ("Cho_g", 10m), ("Fibre_g", 1m), ("Na_mg", 1m), ("AddedSugar_g", 0m), ("AlcoholVol_pct", 0m)),
        };

        var result = NcphaValidator.Validate(rows);

        result.Passed.ShouldBeFalse();
        result.Failures.ShouldContain(f => f.Contains("appears 2 times"));
        result.Failures.ShouldContain(f => f.Contains("is negative"));
        result.Failures.ShouldContain(f => f.Contains("> 100"));
        result.Failures.ShouldContain(f => f.Contains("expected exactly 828"));
    }
}
