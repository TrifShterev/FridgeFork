using FridgeFork.Application.Vision;
using static FridgeFork.Application.Tests.Vision.VisionAnswers;

namespace FridgeFork.Application.Tests.Vision;

/// <summary>
/// The server side of the vision answer: strict schema first, then the cleaning rules (names, counts, duplicates, the cap of 40).
/// Pure: no model, no network.
/// </summary>
public sealed class FridgeVisionResultValidatorTests
{
    private static ValidatedVision Accept(string json)
    {
        FridgeVisionResultValidator.TryValidate(json, out var result, out var error).ShouldBeTrue(error);
        result.ShouldNotBeNull();
        return result;
    }

    private static void Reject(string json) =>
        FridgeVisionResultValidator.TryValidate(json, out _, out var error).ShouldBeFalse(error);

    // 1. Names: what is dropped ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("500g milk")]
    [InlineData("milk 1l")]
    [InlineData("2%")]
    [InlineData("milk 2%")]
    [InlineData("12/05/2026")]
    [InlineData("milk exp")]
    [InlineData("milk expiry")]
    [InlineData("yoghurt bbd")]
    [InlineData("Milk®")]
    [InlineData("Milk™")]
    [InlineData("milk ©")]
    [InlineData("milk (organic)")]
    [InlineData("a")]
    [InlineData("  ")]
    [InlineData("milk!")]
    public void CleanName_DropsTheName(string raw)
    {
        FridgeVisionResultValidator.CleanName(raw).ShouldBeNull();
    }

    [Fact]
    public void CleanName_SixtyOneCharacters_IsDropped_AndSixtyIsKept()
    {
        var sixty = new string('a', 60);
        var sixtyOne = new string('a', 61);

        FridgeVisionResultValidator.CleanName(sixty).ShouldBe(sixty);
        FridgeVisionResultValidator.CleanName(sixtyOne).ShouldBeNull();
    }

    [Theory]
    [InlineData("Jalapeño", "jalapeño")]
    [InlineData("кисело мляко", "кисело мляко")]
    [InlineData("MILK", "milk")]
    [InlineData("Cherry Tomato", "cherry tomato")]
    [InlineData("cheddar cheese", "cheddar cheese")]
    [InlineData("  Milk   ", "milk")]
    [InlineData("ab", "ab")]
    [InlineData("crème fraîche", "crème fraîche")]
    [InlineData("chef's salad", "chef's salad")]
    public void CleanName_KeepsAndNormalises(string raw, string expected)
    {
        FridgeVisionResultValidator.CleanName(raw).ShouldBe(expected);
    }

    /// <summary>
    /// Decided (orchestrator): the case-based brand heuristic is gone. Only the wording of the name is cleaned, so a
    /// mixed-case word stays and "Arla MILK" becomes "arla milk". Brand text is the model's job (prompt rule 2).
    /// </summary>
    [Fact]
    public void CleanName_ArlaMilk_StaysAsArlaMilk_BecauseTheCaseHeuristicIsGone()
    {
        FridgeVisionResultValidator.CleanName("Arla MILK").ShouldBe("arla milk");
    }

    [Fact]
    public void CleanName_AllCapsItem_IsLowerCasedNotDropped()
    {
        FridgeVisionResultValidator.CleanName("MILK").ShouldBe("milk");
    }

    // 2. Items: dropping inside a valid answer ---------------------------------------------------------------------------

    [Fact]
    public void AnAnswerWithBadNames_KeepsTheGoodItemsOnly()
    {
        var result = Accept(Json("none", Item("milk"), Item("500g eggs"), Item("cheese (aged)"), Item("yoghurt")));

        result.Items.Select(item => item.Name).ShouldBe(["milk", "yoghurt"]);
        result.Dropped.ShouldBe(2);
    }

    [Fact]
    public void MoreThanFortyItems_AreCutToForty()
    {
        var items = Enumerable.Range(0, 45).Select(i => Item($"item{(char)('a' + i / 26)}{(char)('a' + i % 26)}")).ToArray();

        var result = Accept(Json("none", items));

        result.Items.Count.ShouldBe(FridgeVisionResultValidator.MaxItems);
        result.Items.Count.ShouldBe(40);
        result.Items[0].Name.ShouldBe("itemaa");
        result.Items[39].Name.ShouldBe("itembn");
        result.Dropped.ShouldBe(5);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(20, 20)]
    [InlineData(99, 20)]
    public void VisibleCount_IsClampedToZeroTwenty(long raw, int expected)
    {
        var result = Accept(Json("none", Item("milk", visibleCount: raw)));

        result.Items.Single().VisibleCount.ShouldBe(expected);
    }

    [Fact]
    public void Duplicates_AreMerged_TheHighestConfidenceWins_AndTheFirstPositionIsKept()
    {
        var result = Accept(Json(
            "none",
            Item("Milk", confidence: "low"),
            Item("egg"),
            Item("milk", confidence: "high", evidence: "label_readable"),
            Item("MILK", confidence: "medium")));

        result.Items.Count.ShouldBe(2);
        result.Items[0].Name.ShouldBe("milk");
        result.Items[0].Confidence.ShouldBe(DetectionConfidence.High);
        result.Items[0].Evidence.ShouldBe(VisionEvidence.LabelReadable);
        result.Items[1].Name.ShouldBe("egg");
    }

    [Fact]
    public void ItemsWin_NoFoodVisibleWithAnItemLeft_IsKept_AndReportedAsOk()
    {
        var result = Accept(Json("no_food_visible", Item("milk"), Item("egg")));

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Select(item => item.Name).ShouldBe(["milk", "egg"]);
    }

    [Fact]
    public void ItemsWin_NoFoodVisibleWithOnlyDroppedNames_StaysNotFood()
    {
        // Every name is cleaned away, so the cleaned list is empty and the photo is still reported as no food.
        var result = Accept(Json("no_food_visible", Item("500g eggs"), Item("a")));

        result.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        result.Items.ShouldBeEmpty();
    }

    [Fact]
    public void NoFoodVisible_WithAnEmptyList_IsNotFood()
    {
        var result = Accept(Json("no_food_visible"));

        result.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        result.Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("none", ScanImageQuality.Ok)]
    [InlineData("blurry", ScanImageQuality.Blurry)]
    [InlineData("too_dark", ScanImageQuality.TooDark)]
    [InlineData("partly_visible", ScanImageQuality.PartlyVisible)]
    [InlineData("no_food_visible", ScanImageQuality.NotFood)]
    public void PhotoIssue_MapsEachWireCode_OnAnEmptyList(string code, ScanImageQuality expected)
    {
        Accept(Json(code)).ImageQuality.ShouldBe(expected);
    }

    // 3. Schema: the answer is rejected as a whole -----------------------------------------------------------------------

    [Fact]
    public void UnknownCategory_IsRejected()
    {
        Reject("{\"items\":[{\"name\":\"milk\",\"category\":\"meat\",\"confidence\":\"high\",\"evidence\":\"item_visible\",\"visible_count\":1}],\"photo_issue\":\"none\"}");
    }

    [Fact]
    public void UnknownConfidence_IsRejected()
    {
        Reject("{\"items\":[{\"name\":\"milk\",\"category\":\"fruit\",\"confidence\":\"certain\",\"evidence\":\"item_visible\",\"visible_count\":1}],\"photo_issue\":\"none\"}");
    }

    [Fact]
    public void UnknownEvidence_IsRejected()
    {
        Reject("{\"items\":[{\"name\":\"milk\",\"category\":\"fruit\",\"confidence\":\"high\",\"evidence\":\"guessed\",\"visible_count\":1}],\"photo_issue\":\"none\"}");
    }

    [Fact]
    public void UnknownImageQuality_IsRejected()
    {
        Reject("{\"items\":[],\"photo_issue\":\"great\"}");
    }

    [Fact]
    public void MissingField_IsRejected()
    {
        Reject("{\"items\":[{\"name\":\"milk\",\"category\":\"fruit\",\"confidence\":\"high\",\"evidence\":\"item_visible\"}],\"photo_issue\":\"none\"}");
    }

    [Fact]
    public void ExtraField_IsRejected()
    {
        Reject("{\"items\":[{\"name\":\"milk\",\"brand\":\"Arla\",\"category\":\"fruit\",\"confidence\":\"high\",\"evidence\":\"item_visible\",\"visible_count\":1}],\"photo_issue\":\"none\"}");
    }

    [Fact]
    public void ExtraTopLevelField_IsRejected()
    {
        Reject("{\"items\":[],\"photo_issue\":\"none\",\"product_id\":\"123\"}");
    }

    [Fact]
    public void TruncatedJson_IsRejected()
    {
        Reject("{\"items\":[{\"name\":\"mi");
    }

    [Fact]
    public void NotJson_IsRejected()
    {
        Reject("Here is the list: milk, eggs");
    }

    [Fact]
    public void NullJson_IsRejected()
    {
        FridgeVisionResultValidator.TryValidate(null, out _, out _).ShouldBeFalse();
    }

    [Fact]
    public void Truncated_AnswerHelper_IsNotASchemaAnswer()
    {
        // The truncated helper is used by the service tests: the validator itself must refuse it.
        Reject(Truncated().Json);
    }
}
