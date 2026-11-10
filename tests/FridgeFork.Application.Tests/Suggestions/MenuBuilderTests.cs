using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>
/// <see cref="MenuBuilder"/> and <see cref="MenuKey"/>. Fridge products f1..f6 are used so that a recipe requiring
/// the first k of them (60 minutes, no time bonus) scores 1 + 0.02 * k, which makes the cuisine sums easy to read.
/// </summary>
public sealed class MenuBuilderTests
{
    private static readonly string[] FridgeKeys = ["f1", "f2", "f3", "f4", "f5", "f6"];

    private readonly MatchingEngine _matching = new();
    private readonly MenuBuilder _builder = new();

    private static string[] Use(int k) => [.. FridgeKeys.Take(k)];

    private IReadOnlyList<Menu> Build(TestCatalogue catalogue, int count = 3)
    {
        var ranked = _matching.Rank(catalogue.Index().Current, Fridge(FridgeKeys));
        return _builder.Build(ranked, count);
    }

    [Fact]
    public void Build_NeverPicksADrink_EvenWhenTheDrinkWouldRankBest()
    {
        // The drink needs the fewest products of all, so it would score best in its cuisine if drinks were eligible.
        var catalogue = new TestCatalogue()
            .Recipe("a-starter", Course.Starter, "a", Use(3))
            .Recipe("a-main", Course.Main, "a", Use(3))
            .Recipe("a-drink", Course.Drink, "a", Use(1))
            .Recipe("b-dessert", Course.Dessert, "b", Use(2));

        var menus = Build(catalogue);

        menus.SelectMany(m => m.Courses).Select(c => c.Recipe.Id).ShouldNotContain(R("a-drink"));
        // Cuisine a has no dessert of its own once its drink is ignored, so the dessert is borrowed from b.
        var menu = menus.ShouldHaveSingleItem();
        menu.Cuisine.ShouldBe("a");
        menu.Dessert.Recipe.Id.ShouldBe(R("b-dessert"));
        menu.BorrowedCourses.ShouldBe([Course.Dessert]);
    }

    [Fact]
    public void Build_ACuisineWithOnlyDrinks_MakesNoMenu()
    {
        var catalogue = new TestCatalogue()
            .Recipe("a-drink-1", Course.Drink, "a", Use(1))
            .Recipe("a-drink-2", Course.Drink, "a", Use(2));

        Build(catalogue).ShouldBeEmpty();
    }

    [Fact]
    public void Build_RanksCuisinesByTheBestScorePerCourse_NotBySumOfAllRecipes()
    {
        var catalogue = new TestCatalogue()
            // a: best per course 1.10 + 1.02 + 1.02 = 3.14 (summing every recipe would give 3.22)
            .Recipe("a-main-1", Course.Main, "a", Use(5))
            .Recipe("a-main-2", Course.Main, "a", Use(4))
            .Recipe("a-starter", Course.Starter, "a", Use(1))
            .Recipe("a-dessert", Course.Dessert, "a", Use(1))
            // b: best per course 1.04 + 1.06 + 1.06 = 3.16
            .Recipe("b-starter", Course.Starter, "b", Use(2))
            .Recipe("b-main", Course.Main, "b", Use(3))
            .Recipe("b-dessert", Course.Dessert, "b", Use(3));

        var menus = Build(catalogue);

        menus.Select(m => m.Cuisine).ShouldBe(["b", "a"]);
        menus[0].Main.Recipe.Id.ShouldBe(R("b-main"));
        menus[1].Main.Recipe.Id.ShouldBe(R("a-main-1"));
    }

    [Fact]
    public void Build_EachCourseTakesTheBestRankedRecipeOfTheCuisine()
    {
        var catalogue = new TestCatalogue()
            .Recipe("starter-low", Course.Starter, "it", Use(1))
            .Recipe("starter-high", Course.Starter, "it", Use(3))
            .Recipe("main", Course.Main, "it", Use(2))
            .Recipe("dessert", Course.Dessert, "it", Use(2));

        var menu = Build(catalogue).ShouldHaveSingleItem();

        menu.Starter.Recipe.Id.ShouldBe(R("starter-high"));
        menu.BorrowedCourses.ShouldBeEmpty();
    }

    [Fact]
    public void Build_MissingCourse_IsBorrowedFromAnotherCuisineAndListed()
    {
        var catalogue = new TestCatalogue()
            .Recipe("it-starter", Course.Starter, "italian", Use(5))
            .Recipe("it-main", Course.Main, "italian", Use(5))
            .Recipe("fr-dessert", Course.Dessert, "french", Use(2));

        var menu = Build(catalogue).ShouldHaveSingleItem();

        menu.Cuisine.ShouldBe("italian");
        menu.Dessert.Recipe.Id.ShouldBe(R("fr-dessert"));
        menu.BorrowedCourses.ShouldBe([Course.Dessert]);
    }

    [Fact]
    public void Build_SeveralMissingCourses_AreAllListedAsBorrowedInMenuOrder()
    {
        var catalogue = new TestCatalogue()
            .Recipe("it-main", Course.Main, "italian", Use(5))
            .Recipe("fr-starter", Course.Starter, "french", Use(1))
            .Recipe("gr-dessert", Course.Dessert, "greek", Use(1));

        var menus = Build(catalogue);

        // italian (1.10) outranks french (1.02) and greek (1.02) and borrows both missing courses.
        var menu = menus[0];
        menu.Cuisine.ShouldBe("italian");
        menu.Starter.Recipe.Id.ShouldBe(R("fr-starter"));
        menu.Dessert.Recipe.Id.ShouldBe(R("gr-dessert"));
        menu.BorrowedCourses.ShouldBe([Course.Starter, Course.Dessert]);
    }

    [Fact]
    public void Build_NoRecipeRepeatsAcrossMenus()
    {
        var catalogue = new TestCatalogue();
        foreach (var cuisine in new[] { "it", "fr", "gr" })
        {
            for (var n = 1; n <= 2; n++)
            {
                catalogue
                    .Recipe($"{cuisine}-starter-{n}", Course.Starter, cuisine, Use(n + 1))
                    .Recipe($"{cuisine}-main-{n}", Course.Main, cuisine, Use(n + 1))
                    .Recipe($"{cuisine}-dessert-{n}", Course.Dessert, cuisine, Use(n + 1));
            }
        }

        var menus = Build(catalogue);

        menus.Count.ShouldBe(3);
        var ids = menus.SelectMany(m => m.Courses).Select(c => c.Recipe.Id).ToList();
        ids.Count.ShouldBe(9);
        ids.Distinct().Count().ShouldBe(9);
    }

    [Fact]
    public void Build_ABorrowedRecipe_IsNotReusedByTheCuisineItBelongsTo()
    {
        // The best italian menu borrows the only french dessert; the french menu then has no dessert left
        // and, with nothing else to borrow, is skipped instead of repeating the dish.
        var catalogue = new TestCatalogue()
            .Recipe("it-starter", Course.Starter, "italian", Use(5))
            .Recipe("it-main", Course.Main, "italian", Use(5))
            .Recipe("fr-dessert", Course.Dessert, "french", Use(2));

        var menus = Build(catalogue);

        menus.Count.ShouldBe(1);
        menus.SelectMany(m => m.Courses).Count(c => c.Recipe.Id == R("fr-dessert")).ShouldBe(1);
    }

    [Fact]
    public void Build_CountLimitsTheNumberOfMenus()
    {
        var catalogue = new TestCatalogue();
        foreach (var cuisine in new[] { "it", "fr", "gr" })
        {
            catalogue
                .Recipe(cuisine + "-starter", Course.Starter, cuisine, Use(2))
                .Recipe(cuisine + "-main", Course.Main, cuisine, Use(2))
                .Recipe(cuisine + "-dessert", Course.Dessert, cuisine, Use(2));
        }

        Build(catalogue, count: 2).Count.ShouldBe(2);
        Build(catalogue, count: 1).Count.ShouldBe(1);
        Build(catalogue, count: 0).ShouldBeEmpty();
    }

    [Fact]
    public void Build_RecipesWithoutACuisine_AreNeverAMenuTheme()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, cuisine: null, Use(2))
            .Recipe("m", Course.Main, cuisine: null, Use(2))
            .Recipe("d", Course.Dessert, cuisine: null, Use(2));

        Build(catalogue).ShouldBeEmpty();
    }

    [Fact]
    public void Build_RecipesNotUsingTheFridge_AreNotInAnyMenu()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "it", Use(2))
            .Recipe("m", Course.Main, "it", Use(2))
            .Recipe("d", Course.Dessert, "it", ["nothing-in-fridge"]);

        // The dessert does not use the fridge, so italian has no dessert and nobody else has one.
        Build(catalogue).ShouldBeEmpty();
    }

    [Fact]
    public void Build_ACuisineWhoseRecipesNoneUseTheFridge_IsNeverAMenuTheme()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "ghost", ["nothing-in-fridge"])
            .Recipe("m", Course.Main, "ghost", ["nothing-in-fridge"])
            .Recipe("d", Course.Dessert, "ghost", ["nothing-in-fridge"]);

        Build(catalogue).ShouldBeEmpty();
    }

    [Fact]
    public void Menu_TotalMinutes_IsTheSumOfTheThreeRecipes()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "it", Use(2), minutes: 15)
            .Recipe("m", Course.Main, "it", Use(2), minutes: 50)
            .Recipe("d", Course.Dessert, "it", Use(2), minutes: 25);

        var menu = Build(catalogue).ShouldHaveSingleItem();

        menu.TotalMinutes.ShouldBe(90);
    }

    [Fact]
    public void Menu_Missing_IsTheUnionOfTheRecipesMissingProductsWithoutDuplicates()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "it", ["f1", "x", "y"])
            .Recipe("m", Course.Main, "it", ["f1", "x", "z"])
            .Recipe("d", Course.Dessert, "it", ["f1", "y"]);

        var menu = Build(catalogue).ShouldHaveSingleItem();

        menu.Missing.ShouldBe([P("x"), P("y"), P("z")]);
    }

    [Fact]
    public void Menu_Coverage_IsMatchedOverRequiredAcrossTheThreeRecipes()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "it", ["f1", "x"])
            .Recipe("m", Course.Main, "it", ["f1", "f2"])
            .Recipe("d", Course.Dessert, "it", ["f1", "y"]);

        var menu = Build(catalogue).ShouldHaveSingleItem();

        menu.Coverage.ShouldBe(4d / 6d, 1e-9);
    }

    [Fact]
    public void Menu_Id_IsTheMenuKeyOfTheThreeRecipeIds()
    {
        var catalogue = new TestCatalogue()
            .Recipe("s", Course.Starter, "it", Use(2))
            .Recipe("m", Course.Main, "it", Use(2))
            .Recipe("d", Course.Dessert, "it", Use(2));

        var menu = Build(catalogue).ShouldHaveSingleItem();

        menu.MenuId.ShouldBe(MenuKey.From(R("s"), R("m"), R("d")));
        Build(catalogue).Single().MenuId.ShouldBe(menu.MenuId);
    }

    [Fact]
    public void Build_IsDeterministic_ForTheSameInput()
    {
        var catalogue = new TestCatalogue();
        foreach (var cuisine in new[] { "it", "fr", "gr", "es" })
        {
            catalogue
                .Recipe(cuisine + "-s", Course.Starter, cuisine, Use(2))
                .Recipe(cuisine + "-m", Course.Main, cuisine, Use(2))
                .Recipe(cuisine + "-d", Course.Dessert, cuisine, Use(2));
        }

        var first = Build(catalogue).Select(m => (m.Cuisine, m.MenuId)).ToList();
        var second = Build(catalogue).Select(m => (m.Cuisine, m.MenuId)).ToList();

        second.ShouldBe(first);
        // equal sums: ties are broken by cuisine code
        first.Select(m => m.Cuisine).ShouldBe(["es", "fr", "gr"]);
    }

    public sealed class MenuKeyTests
    {
        private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid B = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly Guid C = Guid.Parse("33333333-3333-3333-3333-333333333333");

        [Fact]
        public void From_SameDishes_GiveTheSameId() =>
            MenuKey.From(A, B, C).ShouldBe(MenuKey.From(A, B, C));

        [Fact]
        public void From_IsOrderSensitive()
        {
            var ids = new[]
            {
                MenuKey.From(A, B, C),
                MenuKey.From(A, C, B),
                MenuKey.From(B, A, C),
                MenuKey.From(B, C, A),
                MenuKey.From(C, A, B),
                MenuKey.From(C, B, A),
            };

            ids.Distinct().Count().ShouldBe(6);
        }

        [Fact]
        public void From_DifferentDishes_GiveDifferentIds() =>
            MenuKey.From(A, B, C).ShouldNotBe(MenuKey.From(A, B, B));

        [Fact]
        public void From_IsAVersion8Rfc9562Uuid()
        {
            var text = MenuKey.From(A, B, C).ToString("D");

            text[14].ShouldBe('8');
            "89ab".ShouldContain(text[19]);
        }

        [Fact]
        public void From_IsNotEmpty() =>
            MenuKey.From(Guid.Empty, Guid.Empty, Guid.Empty).ShouldNotBe(Guid.Empty);
    }
}
