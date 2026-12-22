using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>USDA FoodData Central: portion mapping, the SR Legacy CSV reader, and the streamed Foundation / FNDDS JSON.</summary>
public sealed class UsdaTests : IDisposable
{
    private readonly TempDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    private void Write(string name, string content) => File.WriteAllText(_folder.File(name), content, new UTF8Encoding(false));

    // ---------------------------------------------------------------- portions

    [Fact]
    public void Portion_OneCup_IsTwoHundredFortyMillilitres()
    {
        var p = UsdaPortions.Map("1 cup", 0m, 120m, parseLeadingAmount: true);

        p.ShouldBe(new ParsedPortion("1 cup", Unit.Millilitre, 240m, 120m, 240m));
    }

    [Fact]
    public void Portion_TwoTablespoons_AreTwoTimesFifteenMillilitres()
    {
        var p = UsdaPortions.Map("2 tbsp", 0m, 30m, parseLeadingAmount: true);

        p.ShouldBe(new ParsedPortion("2 tbsp", Unit.Tablespoon, 2m, 30m, 30m));
    }

    [Fact]
    public void Portion_HalfACup_AndAMixedNumber()
    {
        UsdaPortions.Map("1/2 cup", 0m, 60m, parseLeadingAmount: true).ShouldBe(new ParsedPortion("1/2 cup", Unit.Millilitre, 120m, 60m, 120m));
        UsdaPortions.Map("1 1/2 tsp", 0m, 7m, parseLeadingAmount: true).ShouldBe(new ParsedPortion("1 1/2 tsp", Unit.Teaspoon, 1.5m, 7m, 7.5m));
    }

    [Theory]
    [InlineData("1 cup (8 fl oz)")]
    [InlineData("1 cups")]
    [InlineData("1 tablespoon")]
    [InlineData("1 teaspoon")]
    [InlineData("1 tsps")]
    public void Portion_VolumeUnitSpellings_AreRecognised(string text) =>
        UsdaPortions.Map(text, 0m, 10m, parseLeadingAmount: true).ShouldNotBeNull().MillilitreVolume.ShouldNotBeNull();

    [Theory]
    [InlineData("1 serving")]
    [InlineData("1 serving 5 sticks")]
    [InlineData("1 stick")]
    [InlineData("1 drumstick")]
    [InlineData("1 tbsp, heaping")]
    [InlineData("1 fl oz, packed")]
    [InlineData("1 cup leaves, whole")]
    [InlineData("")]
    public void Portion_NotAPlainVolumeOrPiece_IsSkipped(string text) =>
        UsdaPortions.Map(text, 1m, 50m, parseLeadingAmount: text.Length > 0 && char.IsDigit(text[0])).ShouldBeNull();

    [Theory]
    [InlineData("cup, chopped", false)]
    [InlineData("1 cup, packed", true)]
    [InlineData("1 tbsp, packed", true)]
    [InlineData("1 tsp, ground", true)]
    [InlineData("tsp, ground", false)]
    public void Portion_QualifiedVolumeMeasures_AreKept(string text, bool leading)
    {
        var p = UsdaPortions.Map(text, 1m, 50m, parseLeadingAmount: leading).ShouldNotBeNull();
        p.MillilitreVolume.ShouldNotBeNull();
        p.Description.ShouldBe(text);
    }

    [Fact]
    public void Portion_FluidOunce_IsAVolume()
    {
        var p = UsdaPortions.Map("2 fl oz", 0m, 60m, parseLeadingAmount: true).ShouldNotBeNull();
        (p.Unit, p.Amount).ShouldBe((Unit.Millilitre, 59.147m));
        p.MillilitreVolume.ShouldBe(59.147m);
    }

    [Theory]
    [InlineData("1 clove", 1, 3, Unit.Clove)]
    [InlineData("3 cloves", 3, 9, Unit.Clove)]
    [InlineData("1 bulb", 1, 40, Unit.Head)]
    [InlineData("1 head, medium (6\" dia)", 1, 600, Unit.Head)]
    [InlineData("1 slice", 1, 20, Unit.Slice)]
    [InlineData("1 slice, medium", 1, 20, Unit.Slice)]
    [InlineData("1 wedge or slice (1/4 of 6\" dia)", 1, 30, Unit.Slice)]
    [InlineData("1 leaf, large", 1, 3, Unit.Leaf)]
    [InlineData("5 leaves", 5, 2, Unit.Leaf)]
    [InlineData("10 sprigs", 10, 5, Unit.Sprig)]
    [InlineData("1 bunch", 1, 100, Unit.Bunch)]
    [InlineData("1 handful", 1, 30, Unit.Handful)]
    [InlineData("1 fruit (2-3/8\" dia)", 1, 120, Unit.Piece)]
    [InlineData("1 medium (3\" dia)", 1, 150, Unit.Piece)]
    public void Portion_CountableUnits_AreClassified_KeepingTheSourceText(string text, decimal amount, decimal grams, Unit unit)
    {
        var p = UsdaPortions.Map(text, 0m, grams, parseLeadingAmount: true).ShouldNotBeNull();

        (p.Unit, p.Amount, p.GramWeight, p.MillilitreVolume).ShouldBe((unit, amount, grams, (decimal?)null));
        p.Description.ShouldBe(text);
    }

    [Fact]
    public void Portion_ThreeCloves9g_IsThreeGramsPerClove_AndMediumStaysInTheDescription()
    {
        var cloves = UsdaPortions.Map("3 cloves", 0m, 9m, parseLeadingAmount: true).ShouldNotBeNull();
        (cloves.GramWeight / cloves.Amount).ShouldBe(3.0m);
        UsdaPortions.Map("medium (2-1/2\" dia)", 1m, 110m, parseLeadingAmount: false).ShouldNotBeNull().Description.ShouldContain("medium");
        UsdaPortions.Map("head, medium (6\" dia)", 1m, 600m, parseLeadingAmount: false).ShouldNotBeNull().Unit.ShouldBe(Unit.Head);
    }

    [Fact]
    public void Portion_ModifierOnlyForms_UseTheAmountField()
    {
        // SR Legacy: the amount is its own column and the text is "unit, modifier".
        UsdaPortions.Map("cup", 0.5m, 120m, parseLeadingAmount: false).ShouldBe(new ParsedPortion("cup", Unit.Millilitre, 120m, 120m, 120m));
        UsdaPortions.Map("tbsp", 1m, 15m, parseLeadingAmount: false).ShouldBe(new ParsedPortion("tbsp", Unit.Tablespoon, 1m, 15m, 15m));
        UsdaPortions.Map("tsp", 3m, 14m, parseLeadingAmount: false).ShouldBe(new ParsedPortion("tsp", Unit.Teaspoon, 3m, 14m, 15m));
        UsdaPortions.Map("tablespoons", 2m, 30m, parseLeadingAmount: false)!.Unit.ShouldBe(Unit.Tablespoon);
    }

    [Theory]
    [InlineData("1 large")]
    [InlineData("1 medium")]
    [InlineData("1 extra large")]
    [InlineData("1 each")]
    [InlineData("1 egg, large")]
    [InlineData("1 medium (2-1/2\" dia)")]
    public void Portion_Pieces_AreRecognised_WithALeadingAmount(string text)
    {
        var p = UsdaPortions.Map(text, 0m, 50m, parseLeadingAmount: true);

        p.ShouldNotBeNull();
        p.Unit.ShouldBe(Unit.Piece);
        p.Amount.ShouldBe(1m);
        p.MillilitreVolume.ShouldBeNull();
    }

    [Theory]
    [InlineData("egg, large")]
    [InlineData("large")]
    [InlineData("each")]
    public void Portion_Pieces_AreRecognised_WithoutALeadingAmount(string text) =>
        UsdaPortions.Map(text, 1m, 50m, parseLeadingAmount: false)!.Unit.ShouldBe(Unit.Piece);

    [Fact]
    public void Portion_NonsenseValues_AreSkipped()
    {
        UsdaPortions.Map("1 cup", 0m, 0m, parseLeadingAmount: true).ShouldBeNull(); // no weight
        UsdaPortions.Map("0 cup", 0m, 10m, parseLeadingAmount: true).ShouldBeNull(); // no amount
        UsdaPortions.Map("cup", 0m, 10m, parseLeadingAmount: false).ShouldBeNull();
        UsdaPortions.Map("1 cup", 0m, 1_000_000m, parseLeadingAmount: true).ShouldBeNull();
        UsdaPortions.Map(new string('x', 101), 1m, 10m, parseLeadingAmount: false).ShouldBeNull();
    }

    // ---------------------------------------------------------------- SR Legacy CSV

    private void WriteSrPackage(string nutrientEnergyUnit = "KCAL")
    {
        Write(
            "nutrient.csv",
            "id,name,unit_name,nutrient_nbr,rank\n"
            + "1003,Protein,G,203,600\n1004,Total lipid (fat),G,204,800\n1005,\"Carbohydrate, by difference\",G,205,1110\n"
            + $"1008,Energy,{nutrientEnergyUnit},208,300\n1018,Alcohol,G,221,18200\n1079,\"Fiber, total dietary\",G,291,1200\n"
            + "1093,\"Sodium, Na\",MG,307,5800\n2000,Sugars,G,269,1510\n1063,\"Sugars, Total NLEA\",G,269.3,1511\n"
            + "2047,Energy (Atwater General),KCAL,957,280\n2048,Energy (Atwater Specific),KCAL,958,290\n");
        Write("food_category.csv", "id,code,description\n1,0100,\"Dairy and Egg Products\"\n2,2200,\"Meals, Entrees, and Side Dishes\"\n");
        Write("measure_unit.csv", "id,name\n1,cup\n2,tbsp\n3,undetermined\n");
        Write(
            "food.csv",
            "fdc_id,data_type,description,food_category_id,publication_date\n"
            + "100,sr_legacy_food,\"Egg, whole, raw, fresh\",1,2019-04-01\n"
            + "101,sr_legacy_food,\"Soup, tomato \"\"special\"\", prepared\",2,2019-04-01\n"
            + "102,foundation_food,\"Not SR\",1,2019-04-01\n"
            + "103,sr_legacy_food,\"Bread,\n white\",,2019-04-01\n");
        Write(
            "food_nutrient.csv",
            "id,fdc_id,nutrient_id,amount,data_points\n"
            + "1,100,1003,12.6,1\n2,100,1004,9.5,1\n3,100,1005,0.72,1\n4,100,1008,143,1\n5,100,2000,0.37,1\n6,100,1093,142,1\n7,100,1018,,1\n"
            + "8,101,1003,1,1\n9,101,1004,1,1\n10,101,1005,5,1\n11,101,1008,30,1\n"
            + "12,102,1003,99,1\n"
            + "13,103,1003,8,1\n14,103,1004,3,1\n15,103,1005,50,1\n16,103,1008,270,1\n17,103,1079,2,1\n");
        Write(
            "food_portion.csv",
            "id,fdc_id,seq_num,amount,measure_unit_id,portion_description,modifier,gram_weight,data_points,footnote\n"
            + "1,100,1,1,3,,large,50,1,\n"
            + "2,100,2,1,1,,\"chopped\",136,1,\n"
            + "3,100,3,2,2,,,30,1,\n"
            + "4,100,4,1,1,,,243,1,\n"
            + "5,100,5,1,3,,\"egg, large\",50,1,\n"
            + "6,999,1,1,1,,,100,1,\n");
    }

    [Fact]
    public async Task Sr_ReadsQuotedFieldsWithCommasQuotesAndLineBreaks()
    {
        WriteSrPackage();

        var (foods, report) = await UsdaParser.ParseSrAsync(_folder.Path, TestContext.Current.CancellationToken);

        foods.Select(f => f.SourceFoodId).ShouldBe(["100", "101", "103"]); // the foundation_food row is not SR
        foods[0].Names.ShouldBe([(Language.En, "Egg, whole, raw, fresh")]);
        foods[1].Names.ShouldBe([(Language.En, "Soup, tomato \"special\", prepared")]);
        foods[2].Names.Single().Name.ShouldBe("Bread,\n white");
        report.Foods.ShouldBe(3);
    }

    [Fact]
    public async Task Sr_HarmonisesNutrients_ToTheEuDefinitions()
    {
        WriteSrPackage();

        var (foods, report) = await UsdaParser.ParseSrAsync(_folder.Path, TestContext.Current.CancellationToken);

        var egg = foods[0];
        egg.ProteinG.ShouldBe(12.6m);
        egg.FatG.ShouldBe(9.5m);
        egg.CarbohydrateG.ShouldBe(0.72m); // by difference minus a missing fibre (0)
        egg.SugarsG.ShouldBe(0.37m);
        egg.SaltG.ShouldBe(0.355m); // 142 mg Na * 2.5 / 1000
        egg.AlcoholG.ShouldBeNull(); // an empty amount
        egg.SourceEnergyKcal.ShouldBe(143m);
        egg.EnergyKcal.ShouldBe(138.78m); // 50.4 + 2.88 + 85.5
        egg.State.ShouldBe(FoodState.Raw);
        egg.IsDish.ShouldBeFalse();
        var bread = foods[2];
        bread.CarbohydrateG.ShouldBe(48m); // 50 by difference minus 2 fibre
        bread.EnergyKcal.ShouldBe(32m + 192m + 27m + 4m);
        report.EnergyAbove10.ShouldBe(0);
    }

    [Fact]
    public async Task Sr_SoupsAndMealCategories_AreDishes()
    {
        WriteSrPackage();

        var (foods, report) = await UsdaParser.ParseSrAsync(_folder.Path, TestContext.Current.CancellationToken);

        foods[1].IsDish.ShouldBeTrue();
        foods[1].State.ShouldBe(FoodState.Prepared);
        report.Dishes.ShouldBe(1);
    }

    [Fact]
    public async Task Sr_Portions_AreMapped_AndOnlyCleanOnesAreKept()
    {
        WriteSrPackage();

        var (foods, report) = await UsdaParser.ParseSrAsync(_folder.Path, TestContext.Current.CancellationToken);

        var portions = foods[0].Portions;
        portions.Select(p => p.Description).ShouldBe(["large", "cup, chopped", "tbsp", "cup", "egg, large"]);
        portions[0].Unit.ShouldBe(Unit.Piece);
        portions[1].Unit.ShouldBe(Unit.Millilitre); // a qualified cup is kept now
        portions[2].ShouldBe(new ParsedPortion("tbsp", Unit.Tablespoon, 2m, 30m, 30m));
        portions[3].ShouldBe(new ParsedPortion("cup", Unit.Millilitre, 240m, 243m, 240m));
        report.SkippedPortions.ShouldBe(0);
    }

    [Fact]
    public async Task Sr_ANutrientWithTheWrongUnit_Throws()
    {
        WriteSrPackage(nutrientEnergyUnit: "KJ");

        var error = await Should.ThrowAsync<InvalidDataException>(() => UsdaParser.ParseSrAsync(_folder.Path, TestContext.Current.CancellationToken));

        error.Message.ShouldContain("1008");
    }

    // ---------------------------------------------------------------- Foundation and FNDDS JSON (streamed)

    private static string Nutrient(int id, string unit, string amount) =>
        $"{{\"nutrient\":{{\"id\":{id},\"unitName\":\"{unit}\"}},\"amount\":{amount}}}";

    [Fact]
    public async Task Foundation_StreamsTheArrayOfAWrapperObject_AndSkipsOtherClasses()
    {
        var json = "{\"FoundationFoods\":[\n"
            + "{\"foodClass\":\"FinalFood\",\"fdcId\":2000001,\"description\":\"Flour [wheat], white\",\"foodCategory\":{\"description\":\"Cereal Grains and Pasta\"},"
            + $"\"foodNutrients\":[{Nutrient(1003, "g", "10.3")},{Nutrient(1004, "g", "1.0")},{Nutrient(1005, "g", "76.3")},{Nutrient(1079, "g", "2.7")},{Nutrient(1008, "kcal", "364")},{Nutrient(1093, "mg", "2")}],"
            + "\"foodPortions\":[{\"measureUnit\":{\"name\":\"cup\"},\"modifier\":\"\",\"amount\":1,\"gramWeight\":125},{\"measureUnit\":{\"name\":\"undetermined\"},\"modifier\":\"large\",\"amount\":1,\"gramWeight\":50}]},\n"
            + "{\"foodClass\":\"Experimental\",\"fdcId\":2000002,\"description\":\"Skipped\",\"foodNutrients\":[]},\n"
            + $"{{\"foodClass\":\"FinalFood\",\"fdcId\":2000003,\"description\":\"Olive oil\",\"foodNutrients\":[{Nutrient(1004, "g", "100")},{Nutrient(1003, "g", "0")},{Nutrient(1005, "g", "0")}]}}\n"
            + "]}";
        Write("foundation.json", json);

        var (foods, _) = await UsdaParser.ParseFoundationAsync(_folder.File("foundation.json"), TestContext.Current.CancellationToken);

        foods.Select(f => f.SourceFoodId).ShouldBe(["2000001", "2000003"]);
        var flour = foods[0];
        flour.Names.ShouldBe([(Language.En, "Flour [wheat], white")]);
        flour.CarbohydrateG.ShouldBe(73.6m); // 76.3 - 2.7
        flour.SourceEnergyKcal.ShouldBe(364m);
        flour.Portions.Count.ShouldBe(2);
        flour.Portions[0].ShouldBe(new ParsedPortion("cup", Unit.Millilitre, 240m, 125m, 240m));
        foods[1].EnergyKcal.ShouldBe(900m);
    }

    [Fact]
    public async Task Foundation_AFileWithoutAnArray_Throws()
    {
        Write("bad.json", "{\"FoundationFoods\":123}");

        await Should.ThrowAsync<InvalidDataException>(() => UsdaParser.ParseFoundationAsync(_folder.File("bad.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fndds_ParsesTheAmountFromThePortionDescription_AndFlagsMixedDishCategories()
    {
        var json = "{\"SurveyFoods\":[{\"fdcId\":3000001,\"description\":\"Macaroni and cheese\",\"wweiaFoodCategory\":{\"wweiaFoodCategoryDescription\":\"Macaroni and cheese\"},"
            + $"\"foodNutrients\":[{Nutrient(1003, "g", "8")},{Nutrient(1004, "g", "7")},{Nutrient(1005, "g", "20")},{Nutrient(1008, "kcal", "175")}],"
            + "\"foodPortions\":[{\"portionDescription\":\"1 cup\",\"gramWeight\":200},{\"portionDescription\":\"2 tbsp\",\"gramWeight\":30},{\"portionDescription\":\"Quantity not specified\",\"gramWeight\":100}]}]}";
        Write("fndds.json", json);

        var (foods, report) = await UsdaParser.ParseFnddsAsync(_folder.File("fndds.json"), TestContext.Current.CancellationToken);

        var food = foods.ShouldHaveSingleItem();
        food.IsDish.ShouldBeTrue();
        food.Portions.Select(p => (p.Unit, p.Amount)).ShouldBe([(Unit.Millilitre, 240m), (Unit.Tablespoon, 2m)]);
        report.SkippedPortions.ShouldBe(1);
    }

    [Fact]
    public async Task Fndds_AFoodWithNothingAnalysed_IsSkipped()
    {
        Write("empty.json", "{\"SurveyFoods\":[{\"fdcId\":3000009,\"description\":\"Milk, human\",\"foodNutrients\":[]}]}");

        var (foods, report) = await UsdaParser.ParseFnddsAsync(_folder.File("empty.json"), TestContext.Current.CancellationToken);

        foods.ShouldBeEmpty();
        report.SkippedFoods.ShouldBe(1);
    }

    // ---------------------------------------------------------------- BoundedStream

    [Fact]
    public async Task BoundedStream_ExposesOnlyTheFirstNBytes()
    {
        await using var bounded = new BoundedStream(new MemoryStream("0123456789"u8.ToArray()), 4);

        var buffer = new byte[10];
        var read = await bounded.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken);
        var more = await bounded.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken);

        read.ShouldBe(4);
        Encoding.ASCII.GetString(buffer, 0, read).ShouldBe("0123");
        more.ShouldBe(0);
    }

    [Fact]
    public void BoundedStream_SyncReads_AreBoundedToo_AndTheStreamIsReadOnlyAndForwardOnly()
    {
        using var bounded = new BoundedStream(new MemoryStream("abcdefgh"u8.ToArray()), 5);
        var buffer = new byte[3];

        bounded.Read(buffer, 0, 3).ShouldBe(3);
        bounded.Read(buffer, 0, 3).ShouldBe(2); // 5 in total
        bounded.Read(buffer, 0, 3).ShouldBe(0);
        bounded.CanRead.ShouldBeTrue();
        bounded.CanSeek.ShouldBeFalse();
        bounded.CanWrite.ShouldBeFalse();
        Should.Throw<NotSupportedException>(() => bounded.Write(buffer, 0, 1));
        Should.Throw<NotSupportedException>(() => bounded.Seek(0, SeekOrigin.Begin));
        Should.Throw<NotSupportedException>(() => _ = bounded.Length);
    }

    [Fact]
    public void BoundedStream_AnInnerStreamShorterThanTheBound_EndsEarly()
    {
        using var bounded = new BoundedStream(new MemoryStream([1, 2]), 100);
        var buffer = new byte[10];

        bounded.Read(buffer, 0, 10).ShouldBe(2);
        bounded.Read(buffer, 0, 10).ShouldBe(0);
    }
}
