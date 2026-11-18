using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Saved;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Tests.Kitchen;
using FridgeFork.Application.Tests.MyFridge;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// The reader port returns rows of recipes and products that were not asked for when <c>ReturnEverything</c> is set.
/// The shared read (<c>RecipeShoppingLines.ReadAsync</c>) must drop them, so the missing-mode needs and counts, the
/// meal-plan add and the preview come out exactly as they do with a filtering reader.
/// </summary>
public sealed class ReaderOverReturnTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Now = new(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);

    private static readonly DateTimeOffset NowOffset = new(2026, 11, 15, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Monday = new(2026, 11, 16);

    /// <summary>
    /// bread (base 4): banana 3 pcs, flour 300 g, salt to taste (a staple), milk 100 ml (optional). loaf: banana 2 pcs.
    /// cake: flour 500 g. These other recipes are the rows a sloppy reader would leak into bread's needs.
    /// </summary>
    private static TestCatalogue BreadKitchen() => new TestCatalogue()
        .Product("banana", ProductCategory.Vegetables)
        .Product("flour", ProductCategory.Pantry)
        .Product("milk", ProductCategory.DairyAndEggs)
        .Staple("salt")
        .Recipe("bread", Course.Main, "bulgarian", ["banana", "flour", "salt"], ["milk"])
        .Recipe("loaf", Course.Main, "bulgarian", ["banana"])
        .Recipe("cake", Course.Dessert, "french", ["flour"]);

    private static RecipeIngredientLineRow[] BreadLoafCake() =>
    [
        new(R("bread"), P("banana"), 1, Quantity.Of(3, Unit.Piece), false),
        new(R("bread"), P("flour"), 2, Quantity.Of(300, Unit.Gram), false),
        new(R("bread"), P("salt"), 3, Quantity.ToTaste, false),
        new(R("bread"), P("milk"), 4, Quantity.Of(100, Unit.Millilitre), true),
        new(R("loaf"), P("banana"), 1, Quantity.Of(2, Unit.Piece), false),
        new(R("cake"), P("flour"), 1, Quantity.Of(500, Unit.Gram), false),
    ];

    private static FridgeItemRecord Have(string product, Quantity quantity) =>
        new(P(product), quantity, null, FridgeItemSource.Manual, Now, Now);

    /// <summary>The additions as flat rows, so two runs compare by value (the record's lists compare by reference).</summary>
    private static List<(Guid ProductId, Guid RecipeId, int Position, Quantity Quantity, Quantity? FridgeQuantity)> Flatten(
        IEnumerable<ShoppingListAddition> additions) =>
        [.. additions.SelectMany(a => a.Lines.Select(l => (a.ProductId, l.RecipeId, l.Position, l.Quantity, a.FridgeQuantity)))];

    // ---------------------------------------------------------------- missing mode (AddShoppingListItemsHandler)

    private sealed record MissingRun(AddShoppingListItemsResponse Response, FakeShoppingListStore Store);

    private static async Task<MissingRun> AddMissingAsync(bool returnEverything, params FridgeItemRecord[] fridge)
    {
        var store = new FakeShoppingListStore();
        var reader = new FakeIngredientReader(BreadLoafCake()) { ReturnEverything = returnEverything };
        var fridgeStore = new FakeUserFridgeStore();
        fridgeStore.Records.AddRange(fridge);
        var handler = new AddShoppingListItemsHandler(
            store,
            reader,
            new FakeOwnRecipeCards(),
            fridgeStore,
            BreadKitchen().Index(),
            TestCaller.At(RoleLevel.User),
            new ShoppingListOptions());

        var response = await handler.HandleAsync(new AddShoppingListItemsRequest([R("bread")]), Token);
        return new MissingRun(response, store);
    }

    [Fact]
    public async Task MissingMode_OverReturnedRows_DoNotChangeTheNeeds_NorTheFridgeCounts()
    {
        FridgeItemRecord[] fridge = [Have("banana", Quantity.Of(1, Unit.Piece))];
        var filtered = await AddMissingAsync(returnEverything: false, fridge);
        var overReturned = await AddMissingAsync(returnEverything: true, fridge);

        Flatten(overReturned.Store.AddCalls.Single().Additions)
            .ShouldBe(Flatten(filtered.Store.AddCalls.Single().Additions), ignoreOrder: true);
        overReturned.Response.ShouldBe(filtered.Response);

        // The loaf's 2 pcs and the cake's 500 g must not join bread's 3 pcs and 300 g (that would be 5 pcs and 800 g).
        var additions = overReturned.Store.AddCalls.Single().Additions;
        additions.Single(a => a.ProductId == P("banana")).Lines
            .ShouldBe([new ShoppingListSourceLine(R("bread"), 1, Quantity.Of(3, Unit.Piece))]);
        additions.Single(a => a.ProductId == P("flour")).Lines
            .ShouldBe([new ShoppingListSourceLine(R("bread"), 2, Quantity.Of(300, Unit.Gram))]);
        overReturned.Response.PartlyInFridgeCount.ShouldBe(1);
        overReturned.Response.InFridgeCount.ShouldBe(0);
    }

    [Fact]
    public async Task MissingMode_OverReturnedRows_DoNotTurnACoveredProductPartial_NorCountItWrong()
    {
        // Banana 3 pcs and flour 300 g cover bread fully. Leaked rows (loaf's banana, cake's flour) would make both short.
        FridgeItemRecord[] fridge = [Have("banana", Quantity.Of(3, Unit.Piece)), Have("flour", Quantity.Of(300, Unit.Gram))];
        var filtered = await AddMissingAsync(returnEverything: false, fridge);
        var overReturned = await AddMissingAsync(returnEverything: true, fridge);

        Flatten(overReturned.Store.AddCalls.Single().Additions)
            .ShouldBe(Flatten(filtered.Store.AddCalls.Single().Additions), ignoreOrder: true);
        overReturned.Store.AddCalls.Single().Additions.Select(a => a.ProductId)
            .ShouldBe([P("salt"), P("milk")], ignoreOrder: true);
        overReturned.Response.InFridgeCount.ShouldBe(2);
        overReturned.Response.PartlyInFridgeCount.ShouldBe(0);
        overReturned.Response.ShouldBe(filtered.Response);
    }

    // ---------------------------------------------------------------- meal plan (AddMealPlanToShoppingListHandler)

    /// <summary>soup: tomato, salt (staple). pasta: tomato, pasta. cake: flour. Only soup is planned.</summary>
    private static TestCatalogue MealKitchen() => new TestCatalogue()
        .Staple("salt")
        .Recipe("soup", Course.Starter, "x", ["tomato", "salt"], minutes: 30)
        .Recipe("pasta", Course.Main, "x", ["tomato", "pasta"], minutes: 20)
        .Recipe("cake", Course.Dessert, "x", ["flour"], minutes: 50);

    private static RecipeIngredientLineRow[] MealLines() =>
    [
        new(R("soup"), P("tomato"), 1, Quantity.Of(100, Unit.Gram), false),
        new(R("pasta"), P("tomato"), 1, Quantity.Of(100, Unit.Gram), false),
        new(R("pasta"), P("pasta"), 2, Quantity.Of(200, Unit.Gram), false),
        new(R("cake"), P("flour"), 1, Quantity.Of(100, Unit.Gram), false),
    ];

    private sealed record MealPlanRun(MealPlanShoppingListResponse Response, FakeShoppingListStore Store);

    private static async Task<MealPlanRun> AddMealPlanAsync(bool returnEverything)
    {
        var catalogue = MealKitchen().Index();
        var plan = new FakeMealPlan();
        plan.Entries.Add(new MealPlanEntryRecord(Guid.CreateVersion7(), Monday, MealSlot.Dinner, 0, KitchenItemKind.Recipe, R("soup"), null, DateTime.UtcNow));
        var list = new FakeShoppingListStore();
        var reader = new FakeIngredientReader(MealLines()) { ReturnEverything = returnEverything };
        var saved = new FakeSavedStore();
        var menus = new FakeKitchenMenus();
        var handler = new AddMealPlanToShoppingListHandler(
            plan,
            list,
            reader,
            new FakeOwnRecipeCards(),
            new FakeUserFridgeStore(),
            catalogue,
            new KitchenViewLoader(catalogue, saved, menus, new FakeOwnRecipeCards()),
            new SavedItemsPlanSync(saved, TestCaller.At(RoleLevel.Pro), new FixedUtcClock(NowOffset)),
            new PlanLimitsOptions(),
            new ShoppingListOptions());

        var response = await handler.HandleAsync(new MealPlanRange(Monday, Monday.AddDays(6)), Token);
        return new MealPlanRun(response, list);
    }

    [Fact]
    public async Task MealPlanAdd_OverReturnedRows_AddOnlyThePlannedRecipesLines()
    {
        var filtered = await AddMealPlanAsync(returnEverything: false);
        var overReturned = await AddMealPlanAsync(returnEverything: true);

        Flatten(overReturned.Store.AddCalls.Single().Additions)
            .ShouldBe(Flatten(filtered.Store.AddCalls.Single().Additions), ignoreOrder: true);
        overReturned.Response.ShouldBe(filtered.Response);

        // Pasta's tomato and pasta, and cake's flour, were never planned: they must not reach the list.
        overReturned.Store.AddCalls.Single().Additions.Select(a => a.ProductId).ShouldBe([P("tomato")]);
        overReturned.Response.RecipeCount.ShouldBe(1);
        overReturned.Response.Added.ShouldBe(1);
    }

    // ---------------------------------------------------------------- the recipe page's preview

    private static async Task<ShoppingListPreviewResponse> PreviewAsync(bool returnEverything)
    {
        var fridgeStore = new FakeUserFridgeStore();
        fridgeStore.Records.Add(Have("banana", Quantity.Of(1, Unit.Piece)));
        var handler = new PreviewShoppingListMissingHandler(
            new FakeIngredientReader(BreadLoafCake()) { ReturnEverything = returnEverything },
            new FakeOwnRecipeCards(),
            fridgeStore,
            BreadKitchen().Index(),
            TestCaller.At(RoleLevel.User));

        return await handler.HandleAsync(new ShoppingListPreviewQuery(R("bread"), null), Language.En, Token);
    }

    [Fact]
    public async Task Preview_OverReturnedRows_DoNotChangeTheNeedsOrTheCounts()
    {
        var filtered = await PreviewAsync(returnEverything: false);
        var overReturned = await PreviewAsync(returnEverything: true);

        overReturned.ToBuyCount.ShouldBe(filtered.ToBuyCount);
        overReturned.PartlyInFridgeCount.ShouldBe(filtered.PartlyInFridgeCount);
        overReturned.InFridgeCount.ShouldBe(filtered.InFridgeCount);
        overReturned.Items.Count.ShouldBe(filtered.Items.Count);

        var banana = overReturned.Items.Single(i => i.ProductId == P("banana"));
        banana.Coverage.ShouldBe(FridgeCoverage.Partial);
        banana.Need.ShouldBe([QuantityDto.From(Quantity.Of(3, Unit.Piece))]);
        banana.ToBuy.ShouldBe([QuantityDto.From(Quantity.Of(2, Unit.Piece))]);

        // Cake's 500 g of flour must not make bread's 300 g need 800 g.
        var flour = overReturned.Items.Single(i => i.ProductId == P("flour"));
        flour.Need.ShouldBe([QuantityDto.From(Quantity.Of(300, Unit.Gram))]);
        flour.Coverage.ShouldBe(FridgeCoverage.Missing);
    }
}
