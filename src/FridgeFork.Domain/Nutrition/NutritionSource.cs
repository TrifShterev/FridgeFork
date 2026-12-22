namespace FridgeFork.Domain.Nutrition;

/// <summary>A reference data source (Fineli, НЦОЗА, ...). The attribution shown in the UI comes from here.</summary>
public class NutritionSource
{
    /// <summary>Small identity key (smallint).</summary>
    public short Id { get; set; }

    /// <summary>Stable code: <c>fineli</c>, <c>ncpha</c>, <c>usda-sr</c>, <c>admin</c>, ...</summary>
    public required string Code { get; set; }

    public required string Name { get; set; }

    public string? Licence { get; set; }

    public required string AttributionText { get; set; }

    public string? Url { get; set; }

    public string? ReleaseLabel { get; set; }

    public DateTime ImportedAt { get; set; }
}
