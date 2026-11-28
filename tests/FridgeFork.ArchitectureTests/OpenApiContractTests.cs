using System.Text.Json;

namespace FridgeFork.ArchitectureTests;

/// <summary>Checks on the committed API contract, <c>openapi/v1.json</c>.</summary>
public sealed class OpenApiContractTests
{
    private static JsonElement Schema(string name)
    {
        var path = Path.Combine(Layers.RepoRoot, "openapi", "v1.json");
        File.Exists(path).ShouldBeTrue($"Contract not found: {path}");

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name).Clone();
    }

    [Fact]
    public void RecipeDetailDto_Diets_IsARequiredArrayOfDietCode()
    {
        var schema = Schema("RecipeDetailDto");

        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ShouldContain("diets");

        var diets = schema.GetProperty("properties").GetProperty("diets");
        diets.GetProperty("type").GetString().ShouldBe("array");
        diets.GetProperty("items").GetProperty("$ref").GetString().ShouldBe("#/components/schemas/DietCode");
    }

    [Fact]
    public void RecipeDetailDto_Diets_IsNotNullable()
    {
        var diets = Schema("RecipeDetailDto").GetProperty("properties").GetProperty("diets");

        // A plain "type": "array" (not ["null","array"]) and no oneOf/anyOf with a null branch.
        diets.GetProperty("type").ValueKind.ShouldBe(JsonValueKind.String);
        diets.TryGetProperty("oneOf", out _).ShouldBeFalse();
        diets.TryGetProperty("anyOf", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("AddShoppingListItemsResponse")]
    [InlineData("MealPlanShoppingListResponse")]
    public void PantryStaplesAdded_IsOptional_AndAnArrayOfPantryStapleAddedDto(string schemaName)
    {
        var schema = Schema(schemaName);

        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ShouldNotContain("pantryStaplesAdded");
        var field = schema.GetProperty("properties").GetProperty("pantryStaplesAdded");
        field.GetProperty("items").GetProperty("$ref").GetString().ShouldBe("#/components/schemas/PantryStapleAddedDto");
    }

    [Fact]
    public void PantryStapleAddedDto_RequiresProductIdAndName()
    {
        var schema = Schema("PantryStapleAddedDto");

        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ShouldBe(["productId", "name"], ignoreOrder: true);
    }

    [Fact]
    public void DietCode_ListsEverySingleDiet_InDietCodesAllOrder()
    {
        var schema = Schema("DietCode");

        schema.GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .ShouldBe(FridgeFork.Application.Common.DietCodes.All);
    }
}
