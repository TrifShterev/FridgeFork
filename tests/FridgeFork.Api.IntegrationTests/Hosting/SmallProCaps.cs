namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// Pro caps small enough to hit in a test (plans + pricing update: the product's Pro limits are now 9 spins, 49 saves, 19 custom
/// menus and cookbooks and 9 scans a day, so a test of "the cap is enforced" lowers them through configuration instead of
/// making dozens of requests). The limits are read lazily from <c>Limits:*</c> and <c>SnapFridge:*</c>.
/// </summary>
public static class SmallProCaps
{
    public static IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["Limits:Pro:RecipeSpins"] = "5",
        ["Limits:Pro:MenuSpins"] = "5",
        ["Limits:Pro:SavedRecipes"] = "3",
        ["Limits:Pro:SavedMenus"] = "3",
        ["Limits:Pro:CustomMenus"] = "3",
        ["Limits:Pro:Cookbooks"] = "2",
        ["SnapFridge:ProDailyLimit"] = "3",
    };
}
