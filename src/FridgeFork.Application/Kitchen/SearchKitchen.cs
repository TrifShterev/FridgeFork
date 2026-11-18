using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Kitchen;

/// <summary>
/// Use case: search My Kitchen. Any signed-in user. In memory (rule 6): the caller's own rows are read once (ids of saved
/// and own recipes, saved and custom menus, cookbooks) and matched with <see cref="TextFolding"/> (accent- and
/// case-insensitive; every word of <c>q</c> must appear) against recipe titles in the served language
/// (<see cref="CatalogueData.RecipeTextIn"/>, as catalogue search does), menu names, themes and their recipes' titles,
/// and cookbook names and descriptions. Each group is capped at <see cref="KitchenRules.MaxSearchHits"/>.
/// <list type="bullet">
/// <item>Recipes: visible saved recipes and the caller's own recipes that are listed, plus the caller's own approved
/// private recipes (their titles read in one query with <see cref="KitchenViewLoader"/>); by folded title, then id.</item>
/// <item>Menus: visible saved and custom menus; name (or theme) matches first, then newest.</item>
/// <item>Cookbooks: visible cookbooks; name matches first, then most recently updated.</item>
/// </list>
/// </summary>
public sealed class SearchKitchenHandler(
    IKitchenTargetReader targetReader,
    ISavedItemsStore savedItems,
    IKitchenMenuStore kitchenMenus,
    ICookbookStore cookbooks,
    KitchenViewLoader views,
    SavedItemsPlanSync planSync)
{
    public async Task<KitchenSearchResponse> HandleAsync(KitchenSearchQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        var words = TextFolding.Fold(query.Q).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Wants(KitchenSearchKind kind) => query.Kind is null || query.Kind == kind;
        bool Matches(string folded) => words.Length > 0 && words.All(w => folded.Contains(w, StringComparison.Ordinal));

        var wantsMenus = Wants(KitchenSearchKind.Menus);
        var wantsCookbooks = Wants(KitchenSearchKind.Cookbooks);
        IReadOnlyList<SavedMenuRecord> saved = wantsMenus || wantsCookbooks
            ? (await savedItems.ListAsync(userId, cancellationToken)).Menus
            : [];
        IReadOnlyList<KitchenMenuRecord> custom = wantsMenus || wantsCookbooks
            ? (await kitchenMenus.ListAsync(userId, cancellationToken)).Menus
            : [];
        List<Guid> recipeIds = [];
        if (Wants(KitchenSearchKind.Recipes))
        {
            var targets = await targetReader.ReadAsync(userId, cancellationToken);
            recipeIds = [.. targets.SavedRecipeIds.Concat(targets.AuthoredRecipeIds).Distinct()];
        }

        var view = await views.WithAsync(userId, language, saved, custom, recipeIds, cancellationToken);
        var text = view.Data.RecipeTextIn(language);
        string TitleOf(Guid recipeId) => text.For(recipeId)?.Title ?? TextFolding.Fold(view.Card(recipeId)?.Title);

        List<RecipeCardDto> recipes = [];
        if (recipeIds.Count > 0)
        {
            recipes =
            [
                .. recipeIds
                    .Where(id => view.Card(id) is not null)
                    .Select(id => (Id: id, Title: TitleOf(id)))
                    .Where(r => Matches(r.Title))
                    .OrderBy(r => r.Title, StringComparer.Ordinal)
                    .ThenBy(r => r.Id)
                    .Take(KitchenRules.MaxSearchHits)
                    .Select(r => view.Card(r.Id)!),
            ];
        }

        List<KitchenMenuDto> menus = [];
        if (wantsMenus)
        {
            var hits = new List<(KitchenMenuDto Menu, bool InName)>();
            foreach (var menu in saved)
            {
                var label = TextFolding.Fold($"{menu.Name} {menu.Theme}");
                var all = $"{label} {string.Join(' ', KitchenViews.RecipeIds(menu).Select(TitleOf))}";
                if (Matches(all))
                {
                    hits.Add((view.Menu(menu), Matches(label)));
                }
            }

            foreach (var menu in custom)
            {
                var label = TextFolding.Fold(menu.Name);
                var all = $"{label} {string.Join(' ', menu.Items.Select(i => TitleOf(i.RecipeId)))}";
                if (Matches(all))
                {
                    hits.Add((view.Menu(menu), Matches(label)));
                }
            }

            menus =
            [
                .. hits
                    .OrderByDescending(h => h.InName)
                    .ThenByDescending(h => h.Menu.CreatedAt)
                    .ThenBy(h => h.Menu.Id)
                    .Take(KitchenRules.MaxSearchHits)
                    .Select(h => h.Menu),
            ];
        }

        List<CookbookSummaryDto> books = [];
        if (wantsCookbooks)
        {
            var list = await cookbooks.ListAsync(userId, cancellationToken);
            books =
            [
                .. list.Cookbooks
                    .Select(c => (Cookbook: c, Name: TextFolding.Fold(c.Name), Description: TextFolding.Fold(c.Description)))
                    .Where(c => Matches($"{c.Name} {c.Description}"))
                    .OrderByDescending(c => Matches(c.Name))
                    .ThenByDescending(c => c.Cookbook.UpdatedAt)
                    .ThenBy(c => c.Cookbook.Id)
                    .Take(KitchenRules.MaxSearchHits)
                    .Select(c => view.Summary(c.Cookbook)),
            ];
        }

        return new KitchenSearchResponse(recipes, menus, books);
    }
}
