using System.Globalization;
using FridgeFork.Application.Translation;
using FridgeFork.Importer.Mapping;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The outcome of resolving a list of source ids against the mapped catalogue.</summary>
/// <param name="Recipes">Mapped recipes that can be imported, in source id order.</param>
/// <param name="Skipped">Ids that cannot be imported, with the reasons (not in the source, or dropped by the Quality filter).</param>
internal sealed record TargetedResolution(List<MappedRecipe> Recipes, List<(string Id, string Reason)> Skipped);

/// <summary>
/// The targeted import: bring named source recipes through the normal pipeline (classify, translate, load) without
/// going through the pool or the selection, optionally forcing their cuisine. Pure helpers; the verb is in <see cref="PipelineRunner"/>.
/// </summary>
internal static class TargetedImport
{
    /// <summary>Parses ids given as separate tokens and/or separated by commas, spaces or semicolons. Distinct, ordered numerically.</summary>
    public static IReadOnlyList<string> ParseIds(IEnumerable<string>? raw)
    {
        var ids = new SortedSet<int>();
        foreach (var token in (raw ?? []).SelectMany(r => r.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)))
        {
            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                throw new ArgumentException($"'{token}' is not a source recipe id (a whole number).");
            }

            ids.Add(id);
        }

        return ids.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToList();
    }

    /// <summary>The stored vocabulary code of a cuisine given in any case ("nordic", "Nordic"), or null when it is not a known cuisine.</summary>
    public static string? ParseCuisine(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? null
            : ClassificationVocabulary.Cuisine.All.FirstOrDefault(c => string.Equals(c, text.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Keeps the ids that exist in the source and pass the Quality filter (ingredients, steps, usable names); the rest are reported with the reason.</summary>
    public static TargetedResolution Resolve(MappedCatalogue catalogue, IReadOnlyList<string> ids)
    {
        var byId = catalogue.Recipes.ToDictionary(r => r.ExternalId, StringComparer.Ordinal);
        var recipes = new List<MappedRecipe>();
        var skipped = new List<(string, string)>();
        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var recipe))
            {
                skipped.Add((id, "not in the mapped source (missing, or a non-food category)"));
                continue;
            }

            var reasons = ImportFilter.Reasons(recipe, ImportFilterKind.Quality);
            if (reasons.Count > 0)
            {
                skipped.Add((id, string.Join("; ", reasons)));
                continue;
            }

            recipes.Add(recipe);
        }

        return new TargetedResolution(recipes.OrderBy(r => r.SourceId).ToList(), skipped);
    }

    /// <summary>
    /// Appends a classification line with <paramref name="cuisine"/> for every recipe whose staged cuisine differs
    /// (the last line for a key wins, so earlier AI results stay in the file). Recipes with no staged classification are left alone.
    /// </summary>
    public static int ApplyCuisine(Staging staging, IEnumerable<MappedRecipe> recipes, string cuisine)
    {
        var store = staging.ClassifiedRecipes;
        var current = store.LoadAll();
        var changed = recipes
            .Select(r => current.GetValueOrDefault(r.ExternalId))
            .OfType<ClassifiedRecipe>()
            .Where(c => !string.Equals(c.Cuisine, cuisine, StringComparison.Ordinal))
            .Select(c => c with { Cuisine = cuisine })
            .ToList();
        if (changed.Count > 0)
        {
            store.Append(changed);
        }

        return changed.Count;
    }

    /// <summary>Adds the ids to the selection file (append only, keeps the order and the requested count of the existing selection).</summary>
    public static SelectionFile AddToSelection(SelectionFile? existing, IEnumerable<string> ids)
    {
        var keys = existing?.Keys.ToList() ?? [];
        var known = keys.ToHashSet(StringComparer.Ordinal);
        keys.AddRange(ids.Where(known.Add));
        return new SelectionFile(existing?.Count ?? keys.Count, keys);
    }
}
