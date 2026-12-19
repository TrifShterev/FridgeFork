using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Kitchen;

/// <summary>Capability checks of the My Kitchen use cases (403 <c>feature-requires-pro</c>, the code SnapMyFridge uses).</summary>
internal static class KitchenAccess
{
    public static void RequireMenus(PlanTierLimits tier) => Require(PlanTierLimits.Includes(tier.CustomMenus), "Custom menus");

    public static void RequireCookbooks(PlanTierLimits tier) => Require(PlanTierLimits.Includes(tier.Cookbooks), "Cookbooks");

    public static void RequirePlanner(PlanTierLimits tier) => Require(PlanTierLimits.Includes(tier.PlannerDaysAhead), "The meal planner");

    private static void Require(bool included, string feature)
    {
        if (!included)
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureRequiresPro, $"{feature} need a Pro or Premium plan.");
        }
    }

    /// <summary>404 unless the user may point an entry at the target (another user's id looks unknown).</summary>
    public static void RequireOwned(KitchenTargets targets, KitchenItemKind kind, Guid targetId)
    {
        if (!targets.Owns(kind, targetId))
        {
            throw new EntityNotFoundException(kind.ToString(), targetId.ToString());
        }
    }

}

/// <summary>
/// Loads what kitchen views need (saved and custom menus, and cards of the caller's own approved recipes that the index
/// does not hold) and builds them, with cards from the in-memory catalogue index. One instance per request.
/// </summary>
public sealed class KitchenViewLoader(
    CatalogueIndex index,
    ISavedItemsStore savedItems,
    IKitchenMenuStore kitchenMenus,
    IOwnRecipeCardReader ownRecipes,
    RecipeRatingCache? ratings = null,
    RecipeCommentCountCache? comments = null,
    IUserFridgeStore? fridge = null,
    NutritionAccess? nutrition = null)
{
    /// <summary>
    /// 404 unless every recipe can be shown as a card: listed in the catalogue index, or the caller's own approved recipe
    /// (public or private; one query for the ids the index lacks). Another user's private recipe looks unknown.
    /// </summary>
    internal async Task RequireAvailableAsync(Guid userId, IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        var data = index.Current;
        var missing = recipeIds.Where(id => !data.RecipesById.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var own = (await ownRecipes.GetApprovedAsync(userId, missing, cancellationToken)).Select(r => r.Id).ToHashSet();
        foreach (var recipeId in missing)
        {
            if (!own.Contains(recipeId))
            {
                throw new EntityNotFoundException("Recipe", recipeId.ToString());
            }
        }
    }

    /// <summary>
    /// Loads the user's visible saved menus and/or custom menus, as the <paramref name="targets"/> need them, and returns a
    /// view builder that also knows the caller's own recipes among the targets and the menus' courses.
    /// </summary>
    internal async Task<KitchenViews> LoadAsync(
        Guid userId,
        Language language,
        IEnumerable<(KitchenItemKind Kind, Guid TargetId)> targets,
        CancellationToken cancellationToken,
        bool matchFridge = true)
    {
        var list = targets.ToList();
        IReadOnlyList<SavedMenuRecord> saved = list.Any(t => t.Kind == KitchenItemKind.SavedMenu)
            ? (await savedItems.ListAsync(userId, cancellationToken)).Menus
            : [];
        IReadOnlyList<KitchenMenuRecord> custom = list.Any(t => t.Kind == KitchenItemKind.KitchenMenu)
            ? (await kitchenMenus.ListAsync(userId, cancellationToken)).Menus
            : [];
        var recipes = list.Where(t => t.Kind == KitchenItemKind.Recipe).Select(t => t.TargetId);
        return await WithAsync(userId, language, saved, custom, recipes, cancellationToken, matchFridge);
    }

    /// <summary>
    /// A view builder over menus the caller already has. Cards for the caller's own approved recipes that the index does
    /// not hold (the menus' courses and <paramref name="recipeIds"/>) are read once here. When there is at least one menu
    /// and <paramref name="matchFridge"/> is true, the items of <paramref name="userId"/>'s <b>active</b> fridge are read
    /// once too, so every menu carries its <c>missing</c> list; otherwise (no menus, a company admin's read-only view of a
    /// member, or no fridge store) <c>missing</c> stays empty.
    /// </summary>
    internal async Task<KitchenViews> WithAsync(
        Guid userId,
        Language language,
        IReadOnlyList<SavedMenuRecord> saved,
        IReadOnlyList<KitchenMenuRecord> custom,
        IEnumerable<Guid>? recipeIds,
        CancellationToken cancellationToken,
        bool matchFridge = true)
    {
        var data = index.Current;
        var ids = (recipeIds ?? [])
            .Concat(saved.SelectMany(KitchenViews.RecipeIds))
            .Concat(custom.SelectMany(m => m.Items.Select(i => i.RecipeId)));
        var own = await OwnRecipeCards.LoadAsync(ownRecipes, userId, ids, data, language, cancellationToken);
        IReadOnlySet<Guid>? fridgeProducts = null;
        if (matchFridge && fridge is not null && (saved.Count > 0 || custom.Count > 0))
        {
            fridgeProducts = (await fridge.ListAsync(userId, cancellationToken)).Select(i => i.ProductId).ToHashSet();
        }

        var withNutrition = nutrition is not null && await nutrition.IsShownAsync(cancellationToken);
        return new KitchenViews(data, language, saved, custom, own, ratings, comments, fridgeProducts) { WithNutrition = withNutrition };
    }
}

/// <summary>Builds kitchen DTOs for one request: recipe cards in the request language, menus and resolved targets.</summary>
internal sealed class KitchenViews
{
    private static readonly Course[] GeneratedCourses = [Course.Starter, Course.Main, Course.Dessert];

    private readonly Dictionary<Guid, RecipeCardDto?> _cards = [];
    private readonly IReadOnlyDictionary<Guid, RecipeCardDto> _ownCards;
    private readonly RecipeRatingCache? _ratings;
    private readonly RecipeCommentCountCache? _comments;
    private readonly IReadOnlySet<Guid>? _fridge;

    public KitchenViews(
        CatalogueData data,
        Language language,
        IReadOnlyList<SavedMenuRecord> savedMenus,
        IReadOnlyList<KitchenMenuRecord> customMenus,
        IReadOnlyDictionary<Guid, RecipeCardDto>? ownCards = null,
        RecipeRatingCache? ratings = null,
        RecipeCommentCountCache? comments = null,
        IReadOnlySet<Guid>? fridge = null)
    {
        _ratings = ratings;
        _comments = comments;
        _fridge = fridge;
        _ownCards = ownCards ?? new Dictionary<Guid, RecipeCardDto>();
        Data = data;
        Language = language;
        SavedMenus = savedMenus;
        CustomMenus = customMenus;
        SavedById = savedMenus.GroupBy(m => m.MenuId).ToDictionary(g => g.Key, g => g.First());
        CustomById = customMenus.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>The <c>nutrition</c> feature is on for the caller: index cards carry the nutrition badge.</summary>
    public bool WithNutrition { get; init; }

    public CatalogueData Data { get; }

    public Language Language { get; }

    public IReadOnlyList<SavedMenuRecord> SavedMenus { get; }

    public IReadOnlyList<KitchenMenuRecord> CustomMenus { get; }

    public IReadOnlyDictionary<Guid, SavedMenuRecord> SavedById { get; }

    public IReadOnlyDictionary<Guid, KitchenMenuRecord> CustomById { get; }

    /// <summary>
    /// The recipe's card in the request language: from the catalogue index, else the caller's own approved recipe loaded
    /// with the view; null when neither (not listed, or another user's private recipe).
    /// </summary>
    public RecipeCardDto? Card(Guid recipeId)
    {
        if (!_cards.TryGetValue(recipeId, out var card))
        {
            card = Data.RecipesById.TryGetValue(recipeId, out var recipe)
                ? RecipeCards.Plain(recipe, Language, _ratings, _comments, WithNutrition)
                : _ownCards.GetValueOrDefault(recipeId);
            _cards[recipeId] = card;
        }

        return card;
    }

    /// <summary>The recipe ids of a saved menu, in course order.</summary>
    public static IReadOnlyList<Guid> RecipeIds(SavedMenuRecord menu) => [menu.StarterId, menu.MainId, menu.DessertId];

    public KitchenMenuDto Menu(SavedMenuRecord menu)
    {
        var ids = RecipeIds(menu);
        var items = new List<KitchenMenuItemDto>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            items.Add(new KitchenMenuItemDto(GeneratedCourses[i], ids[i], Card(ids[i])));
        }

        var savedAt = Utc.From(menu.SavedAt);
        return new KitchenMenuDto(
            menu.MenuId,
            KitchenMenuKind.Generated,
            menu.Name,
            menu.Theme,
            items,
            items.Sum(i => i.Recipe?.Minutes ?? 0),
            items.All(i => i.Recipe is not null),
            savedAt,
            savedAt,
            MissingFor(ids));
    }

    /// <summary>
    /// What the recipes need that the active fridge lacks (<see cref="RecipeCards.MissingFor"/>); empty when the view was
    /// built without the fridge.
    /// </summary>
    public IReadOnlyList<MissingProductDto> MissingFor(IEnumerable<Guid> recipeIds) =>
        _fridge is null ? [] : RecipeCards.MissingFor(recipeIds, Data, _fridge, Language);

    public KitchenMenuDto Menu(KitchenMenuRecord menu)
    {
        var items = menu.Items
            .OrderBy(i => i.Position)
            .Select(i => new KitchenMenuItemDto(i.Course, i.RecipeId, Card(i.RecipeId)))
            .ToList();
        return new KitchenMenuDto(
            menu.Id,
            KitchenMenuKind.Custom,
            menu.Name,
            null,
            items,
            items.Sum(i => i.Recipe?.Minutes ?? 0),
            items.Count > 0 && items.All(i => i.Recipe is not null),
            Utc.From(menu.CreatedAt),
            Utc.From(menu.UpdatedAt),
            MissingFor(items.Select(i => i.RecipeId)));
    }

    /// <summary>Saved and custom menus together, newest first (then by id).</summary>
    public List<KitchenMenuDto> AllMenus() =>
        [.. SavedMenus.Select(Menu).Concat(CustomMenus.Select(Menu)).OrderByDescending(m => m.CreatedAt).ThenBy(m => m.Id)];

    /// <summary>Resolves an entry target; never drops it (unavailable targets come back with <c>isAvailable</c> false).</summary>
    public KitchenTargetDto Target(KitchenItemKind kind, Guid targetId)
    {
        var wireKind = kind.ToTargetKind();
        switch (kind)
        {
            case KitchenItemKind.Recipe:
                var card = Card(targetId);
                return new KitchenTargetDto(wireKind, targetId, card is not null, card, null);
            case KitchenItemKind.SavedMenu when SavedById.TryGetValue(targetId, out var saved):
                return new KitchenTargetDto(wireKind, targetId, true, null, Menu(saved));
            case KitchenItemKind.KitchenMenu when CustomById.TryGetValue(targetId, out var custom):
                return new KitchenTargetDto(wireKind, targetId, true, null, Menu(custom));
            default:
                return new KitchenTargetDto(wireKind, targetId, false, null, null);
        }
    }

    public CookbookSummaryDto Summary(CookbookRecord cookbook)
    {
        var covers = Covers(cookbook, CookbookSummaryDto.MaxCoverImages);
        return new CookbookSummaryDto(
            cookbook.Id,
            cookbook.Name,
            cookbook.Description,
            cookbook.Entries.Count,
            covers.Count > 0 ? covers[0] : null,
            covers,
            Utc.From(cookbook.CreatedAt),
            Utc.From(cookbook.UpdatedAt));
    }

    public CookbookDto Detail(CookbookRecord cookbook) => new(
        cookbook.Id,
        cookbook.Name,
        cookbook.Description,
        [.. cookbook.Entries.OrderBy(e => e.Position).Select(e => Target(e.Kind, e.TargetId))],
        Utc.From(cookbook.CreatedAt),
        Utc.From(cookbook.UpdatedAt));

    /// <summary>The recipes a target stands for (menus expanded), or null when it is not available.</summary>
    public IReadOnlyList<Guid>? RecipesOf(KitchenItemKind kind, Guid targetId) => kind switch
    {
        KitchenItemKind.Recipe => [targetId],
        KitchenItemKind.SavedMenu when SavedById.TryGetValue(targetId, out var saved) => RecipeIds(saved),
        KitchenItemKind.KitchenMenu when CustomById.TryGetValue(targetId, out var custom) =>
            [.. custom.Items.OrderBy(i => i.Position).Select(i => i.RecipeId)],
        _ => null,
    };

    /// <summary>
    /// The photos of the cookbook's first available recipes, in entry order (a menu entry contributes its recipes in course
    /// order), distinct, at most <paramref name="max"/>.
    /// </summary>
    private List<string> Covers(CookbookRecord cookbook, int max)
    {
        var covers = new List<string>(max);
        foreach (var entry in cookbook.Entries.OrderBy(e => e.Position))
        {
            if (RecipesOf(entry.Kind, entry.TargetId) is not { } recipeIds)
            {
                continue;
            }

            foreach (var recipeId in recipeIds)
            {
                if (Card(recipeId)?.ImageUrl is { } url && !covers.Contains(url, StringComparer.Ordinal))
                {
                    covers.Add(url);
                    if (covers.Count == max)
                    {
                        return covers;
                    }
                }
            }
        }

        return covers;
    }
}
