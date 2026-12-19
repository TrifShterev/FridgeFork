using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The Fineli Release 20 reader on a tiny ISO-8859-1 package (';' separated, decimal comma).</summary>
public sealed class FineliParserTests : IDisposable
{
    private readonly TempDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    private void Write(string name, string content) => File.WriteAllText(_folder.File(name), content, Encoding.Latin1);

    private (List<ParsedFood> Foods, ParseReport Report) Parse()
    {
        Write(
            "food.csv",
            "FOODID;FOODNAME;FOODTYPE;PROCESS;EDPORT\n"
            + "100;Jauho;FOOD;DRIE;100\n"
            + "101;Tyhj\u00e4;FOOD;RAW;\n"
            + "102;Kaurapuuro;DISH;BOIL;100\n"
            + "103;Outo;FOOD;IND;98,5\n"
            + "104;Mysteeri;FOOD;XYZ;100\n");
        Write("foodname_EN.csv", "FOODID;FOODNAME;LANG\n100;Wheat flour;EN\n102;Oat porridge;EN\n103;Odd food;EN\n");
        Write("foodname_FI.csv", "FOODID;FOODNAME;LANG\n100;Vehn\u00e4jauho;FI\n102;Kaurapuuro;FI\n101;Tyhj\u00e4;FI\n999;Tuntematon;FI\n");
        Write(
            "component_value.csv",
            "FOODID;EUFDNAME;BESTLOC\n"
            + "100;PROT;10,5\n100;CHOAVL;72\n100;FAT;1,0\n100;FIBC;3,0\n100;SUGAR;1,5\n100;ENERC;1443,5\n100;NACL;10\n"
            + "101;PROT;\n101;FAT;1\n"
            + "102;PROT;3\n102;CHOAVL;10\n102;FAT;2\n102;FIBC;1\n102;ENERC;301\n"
            + "103;PROT;10\n103;CHOAVL;10\n103;FAT;10\n103;ENERC;1000\n"
            + "104;PROT;1\n104;CHOAVL;1\n104;FAT;1\n"
            + "999;PROT;5\n");
        Write(
            "foodaddunit.csv",
            "FOODID;FOODUNIT;MASS\n"
            + "100;DL;55\n100;RKL;10\n100;TL;3,5\n100;KPL_M;60\n100;PORTM;250\n100;KG;1000\n100;L;1030\n100;XYZ;5\n100;KPL_S;\n999;DL;5\n");
        return FineliParser.Parse(_folder.Path);
    }

    [Fact]
    public void Foods_AreReadInIdOrder_WithTheirNames_InIsoLatin1()
    {
        var (foods, report) = Parse();

        foods.Select(f => f.SourceFoodId).ShouldBe(["100", "101", "102", "103", "104"]);
        report.Foods.ShouldBe(5);
        var flour = foods[0];
        flour.Names.ShouldBe([(Language.En, "Wheat flour"), (Language.Fi, "Vehn\u00e4jauho")], ignoreOrder: true);
        foods[1].Names.ShouldBe([(Language.Fi, "Tyhj\u00e4")]);
    }

    [Fact]
    public void DecimalCommas_AreRead_AndEmptyValuesAreNull_NotZero()
    {
        var (foods, _) = Parse();

        var flour = foods[0];
        flour.ProteinG.ShouldBe(10.5m);
        flour.CarbohydrateG.ShouldBe(72m);
        flour.FatG.ShouldBe(1m);
        flour.FibreG.ShouldBe(3m);
        flour.SugarsG.ShouldBe(1.5m);
        flour.AlcoholG.ShouldBeNull();
        var empty = foods[1];
        empty.ProteinG.ShouldBeNull(); // an empty BESTLOC
        empty.CarbohydrateG.ShouldBeNull(); // no row at all
        empty.FatG.ShouldBe(1m);
        empty.SugarsG.ShouldBeNull();
        empty.EnergyKcal.ShouldBeNull(); // protein is unknown, so no partial sum
    }

    [Fact]
    public void Energy_IsRecomputedWithTheEuFactors_AndTheSourceKjIsKeptAsKcal()
    {
        var (foods, _) = Parse();

        var flour = foods[0];
        flour.EnergyKcal.ShouldBe(345m); // 10.5*4 + 72*4 + 1*9 + 3*2
        flour.SourceEnergyKcal!.Value.ShouldBe(345m, 0.01m); // 1443.5 kJ / 4.184
        flour.IsEnergyFlagged.ShouldBeFalse();
        foods[4].SourceEnergyKcal.ShouldBeNull(); // no ENERC
        foods[4].EnergyKcal.ShouldBe(17m);
    }

    [Fact]
    public void SaltComesFromNaclInMilligrams() => Parse().Foods[0].SaltG.ShouldBe(0.01m);

    [Fact]
    public void EnergyAbove10Percent_FlagsTheFood_AndIsReported()
    {
        var (foods, report) = Parse();

        var odd = foods[3];
        odd.EnergyKcal.ShouldBe(170m); // 40 + 40 + 90
        odd.SourceEnergyKcal!.Value.ShouldBe(239.0m, 0.1m);
        odd.IsEnergyFlagged.ShouldBeTrue();
        report.EnergyAbove10.ShouldBe(1);
        report.EnergyAbove5.ShouldBe(1);
        report.Flagged.ShouldHaveSingleItem().ShouldContain("103");
        foods.Count(f => f.IsEnergyFlagged).ShouldBe(1);
    }

    [Fact]
    public void FoodsWithoutEnergy_AreCounted()
    {
        var (_, report) = Parse();

        report.WithoutEnergy.ShouldBe(1); // food 101
    }

    [Fact]
    public void ProcessBecomesState_AndFoodTypeBecomesTheDishFlag()
    {
        var (foods, report) = Parse();

        foods.Select(f => f.State).ShouldBe([FoodState.Raw, FoodState.Raw, FoodState.Cooked, FoodState.Prepared, FoodState.Unknown]);
        foods.Select(f => f.IsDish).ShouldBe([false, false, true, false, false]);
        report.Dishes.ShouldBe(1);
    }

    [Fact]
    public void EdiblePortion_IsReadWithADecimalComma()
    {
        var (foods, _) = Parse();

        foods[0].EdiblePercent.ShouldBe(100m);
        foods[1].EdiblePercent.ShouldBeNull();
        foods[3].EdiblePercent.ShouldBe(98.5m);
    }

    [Fact]
    public void Portions_AreMappedToUnits_AndUnknownOrEmptyOnesAreSkipped()
    {
        var (foods, _) = Parse();

        var portions = foods[0].Portions;
        portions.Select(p => p.Description).ShouldBe(["DL", "RKL", "TL", "KPL_M", "PORTM", "KG", "L"]);
        portions[0].ShouldBe(new ParsedPortion("DL", Unit.Millilitre, 100m, 55m, 100m));
        portions[1].ShouldBe(new ParsedPortion("RKL", Unit.Tablespoon, 1m, 10m, 15m));
        portions[2].ShouldBe(new ParsedPortion("TL", Unit.Teaspoon, 1m, 3.5m, 5m));
        portions[3].ShouldBe(new ParsedPortion("KPL_M", Unit.Piece, 1m, 60m, null));
        portions[4].ShouldBe(new ParsedPortion("PORTM", null, 1m, 250m, null));
        portions[5].ShouldBe(new ParsedPortion("KG", Unit.Kilogram, 1m, 1000m, null));
        portions[6].ShouldBe(new ParsedPortion("L", Unit.Litre, 1m, 1030m, 1000m));
        foods[1].Portions.ShouldBeEmpty();
    }

    [Fact]
    public void TheSource_IsFineliWithItsLicence()
    {
        FineliParser.Source.Code.ShouldBe("fineli");
        FineliParser.Source.Licence.ShouldBe("CC BY 4.0");
        FineliParser.Source.AttributionText.ShouldContain("Fineli");
    }

    [Fact]
    public void AnEmptyFile_Throws()
    {
        Write("food.csv", string.Empty);
        Write("foodname_EN.csv", "FOODID;FOODNAME;LANG\n");
        Write("foodname_FI.csv", "FOODID;FOODNAME;LANG\n");
        Write("component_value.csv", "FOODID;EUFDNAME;BESTLOC\n");
        Write("foodaddunit.csv", "FOODID;FOODUNIT;MASS\n");

        Should.Throw<InvalidDataException>(() => FineliParser.Parse(_folder.Path));
    }
}
