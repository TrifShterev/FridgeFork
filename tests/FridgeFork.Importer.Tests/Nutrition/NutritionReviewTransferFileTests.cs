using System.Text;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The file of export-/import-nutrition-reviews (recipe review plan section 3.4). No database.</summary>
public sealed class NutritionReviewTransferFileTests
{
    private static readonly DateTime ExportedAt = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime AcceptedAt = new DateTime(2026, 12, 22, 9, 30, 15, DateTimeKind.Utc).AddTicks(1234567);

    private static readonly RecipeReviewTransfer[] Items =
    [
        new("epi:2", RecipeReviewRules.EnergyPerServing | RecipeReviewRules.DominantLine, 3324.5m, AcceptedAt),
        new("epi:10", RecipeReviewRules.EnergyDensity, 0.125m, AcceptedAt),
        new("Epi:3", RecipeReviewRules.DominantLine, 600m, AcceptedAt),
    ];

    private static byte[] Bytes(IReadOnlyList<RecipeReviewTransfer> items) =>
        NutritionReviewTransferFile.Serialize(NutritionReviewTransferFile.Create(items, ExportedAt));

    [Fact]
    public void RoundTrip_KeepsEveryDecision_InOrdinalOrder()
    {
        var read = NutritionReviewTransferFile.Deserialize(Bytes(Items));

        read.ShouldBe([Items[2], Items[1], Items[0]]);
        read.ShouldAllBe(i => i.AcceptedAt.Kind == DateTimeKind.Utc);
    }

    [Fact]
    public void TheFile_IsDeterministic_WhateverTheInputOrder_WithLfAndNoBom_AndNoReviewerId()
    {
        var bytes = Bytes(Items);

        Bytes([.. Items.Reverse()]).ShouldBe(bytes);
        Bytes(NutritionReviewTransferFile.Deserialize(bytes)).ShouldBe(bytes);
        bytes[0].ShouldBe((byte)'{');
        var text = Encoding.UTF8.GetString(bytes);
        text.ShouldNotContain("\r");
        text.ShouldEndWith("\n");
        text.ShouldContain("\"DominantLine\"");
        text.ShouldNotContain("acceptedBy", Case.Insensitive);
    }

    [Fact]
    public void AByteOrderMark_IsAccepted() =>
        NutritionReviewTransferFile.Deserialize([.. Encoding.UTF8.Preamble.ToArray(), .. Bytes(Items)]).Count.ShouldBe(3);

    private static byte[] File(string entry, int version = 1) => Encoding.UTF8.GetBytes(
        $$"""{"header":{"formatVersion":{{version}},"exportedAtUtc":"2026-12-23T10:00:00Z","note":"n","recipes":1},"recipes":[{{entry}}]}""");

    private const string Good = """{"externalId":"epi:1","rules":["DominantLine"],"kcalPerServing":600,"acceptedAt":"2026-12-22T09:00:00Z"}""";

    [Fact]
    public void TheHandWrittenShape_IsReadable() =>
        NutritionReviewTransferFile.Deserialize(File(Good)).ShouldHaveSingleItem().Rules.ShouldBe(RecipeReviewRules.DominantLine);

    [Theory]
    [InlineData("\"Whatever\"")] // unknown name
    [InlineData("\"dominantLine\"")] // names are exact
    [InlineData("\"4\"")] // a number as text
    [InlineData("\"EnergyDensity, DominantLine\"")] // a comma list
    public void AnUnknownRuleName_IsRejected(string rule) =>
        Should.Throw<InvalidDataException>(() => NutritionReviewTransferFile.Deserialize(File(Good.Replace("\"DominantLine\"", rule, StringComparison.Ordinal))));

    [Fact]
    public void ANumericRule_IsRejected() =>
        Should.Throw<JsonException>(() => NutritionReviewTransferFile.Deserialize(File(Good.Replace("\"DominantLine\"", "4", StringComparison.Ordinal))));

    [Theory]
    [InlineData("""{"rules":["DominantLine"],"kcalPerServing":600,"acceptedAt":"2026-12-22T09:00:00Z"}""")]
    [InlineData("""{"externalId":" ","rules":["DominantLine"],"kcalPerServing":600,"acceptedAt":"2026-12-22T09:00:00Z"}""")]
    [InlineData("""{"externalId":"epi:1","kcalPerServing":600,"acceptedAt":"2026-12-22T09:00:00Z"}""")]
    [InlineData("""{"externalId":"epi:1","rules":["DominantLine"],"acceptedAt":"2026-12-22T09:00:00Z"}""")]
    [InlineData("""{"externalId":"epi:1","rules":["DominantLine"],"kcalPerServing":1000000,"acceptedAt":"2026-12-22T09:00:00Z"}""")]
    [InlineData("""{"externalId":"epi:1","rules":["DominantLine"],"kcalPerServing":600}""")]
    [InlineData("null")]
    public void AnIncompleteEntry_RejectsTheWholeFile(string entry) =>
        Should.Throw<InvalidDataException>(() => NutritionReviewTransferFile.Deserialize(File(Good + "," + entry)));

    [Fact]
    public void AnotherFormatVersion_IsRejected() =>
        Should.Throw<InvalidDataException>(() => NutritionReviewTransferFile.Deserialize(File(Good, version: 2)));

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"header\":")]
    public void MalformedJson_IsRejected(string text) =>
        Should.Throw<JsonException>(() => NutritionReviewTransferFile.Deserialize(Encoding.UTF8.GetBytes(text)));

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    public void AFileWithoutHeaderOrRecipes_IsRejected(string text) =>
        Should.Throw<InvalidDataException>(() => NutritionReviewTransferFile.Deserialize(Encoding.UTF8.GetBytes(text)));
}
