namespace FridgeFork.Domain.Features;

/// <summary>Well-known feature keys for <see cref="FeatureSwitch"/>.</summary>
public static class FeatureKeys
{
    public const string SmartBasket = "smart-basket";

    /// <summary>Nutrition values on recipe pages and cards (nutrition plan section 9).</summary>
    public const string Nutrition = "nutrition";
}

/// <summary>Global on/off switch of a feature. No row means "fall back to configuration".</summary>
public class FeatureSwitch
{
    public string Key { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}

/// <summary>Per-company override of a feature: true = always on, false = always off. No row = follow global.</summary>
public class OrganizationFeatureOverride
{
    public Guid OrganizationId { get; set; }

    public string FeatureKey { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}
