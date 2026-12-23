using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The weight yield factors (cooked edible weight ÷ raw ready-to-cook weight) of the final-weight plan, sections 2.2 and
/// 2.3, transcribed from Bognár (2002) into <c>db/catalogue/cooking-yields.json</c>. Immutable and pure: build it with
/// <see cref="Parse"/> (the file is read by the persistence loader) or from rows.
/// <list type="bullet">
/// <item><b>Ingredient factors</b> per (<see cref="YieldGroup"/>, <see cref="CookingMethod"/>), looked up with
/// <see cref="TryGetIngredientFactor"/>: the exact row, then the group's <see cref="CookingMethod.Cooked"/> row (dry
/// starches, fruit), then its <see cref="CookingMethod.Any"/> row (<see cref="YieldGroup.NoChange"/>).
/// <see cref="YieldGroup.Meal"/> has no rows of its own and is looked up as <see cref="YieldGroup.NoChange"/>.</item>
/// <item><b>Dish factors</b> per <see cref="DishType"/> (baked goods and whole dishes, 20 to 38), looked up with
/// <see cref="TryGetDishFactor"/>.</item>
/// </list>
/// </summary>
public sealed class CookingYieldTable
{
    /// <summary>The only <c>formatVersion</c> <see cref="Parse"/> accepts.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    private readonly Dictionary<(YieldGroup Group, CookingMethod Method), decimal> _ingredient;
    private readonly Dictionary<DishType, decimal> _dish;

    /// <summary>
    /// Builds a table from rows. Throws <see cref="ArgumentException"/> on an undefined enum value, a factor that is not
    /// positive, a duplicate (group, method) or dish type, a dish row for a dish type that is not a dish-method type
    /// (20 to 38), or an ingredient row for <see cref="YieldGroup.Meal"/> (it always factors like
    /// <see cref="YieldGroup.NoChange"/>, so a row of its own would be ignored).
    /// </summary>
    public CookingYieldTable(IEnumerable<IngredientYieldFactor> ingredientFactors, IEnumerable<DishYieldFactor> dishFactors)
    {
        ArgumentNullException.ThrowIfNull(ingredientFactors);
        ArgumentNullException.ThrowIfNull(dishFactors);

        _ingredient = [];
        var ingredientRows = new List<IngredientYieldFactor>();
        foreach (var row in ingredientFactors)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (!Enum.IsDefined(row.Group) || !Enum.IsDefined(row.Method))
            {
                throw new ArgumentException($"Ingredient factor with an undefined group or method: {row.Group}/{row.Method}.", nameof(ingredientFactors));
            }

            if (row.Group == YieldGroup.Meal)
            {
                throw new ArgumentException($"Ingredient factor {row.Group}/{row.Method}: Meal has no factors of its own; it uses NoChange's.", nameof(ingredientFactors));
            }

            CheckFactor(row.Factor, $"{row.Group}/{row.Method}", nameof(ingredientFactors));
            if (!_ingredient.TryAdd((row.Group, row.Method), row.Factor))
            {
                throw new ArgumentException($"Duplicate ingredient factor {row.Group}/{row.Method}.", nameof(ingredientFactors));
            }

            ingredientRows.Add(row);
        }

        _dish = [];
        var dishRows = new List<DishYieldFactor>();
        foreach (var row in dishFactors)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (!IsDishMethod(row.DishType))
            {
                throw new ArgumentException($"Dish factor for {row.DishType}, which is not a dish-method type.", nameof(dishFactors));
            }

            CheckFactor(row.Factor, row.DishType.ToString(), nameof(dishFactors));
            if (!_dish.TryAdd(row.DishType, row.Factor))
            {
                throw new ArgumentException($"Duplicate dish factor {row.DishType}.", nameof(dishFactors));
            }

            dishRows.Add(row);
        }

        IngredientFactors = ingredientRows.AsReadOnly();
        DishFactors = dishRows.AsReadOnly();
        Fingerprint = ComputeFingerprint(ingredientRows, dishRows);
    }

    /// <summary>
    /// A stable hash of the rows (lowercase hex SHA-256), computed once: rows sorted by (group, method) and by dish type,
    /// factors without trailing zeros (1.50 and 1.5 are the same). Input order and the source columns do not count; a
    /// changed, added or removed factor changes it. Part of <see cref="NutritionInputHash"/>, so a new table makes the
    /// results of the recipes it applies to stale.
    /// </summary>
    public string Fingerprint { get; }

    /// <summary>A table without rows: every lookup fails, so no recipe gets an estimate.</summary>
    public static CookingYieldTable Empty { get; } = new([], []);

    /// <summary>Every ingredient row, in input order.</summary>
    public IReadOnlyList<IngredientYieldFactor> IngredientFactors { get; }

    /// <summary>Every dish row, in input order.</summary>
    public IReadOnlyList<DishYieldFactor> DishFactors { get; }

    /// <summary>
    /// Parses the contents of <c>cooking-yields.json</c>: <c>formatVersion</c> (must be <see cref="FormatVersion"/>),
    /// <c>ingredientFactors</c> rows (<c>group</c>, <c>method</c>, <c>factor</c>) and <c>dishFactors</c> rows
    /// (<c>dishType</c>, <c>factor</c>). Enum values are names; the source columns (<c>table</c>, <c>row</c>, <c>n</c>,
    /// <c>nearest</c>) are documentation and ignored. No file I/O. Throws <see cref="FormatException"/> on invalid
    /// content.
    /// </summary>
    public static CookingYieldTable Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        YieldFile? file;
        try
        {
            file = JsonSerializer.Deserialize<YieldFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("cooking-yields.json is not valid: " + ex.Message, ex);
        }

        if (file is null)
        {
            throw new FormatException("cooking-yields.json is empty.");
        }

        if (file.FormatVersion != FormatVersion)
        {
            throw new FormatException($"cooking-yields.json has formatVersion {file.FormatVersion}; expected {FormatVersion}.");
        }

        try
        {
            return new CookingYieldTable(
                (file.IngredientFactors ?? []).Select(r => new IngredientYieldFactor(
                    r.Group ?? throw new FormatException("An ingredient factor has no group."),
                    r.Method ?? throw new FormatException("An ingredient factor has no method."),
                    r.Factor ?? throw new FormatException("An ingredient factor has no factor."))),
                (file.DishFactors ?? []).Select(r => new DishYieldFactor(
                    r.DishType ?? throw new FormatException("A dish factor has no dish type."),
                    r.Factor ?? throw new FormatException("A dish factor has no factor."))));
        }
        catch (ArgumentException ex)
        {
            throw new FormatException("cooking-yields.json is not valid: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// The ingredient factor of <paramref name="group"/> cooked by <paramref name="method"/>: the exact row; else, for a
    /// method other than <see cref="CookingMethod.Any"/>, the group's <see cref="CookingMethod.Cooked"/> row; else the
    /// group's <see cref="CookingMethod.Any"/> row. False when none exists. <see cref="YieldGroup.Meal"/> is looked up exactly as <see cref="YieldGroup.NoChange"/>:
    /// coatings, doughs and polenta baked without added liquid keep their weight (1.00). Meal cooked in water is the
    /// calculator's <see cref="EstimateSkipReason.MealCookedInLiquid"/> rule, not a factor.
    /// </summary>
    public bool TryGetIngredientFactor(YieldGroup group, CookingMethod method, out decimal factor)
    {
        if (group == YieldGroup.Meal)
        {
            group = YieldGroup.NoChange;
        }

        if (_ingredient.TryGetValue((group, method), out factor))
        {
            return true;
        }

        if (method != CookingMethod.Any && _ingredient.TryGetValue((group, CookingMethod.Cooked), out factor))
        {
            return true;
        }

        return _ingredient.TryGetValue((group, CookingMethod.Any), out factor);
    }

    /// <summary>The whole-dish factor of <paramref name="dishType"/>; false when it has none (every non-dish-method type).</summary>
    public bool TryGetDishFactor(DishType dishType, out decimal factor) => _dish.TryGetValue(dishType, out factor);

    /// <summary>True for the ingredient-method dish types (1 to 7, numbered like <see cref="CookingMethod"/>).</summary>
    public static bool IsIngredientMethod(DishType dishType) => (int)dishType is >= 1 and <= 7 && Enum.IsDefined(dishType);

    /// <summary>True for the dish-method dish types (20 to 38: baked goods, whole dishes, no-cook).</summary>
    public static bool IsDishMethod(DishType dishType) => (int)dishType is >= 20 and <= 38 && Enum.IsDefined(dishType);

    /// <summary>True for the liquid dishes that never get an estimate in v1: soup, stew and sauce (plan section 2.3a).</summary>
    public static bool IsLiquidDish(DishType dishType) => dishType is DishType.Soup or DishType.Stew or DishType.Sauce;

    /// <summary>
    /// True for the dry starches that are boiled or soaked before they are eaten: dry beans, lentils and peas, rice,
    /// pasta, egg pasta, barley, buckwheat, millet, quinoa, oats and wheat grain (bulgur, couscous), whose factors include
    /// the water they take up, and <see cref="YieldGroup.Meal"/> (cornmeal, polenta, semolina, grits), which factors like
    /// <see cref="YieldGroup.NoChange"/>. A <see cref="DishType.NoCook"/> recipe with such a line gets no estimate (plan
    /// section 2.5): raw semolina or bulgur in a no-cook dish is soaked or cooked first, so its raw weight × 1.00
    /// understates the dish. Used only for that rule (and the importer's coverage report that mirrors it).
    /// </summary>
    public static bool IsDryStarch(YieldGroup group) => group is YieldGroup.DryBeans or YieldGroup.DryLentils
        or YieldGroup.DryPeas or YieldGroup.Rice or YieldGroup.Pasta or YieldGroup.EggPasta or YieldGroup.Barley
        or YieldGroup.Buckwheat or YieldGroup.Millet or YieldGroup.Quinoa or YieldGroup.Oats or YieldGroup.WheatGrain
        or YieldGroup.Meal;

    private static string ComputeFingerprint(List<IngredientYieldFactor> ingredientRows, List<DishYieldFactor> dishRows)
    {
        var text = new StringBuilder();
        foreach (var row in ingredientRows.OrderBy(r => (int)r.Group).ThenBy(r => (int)r.Method))
        {
            text.Append("I|").Append(row.Group.ToString()).Append('|').Append(row.Method.ToString()).Append('|').Append(Normalized(row.Factor)).Append('\n');
        }

        foreach (var row in dishRows.OrderBy(r => (int)r.DishType))
        {
            text.Append("D|").Append(row.DishType.ToString()).Append('|').Append(Normalized(row.Factor)).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));

        static string Normalized(decimal value) => (value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
    }

    private static void CheckFactor(decimal factor, string what, string paramName)
    {
        if (factor <= 0m)
        {
            throw new ArgumentException($"Factor of {what} must be positive (was {factor}).", paramName);
        }
    }

    private sealed record YieldFile(int FormatVersion, List<IngredientRow>? IngredientFactors, List<DishRow>? DishFactors);

    private sealed record IngredientRow(YieldGroup? Group, CookingMethod? Method, decimal? Factor);

    private sealed record DishRow(DishType? DishType, decimal? Factor);
}

/// <summary>One ingredient row of <see cref="CookingYieldTable"/>.</summary>
/// <param name="Group">The food group.</param>
/// <param name="Method">The cooking method (<see cref="CookingMethod.Cooked"/> = any cooking, <see cref="CookingMethod.Any"/> = cooked or raw).</param>
/// <param name="Factor">Cooked weight ÷ raw weight.</param>
public sealed record IngredientYieldFactor(YieldGroup Group, CookingMethod Method, decimal Factor);

/// <summary>One dish row of <see cref="CookingYieldTable"/>.</summary>
/// <param name="DishType">A dish-method type (20 to 38).</param>
/// <param name="Factor">Finished weight ÷ weight of all ingredients.</param>
public sealed record DishYieldFactor(DishType DishType, decimal Factor);
