using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Tests.MyFridge;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// Per-recipe servings on the shopping list: the validators, what the add handler passes to the store, how the GET
/// handler scales amounts, and the PUT handler. Expected amounts are computed with <see cref="ServingsScaler"/>.
/// </summary>
public sealed class ShoppingListServingsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Monday = new(2026, 11, 2, 8, 0, 0, DateTimeKind.Unspecified);

    // Every TestCatalogue recipe is written for 4 servings.
    private const int Base = 4;

    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Product("egg", ProductCategory.DairyAndEggs)
        .Product("flour", ProductCategory.Pantry)
        .Staple("salt")
        .Recipe("r1", Course.Main, "bulgarian", ["egg", "flour", "salt"])
        .Recipe("r2", Course.Main, "bulgarian", ["egg", "flour", "salt"]);

    private static Guid[] Ids(int count) => [.. Enumerable.Range(1, count).Select(i => new Guid(i, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]))];

    private static string[] Properties(FluentValidation.Results.ValidationResult result) =>
        [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    // ---------------------------------------------------------------- AddShoppingListItemsRequest validator

    private static FluentValidation.Results.ValidationResult ValidateAdd(int recipes, int? servings) =>
        new AddShoppingListItemsRequestValidator().Validate(new AddShoppingListItemsRequest(Ids(recipes), Ids(2), servings));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Add_NullServings_IsValid_WithAnyRecipeCount(int recipes) => ValidateAdd(recipes, null).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(50)]
    public void Add_ServingsInRange_WithOneRecipe_IsValid(int servings) => ValidateAdd(1, servings).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    [InlineData(-1)]
    public void Add_ServingsOutOfRange_IsInvalid_OnServings(int servings) =>
        Properties(ValidateAdd(1, servings)).ShouldBe(["Servings"]);

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public void Add_ServingsWithZeroOrManyRecipes_IsInvalid_OnServings(int recipes) =>
        Properties(ValidateAdd(recipes, 4)).ShouldBe(["Servings"]);

    // ---------------------------------------------------------------- PUT validator

    private static FluentValidation.Results.ValidationResult ValidatePut(Guid recipeId, int servings) =>
        new SetShoppingListRecipeServingsCommandValidator()
            .Validate(new SetShoppingListRecipeServingsCommand(recipeId, new SetShoppingListRecipeServingsRequest(servings)));

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(50)]
    public void Put_ServingsInRange_IsValid(int servings) => ValidatePut(Ids(1)[0], servings).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    [InlineData(-3)]
    public void Put_ServingsOutOfRange_IsInvalid(int servings) =>
        Properties(ValidatePut(Ids(1)[0], servings)).ShouldBe(["servings"]);

    [Fact]
    public void Put_EmptyRecipeId_IsInvalid() => Properties(ValidatePut(Guid.Empty, 4)).ShouldBe(["RecipeId"]);

    [Fact]
    public void Put_NullBody_IsInvalid_NotACrash() =>
        Properties(new SetShoppingListRecipeServingsCommandValidator()
            .Validate(new SetShoppingListRecipeServingsCommand(Ids(1)[0], null!))).ShouldBe(["Body"]);

    // ---------------------------------------------------------------- add handler

    private static (AddShoppingListItemsHandler Handler, FakeShoppingListStore Store) BuildAdd()
    {
        var store = new FakeShoppingListStore();
        var reader = new FakeIngredientReader(
            new RecipeIngredientLineRow(R("r1"), P("egg"), 1, Quantity.Of(3, Unit.Piece), false),
            new RecipeIngredientLineRow(R("r2"), P("egg"), 1, Quantity.Of(2, Unit.Piece), false));
        var handler = new AddShoppingListItemsHandler(store, reader, new FakeOwnRecipeCards(), new FakeUserFridgeStore(), Kitchen().Index(), TestCaller.At(RoleLevel.User), new ShoppingListOptions());
        return (handler, store);
    }

    [Fact]
    public async Task Add_WithServings_PassesTheRecipeServingsToTheStore()
    {
        var (handler, store) = BuildAdd();

        await handler.HandleAsync(new AddShoppingListItemsRequest([R("r1")], [P("egg")], 6), Token);

        var call = store.AddServingsCalls.ShouldHaveSingleItem();
        call.ServingsByRecipe.ShouldNotBeNull().ShouldBe(new Dictionary<Guid, int> { [R("r1")] = 6 });
    }

    [Fact]
    public async Task Add_WithoutServings_PassesNull()
    {
        var (handler, store) = BuildAdd();

        await handler.HandleAsync(new AddShoppingListItemsRequest([R("r1"), R("r2")], [P("egg")]), Token);

        store.AddServingsCalls.ShouldHaveSingleItem().ServingsByRecipe.ShouldBeNull();
    }

    [Fact]
    public async Task Add_ManualWithoutServings_PassesNull()
    {
        var (handler, store) = BuildAdd();

        await handler.HandleAsync(new AddShoppingListItemsRequest([], [P("egg")]), Token);

        store.AddServingsCalls.ShouldHaveSingleItem().ServingsByRecipe.ShouldBeNull();
    }

    [Fact]
    public async Task Add_ServingsWithTwoRecipes_BypassingTheValidator_IsNotPassedOn()
    {
        var (handler, store) = BuildAdd();

        await handler.HandleAsync(new AddShoppingListItemsRequest([R("r1"), R("r2")], [P("egg")], 9), Token);

        store.AddServingsCalls.ShouldHaveSingleItem().ServingsByRecipe.ShouldBeNull();
    }

    // ---------------------------------------------------------------- GET handler scaling

    private static ShoppingListItemRecord Item(string product, params ShoppingListSourceLine[] lines) =>
        new(P(product), false, false, Monday, lines);

    private static ShoppingListSourceLine Source(string recipe, int position, Quantity quantity) => new(R(recipe), position, quantity);

    private static Task<ShoppingListResponse> GetAsync(FakeShoppingListStore store) =>
        new GetShoppingListHandler(store, Kitchen().Index(), new FakeOwnRecipeCards(), TestCaller.At(RoleLevel.User), new ShoppingListOptions())
            .HandleAsync(Language.En, Token);

    [Fact]
    public async Task Get_ScalesPiecesToTheChosenServings_LikeTheScaler()
    {
        var eggs = Quantity.Of(3, Unit.Piece);
        var store = new FakeShoppingListStore
        {
            Records = { Item("egg", Source("r1", 1, eggs)) },
            RecipeServingRows = { (R("r1"), 2, Base) },
        };

        var item = (await GetAsync(store)).Items.Single();

        var expected = ServingsScaler.Scale(eggs, Base, 2);
        expected.Amount.ShouldNotBe(eggs.Amount, "the test must actually scale");
        item.Total.ShouldBe(QuantityDto.From(expected));
        item.Sources.Single().Quantities.ShouldBe([QuantityDto.From(expected)]);
    }

    [Fact]
    public async Task Get_ScalesGramsUp_LikeTheScaler()
    {
        var flour = Quantity.Of(250, Unit.Gram);
        var store = new FakeShoppingListStore
        {
            Records = { Item("flour", Source("r1", 1, flour)) },
            RecipeServingRows = { (R("r1"), 6, Base) },
        };

        var item = (await GetAsync(store)).Items.Single();

        var expected = ServingsScaler.Scale(flour, Base, 6);
        expected.Amount.ShouldNotBe(flour.Amount);
        item.Total.ShouldBe(QuantityDto.From(expected));
    }

    [Fact]
    public async Task Get_ToTaste_IsNeverScaled()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("salt", Source("r1", 1, Quantity.ToTaste)) },
            RecipeServingRows = { (R("r1"), 12, Base) },
        };

        var item = (await GetAsync(store)).Items.Single();

        item.Total.ShouldBeNull();
        item.Sources.Single().Quantities.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_EchoesServingsAndBaseServings_OnEverySource()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("egg", Source("r1", 1, Quantity.Of(3, Unit.Piece)), Source("r2", 1, Quantity.Of(2, Unit.Piece))) },
            RecipeServingRows = { (R("r1"), 8, Base), (R("r2"), 1, Base) },
        };

        var sources = (await GetAsync(store)).Items.Single().Sources.ToDictionary(s => s.RecipeId);

        (sources[R("r1")].Servings, sources[R("r1")].BaseServings).ShouldBe((8, Base));
        (sources[R("r2")].Servings, sources[R("r2")].BaseServings).ShouldBe((1, Base));
    }

    [Fact]
    public async Task Get_AMissingServingsRow_FallsBackToTheBaseServings_Unscaled()
    {
        var flour = Quantity.Of(250, Unit.Gram);
        var store = new FakeShoppingListStore { Records = { Item("flour", Source("r1", 1, flour)) } };

        var item = (await GetAsync(store)).Items.Single();

        item.Total.ShouldBe(QuantityDto.From(flour));
        var source = item.Sources.Single();
        (source.Servings, source.BaseServings).ShouldBe((Base, Base));
    }

    [Fact]
    public async Task Get_TwoRecipesWithDifferentServings_SumTheScaledAmounts()
    {
        var a = Quantity.Of(250, Unit.Gram);
        var b = Quantity.Of(300, Unit.Gram);
        var store = new FakeShoppingListStore
        {
            Records = { Item("flour", Source("r1", 1, a), Source("r2", 1, b)) },
            RecipeServingRows = { (R("r1"), 8, Base), (R("r2"), 2, Base) },
        };

        var item = (await GetAsync(store)).Items.Single();

        var scaledA = ServingsScaler.Scale(a, Base, 8).Amount!.Value;
        var scaledB = ServingsScaler.Scale(b, Base, 2).Amount!.Value;
        item.Total.ShouldBe(new QuantityDto(Unit.Gram, scaledA + scaledB));
        item.Sources.Select(s => s.Quantities.Single().Amount).ShouldBe(new decimal?[] { scaledA, scaledB }, ignoreOrder: true);
    }

    [Fact]
    public async Task Get_AnEmptyList_DoesNotReadTheServings()
    {
        var store = new FakeShoppingListStore();

        await GetAsync(store);

        store.ListServingsCalls.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- PUT handler

    [Fact]
    public async Task SetServings_PassesTheCallersIdTheRecipeAndTheValue()
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore();
        var handler = new SetShoppingListRecipeServingsHandler(store, TestCaller.At(RoleLevel.User, userId));

        await handler.HandleAsync(new SetShoppingListRecipeServingsCommand(R("r1"), new SetShoppingListRecipeServingsRequest(7)), Token);

        store.SetServingsCalls.ShouldBe([(userId, R("r1"), 7)]);
    }

    [Fact]
    public async Task SetServings_ForARecipeNotOnTheList_Is404()
    {
        var store = new FakeShoppingListStore { SetServingsResult = false };
        var handler = new SetShoppingListRecipeServingsHandler(store, TestCaller.At(RoleLevel.User));

        var ex = await Should.ThrowAsync<EntityNotFoundException>(
            () => handler.HandleAsync(new SetShoppingListRecipeServingsCommand(R("r1"), new SetShoppingListRecipeServingsRequest(7)), Token));

        ex.Entity.ShouldBe("ShoppingListRecipe");
        ex.Id.ShouldBe(R("r1").ToString());
    }

    [Fact]
    public async Task SetServings_Guest_Gets401_AndTheStoreIsNotTouched()
    {
        var store = new FakeShoppingListStore();
        var handler = new SetShoppingListRecipeServingsHandler(store, TestCaller.Guest);

        var ex = await Should.ThrowAsync<AccessDeniedException>(
            () => handler.HandleAsync(new SetShoppingListRecipeServingsCommand(R("r1"), new SetShoppingListRecipeServingsRequest(7)), Token));

        ex.IsAuthenticated.ShouldBeFalse();
        store.SetServingsCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task SetServings_IsOpenToADowngradedAccountWithoutRoles()
    {
        var store = new FakeShoppingListStore();

        await new SetShoppingListRecipeServingsHandler(store, TestCaller.WithoutRoles())
            .HandleAsync(new SetShoppingListRecipeServingsCommand(R("r1"), new SetShoppingListRecipeServingsRequest(3)), Token);

        store.SetServingsCalls.Count.ShouldBe(1);
    }
}
