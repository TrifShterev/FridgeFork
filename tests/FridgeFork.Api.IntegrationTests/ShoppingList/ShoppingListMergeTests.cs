using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// Adding, merging and summing end to end: what is added or merged, what un-checks an item, and the amounts the list
/// shows (200 g + 150 g = 350 g, 600 ml + 0.4 l = 1 l, mixed units have no total).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListMergeTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private string _token = null!;

    private async Task StartAsUserAsync()
    {
        await StartShoppingAsync();
        _token = (await SignInAsync()).AccessToken;
    }

    private static (int Added, int Updated, int AlreadyOnList, int Total) Counts(System.Text.Json.JsonElement answer) =>
        (answer.GetProperty("added").GetInt32(), answer.GetProperty("updated").GetInt32(), answer.GetProperty("alreadyOnList").GetInt32(), answer.GetProperty("totalCount").GetInt32());

    // ---------------------------------------------------------------- the first add

    [Fact]
    public async Task AddingFromARecipe_CreatesItemsWithTheirSourcesAndAmounts()
    {
        await StartAsUserAsync();

        var answer = await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);

        Counts(answer).ShouldBe((2, 0, 0, 2));
        var list = await ListAsync(_token);
        var tomato = ItemOf(list, ShoppingSeed.Tomato);
        tomato.GetProperty("name").GetString().ShouldBe("Tomato");
        tomato.GetProperty("category").GetString().ShouldBe("vegetables");
        tomato.GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        tomato.GetProperty("isManual").GetBoolean().ShouldBeFalse();
        tomato.GetProperty("isPantryStaple").GetBoolean().ShouldBeFalse();
        tomato.GetProperty("addedAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
        TotalOf(tomato).ShouldBe("200 gram");
        var source = tomato.GetProperty("sources").EnumerateArray().Single();
        source.GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);
        source.GetProperty("slug").GetString().ShouldBe("tomato-soup");
        source.GetProperty("title").GetString().ShouldBe("Tomato soup");
        Amount(source.GetProperty("quantities").EnumerateArray().Single()).ShouldBe("200 gram");
    }

    [Fact]
    public async Task APantryStaple_IsAccepted_WithoutAnAmount()
    {
        await StartAsUserAsync();

        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Salt);

        var salt = ItemOf(await ListAsync(_token), ShoppingSeed.Salt);
        salt.GetProperty("isPantryStaple").GetBoolean().ShouldBeTrue();
        salt.GetProperty("total").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        salt.GetProperty("sources").EnumerateArray().Single().GetProperty("quantities").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AManualAdd_CreatesAnItemWithoutSources_MarkedAsAddedByYou()
    {
        await StartAsUserAsync();

        var answer = await AddOkAsync(_token, [], ShoppingSeed.Sugar);

        Counts(answer).ShouldBe((1, 0, 0, 1));
        var sugar = ItemOf(await ListAsync(_token), ShoppingSeed.Sugar);
        sugar.GetProperty("isManual").GetBoolean().ShouldBeTrue();
        sugar.GetProperty("sources").GetArrayLength().ShouldBe(0);
        sugar.GetProperty("total").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    // ---------------------------------------------------------------- what is rejected

    [Fact]
    public async Task AnOptionalIngredient_IsAccepted_BecauseEveryLineKindCounts()
    {
        await StartAsUserAsync();

        // Basil is the soup's optional garnish: chosen mode accepts required, optional and pantry lines alike.
        var answer = await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Basil);

        Counts(answer).ShouldBe((2, 0, 0, 2));
        ProductIdsOf(await ListAsync(_token)).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Basil], ignoreOrder: true);
    }

    [Fact]
    public async Task AProductNoGivenRecipeRequires_Is400()
    {
        await StartAsUserAsync();

        using var response = await AddAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Flour);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["productIds[0]"]);
    }

    [Fact]
    public async Task AProduct_IsAccepted_WhenAnyGivenRecipeRequiresIt_EvenIfAnotherListsItAsOptional()
    {
        await StartAsUserAsync();
        // The soup lists basil as optional; give the stew a required basil line.
        await WithDbAsync(async db =>
        {
            db.RecipeIngredients.Add(new RecipeIngredient
            {
                Id = Guid.NewGuid(),
                RecipeId = ShoppingSeed.Stew,
                ProductId = ShoppingSeed.Basil,
                Position = 3,
                Quantity = Quantity.Of(1, Unit.Bunch),
                IsOptional = false,
            });
            await db.SaveChangesAsync(Token);
        });

        var answer = await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Stew], ShoppingSeed.Basil);

        Counts(answer).ShouldBe((1, 0, 0, 1));
        // Chosen mode takes every line that names the product (optional or required): the soup's optional garnish is a source too.
        SourceRecipeIds(ItemOf(await ListAsync(_token), ShoppingSeed.Basil)).ShouldBe([ShoppingSeed.Soup, ShoppingSeed.Stew], ignoreOrder: true);
    }

    [Fact]
    public async Task AnUnknownRecipe_Is404()
    {
        await StartAsUserAsync();

        using var response = await AddAsync(_token, [Guid.NewGuid()], ShoppingSeed.Tomato);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AnUnknownProduct_Is404_ForARecipeAddAndAManualAdd()
    {
        await StartAsUserAsync();

        using var withRecipe = await AddAsync(_token, [ShoppingSeed.Soup], Guid.NewGuid());
        using var manual = await AddAsync(_token, [], Guid.NewGuid());

        await withRecipe.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await manual.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AManualAddOfAPendingReviewProduct_Is404()
    {
        await StartAsUserAsync();

        using var response = await AddAsync(_token, [], ShoppingSeed.Mystery);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task ARecipeThatIsNotListed_Is404()
    {
        await StartAsUserAsync();
        await WithDbAsync(async db =>
        {
            await db.RecipeTranslations
                .Where(t => t.RecipeId == ShoppingSeed.HideMe && t.Lang == Language.En)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Draft), Token);
        });
        await ReloadIndexAsync();

        using var response = await AddAsync(_token, [ShoppingSeed.HideMe], ShoppingSeed.Tomato);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- merging

    [Fact]
    public async Task AddingTheSameAgain_ChangesNothing_AndKeepsACheckedItemChecked()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();
        var before = await ListAsync(_token);

        var again = await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);

        Counts(again).ShouldBe((0, 0, 2, 2));
        var after = await ListAsync(_token);
        ItemOf(after, ShoppingSeed.Tomato).GetProperty("isChecked").GetBoolean().ShouldBeTrue("an add that changes nothing leaves the tick");
        ItemOf(after, ShoppingSeed.Tomato).GetProperty("addedAt").GetDateTimeOffset().ShouldBe(ItemOf(before, ShoppingSeed.Tomato).GetProperty("addedAt").GetDateTimeOffset());
        after.GetProperty("checkedCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task ANewRecipeSource_MergesIntoTheItem_UnChecksIt_AndSumsTheAmounts()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();

        var answer = await AddOkAsync(_token, [ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        Counts(answer).ShouldBe((0, 1, 0, 1));
        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        tomato.GetProperty("isChecked").GetBoolean().ShouldBeFalse("there is something new to buy");
        SourceRecipeIds(tomato).ShouldBe([ShoppingSeed.Soup, ShoppingSeed.Pasta], ignoreOrder: true);
        TotalOf(tomato).ShouldBe("350 gram");
    }

    [Fact]
    public async Task TheManualMark_OnARecipeItem_IsAnUpdate_UnChecksIt_AndNeverGoesBack()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();

        var manual = await AddOkAsync(_token, [], ShoppingSeed.Tomato);
        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);

        Counts(manual).ShouldBe((0, 1, 0, 1));
        tomato.GetProperty("isManual").GetBoolean().ShouldBeTrue();
        tomato.GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        SourceRecipeIds(tomato).ShouldBe([ShoppingSeed.Soup], "the recipe source stays");
        TotalOf(tomato).ShouldBe("200 gram");

        // Again by hand: nothing new. From a recipe again: the mark stays.
        Counts(await AddOkAsync(_token, [], ShoppingSeed.Tomato)).ShouldBe((0, 0, 1, 1));
        Counts(await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato)).ShouldBe((0, 0, 1, 1));
        ItemOf(await ListAsync(_token), ShoppingSeed.Tomato).GetProperty("isManual").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ARecipeAdd_OnAManualItem_AddsTheSource_KeepsTheManualMark_AndUnChecks()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [], ShoppingSeed.Tomato);
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();

        var answer = await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        Counts(answer).ShouldBe((0, 1, 0, 1));
        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        tomato.GetProperty("isManual").GetBoolean().ShouldBeTrue();
        tomato.GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        TotalOf(tomato).ShouldBe("200 gram");
    }

    [Fact]
    public async Task AMixedAdd_CountsAddedUpdatedAndAlreadyOnTheListSeparately()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);
        await AddOkAsync(_token, [ShoppingSeed.Pasta], ShoppingSeed.Salt);

        var answer = await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Flour);

        // tomato has both recipes already (unchanged); salt gains the soup (updated); flour is new (added).
        Counts(answer).ShouldBe((1, 1, 1, 3));
    }

    [Fact]
    public async Task Amounts_AreCopiedOnce_AndNeverRefreshedWhenTheRecipeChanges()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        await WithDbAsync(async db =>
        {
            await db.RecipeIngredients
                .Where(i => i.RecipeId == ShoppingSeed.Soup && i.ProductId == ShoppingSeed.Tomato)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity.Amount, 999m), Token);
        });

        var again = await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        Counts(again).ShouldBe((0, 0, 1, 1));
        TotalOf(ItemOf(await ListAsync(_token), ShoppingSeed.Tomato)).ShouldBe("200 gram");
    }

    [Fact]
    public async Task ItemsAreListedOldestFirst_AndAMergeKeepsTheOriginalAddedAt()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [], ShoppingSeed.Sugar);
        App.Clock.Advance(TimeSpan.FromMinutes(5));
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        App.Clock.Advance(TimeSpan.FromMinutes(5));
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Salt);
        App.Clock.Advance(TimeSpan.FromMinutes(5));

        // A merge into the first item must not move it to the end.
        await AddOkAsync(_token, [], ShoppingSeed.Sugar);
        await AddOkAsync(_token, [ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        ProductIdsOf(await ListAsync(_token)).ShouldBe([ShoppingSeed.Sugar, ShoppingSeed.Tomato, ShoppingSeed.Salt]);
    }

    // ---------------------------------------------------------------- amounts end to end

    [Fact]
    public async Task TwoRecipesInGrams_SumTo350Grams_AndEachSourceKeepsItsOwnAmount()
    {
        await StartAsUserAsync();

        await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        TotalOf(tomato).ShouldBe("350 gram");
        var perSource = tomato.GetProperty("sources").EnumerateArray()
            .ToDictionary(s => s.GetProperty("recipeId").GetGuid(), s => Amount(s.GetProperty("quantities").EnumerateArray().Single()));
        perSource[ShoppingSeed.Soup].ShouldBe("200 gram");
        perSource[ShoppingSeed.Pasta].ShouldBe("150 gram");
    }

    [Fact]
    public async Task MillilitresAndLitres_AddUpAndShowInLitresFromAThousand()
    {
        await StartAsUserAsync();

        // pasta 600 ml + cake 0.4 l = 1000 ml = 1 l.
        await AddOkAsync(_token, [ShoppingSeed.Pasta, ShoppingSeed.Cake], ShoppingSeed.Milk);

        TotalOf(ItemOf(await ListAsync(_token), ShoppingSeed.Milk)).ShouldBe("1 litre");
    }

    [Fact]
    public async Task ARecipeThatListsTheProductTwice_SumsBothLines()
    {
        await StartAsUserAsync();

        await AddOkAsync(_token, [ShoppingSeed.Pasta, ShoppingSeed.Cake], ShoppingSeed.Flour);

        // pasta 300 g + cake 200 g + cake 50 g.
        var flour = ItemOf(await ListAsync(_token), ShoppingSeed.Flour);
        TotalOf(flour).ShouldBe("550 gram");
        var cake = flour.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("recipeId").GetGuid() == ShoppingSeed.Cake);
        Amount(cake.GetProperty("quantities").EnumerateArray().Single()).ShouldBe("250 gram");
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count(s => s.ProductId == ShoppingSeed.Flour)))).ShouldBe(3);
    }

    [Fact]
    public async Task GramsAndTablespoons_HaveNoTotal_ButEverySourceListsItsAmount()
    {
        await StartAsUserAsync();

        await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Stew], ShoppingSeed.Tomato);

        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        tomato.GetProperty("total").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        tomato.GetProperty("sources").EnumerateArray()
            .Select(s => Amount(s.GetProperty("quantities").EnumerateArray().Single()))
            .ShouldBe(["200 gram", "2 tablespoon"], ignoreOrder: true);
    }

    [Fact]
    public async Task PiecesFromTwoRecipes_AddUp()
    {
        await StartAsUserAsync();

        await AddOkAsync(_token, [ShoppingSeed.Cake, ShoppingSeed.Stew], ShoppingSeed.Egg);

        TotalOf(ItemOf(await ListAsync(_token), ShoppingSeed.Egg)).ShouldBe("4 piece");
    }
}
