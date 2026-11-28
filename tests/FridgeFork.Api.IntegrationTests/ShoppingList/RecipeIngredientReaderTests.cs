using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// <see cref="IRecipeIngredientReader"/> against SQL Server, resolved from the API's container (which also proves the
/// port is registered): which recipe x product lines come back, in which order, with which quantities.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class RecipeIngredientReaderTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private async Task<IReadOnlyList<RecipeIngredientLineRow>> ReadAsync(Guid[] recipes, Guid[] products)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IRecipeIngredientReader>();
        return await reader.ReadLinesAsync(recipes, products, Token);
    }

    private static string Describe(RecipeIngredientLineRow row) =>
        $"{row.RecipeId.ToString()[..4]}#{row.Position}:{row.ProductId.ToString()[..4]}{(row.IsOptional ? "?" : string.Empty)}";

    [Fact]
    public async Task OptionalLines_AreIncluded_AndSaySo()
    {
        await StartShoppingAsync();

        var rows = await ReadAsync([ShoppingSeed.Soup], [ShoppingSeed.Basil]);

        var basil = rows.ShouldHaveSingleItem();
        basil.IsOptional.ShouldBeTrue();
        basil.Position.ShouldBe(3);
        basil.Quantity.ShouldBe(Quantity.Of(3, Unit.Piece));
    }

    [Fact]
    public async Task RequiredAndOptionalLines_ComeTogether_InPositionOrder()
    {
        await StartShoppingAsync();

        var rows = await ReadAsync([ShoppingSeed.Soup], [ShoppingSeed.Basil, ShoppingSeed.Salt, ShoppingSeed.Tomato]);

        rows.Select(r => (r.Position, r.ProductId, r.IsOptional)).ShouldBe(
        [
            (1, ShoppingSeed.Tomato, false),
            (2, ShoppingSeed.Salt, false),
            (3, ShoppingSeed.Basil, true),
        ]);
    }

    [Fact]
    public async Task OnlyTheRequestedRecipeProductPairs_AreReturned_NotTheirCrossProduct()
    {
        await StartShoppingAsync();

        // The pasta has flour but the soup does not: asking the soup for flour yields nothing, not the pasta's line.
        (await ReadAsync([ShoppingSeed.Soup], [ShoppingSeed.Flour])).ShouldBeEmpty();

        var tomatoOfPasta = (await ReadAsync([ShoppingSeed.Pasta], [ShoppingSeed.Tomato])).ShouldHaveSingleItem();
        tomatoOfPasta.RecipeId.ShouldBe(ShoppingSeed.Pasta);
        tomatoOfPasta.Quantity.ShouldBe(Quantity.Of(150, Unit.Gram));
    }

    [Fact]
    public async Task AProductListedTwiceInARecipe_ComesBackAsTwoLines()
    {
        await StartShoppingAsync();

        var rows = await ReadAsync([ShoppingSeed.Cake], [ShoppingSeed.Flour]);

        rows.Select(r => (r.Position, r.Quantity)).ShouldBe([(1, Quantity.Of(200, Unit.Gram)), (2, Quantity.Of(50, Unit.Gram))]);
    }

    [Fact]
    public async Task Quantities_AreTheStoredOnes_Unscaled()
    {
        await StartShoppingAsync();

        var rows = await ReadAsync([ShoppingSeed.Pasta, ShoppingSeed.Cake], [ShoppingSeed.Milk, ShoppingSeed.Salt]);

        rows.Single(r => r.RecipeId == ShoppingSeed.Pasta && r.ProductId == ShoppingSeed.Milk).Quantity.ShouldBe(Quantity.Of(600, Unit.Millilitre));
        rows.Single(r => r.RecipeId == ShoppingSeed.Cake && r.ProductId == ShoppingSeed.Milk).Quantity.ShouldBe(Quantity.Of(0.4m, Unit.Litre));
        var toTaste = rows.Single(r => r.ProductId == ShoppingSeed.Salt).Quantity;
        toTaste.Unit.ShouldBe(Unit.ToTaste);
        toTaste.Amount.ShouldBeNull();
    }

    [Fact]
    public async Task Lines_AreOrderedByRecipeThenPosition_TheSqlServerWay()
    {
        await StartShoppingAsync();
        Guid[] recipes = [ShoppingSeed.Cake, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew];
        Guid[] products = [ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Egg, ShoppingSeed.Salt, ShoppingSeed.Basil];

        var rows = await ReadAsync(recipes, products);

        var expected = await WithDbAsync(db => db.RecipeIngredients
            .Where(i => recipes.Contains(i.RecipeId) && products.Contains(i.ProductId))
            .OrderBy(i => i.RecipeId)
            .ThenBy(i => i.Position)
            .Select(i => new { i.RecipeId, i.Position })
            .ToListAsync(Token));
        rows.Select(r => (r.RecipeId, r.Position)).ShouldBe(expected.Select(e => (e.RecipeId, e.Position)));
        // cake 4 lines + soup 3 + pasta 4 + stew 2.
        rows.Count.ShouldBe(13, string.Join(", ", rows.Select(Describe)));
    }

    [Fact]
    public async Task SoftDeletedRecipes_AreSkipped_TheOthersStayAfterAMixedRequest()
    {
        await StartShoppingAsync();
        await WithDbAsync(async db => await db.Recipes
            .Where(r => r.Id == ShoppingSeed.DeleteMe)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), Token));

        var rows = await ReadAsync([ShoppingSeed.DeleteMe, ShoppingSeed.PurgeMe], [ShoppingSeed.Tomato]);

        rows.ShouldHaveSingleItem().RecipeId.ShouldBe(ShoppingSeed.PurgeMe);
        (await ReadAsync([ShoppingSeed.DeleteMe], [ShoppingSeed.Tomato])).ShouldBeEmpty();
    }

    [Fact]
    public async Task NoVisibilityRulesApply_AHiddenButNotDeletedRecipeStillReadsItsLines()
    {
        await StartShoppingAsync();
        await WithDbAsync(async db => await db.RecipeTranslations
            .Where(t => t.RecipeId == ShoppingSeed.HideMe && t.Lang == Language.En)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Draft), Token));

        (await ReadAsync([ShoppingSeed.HideMe], [ShoppingSeed.Tomato])).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task EmptyInput_ReturnsEmpty_WithoutError()
    {
        await StartShoppingAsync();

        (await ReadAsync([], [ShoppingSeed.Tomato])).ShouldBeEmpty();
        (await ReadAsync([ShoppingSeed.Soup], [])).ShouldBeEmpty();
        (await ReadAsync([], [])).ShouldBeEmpty();
    }

    [Fact]
    public async Task UnknownIds_AreSimplyAbsent()
    {
        await StartShoppingAsync();

        (await ReadAsync([Guid.NewGuid()], [ShoppingSeed.Tomato])).ShouldBeEmpty();
        (await ReadAsync([ShoppingSeed.Soup], [Guid.NewGuid()])).ShouldBeEmpty();
        var rows = await ReadAsync([ShoppingSeed.Soup, Guid.NewGuid()], [ShoppingSeed.Tomato, Guid.NewGuid()]);
        rows.ShouldHaveSingleItem().ProductId.ShouldBe(ShoppingSeed.Tomato);
    }

    [Fact]
    public async Task TheLargestAddPermitted_TwelveRecipesAndAHundredProducts_Works()
    {
        await StartShoppingAsync();
        var recipes = new[] { ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, ShoppingSeed.Stew }
            .Concat(Enumerable.Range(1, 8).Select(_ => Guid.NewGuid())).ToArray();
        var products = new[] { ShoppingSeed.Tomato, ShoppingSeed.Flour }
            .Concat(Enumerable.Range(1, 98).Select(_ => Guid.NewGuid())).ToArray();

        var rows = await ReadAsync(recipes, products);

        rows.Select(r => r.ProductId).Distinct().ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Flour], ignoreOrder: true);
    }
}
