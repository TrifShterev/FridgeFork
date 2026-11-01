using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// The local engine: matches the fridge against the in-memory <see cref="CatalogueIndex"/> (no database call).
/// Gates: fewer than 3 known products → hint only; 3–5 → 3 recipes; 6+ → 3 recipes and 3 menus. The gate counts the
/// fridge only: a cooking-time filter (<see cref="SuggestionQuery.CookingTime"/>) or a diet filter
/// (<see cref="SuggestionQuery.Diets"/>) can leave the lists short or empty (still a normal response).
/// Throws <see cref="Common.CatalogueNotReadyException"/> before the index is loaded.
/// </summary>
public sealed class LocalSuggestionEngine(CatalogueIndex index, MatchingEngine matching, MenuBuilder menus) : ISuggestionEngine
{
    public SuggestionSource Source => SuggestionSource.Local;

    public Task<SuggestionsResponse> SuggestAsync(SuggestionQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var data = index.Current;

        var fridge = new HashSet<Guid>();
        var ignored = new List<Guid>();
        foreach (var item in query.Items)
        {
            if (data.Products.ContainsKey(item.ProductId))
            {
                fridge.Add(item.ProductId);
            }
            else if (!ignored.Contains(item.ProductId))
            {
                ignored.Add(item.ProductId);
            }
        }

        var gate = SuggestionRules.GateFor(fridge.Count);
        if (gate == SuggestionGate.Hint)
        {
            return Task.FromResult(new SuggestionsResponse(gate, fridge.Count, Source, [], [], ignored));
        }

        // The cooking-time and diet filters remove candidates before scoring, so recipe picks and menus both respect them.
        var ranked = matching.Rank(data, fridge, query.CookingTime, query.Diets);
        var recipes = matching.PickDiverse(ranked, SuggestionRules.RecipeCount)
            .Select(m => ToCard(m, data, query.Language))
            .ToList();

        var menuCards = gate == SuggestionGate.RecipesAndMenus
            ? menus.Build(ranked, SuggestionRules.MenuCount).Select(m => ToMenuCard(m, data, query.Language)).ToList()
            : [];

        return Task.FromResult(new SuggestionsResponse(gate, fridge.Count, Source, recipes, menuCards, ignored));
    }

    private static RecipeCardDto ToCard(RecipeMatch match, CatalogueData data, Language language)
    {
        var recipe = match.Recipe;
        var served = recipe.ServedLanguage(language);
        return new RecipeCardDto(
            recipe.Id,
            recipe.Slug,
            recipe.TitleIn(served),
            served,
            recipe.Origin,
            recipe.Course,
            recipe.Cuisine,
            recipe.Minutes,
            recipe.Difficulty,
            Math.Round(match.Coverage, 3),
            recipe.Required.Count,
            match.MatchedRequired,
            match.UsedFridge,
            ToMissing(match.MissingRequired, data, served));
    }

    private static MenuCardDto ToMenuCard(Menu menu, CatalogueData data, Language language) => new(
        menu.MenuId,
        menu.Cuisine,
        ToCard(menu.Starter, data, language),
        ToCard(menu.Main, data, language),
        ToCard(menu.Dessert, data, language),
        menu.BorrowedCourses,
        menu.TotalMinutes,
        Math.Round(menu.Coverage, 3),
        ToMissing(menu.Missing, data, language));

    private static List<MissingProductDto> ToMissing(IEnumerable<Guid> productIds, CatalogueData data, Language language) =>
        [.. productIds
            .Where(data.Products.ContainsKey)
            .Select(id => data.Products[id])
            .Select(p => new MissingProductDto(p.Id, p.NameIn(language), p.Category))];
}
