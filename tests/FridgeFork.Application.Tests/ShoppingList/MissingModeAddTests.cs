using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Tests.MyFridge;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// "Add missing" (<see cref="AddShoppingListItemsHandler"/>, missing mode: <c>productIds</c> omitted) with the fridge
/// and the list as fakes: the quantity-aware rule per product, what reaches the store, the counts, servings
/// precedence, the already-on-list cases, chosen and manual modes ignoring the fridge, and own recipes. The merge rules
/// of the store itself are tested against SQL Server.
/// </summary>
public sealed class MissingModeAddTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Now = new(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// bread (base 4): banana 3 pcs, flour 300 g, salt to taste, milk 100 ml optional. loaf: banana 2 pcs. roll: banana
    /// 2 pcs. cake: flour 500 g. need: every product required, so a test can give it any single line.
    /// </summary>
    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Product("banana", ProductCategory.Vegetables)
        .Product("flour", ProductCategory.Pantry)
        .Product("milk", ProductCategory.DairyAndEggs)
        .Product("pear", ProductCategory.Vegetables)
        .Staple("salt")
        .Recipe("bread", Course.Main, "bulgarian", ["banana", "flour", "salt"], ["milk"])
        .Recipe("loaf", Course.Main, "bulgarian", ["banana"])
        .Recipe("roll", Course.Starter, "bulgarian", ["banana"])
        .Recipe("cake", Course.Dessert, "french", ["flour"])
        .Recipe("need", Course.Main, "x", ["banana", "milk", "flour", "salt", "pear"]);

    private static RecipeIngredientLineRow Line(string recipe, string product, int position, Quantity quantity, bool optional = false) =>
        new(R(recipe), P(product), position, quantity, optional);

    private static RecipeIngredientLineRow[] BreadLoafRoll() =>
    [
        Line("bread", "banana", 1, Quantity.Of(3, Unit.Piece)),
        Line("bread", "flour", 2, Quantity.Of(300, Unit.Gram)),
        Line("bread", "salt", 3, Quantity.ToTaste),
        Line("bread", "milk", 4, Quantity.Of(100, Unit.Millilitre), optional: true),
        Line("loaf", "banana", 1, Quantity.Of(2, Unit.Piece)),
        Line("roll", "banana", 1, Quantity.Of(2, Unit.Piece)),
        Line("cake", "flour", 1, Quantity.Of(500, Unit.Gram)),
    ];

    private sealed record Rig(
        AddShoppingListItemsHandler Handler,
        FakeShoppingListStore Store,
        FakeOwnRecipeCards OwnRecipes,
        FakeUserFridgeStore Fridge);

    private static Rig Build(IEnumerable<RecipeIngredientLineRow> lines, params FridgeItemRecord[] fridge)
    {
        var store = new FakeShoppingListStore();
        var ownRecipes = new FakeOwnRecipeCards();
        var fridgeStore = new FakeUserFridgeStore();
        fridgeStore.Records.AddRange(fridge);
        var handler = new AddShoppingListItemsHandler(
            store,
            new FakeIngredientReader([.. lines]),
            ownRecipes,
            fridgeStore,
            Kitchen().Index(),
            TestCaller.At(RoleLevel.User),
            new ShoppingListOptions());
        return new Rig(handler, store, ownRecipes, fridgeStore);
    }

    private static FridgeItemRecord Have(string product, Quantity quantity) =>
        new(P(product), quantity, null, FridgeItemSource.Manual, Now, Now);

    private static IReadOnlyList<ShoppingListAddition> Additions(Rig rig) => rig.Store.AddCalls.ShouldHaveSingleItem().Additions;

    private static ShoppingListAddition AdditionOf(Rig rig, string product) => Additions(rig).Single(a => a.ProductId == P(product));

    private static Task<AddShoppingListItemsResponse> MissingAsync(Rig rig, params string[] recipes) =>
        rig.Handler.HandleAsync(new AddShoppingListItemsRequest([.. recipes.Select(R)]), Token);

    private static Task<AddShoppingListItemsResponse> MissingAsync(Rig rig, int servings, string recipe) =>
        rig.Handler.HandleAsync(new AddShoppingListItemsRequest([R(recipe)], null, servings), Token);

    // ---------------------------------------------------------------- the banana: 1 in the fridge, 3 needed

    [Fact]
    public async Task BananaOneInTheFridgeThreeNeeded_GoesOnTheListPartly_WithTheFridgeAmountAsSnapshot()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        var response = await MissingAsync(rig, "bread");

        var banana = AdditionOf(rig, "banana");
        banana.FridgeQuantity.ShouldBe(Quantity.Of(1, Unit.Piece));
        banana.Lines.ShouldBe([new ShoppingListSourceLine(R("bread"), 1, Quantity.Of(3, Unit.Piece))]);
        response.PartlyInFridgeCount.ShouldBe(1);
        response.InFridgeCount.ShouldBe(0);
    }

    [Fact]
    public async Task APartlyCoveredProduct_IsStillAddedInFull_AndTheOtherMissingOnesToo()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        await MissingAsync(rig, "bread");

        Additions(rig).Select(a => a.ProductId).ShouldBe([P("banana"), P("flour"), P("salt"), P("milk")], ignoreOrder: true);
        AdditionOf(rig, "flour").FridgeQuantity.ShouldBeNull();
        AdditionOf(rig, "salt").FridgeQuantity.ShouldBeNull();
    }

    // ---------------------------------------------------------------- the coverage table

    public static TheoryData<Quantity?, Quantity, string, Quantity?> CoverageCases() => new()
    {
        // fridge (null: not in it), need, outcome, the snapshot the item stores
        { null, Quantity.Of(1, Unit.Litre), "missing", null },
        { Quantity.Of(0, Unit.Gram), Quantity.Of(500, Unit.Gram), "missing", null },
        { Quantity.Of(500, Unit.Gram), Quantity.Of(1, Unit.Kilogram), "partial", Quantity.Of(500, Unit.Gram) },
        { Quantity.Of(1, Unit.Kilogram), Quantity.Of(500, Unit.Gram), "covered", null },
        { Quantity.Of(1.5m, Unit.Kilogram), Quantity.Of(500, Unit.Gram), "covered", null },
        { Quantity.Of(500, Unit.Gram), Quantity.Of(1.5m, Unit.Kilogram), "partial", Quantity.Of(500, Unit.Gram) },
        { Quantity.Of(1, Unit.Litre), Quantity.Of(250, Unit.Millilitre), "covered", null },
        { Quantity.Of(250, Unit.Millilitre), Quantity.Of(1, Unit.Litre), "partial", Quantity.Of(250, Unit.Millilitre) },
        { Quantity.Of(3, Unit.Piece), Quantity.Of(3, Unit.Piece), "covered", null },
        // A range in the fridge counts its lower bound; a range need its upper bound.
        { Quantity.Range(2, 3, Unit.Piece), Quantity.Of(3, Unit.Piece), "partial", Quantity.Of(2, Unit.Piece) },
        { Quantity.Of(3, Unit.Piece), Quantity.Range(2, 3, Unit.Piece), "covered", null },
        // Fridge without an amount ("some") covers any need.
        { Quantity.Unspecified, Quantity.Of(500, Unit.Gram), "covered", null },
        { Quantity.ToTaste, Quantity.Of(500, Unit.Gram), "covered", null },
        // Pieces against grams cannot be compared: the full need, nothing subtracted.
        { Quantity.Of(200, Unit.Gram), Quantity.Of(3, Unit.Piece), "notCompared", null },
        { Quantity.Of(2, Unit.Tablespoon), Quantity.Of(2, Unit.Teaspoon), "notCompared", null },
    };

    [Theory]
    [MemberData(nameof(CoverageCases))]
    public async Task EachCoverage_DecidesWhatIsAddedAndWhatTheSnapshotIs(Quantity? fridge, Quantity need, string outcome, Quantity? snapshot)
    {
        var rig = Build(
            [Line("need", "milk", 1, need)],
            fridge is null ? [] : [Have("milk", fridge)]);

        var response = await MissingAsync(rig, "need");

        var milk = Additions(rig).SingleOrDefault(a => a.ProductId == P("milk"));
        switch (outcome)
        {
            case "covered":
                milk.ShouldBeNull("a covered product is left out");
                response.InFridgeCount.ShouldBe(1);
                response.PartlyInFridgeCount.ShouldBe(0);
                break;
            case "partial":
                milk.ShouldNotBeNull();
                milk.FridgeQuantity.ShouldBe(snapshot);
                response.InFridgeCount.ShouldBe(0);
                response.PartlyInFridgeCount.ShouldBe(1);
                break;
            default:
                milk.ShouldNotBeNull();
                milk.FridgeQuantity.ShouldBeNull();
                response.InFridgeCount.ShouldBe(0);
                response.PartlyInFridgeCount.ShouldBe(0, "only a partial cover is counted as partly in the fridge");
                break;
        }
    }

    [Fact]
    public async Task ToTasteOnly_ProductNotInTheFridge_IsAddedWithoutAnAmount()
    {
        var rig = Build([Line("need", "salt", 1, Quantity.ToTaste)]);

        var response = await MissingAsync(rig, "need");

        // "need" also names salt in the catalogue, so the product is accepted and added as to taste.
        var salt = AdditionOf(rig, "salt");
        salt.Lines.ShouldBe([new ShoppingListSourceLine(R("need"), 1, Quantity.ToTaste)]);
        response.Added.ShouldBe(1);
    }

    [Fact]
    public async Task ToTasteOnly_ProductInTheFridge_IsCovered()
    {
        var rig = Build([Line("need", "salt", 1, Quantity.ToTaste)], Have("salt", Quantity.Of(1, Unit.Kilogram)));

        var response = await MissingAsync(rig, "need");

        Additions(rig).ShouldBeEmpty();
        response.InFridgeCount.ShouldBe(1);
    }

    // ---------------------------------------------------------------- several recipes share a product

    [Fact]
    public async Task TwoRecipesWithTheSameProduct_AreNeededTogether_TheFridgeSubtractedOnce()
    {
        // loaf 2 pcs + roll 2 pcs = 4; the fridge has 1 → the snapshot is 1 (the list then reads 3).
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        await MissingAsync(rig, "loaf", "roll");

        var banana = AdditionOf(rig, "banana");
        banana.FridgeQuantity.ShouldBe(Quantity.Of(1, Unit.Piece));
        banana.Lines.Select(l => l.RecipeId).ShouldBe([R("loaf"), R("roll")], ignoreOrder: true);
    }

    [Fact]
    public async Task TwoRecipesWhoseSumIsCoveredByTheFridge_AddNothingForTheProduct()
    {
        // 2 + 2 = 4 needed, 4 in the fridge.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(4, Unit.Piece)));

        var response = await MissingAsync(rig, "loaf", "roll");

        Additions(rig).ShouldBeEmpty();
        response.InFridgeCount.ShouldBe(1);
    }

    [Fact]
    public async Task NothingMissing_StillReachesTheStore_WithNoAdditions_AndReportsTheCounts()
    {
        var rig = Build(
            BreadLoafRoll(),
            Have("banana", Quantity.Of(5, Unit.Piece)),
            Have("flour", Quantity.Of(1, Unit.Kilogram)),
            Have("salt", Quantity.Unspecified),
            Have("milk", Quantity.Of(1, Unit.Litre)));

        var response = await MissingAsync(rig, "bread");

        Additions(rig).ShouldBeEmpty("everything is in the fridge, so nothing is written");
        response.Added.ShouldBe(0);
        response.InFridgeCount.ShouldBe(4);
        response.PartlyInFridgeCount.ShouldBe(0);
    }

    // ---------------------------------------------------------------- servings

    [Fact]
    public async Task RequestServings_ScaleTheNeed_BeforeTheFridgeIsSubtracted()
    {
        // loaf: 2 pcs at base 4. Eight servings need 4 pcs; the fridge has 3 → partly, snapshot 3.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(3, Unit.Piece)));

        await MissingAsync(rig, 8, "loaf");

        AdditionOf(rig, "banana").FridgeQuantity.ShouldBe(Quantity.Of(3, Unit.Piece));
        rig.Store.AddServingsCalls.ShouldHaveSingleItem().ServingsByRecipe.ShouldNotBeNull()[R("loaf")].ShouldBe(8);
    }

    [Fact]
    public async Task RequestServings_LowerThanTheBase_CanMakeTheFridgeCover()
    {
        // loaf at 2 servings needs 1 pc (base 4 = 2 pcs); the fridge has 1 → covered.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        var response = await MissingAsync(rig, 2, "loaf");

        Additions(rig).ShouldBeEmpty();
        response.InFridgeCount.ShouldBe(1);
    }

    [Fact]
    public async Task ServingsAlreadyOnTheList_AreUsed_WhenTheRequestGivesNone()
    {
        // The list has loaf at 2 servings (base 4): 1 pc needed, not 2. Fridge 1 → covered.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.Store.Records.Add(OnList("milk", [new ShoppingListSourceLine(R("bread"), 4, Quantity.Of(100, Unit.Millilitre))]));
        rig.Store.RecipeServingRows.Add((R("loaf"), 2, 4));

        var response = await MissingAsync(rig, "loaf");

        Additions(rig).ShouldBeEmpty();
        response.InFridgeCount.ShouldBe(1);
    }

    [Fact]
    public async Task NoServingsAnywhere_TheBaseServingsAreNeeded()
    {
        // loaf at base 4 needs 2 pcs; the fridge has 1 → partly.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        await MissingAsync(rig, "loaf");

        AdditionOf(rig, "banana").FridgeQuantity.ShouldBe(Quantity.Of(1, Unit.Piece));
    }

    // ---------------------------------------------------------------- already on the list

    private static ShoppingListItemRecord OnList(string product, IEnumerable<ShoppingListSourceLine> lines, Quantity? snapshot = null) =>
        new(P(product), false, false, Now, [.. lines]) { FridgeQuantity = snapshot };

    [Fact]
    public async Task AProductAlreadyOnTheListForTheSameRecipe_IsNotChanged()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.Store.Records.Add(OnList("banana", [new ShoppingListSourceLine(R("loaf"), 1, Quantity.Of(2, Unit.Piece))]));

        await MissingAsync(rig, "loaf");

        // The product comes back with no snapshot change: the store ignores lines of recipes it already has.
        AdditionOf(rig, "banana").FridgeQuantity.ShouldBeNull();
    }

    [Fact]
    public async Task AnItemWithASnapshot_GetsTheNewLinesInFull_NeverASecondSubtraction()
    {
        // bread's 3 pcs were subtracted at 1 in the fridge (snapshot 1). Now loaf joins: its 2 pcs go on in full.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.Store.Records.Add(OnList(
            "banana",
            [new ShoppingListSourceLine(R("bread"), 1, Quantity.Of(3, Unit.Piece))],
            snapshot: Quantity.Of(1, Unit.Piece)));

        await MissingAsync(rig, "loaf");

        var banana = AdditionOf(rig, "banana");
        banana.FridgeQuantity.ShouldBeNull("the item already holds its snapshot; the store never overwrites it");
        banana.Lines.Select(l => l.RecipeId).ShouldContain(R("loaf"));
    }

    [Fact]
    public async Task AnItemWithoutASnapshot_AndAPartialCover_GetsTheSnapshotOnTheAddition()
    {
        // bread (no snapshot yet) is on the list; loaf joins with 1 in the fridge: the add sets the snapshot.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.Store.Records.Add(OnList("banana", [new ShoppingListSourceLine(R("bread"), 1, Quantity.Of(3, Unit.Piece))]));

        await MissingAsync(rig, "loaf");

        AdditionOf(rig, "banana").FridgeQuantity.ShouldBe(Quantity.Of(1, Unit.Piece));
    }

    [Fact]
    public async Task AnItemWithoutASnapshot_WhoseNewRecipeIsCovered_GoesNoFurther()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(5, Unit.Piece)));
        rig.Store.Records.Add(OnList("banana", [new ShoppingListSourceLine(R("bread"), 1, Quantity.Of(3, Unit.Piece))]));

        var response = await MissingAsync(rig, "loaf");

        Additions(rig).ShouldBeEmpty();
        response.InFridgeCount.ShouldBe(1);
    }

    // ---------------------------------------------------------------- chosen and manual modes ignore the fridge

    [Fact]
    public async Task ChosenMode_IgnoresTheFridge_AddsTheProductInFull()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        var response = await rig.Handler.HandleAsync(
            new AddShoppingListItemsRequest([R("bread")], [P("banana")]),
            Token);

        AdditionOf(rig, "banana").FridgeQuantity.ShouldBeNull();
        response.InFridgeCount.ShouldBe(0);
        response.PartlyInFridgeCount.ShouldBe(0);
    }

    [Fact]
    public async Task ChosenMode_EvenWhenTheFridgeCoversIt_StillAddsTheChosenProduct()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(9, Unit.Piece)));

        var response = await rig.Handler.HandleAsync(new AddShoppingListItemsRequest([R("bread")], [P("banana")]), Token);

        AdditionOf(rig, "banana").ShouldNotBeNull();
        response.InFridgeCount.ShouldBe(0);
    }

    [Fact]
    public async Task ManualMode_IgnoresTheFridge_AndHasNoRecipeLines()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(9, Unit.Piece)));

        var response = await rig.Handler.HandleAsync(new AddShoppingListItemsRequest([], [P("banana")]), Token);

        var banana = AdditionOf(rig, "banana");
        banana.IsManual.ShouldBeTrue();
        banana.Lines.ShouldBeEmpty();
        banana.FridgeQuantity.ShouldBeNull();
        response.InFridgeCount.ShouldBe(0);
        rig.OwnRecipes.IngredientCalls.ShouldBe(0);
    }

    // ---------------------------------------------------------------- own recipes outside the index

    private static readonly Guid OtherUser = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static Guid OwnRecipeId { get; } = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static OwnRecipeIngredients Own(Guid id, params RecipeIngredientLineRow[] lines) => new(id, 4, lines);

    [Fact]
    public async Task AnOwnPrivateRecipe_IsReadWithItsOwnIngredients_AndAddedMissingOnly()
    {
        var rig = Build([], Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.OwnRecipes.Ingredients.Add((TestCaller.DefaultUserId, Own(
            OwnRecipeId,
            new RecipeIngredientLineRow(OwnRecipeId, P("banana"), 1, Quantity.Of(3, Unit.Piece), false),
            new RecipeIngredientLineRow(OwnRecipeId, P("pear"), 2, Quantity.Of(1, Unit.Piece), true))));

        var response = await rig.Handler.HandleAsync(new AddShoppingListItemsRequest([OwnRecipeId]), Token);

        rig.OwnRecipes.IngredientCalls.ShouldBe(1);
        rig.OwnRecipes.LastIngredientIds.ShouldBe([OwnRecipeId]);
        AdditionOf(rig, "banana").FridgeQuantity.ShouldBe(Quantity.Of(1, Unit.Piece));
        AdditionOf(rig, "pear").Lines.ShouldBe([new ShoppingListSourceLine(OwnRecipeId, 2, Quantity.Of(1, Unit.Piece))]);
        response.PartlyInFridgeCount.ShouldBe(1);
    }

    [Fact]
    public async Task AnotherUsersPrivateRecipe_Is404_AndNothingIsRead()
    {
        var rig = Build([]);
        rig.OwnRecipes.Ingredients.Add((OtherUser, Own(OwnRecipeId, new RecipeIngredientLineRow(OwnRecipeId, P("banana"), 1, Quantity.Of(3, Unit.Piece), false))));

        var error = await Should.ThrowAsync<EntityNotFoundException>(() => rig.Handler.HandleAsync(new AddShoppingListItemsRequest([OwnRecipeId]), Token));

        error.Entity.ShouldBe("Recipe");
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnIndexedRecipe_NeverAsksForOwnIngredients()
    {
        var rig = Build(BreadLoafRoll());

        await MissingAsync(rig, "bread", "loaf");

        rig.OwnRecipes.IngredientCalls.ShouldBe(0);
    }

    [Fact]
    public async Task OwnRecipe_AndIndexedRecipe_InOneAdd_CombineTheirNeeds()
    {
        // bread (indexed) needs banana 3 pcs; the own recipe needs banana 2 pcs. Fridge 1 → need 5, snapshot 1.
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.OwnRecipes.Ingredients.Add((TestCaller.DefaultUserId, Own(
            OwnRecipeId,
            new RecipeIngredientLineRow(OwnRecipeId, P("banana"), 1, Quantity.Of(2, Unit.Piece), false))));

        await rig.Handler.HandleAsync(new AddShoppingListItemsRequest([R("bread"), OwnRecipeId]), Token);

        var banana = AdditionOf(rig, "banana");
        banana.FridgeQuantity.ShouldBe(Quantity.Of(1, Unit.Piece));
        banana.Lines.Select(l => l.RecipeId).ShouldBe([R("bread"), OwnRecipeId], ignoreOrder: true);
    }

    // ---------------------------------------------------------------- the fridge read

    [Fact]
    public async Task TheAdd_NeverWritesTheFridge()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        await MissingAsync(rig, "bread");

        rig.Fridge.AddCalls.ShouldBeEmpty("the fridge is only read; an add never changes it");
        rig.Fridge.Records.Single().Quantity.ShouldBe(Quantity.Of(1, Unit.Piece));
    }

    [Fact]
    public async Task ServingsWithTwoRecipes_IsNotAppliedToAnything_InMissingMode()
    {
        var rig = Build(BreadLoafRoll(), Have("banana", Quantity.Of(1, Unit.Piece)));

        await rig.Handler.HandleAsync(new AddShoppingListItemsRequest([R("loaf"), R("roll")], null, 8), Token);

        rig.Store.AddServingsCalls.ShouldHaveSingleItem().ServingsByRecipe.ShouldBeNull();
    }
}
