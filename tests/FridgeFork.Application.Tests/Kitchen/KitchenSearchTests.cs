using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Kitchen;

/// <summary>
/// My Kitchen search (<see cref="SearchKitchenHandler"/>): accent- and case-insensitive matching over the served language's
/// titles, names, themes and cookbook text; a menu is found through its recipes' titles; name matches rank first; each
/// group is capped at 50; the <c>kind</c> filter narrows the groups; a guest gets 401.
/// </summary>
public sealed class KitchenSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IReadOnlyList<CatalogueRecipeTextRow> Titles(string bg, string en, string fi) =>
    [
        new(Language.Bg, bg, TranslationStatus.Source),
        new(Language.En, en, TranslationStatus.Reviewed),
        new(Language.Fi, fi, TranslationStatus.Reviewed),
    ];

    private sealed class Rig
    {
        public required FakeSavedStore Saved { get; init; }

        public required FakeKitchenMenus Menus { get; init; }

        public required FakeCookbooks Books { get; init; }

        public required FakeTargets Targets { get; init; }

        public required SearchKitchenHandler Handler { get; init; }
    }

    private static Rig Build(TestCatalogue catalogue, TestCaller caller, FakeTargets? targets = null)
    {
        var index = catalogue.Index();
        var saved = new FakeSavedStore();
        var menus = new FakeKitchenMenus();
        var books = new FakeCookbooks();
        var reader = targets ?? new FakeTargets();
        var planSync = new SavedItemsPlanSync(saved, caller, new FixedUtcClock(Now));
        var handler = new SearchKitchenHandler(
            reader, saved, menus, books, new KitchenViewLoader(index, saved, menus, new FakeOwnRecipeCards()), planSync);
        return new Rig { Saved = saved, Menus = menus, Books = books, Targets = reader, Handler = handler };
    }

    /// <summary>Saves a recipe for the caller: the saved-items list and the target reader the search reads both see it.</summary>
    private static void Save(Rig rig, string key)
    {
        rig.Saved.Recipes.Add(new SavedRecipeRecord(R(key), DateTime.UtcNow));
        rig.Targets.Set(saved: rig.Saved.Recipes.Select(r => r.RecipeId));
    }

    private static KitchenMenuRecord CustomMenu(string name, DateTime createdAt, params Guid[] recipes) => new(
        Guid.CreateVersion7(),
        name,
        createdAt,
        createdAt,
        [.. recipes.Select((r, i) => new KitchenMenuItemRecord(i, r, Course.Main))]);

    private static CookbookRecord Cookbook(string name, string? description = null, DateTime? updated = null) => new(
        Guid.CreateVersion7(),
        name,
        description,
        DateTime.UtcNow,
        updated ?? DateTime.UtcNow,
        []);

    private static Task<KitchenSearchResponse> Search(Rig rig, string q, Language language = Language.En, KitchenSearchKind? kind = null) =>
        rig.Handler.HandleAsync(new KitchenSearchQuery(q, kind), language, Token);

    [Fact]
    public async Task AccentsAreFolded_BothWays()
    {
        var catalogue = new TestCatalogue().Recipe(
            "creme", Course.Dessert, "fr", ["cream"], translations: Titles("Крем брюле", "Crème brûlée", "Creme brulee"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        Save(rig, "creme");

        var plain = await Search(rig, "creme brulee");
        var accented = await Search(rig, "CRÈME BRÛLÉE");

        plain.Recipes.Select(r => r.RecipeId).ShouldBe([R("creme")]);
        accented.Recipes.Select(r => r.RecipeId).ShouldBe([R("creme")]);
    }

    [Fact]
    public async Task Cyrillic_MatchesTheServedLanguageTitle()
    {
        var catalogue = new TestCatalogue().Recipe(
            "borsch", Course.Starter, "ua", ["beet"], translations: Titles("Борш", "Borscht", "Borssi"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        Save(rig, "borsch");

        (await Search(rig, "борш", Language.Bg)).Recipes.Select(r => r.Title).ShouldBe(["Борш"]);
        (await Search(rig, "борш", Language.En)).Recipes.ShouldBeEmpty("the Bulgarian title is not searched in English");
        (await Search(rig, "borscht", Language.En)).Recipes.Select(r => r.Title).ShouldBe(["Borscht"]);
    }

    [Fact]
    public async Task EveryWordOfTheQueryMustAppear()
    {
        var catalogue = new TestCatalogue()
            .Recipe("a", Course.Main, "x", ["p"], translations: Titles("а", "Tomato soup", "t"))
            .Recipe("b", Course.Main, "x", ["p"], translations: Titles("б", "Tomato pasta", "t"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        Save(rig, "a");
        Save(rig, "b");

        var response = await Search(rig, "tomato soup");

        response.Recipes.Select(r => r.RecipeId).ShouldBe([R("a")]);
    }

    [Fact]
    public async Task AMenuIsFoundThroughTheTitleOfItsRecipe()
    {
        var catalogue = new TestCatalogue()
            .Recipe("shakshuka", Course.Main, "me", ["egg"], translations: Titles("Шакшука", "Shakshuka", "Shakshuka"))
            .Recipe("hummus", Course.Starter, "me", ["chickpea"], translations: Titles("Хумус", "Hummus", "Hummus"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        var custom = CustomMenu("Weeknight", DateTime.UtcNow, R("shakshuka"), R("hummus"));
        rig.Menus.Menus.Add(custom);

        var response = await Search(rig, "shakshuka", kind: KitchenSearchKind.Menus);

        response.Menus.Select(m => m.Id).ShouldBe([custom.Id]);
        response.Menus[0].Name.ShouldBe("Weeknight");
    }

    [Fact]
    public async Task SavedMenuIsFoundThroughItsThemeAndItsRecipes()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "x", ["p"], translations: Titles("с", "Soup of the day", "k"))
            .Recipe("m", Course.Main, "x", ["p"], translations: Titles("м", "Roast", "p"))
            .Recipe("d", Course.Dessert, "x", ["p"], translations: Titles("д", "Cake", "k"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        rig.Saved.Menus.Add(new SavedMenuRecord(MenuKeyOf("one"), R("s"), R("m"), R("d"), "italian", DateTime.UtcNow));

        (await Search(rig, "italian", kind: KitchenSearchKind.Menus)).Menus.Count.ShouldBe(1);
        (await Search(rig, "soup", kind: KitchenSearchKind.Menus)).Menus.Count.ShouldBe(1);
        (await Search(rig, "pastry", kind: KitchenSearchKind.Menus)).Menus.ShouldBeEmpty();
    }

    [Fact]
    public async Task NameMatches_RankBeforeTitleOnlyMatches_EvenWhenNewer()
    {
        var catalogue = new TestCatalogue()
            .Recipe("soup", Course.Starter, "x", ["p"], translations: Titles("с", "Tomato soup", "t"))
            .Recipe("pasta", Course.Main, "x", ["p"], translations: Titles("п", "Pasta", "p"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));

        var titleOnly = CustomMenu("Pasta feast", DateTime.UtcNow.AddDays(-1), R("soup"), R("pasta"));
        var nameMatch = CustomMenu("Soup night", DateTime.UtcNow.AddDays(-30), R("pasta"));
        rig.Menus.Menus.Add(titleOnly);
        rig.Menus.Menus.Add(nameMatch);

        var response = await Search(rig, "soup", kind: KitchenSearchKind.Menus);

        response.Menus.Select(m => m.Id).ShouldBe([nameMatch.Id, titleOnly.Id]);
    }

    [Fact]
    public async Task Recipes_AreCappedAt50()
    {
        var catalogue = new TestCatalogue();
        var ids = new List<Guid>();
        for (var i = 1; i <= 60; i++)
        {
            var key = $"soup-{i:000}";
            catalogue.Recipe(key, Course.Main, "x", ["p"], translations: Titles($"с{i}", $"Soup {i:000}", $"k{i}"));
            ids.Add(R(key));
        }

        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        rig.Targets.Set(saved: ids);

        var response = await Search(rig, "soup", kind: KitchenSearchKind.Recipes);

        response.Recipes.Count.ShouldBe(KitchenRules.MaxSearchHits);
        KitchenRules.MaxSearchHits.ShouldBe(50);
    }

    [Fact]
    public async Task Menus_AreCappedAt50()
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["p"], translations: Titles("р", "Stew", "p"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        for (var i = 0; i < 60; i++)
        {
            rig.Menus.Menus.Add(CustomMenu($"Soup menu {i:00}", DateTime.UtcNow.AddMinutes(-i), R("r")));
        }

        var response = await Search(rig, "soup", kind: KitchenSearchKind.Menus);

        response.Menus.Count.ShouldBe(KitchenRules.MaxSearchHits);
    }

    [Fact]
    public async Task Cookbooks_AreCappedAt50_AndMatchOnTheDescriptionToo()
    {
        var catalogue = new TestCatalogue();
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        for (var i = 0; i < 60; i++)
        {
            rig.Books.Books.Add(Cookbook($"Soup book {i:00}"));
        }

        rig.Books.Books.Add(Cookbook("Winter", "Warming soups for January"));

        var response = await Search(rig, "soup", kind: KitchenSearchKind.Cookbooks);

        response.Cookbooks.Count.ShouldBe(KitchenRules.MaxSearchHits);
        var one = await Search(rig, "warming", kind: KitchenSearchKind.Cookbooks);
        one.Cookbooks.Select(c => c.Name).ShouldBe(["Winter"]);
    }

    [Fact]
    public async Task KindFilter_ReturnsOnlyThatGroup()
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["p"], translations: Titles("р", "Soup", "p"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        Save(rig, "r");
        rig.Menus.Menus.Add(CustomMenu("Soup menu", DateTime.UtcNow, R("r")));
        rig.Books.Books.Add(Cookbook("Soup book"));

        var books = await Search(rig, "soup", kind: KitchenSearchKind.Cookbooks);
        var menus = await Search(rig, "soup", kind: KitchenSearchKind.Menus);
        var recipes = await Search(rig, "soup", kind: KitchenSearchKind.Recipes);
        var all = await Search(rig, "soup");

        books.Recipes.ShouldBeEmpty();
        books.Menus.ShouldBeEmpty();
        books.Cookbooks.Count.ShouldBe(1);

        menus.Recipes.ShouldBeEmpty();
        menus.Cookbooks.ShouldBeEmpty();
        menus.Menus.Count.ShouldBe(1);

        recipes.Menus.ShouldBeEmpty();
        recipes.Cookbooks.ShouldBeEmpty();
        recipes.Recipes.Count.ShouldBe(1);

        all.Recipes.Count.ShouldBe(1);
        all.Menus.Count.ShouldBe(1);
        all.Cookbooks.Count.ShouldBe(1);
    }

    [Fact]
    public async Task RecipesNoLongerListed_AreNotFound()
    {
        var catalogue = new TestCatalogue().Recipe("listed", Course.Main, "x", ["p"], translations: Titles("л", "Soup listed", "l"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        rig.Targets.Set(saved: [R("listed"), R("gone")]);

        var response = await Search(rig, "soup", kind: KitchenSearchKind.Recipes);

        response.Recipes.Select(r => r.RecipeId).ShouldBe([R("listed")]);
    }

    [Fact]
    public async Task AuthoredRecipes_AreSearchedToo()
    {
        var catalogue = new TestCatalogue().Recipe("mine", Course.Main, "x", ["p"], translations: Titles("м", "Grandma soup", "m"));
        var rig = Build(catalogue, TestCaller.At(RoleLevel.Pro));
        rig.Targets.Set(authored: [R("mine")]);

        (await Search(rig, "grandma")).Recipes.Select(r => r.RecipeId).ShouldBe([R("mine")]);
    }

    [Fact]
    public async Task AGuest_IsRefused()
    {
        var rig = Build(new TestCatalogue(), TestCaller.Guest);

        await Should.ThrowAsync<AccessDeniedException>(() => Search(rig, "soup"));
    }

    private static Guid MenuKeyOf(string text) => IdOf("menu:" + text);
}
