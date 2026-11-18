using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Tests.MyFridge;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Kitchen;

/// <summary>
/// "Add the planned range to the shopping list" (<see cref="AddMealPlanToShoppingListHandler"/>): menus expand into their
/// recipes, servings add up per recipe (capped at 50), pantry staples stay off the list, unavailable entries are counted
/// as skipped, and a full list (409 <c>shopping-list-full</c>) writes nothing.
/// </summary>
public sealed class MealPlanShoppingListTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Monday = new(2026, 11, 16);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Rig
    {
        public required FakeMealPlan Plan { get; init; }

        public required FakeShoppingListStore List { get; init; }

        public required FakeIngredientReader Ingredients { get; init; }

        public required FakeSavedStore Saved { get; init; }

        public required FakeKitchenMenus Menus { get; init; }

        public required AddMealPlanToShoppingListHandler Handler { get; init; }
    }

    private static Rig Build(TestCatalogue catalogue, RoleLevel level, params RecipeIngredientLineRow[] rows)
    {
        var index = catalogue.Index();
        var plan = new FakeMealPlan();
        var list = new FakeShoppingListStore();
        var ingredients = new FakeIngredientReader(rows);
        var saved = new FakeSavedStore();
        var menus = new FakeKitchenMenus();
        var caller = TestCaller.At(level);
        var handler = new AddMealPlanToShoppingListHandler(
            plan,
            list,
            ingredients,
            new FakeOwnRecipeCards(),
            new FakeUserFridgeStore(),
            index,
            new KitchenViewLoader(index, saved, menus, new FakeOwnRecipeCards()),
            new SavedItemsPlanSync(saved, caller, new FixedUtcClock(Now)),
            new PlanLimitsOptions(),
            new ShoppingListOptions());
        return new Rig { Plan = plan, List = list, Ingredients = ingredients, Saved = saved, Menus = menus, Handler = handler };
    }

    private static RecipeIngredientLineRow Line(string recipe, string product, int position = 1, bool optional = false) =>
        new(R(recipe), P(product), position, Quantity.Of(100, Unit.Gram), optional);

    private static MealPlanEntryRecord Entry(string recipe, int? servings = null, DateOnly? date = null, int position = 0) => new(
        Guid.CreateVersion7(),
        date ?? Monday,
        MealSlot.Dinner,
        position,
        KitchenItemKind.Recipe,
        R(recipe),
        servings,
        DateTime.UtcNow);

    private static MealPlanRange Week => new(Monday, Monday.AddDays(6));

    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Staple("salt")
        .Recipe("soup", Course.Starter, "x", ["tomato", "salt"], minutes: 30)
        .Recipe("pasta", Course.Main, "x", ["tomato", "pasta"], minutes: 20)
        .Recipe("cake", Course.Dessert, "x", ["flour"], minutes: 50);

    [Fact]
    public async Task AMenu_IsExpandedIntoItsRecipes()
    {
        var rig = Build(
            Kitchen(),
            RoleLevel.Pro,
            Line("soup", "tomato"),
            Line("pasta", "pasta"),
            Line("cake", "flour"));
        var menu = Guid.CreateVersion7();
        rig.Menus.Menus.Add(new KitchenMenuRecord(menu, "Sunday", DateTime.UtcNow, DateTime.UtcNow, [
            new KitchenMenuItemRecord(0, R("soup"), Course.Starter),
            new KitchenMenuItemRecord(1, R("pasta"), Course.Main),
            new KitchenMenuItemRecord(2, R("cake"), Course.Dessert),
        ]));
        rig.Plan.Entries.Add(new MealPlanEntryRecord(Guid.CreateVersion7(), Monday, MealSlot.Dinner, 0, KitchenItemKind.KitchenMenu, menu, null, DateTime.UtcNow));

        var response = await rig.Handler.HandleAsync(Week, Token);

        response.RecipeCount.ShouldBe(3);
        response.SkippedCount.ShouldBe(0);
        rig.List.AddCalls.Count.ShouldBe(1);
        rig.List.AddCalls[0].Additions.Select(a => a.ProductId).ShouldBe([P("flour"), P("pasta"), P("tomato")], ignoreOrder: true);
    }

    [Fact]
    public async Task ServingsOfARecipePlannedTwice_AreSummed()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        rig.Plan.Entries.Add(Entry("soup", servings: 10, position: 0));
        rig.Plan.Entries.Add(Entry("soup", servings: null, date: Monday.AddDays(2), position: 0));

        await rig.Handler.HandleAsync(Week, Token);

        // 10 + the recipe's own 4 servings.
        rig.List.AddServingsCalls.Single().ServingsByRecipe!.Values.ShouldBe([14]);
    }

    [Fact]
    public async Task ServingsAreCappedAt50()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        rig.Plan.Entries.Add(Entry("soup", servings: 24, position: 0));
        rig.Plan.Entries.Add(Entry("soup", servings: 24, date: Monday.AddDays(1), position: 0));
        rig.Plan.Entries.Add(Entry("soup", servings: 24, date: Monday.AddDays(2), position: 0));

        await rig.Handler.HandleAsync(Week, Token);

        rig.List.AddServingsCalls.Single().ServingsByRecipe!.Values.ShouldBe([50]);
        ServingsScaler.MaxServings.ShouldBe(50);
    }

    [Fact]
    public async Task PantryStaples_AreLeftOffTheList()
    {
        var rig = Build(
            Kitchen(),
            RoleLevel.Pro,
            Line("soup", "tomato"),
            Line("soup", "salt"));
        rig.Plan.Entries.Add(Entry("soup", servings: 4));

        await rig.Handler.HandleAsync(Week, Token);

        rig.List.AddCalls.Single().Additions.Select(a => a.ProductId).ShouldBe([P("tomato")]);
    }

    [Fact]
    public async Task OptionalIngredients_AreLeftOffTheList()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"), Line("soup", "pasta", position: 2, optional: true));
        rig.Plan.Entries.Add(Entry("soup"));

        await rig.Handler.HandleAsync(Week, Token);

        rig.List.AddCalls.Single().Additions.Select(a => a.ProductId).ShouldBe([P("tomato")]);
    }

    [Fact]
    public async Task UnavailableEntries_AreCountedAsSkipped()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        rig.Plan.Entries.Add(Entry("soup"));
        rig.Plan.Entries.Add(Entry("not-listed"));
        rig.Plan.Entries.Add(new MealPlanEntryRecord(Guid.CreateVersion7(), Monday, MealSlot.Lunch, 0, KitchenItemKind.KitchenMenu, Guid.CreateVersion7(), null, DateTime.UtcNow));

        var response = await rig.Handler.HandleAsync(Week, Token);

        response.SkippedCount.ShouldBe(2);
        response.RecipeCount.ShouldBe(1);
    }

    [Fact]
    public async Task EntriesOutsideTheRange_AreNotPushed()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        rig.Plan.Entries.Add(Entry("soup", date: Monday.AddDays(-1)));

        var response = await rig.Handler.HandleAsync(Week, Token);

        response.RecipeCount.ShouldBe(0);
        rig.List.AddCalls.ShouldHaveSingleItem().Additions.ShouldBeEmpty("nothing in the range goes on the list");
    }

    [Fact]
    public async Task AlreadyOnTheList_IsReportedAsAlreadyOnList()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        rig.Plan.Entries.Add(Entry("soup"));
        rig.List.AddOutcome = new AddShoppingListOutcome(LimitReached: false, Added: 0, Updated: 0, Unchanged: 1, TotalCount: 1);

        var response = await rig.Handler.HandleAsync(Week, Token);

        response.Added.ShouldBe(0);
        response.AlreadyOnList.ShouldBe(1);
        response.TotalCount.ShouldBe(1);
        response.Limit.ShouldBe(ShoppingListOptions.DefaultMaxItems);
    }

    [Fact]
    public async Task OverTheListCap_Is409AndNothingIsWritten()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        rig.Plan.Entries.Add(Entry("soup"));
        rig.List.AddOutcome = new AddShoppingListOutcome(LimitReached: true, Added: 0, Updated: 0, Unchanged: 0, TotalCount: 200);

        var error = await Should.ThrowAsync<StateConflictException>(() => rig.Handler.HandleAsync(Week, Token));

        error.Code.ShouldBe(ShoppingListProblemCodes.ShoppingListFull);
    }

    [Fact]
    public async Task AnEmptyRange_AddsNothing()
    {
        var rig = Build(Kitchen(), RoleLevel.Pro);

        var response = await rig.Handler.HandleAsync(Week, Token);

        response.RecipeCount.ShouldBe(0);
        response.Added.ShouldBe(0);
        rig.List.AddCalls.ShouldHaveSingleItem().Additions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task TheSameRecipeOnSeveralDays_IsCountedOnce(int copies)
    {
        var rig = Build(Kitchen(), RoleLevel.Pro, Line("soup", "tomato"));
        for (var i = 0; i < copies; i++)
        {
            rig.Plan.Entries.Add(Entry("soup", date: Monday.AddDays(i)));
        }

        var response = await rig.Handler.HandleAsync(Week, Token);

        response.RecipeCount.ShouldBe(1, "the same recipe on several days is one recipe");
    }

    [Fact]
    public async Task FreePlan_IsRefusedWith403()
    {
        var rig = Build(Kitchen(), RoleLevel.User);

        var error = await Should.ThrowAsync<ActionForbiddenException>(() => rig.Handler.HandleAsync(Week, Token));

        error.Code.ShouldBe(ForbiddenCodes.FeatureRequiresPro);
    }
}
