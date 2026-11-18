using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Saved;

/// <summary>
/// Saving the caller's own approved recipe (<see cref="SaveRecipeHandler"/>): an own Public or Private recipe is saved with no
/// cap at any plan (own recipes never count against the saved-recipe limit), while a recipe of another author that is not in
/// the catalogue index is unknown (404). The cap still applies to catalogue recipes.
/// </summary>
public sealed class OwnRecipeSaveTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = TestCaller.DefaultUserId;
    private static readonly Guid OwnPrivate = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid Foreign = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000002");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CatalogueIndex Catalogue() => new TestCatalogue().Recipe("main", Course.Main, "x", ["b"]).Index();

    private static OwnRecipeCard Card(Guid id, Visibility visibility) => new(
        id,
        "own-" + id.ToString("N")[..6],
        visibility,
        Course.Main,
        null,
        20,
        Difficulty.Easy,
        2,
        null,
        1,
        [new OwnRecipeTitle(Language.En, "Own soup", TranslationStatus.Machine)]);

    private static SaveRecipeHandler Handler(FakeSavedItemsStore store, FakeOwnRecipeCards ownCards, TestCaller caller) =>
        new(store, ownCards, Catalogue(), new SavedItemsPlanSync(store, caller, new FixedUtcClock(Now)), new PlanLimitsOptions());

    [Theory]
    [InlineData(Visibility.Public)]
    [InlineData(Visibility.Private)]
    public async Task SavingAnOwnApprovedRecipe_HasNoCap_AtAnyPlan(Visibility visibility)
    {
        var store = new FakeSavedItemsStore();
        var ownCards = new FakeOwnRecipeCards();
        ownCards.Cards.Add((Owner, Card(OwnPrivate, visibility)));

        await Handler(store, ownCards, TestCaller.At(RoleLevel.User)).HandleAsync(new SavedRecipeCommand(OwnPrivate), Token);

        // The sync runs first; the save itself is passed no cap (null), which the store treats as "no limit".
        store.Calls.ShouldContain(nameof(FakeSavedItemsStore.SaveRecipeAsync));
        store.LastRecipeLimit.ShouldBeNull();
    }

    [Fact]
    public async Task SavingAnotherAuthorsPrivateRecipe_IsUnknown_404()
    {
        var store = new FakeSavedItemsStore();
        var ownCards = new FakeOwnRecipeCards();
        // The card belongs to someone else: the reader never returns it for this caller.
        ownCards.Cards.Add((Guid.Parse("bbbbbbbb-0000-4000-8000-000000000009"), Card(Foreign, Visibility.Private)));

        await Should.ThrowAsync<EntityNotFoundException>(() => Handler(store, ownCards, TestCaller.At(RoleLevel.User)).HandleAsync(new SavedRecipeCommand(Foreign), Token));
        store.Calls.ShouldNotContain(nameof(FakeSavedItemsStore.SaveRecipeAsync));
    }

    [Fact]
    public async Task SavingACatalogueRecipe_StillUsesTheTierCap()
    {
        var store = new FakeSavedItemsStore();
        var catalogueId = TestCatalogue.R("main");

        await Handler(store, new FakeOwnRecipeCards(), TestCaller.At(RoleLevel.User)).HandleAsync(new SavedRecipeCommand(catalogueId), Token);

        store.LastRecipeLimit.ShouldBe(1);
    }

    [Fact]
    public async Task SavingARecipe_ReadsOwnershipOnceForTheOneId()
    {
        // The handler asks the owner-card reader once, for the one id, before it checks the index.
        var store = new FakeSavedItemsStore();
        var ownCards = new FakeOwnRecipeCards();
        ownCards.Cards.Add((Owner, Card(OwnPrivate, Visibility.Private)));

        await Handler(store, ownCards, TestCaller.At(RoleLevel.User)).HandleAsync(new SavedRecipeCommand(OwnPrivate), Token);

        ownCards.Calls.ShouldBe(1);
    }
}
