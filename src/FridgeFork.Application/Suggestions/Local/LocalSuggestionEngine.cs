using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// The local engine: matches the fridge against the in-memory <see cref="CatalogueIndex"/> (no database call).
/// Gates: fewer than 3 known products → hint only; 3–5 → 3 recipes; 6+ → 3 recipes and 3 menus. The gate counts the
/// fridge only: a cooking-time filter (<see cref="SuggestionQuery.CookingTime"/>) or a diet filter
/// (<see cref="SuggestionQuery.Diets"/>) can leave the lists short or empty (still a normal response).
/// "Spin the fork!" rounds (<see cref="SuggestionQuery.RecipeRound"/>, <see cref="SuggestionQuery.MenuRound"/>) are
/// recomputed from round 0 on every request: deterministic, in memory, no server state.
/// Throws <see cref="Common.CatalogueNotReadyException"/> before the index is loaded. Cards carry the rating badge from
/// the in-memory <see cref="RecipeRatingCache"/> (none when it is not passed).
/// </summary>
public sealed class LocalSuggestionEngine(
    CatalogueIndex index,
    MatchingEngine matching,
    MenuBuilder menus,
    RecipeRatingCache? ratings = null,
    RecipeCommentCountCache? comments = null) : ISuggestionEngine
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
            return Task.FromResult(new SuggestionsResponse(gate, fridge.Count, Source, [], [], ignored, false, false));
        }

        // The cooking-time and diet filters remove candidates before scoring, so recipe picks and menus both respect them.
        var ranked = matching.Rank(data, fridge, query.CookingTime, query.Diets);
        var (recipePicks, hasMoreRecipes) = RecipeRound(ranked, Math.Clamp(query.RecipeRound, 0, SuggestionRules.MaxRound));
        var recipes = recipePicks.Select(m => ToCard(m, data, query.Language, ratings, comments).WithNutrition(m.Recipe, query.WithNutrition)).ToList();

        List<MenuCardDto> menuCards = [];
        var hasMoreMenus = false;
        if (gate == SuggestionGate.RecipesAndMenus)
        {
            var (built, more) = MenuRound(ranked, Math.Clamp(query.MenuRound, 0, SuggestionRules.MaxRound));
            menuCards = [.. built.Select(m => ToMenuCard(m, data, query.Language, ratings, comments, query.WithNutrition))];
            hasMoreMenus = more;
        }

        return Task.FromResult(new SuggestionsResponse(gate, fridge.Count, Source, recipes, menuCards, ignored, hasMoreRecipes, hasMoreMenus));
    }

    /// <summary>
    /// Recipe round <paramref name="round"/>: rounds 0..round are picked in turn, each excluding every recipe picked in
    /// the rounds before it. Round 0 is exactly the plain pick. "More" means round + 1 would pick at least one recipe,
    /// which is the case exactly when an unshown candidate (a ranked recipe that uses the fridge) is left.
    /// </summary>
    private (IReadOnlyList<RecipeMatch> Picks, bool HasMore) RecipeRound(IReadOnlyList<RecipeMatch> ranked, int round)
    {
        var shown = new HashSet<Guid>();
        IReadOnlyList<RecipeMatch> picks = [];
        for (var r = 0; r <= round; r++)
        {
            picks = matching.PickDiverse(ranked, SuggestionRules.RecipeCount, shown);
            if (picks.Count == 0)
            {
                break;
            }

            shown.UnionWith(picks.Select(m => m.Recipe.Id));
        }

        var hasMore = picks.Count > 0 && ranked.Any(m => m.UsesFridge && !shown.Contains(m.Recipe.Id));
        return (picks, hasMore);
    }

    /// <summary>
    /// Menu round <paramref name="round"/>: like <see cref="RecipeRound"/>, each round's menus exclude every recipe
    /// used in the menus of the rounds before it. "More" runs round + 1 and checks it builds at least one menu.
    /// </summary>
    private (IReadOnlyList<Menu> Menus, bool HasMore) MenuRound(IReadOnlyList<RecipeMatch> ranked, int round)
    {
        var used = new HashSet<Guid>();
        IReadOnlyList<Menu> built = [];
        for (var r = 0; r <= round; r++)
        {
            built = menus.Build(ranked, SuggestionRules.MenuCount, used);
            if (built.Count == 0)
            {
                break;
            }

            used.UnionWith(built.SelectMany(m => m.Courses).Select(c => c.Recipe.Id));
        }

        var hasMore = built.Count > 0 && menus.Build(ranked, 1, used).Count > 0;
        return (built, hasMore);
    }

    private static RecipeCardDto ToCard(
        RecipeMatch match,
        CatalogueData data,
        Language language,
        RecipeRatingCache? ratings,
        RecipeCommentCountCache? comments)
    {
        var recipe = match.Recipe;
        var rating = ratings?.Get(recipe.Id) ?? RatingTotals.None;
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
            ToMissing(match.MissingRequired, data, served),
            recipe.DietCodeList,
            comments?.Get(recipe.Id) ?? 0,
            MediaKeys.PublicPathOrNull(recipe.ImageKey),
            RatingMath.Average(rating),
            rating.Count);
    }

    private static MenuCardDto ToMenuCard(
        Menu menu,
        CatalogueData data,
        Language language,
        RecipeRatingCache? ratings,
        RecipeCommentCountCache? comments,
        bool nutrition) => new(
        menu.MenuId,
        menu.Cuisine,
        ToCard(menu.Starter, data, language, ratings, comments).WithNutrition(menu.Starter.Recipe, nutrition),
        ToCard(menu.Main, data, language, ratings, comments).WithNutrition(menu.Main.Recipe, nutrition),
        ToCard(menu.Dessert, data, language, ratings, comments).WithNutrition(menu.Dessert.Recipe, nutrition),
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
