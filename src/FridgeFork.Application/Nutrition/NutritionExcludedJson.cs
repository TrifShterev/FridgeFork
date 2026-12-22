using System.Text.Json;
using System.Text.Json.Serialization;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The <c>RecipeNutrition.ExcludedJson</c> format: <c>[{"position":3,"productId":"…","reason":"noAmount"}]</c>,
/// required exclusions first (by position), then optional lines (reason <c>optional</c>). At most
/// <see cref="MaxLength"/> characters: when the list is longer, entries are dropped from the end (optional lines first),
/// so the stored list can be shorter than <c>LinesTotal − LinesCalculated</c>, never wrong.
/// </summary>
public static class NutritionExcludedJson
{
    /// <summary>The column size.</summary>
    public const int MaxLength = 2048;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The JSON for <paramref name="result"/>, or null when no line is excluded or optional.</summary>
    public static string? Serialize(NutritionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var entries = result.Excluded.OrderBy(e => e.Position)
            .Concat(result.OptionalExcluded.OrderBy(e => e.Position))
            .ToList();
        while (entries.Count > 0)
        {
            var json = JsonSerializer.Serialize(entries, Options);
            if (json.Length <= MaxLength)
            {
                return json;
            }

            entries.RemoveAt(entries.Count - 1);
        }

        return null;
    }

    /// <summary>Reads a stored value back (an empty list for null, blank or unreadable JSON).</summary>
    public static IReadOnlyList<NutritionExcludedLine> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<NutritionExcludedLine>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
