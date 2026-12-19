using System.Text.Json;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>The <c>RecipeNutrition.ExcludedJson</c> format.</summary>
public sealed class NutritionExcludedJsonTests
{
    private static NutritionResult ResultWith(IReadOnlyList<NutritionExcludedLine> excluded, IReadOnlyList<NutritionExcludedLine> optional) =>
        new(Id(900), 1, new byte[32], NutritionStatus.Low, null, null, null, 4, 0m, 4, 3, false, [], [], excluded, optional, []);

    [Fact]
    public void Serialize_IsNull_WhenNothingIsExcludedOrOptional() =>
        NutritionExcludedJson.Serialize(ResultWith([], [])).ShouldBeNull();

    [Fact]
    public void Serialize_WritesCamelCaseKeys_AndCamelCaseReasons()
    {
        var json = NutritionExcludedJson.Serialize(ResultWith([new NutritionExcludedLine(3, Id(7), NutritionExclusionReason.NoAmount)], []));

        json.ShouldNotBeNull();
        using var doc = JsonDocument.Parse(json);
        var entry = doc.RootElement.EnumerateArray().Single();
        entry.GetProperty("position").GetInt32().ShouldBe(3);
        entry.GetProperty("productId").GetGuid().ShouldBe(Id(7));
        entry.GetProperty("reason").GetString().ShouldBe("noAmount");
    }

    [Fact]
    public void Serialize_PutsRequiredExclusionsFirst_ThenOptionalLines_EachByPosition()
    {
        var json = NutritionExcludedJson.Serialize(ResultWith(
            [new NutritionExcludedLine(5, Id(1), NutritionExclusionReason.NotMapped), new NutritionExcludedLine(2, Id(2), NutritionExclusionReason.NoDensity)],
            [new NutritionExcludedLine(4, Id(3), NutritionExclusionReason.Optional), new NutritionExcludedLine(1, Id(4), NutritionExclusionReason.Optional)]));

        var lines = NutritionExcludedJson.Deserialize(json);

        lines.Select(l => (l.Position, l.Reason)).ShouldBe(
        [
            (2, NutritionExclusionReason.NoDensity),
            (5, NutritionExclusionReason.NotMapped),
            (1, NutritionExclusionReason.Optional),
            (4, NutritionExclusionReason.Optional),
        ]);
    }

    [Fact]
    public void Serialize_StaysWithin2048Characters_DroppingOptionalLinesFirst()
    {
        var required = Enumerable.Range(1, 5).Select(i => new NutritionExcludedLine(i, Id(i), NutritionExclusionReason.NoUnitWeight)).ToList();
        var optional = Enumerable.Range(6, 60).Select(i => new NutritionExcludedLine(i, Id(i), NutritionExclusionReason.Optional)).ToList();

        var json = NutritionExcludedJson.Serialize(ResultWith(required, optional));

        json.ShouldNotBeNull();
        json.Length.ShouldBeLessThanOrEqualTo(NutritionExcludedJson.MaxLength);
        NutritionExcludedJson.MaxLength.ShouldBe(2048);
        var back = NutritionExcludedJson.Deserialize(json);
        back.Take(5).Select(l => l.Position).ShouldBe([1, 2, 3, 4, 5]);
        back.Count.ShouldBeLessThan(65);
        back.Count.ShouldBeGreaterThan(5);
    }

    [Fact]
    public void Serialize_ARequiredListLongerThanTheCap_IsCutFromTheEnd()
    {
        var required = Enumerable.Range(1, 100).Select(i => new NutritionExcludedLine(i, Id(i), NutritionExclusionReason.NoUnitWeight)).ToList();

        var json = NutritionExcludedJson.Serialize(ResultWith(required, []));

        json.ShouldNotBeNull();
        json.Length.ShouldBeLessThanOrEqualTo(2048);
        var back = NutritionExcludedJson.Deserialize(json);
        back.Select(l => l.Position).ShouldBe(Enumerable.Range(1, back.Count));
    }

    [Fact]
    public void Roundtrip_ReadsBackWhatWasWritten()
    {
        var excluded = new[] { new NutritionExcludedLine(2, Id(2), NutritionExclusionReason.FoodEnergyFlagged) };

        NutritionExcludedJson.Deserialize(NutritionExcludedJson.Serialize(ResultWith(excluded, []))).ShouldBe(excluded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"a\":1}")]
    [InlineData("[{\"position\":\"x\"}]")]
    public void Deserialize_NullBlankOrBadJson_IsAnEmptyList(string? json) =>
        NutritionExcludedJson.Deserialize(json).ShouldBeEmpty();

    [Fact]
    public void Json_HasOnlyPositionProductIdAndReason()
    {
        // Guard against the JSON format growing fields.
        var json = NutritionExcludedJson.Serialize(ResultWith([new NutritionExcludedLine(1, Id(1), NutritionExclusionReason.NotMapped)], []));

        using var doc = JsonDocument.Parse(json!);
        doc.RootElement[0].EnumerateObject().Select(p => p.Name).ShouldBe(["position", "productId", "reason"]);
    }
}
