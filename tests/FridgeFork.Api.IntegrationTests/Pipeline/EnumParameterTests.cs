using System.Reflection;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// <c>EnumParameter.TryParse</c> (internal to FridgeFork.Api, reached by reflection until the API grants the test
/// project <c>InternalsVisibleTo</c>): route and query enums use the camelCase names of the contract, never numbers.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class EnumParameterTests
{
    private static readonly MethodInfo TryParseDefinition =
        typeof(Program).Assembly.GetType("FridgeFork.Api.Http.EnumParameter")!
            .GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static)!;

    private static (bool Ok, TEnum? Value) TryParse<TEnum>(string? raw)
        where TEnum : struct, Enum
    {
        object?[] args = [raw, null];
        var ok = (bool)TryParseDefinition.MakeGenericMethod(typeof(TEnum)).Invoke(null, args)!;
        return (ok, args[1] is null ? null : (TEnum)args[1]!);
    }

    [Theory]
    [InlineData("dairyAndEggs", ProductCategory.DairyAndEggs)]
    [InlineData("vegetables", ProductCategory.Vegetables)]
    [InlineData("meatAndFish", ProductCategory.MeatAndFish)]
    [InlineData("pantry", ProductCategory.Pantry)]
    [InlineData("unclassified", ProductCategory.Unclassified)]
    [InlineData("DairyAndEggs", ProductCategory.DairyAndEggs)]   // the C# name works too
    [InlineData("DAIRYANDEGGS", ProductCategory.DairyAndEggs)]   // case-insensitive for the C# name
    [InlineData("  pantry  ", ProductCategory.Pantry)]            // trimmed
    public void ProductCategory_ParsesTheWireNames(string raw, ProductCategory expected)
    {
        var (ok, value) = TryParse<ProductCategory>(raw);

        ok.ShouldBeTrue();
        value.ShouldBe(expected);
    }

    [Theory]
    [InlineData("draft", TranslationStatus.Draft)]
    [InlineData("source", TranslationStatus.Source)]
    [InlineData("reviewed", TranslationStatus.Reviewed)]
    [InlineData("machine", TranslationStatus.Machine)]
    public void TranslationStatus_ParsesTheWireNames(string raw, TranslationStatus expected) =>
        TryParse<TranslationStatus>(raw).ShouldBe((true, expected));

    [Theory]
    [InlineData("bg", Language.Bg)]
    [InlineData("en", Language.En)]
    [InlineData("fi", Language.Fi)]
    [InlineData("FI", Language.Fi)]
    public void Language_ParsesTheCodes(string raw, Language expected) =>
        TryParse<Language>(raw).ShouldBe((true, expected));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NullOrBlank_IsSuccess_WithNoValue(string? raw)
    {
        var (ok, value) = TryParse<Course>(raw);

        ok.ShouldBeTrue();
        value.ShouldBeNull();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("-1")]
    [InlineData("99")]
    public void Numbers_AreNeverAccepted_EvenWhenTheyAreValidUnderlyingValues(string raw)
    {
        var (ok, value) = TryParse<Course>(raw);

        ok.ShouldBeFalse();
        value.ShouldBeNull();
    }

    [Theory]
    [InlineData("lunch")]
    [InlineData("starter,main")]
    [InlineData("star")]
    [InlineData("starterr")]
    [InlineData("main;drop table")]
    [InlineData("dairy-and-eggs")]
    [InlineData("dairy_and_eggs")]
    public void UnknownNames_AreRejected(string raw) => TryParse<Course>(raw).Ok.ShouldBeFalse();

    [Fact]
    public void ACombinationOfFlagsStyleNames_IsRejected() => TryParse<Course>("Starter | Main").Ok.ShouldBeFalse();

    [Fact]
    public void ParsingNeverThrows_ForHostileInput()
    {
        foreach (var raw in new[] { new string('x', 10_000), "\0", "‮", "ПЪРВО", "💥" })
        {
            Should.NotThrow(() => TryParse<Course>(raw));
            TryParse<Course>(raw).Ok.ShouldBeFalse();
        }
    }
}
