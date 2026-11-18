using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes;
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
/// <c>GET /me/shopping-list/preview</c> (<see cref="PreviewShoppingListMissingHandler"/>): one recipe's products with
/// the same coverage rule as "add missing", the recipe order, the counts, servings, the 404s, and the query's bounds.
/// </summary>
public sealed class PreviewShoppingListMissingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Now = new(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>bread (base 4): banana 3 pcs, flour 300 g, salt to taste, milk 100 ml (optional).</summary>
    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Product("banana", ProductCategory.Vegetables)
        .Product("flour", ProductCategory.Pantry)
        .Product("milk", ProductCategory.DairyAndEggs)
        .Staple("salt")
        .Recipe("bread", Course.Main, "bulgarian", ["banana", "flour", "salt"], ["milk"]);

    private static readonly RecipeIngredientLineRow[] BreadLines =
    [
        new(R("bread"), P("banana"), 1, Quantity.Of(3, Unit.Piece), false),
        new(R("bread"), P("flour"), 2, Quantity.Of(300, Unit.Gram), false),
        new(R("bread"), P("salt"), 3, Quantity.ToTaste, false),
        new(R("bread"), P("milk"), 4, Quantity.Of(100, Unit.Millilitre), true),
    ];

    private sealed record Rig(PreviewShoppingListMissingHandler Handler, FakeOwnRecipeCards Own);

    private static Rig Build(IEnumerable<RecipeIngredientLineRow> lines, params FridgeItemRecord[] fridge)
    {
        var own = new FakeOwnRecipeCards();
        var fridgeStore = new FakeUserFridgeStore();
        fridgeStore.Records.AddRange(fridge);
        var handler = new PreviewShoppingListMissingHandler(
            new FakeIngredientReader([.. lines]),
            own,
            fridgeStore,
            Kitchen().Index(),
            TestCaller.At(RoleLevel.User));
        return new Rig(handler, own);
    }

    private static FridgeItemRecord Have(string product, Quantity quantity) =>
        new(P(product), quantity, null, FridgeItemSource.Manual, Now, Now);

    private static Task<ShoppingListPreviewResponse> PreviewAsync(Rig rig, int? servings = null, string recipe = "bread") =>
        rig.Handler.HandleAsync(new ShoppingListPreviewQuery(R(recipe), servings), Language.En, Token);

    private static ShoppingListPreviewItemDto ItemOf(ShoppingListPreviewResponse response, string product) =>
        response.Items.Single(i => i.ProductId == P(product));

    // ---------------------------------------------------------------- the coverage per product

    [Fact]
    public async Task OneBananaInTheFridge_IsPartly_NeedThreeInFridgeOneToBuyTwo()
    {
        var rig = Build(BreadLines, Have("banana", Quantity.Of(1, Unit.Piece)));

        var response = await PreviewAsync(rig);

        var banana = ItemOf(response, "banana");
        banana.Coverage.ShouldBe(FridgeCoverage.Partial);
        banana.Need.ShouldBe([QuantityDto.From(Quantity.Of(3, Unit.Piece))]);
        banana.InFridge.ShouldBe(QuantityDto.From(Quantity.Of(1, Unit.Piece)));
        banana.ToBuy.ShouldBe([QuantityDto.From(Quantity.Of(2, Unit.Piece))]);
    }

    [Fact]
    public async Task AProductNotInTheFridge_IsMissing_WithItsWholeNeed()
    {
        var rig = Build(BreadLines);

        var flour = ItemOf(await PreviewAsync(rig), "flour");

        flour.Coverage.ShouldBe(FridgeCoverage.Missing);
        flour.InFridge.ShouldBeNull();
        flour.ToBuy.ShouldBe(flour.Need);
    }

    [Fact]
    public async Task AToTasteLineNotInTheFridge_HasNoNeedAndNothingToBuy()
    {
        var salt = ItemOf(await PreviewAsync(Build(BreadLines)), "salt");

        salt.Coverage.ShouldBe(FridgeCoverage.Missing);
        salt.Need.ShouldBeEmpty();
        salt.ToBuy.ShouldBeEmpty();
    }

    [Fact]
    public async Task NotComparable_ShowsTheWholeNeed_AndNothingSubtracted()
    {
        var rig = Build(BreadLines, Have("banana", Quantity.Of(200, Unit.Gram)));

        var banana = ItemOf(await PreviewAsync(rig), "banana");

        banana.Coverage.ShouldBe(FridgeCoverage.NotCompared);
        banana.ToBuy.ShouldBe([QuantityDto.From(Quantity.Of(3, Unit.Piece))]);
    }

    [Fact]
    public async Task AFridgeItemWithoutAnAmount_CoversItsProduct()
    {
        var rig = Build(BreadLines, Have("salt", Quantity.Unspecified));

        var salt = ItemOf(await PreviewAsync(rig), "salt");

        salt.Coverage.ShouldBe(FridgeCoverage.Covered);
        salt.InFridge.ShouldBe(new QuantityDto(Unit.Unspecified));
        salt.ToBuy.ShouldBeEmpty();
    }

    [Fact]
    public async Task OptionalLinesCount_AndAreFlaggedOptional()
    {
        var response = await PreviewAsync(Build(BreadLines));

        ItemOf(response, "milk").IsOptional.ShouldBeTrue();
        ItemOf(response, "banana").IsOptional.ShouldBeFalse();
        ItemOf(response, "salt").IsOptional.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the counts

    [Fact]
    public async Task TheCounts_SplitTheProductsInThreeWays()
    {
        var rig = Build(
            BreadLines,
            Have("banana", Quantity.Of(1, Unit.Piece)),
            Have("salt", Quantity.Unspecified),
            Have("milk", Quantity.Of(1, Unit.Litre)));

        var response = await PreviewAsync(rig);

        response.PartlyInFridgeCount.ShouldBe(1, "banana");
        response.InFridgeCount.ShouldBe(2, "salt and milk");
        response.ToBuyCount.ShouldBe(2, "banana (partly) and flour (missing); covered ones are not to buy");
    }

    [Fact]
    public async Task EverythingInTheFridge_HasNoPurchases()
    {
        var rig = Build(
            BreadLines,
            Have("banana", Quantity.Of(5, Unit.Piece)),
            Have("flour", Quantity.Of(1, Unit.Kilogram)),
            Have("salt", Quantity.Unspecified),
            Have("milk", Quantity.Of(1, Unit.Litre)));

        var response = await PreviewAsync(rig);

        response.ToBuyCount.ShouldBe(0);
        response.InFridgeCount.ShouldBe(4);
        response.PartlyInFridgeCount.ShouldBe(0);
        response.Items.ShouldAllBe(i => i.Coverage == FridgeCoverage.Covered && i.ToBuy.Count == 0);
    }

    // ---------------------------------------------------------------- servings

    [Fact]
    public async Task NoServingsGiven_ReadsAtTheBaseServings()
    {
        var response = await PreviewAsync(Build(BreadLines));

        response.Servings.ShouldBe(4);
        response.BaseServings.ShouldBe(4);
        ItemOf(response, "banana").Need.ShouldBe([QuantityDto.From(Quantity.Of(3, Unit.Piece))]);
    }

    [Fact]
    public async Task ServingsGiven_ScaleTheNeed_AndTheToBuyWithIt()
    {
        var rig = Build(BreadLines, Have("banana", Quantity.Of(1, Unit.Piece)));

        var response = await PreviewAsync(rig, servings: 8);

        response.Servings.ShouldBe(8);
        response.BaseServings.ShouldBe(4);
        var banana = ItemOf(response, "banana");
        banana.Need.ShouldBe([QuantityDto.From(Quantity.Of(6, Unit.Piece))]);
        banana.ToBuy.ShouldBe([QuantityDto.From(Quantity.Of(5, Unit.Piece))]);
    }

    [Fact]
    public async Task ServingsAboveTheMaximum_AreClampedByTheHandler()
    {
        // The validator answers 400 for 51; a bypassed validator still never scales past the maximum.
        var response = await PreviewAsync(Build(BreadLines), servings: 51);

        response.Servings.ShouldBe(ServingsScaler.MaxServings);
    }

    // ---------------------------------------------------------------- order

    [Fact]
    public async Task TheProductsComeInRecipeOrder_NotByName()
    {
        // milk is the first line of the recipe here.
        var lines = new[]
        {
            new RecipeIngredientLineRow(R("bread"), P("milk"), 1, Quantity.Of(100, Unit.Millilitre), false),
            new RecipeIngredientLineRow(R("bread"), P("banana"), 2, Quantity.Of(3, Unit.Piece), false),
        };

        var response = await PreviewAsync(Build(lines));

        response.Items.Select(i => i.ProductId).ShouldBe([P("milk"), P("banana")]);
    }

    // ---------------------------------------------------------------- 404

    [Fact]
    public async Task AnUnknownRecipe_Is404()
    {
        var error = await Should.ThrowAsync<EntityNotFoundException>(() => PreviewAsync(Build(BreadLines), recipe: "nope"));

        error.Entity.ShouldBe("Recipe");
    }

    [Fact]
    public async Task AnotherUsersPrivateRecipe_Is404_LikeAnUnknownOne()
    {
        var rig = Build([]);
        var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var privateId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        rig.Own.Ingredients.Add((other, new OwnRecipeIngredients(privateId, 4, [])));

        var error = await Should.ThrowAsync<EntityNotFoundException>(() => rig.Handler.HandleAsync(
            new ShoppingListPreviewQuery(privateId, null),
            Language.En,
            Token));

        error.Entity.ShouldBe("Recipe");
    }

    // ---------------------------------------------------------------- the caller's own private recipe

    [Fact]
    public async Task TheCallersOwnApprovedPrivateRecipe_IsPreviewedWithItsOwnBaseServingsAndLines()
    {
        var own = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var rig = Build([], Have("banana", Quantity.Of(1, Unit.Piece)));
        rig.Own.Ingredients.Add((TestCaller.DefaultUserId, new OwnRecipeIngredients(own, 2,
        [
            new RecipeIngredientLineRow(own, P("banana"), 1, Quantity.Of(2, Unit.Piece), false),
            new RecipeIngredientLineRow(own, P("milk"), 2, Quantity.Of(50, Unit.Millilitre), true),
        ])));

        var response = await rig.Handler.HandleAsync(new ShoppingListPreviewQuery(own, 4), Language.En, Token);

        response.BaseServings.ShouldBe(2);
        response.Servings.ShouldBe(4);
        ItemOf(response, "banana").Need.ShouldBe([QuantityDto.From(Quantity.Of(4, Unit.Piece))]);
        ItemOf(response, "banana").ToBuy.ShouldBe([QuantityDto.From(Quantity.Of(3, Unit.Piece))]);
        ItemOf(response, "milk").IsOptional.ShouldBeTrue("only optional lines name milk");
    }
}

/// <summary>Rules for <see cref="ShoppingListPreviewQuery"/>: a recipe id and, when given, 1 to 50 servings.</summary>
public sealed class ShoppingListPreviewQueryValidatorTests
{
    private static readonly Guid Recipe = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static IReadOnlyList<string> Fields(int? servings, Guid? recipe = null) =>
        [.. new ShoppingListPreviewQueryValidator()
            .Validate(new ShoppingListPreviewQuery(recipe ?? Recipe, servings))
            .Errors.Select(e => e.PropertyName)];

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(50)]
    public void ServingsOneToFiftyOrOmitted_AreValid(int? servings) => Fields(servings).ShouldBeEmpty();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(51)]
    public void ServingsOutsideOneToFifty_AreInvalid(int servings) => Fields(servings).ShouldBe(["Servings"]);

    [Fact]
    public void AnEmptyRecipeId_IsInvalid() => Fields(null, Guid.Empty).ShouldBe(["RecipeId"]);
}
