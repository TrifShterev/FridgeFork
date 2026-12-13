using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Ratings;
using FridgeFork.Application.Tests.Saved;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Companies;

/// <summary>
/// <c>OwnRecipeCard.IsOwn</c> decides what only the author may do now that the reader also returns a colleague's shared
/// private recipe: the self-rating block, and the exemption from the saved-recipe cap. A colleague's card (IsOwn = false) is
/// rateable and counts against the cap.
/// </summary>
public sealed class IsOwnSemanticsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Me = TestCaller.DefaultUserId;
    private static readonly Guid SharedRecipe = TestCatalogue.R("shared");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static OwnRecipeCard Card(bool isOwn) => new(
        SharedRecipe,
        "shared-pie",
        Visibility.Private,
        Course.Dessert,
        null,
        20,
        Difficulty.Easy,
        2,
        null,
        1,
        [new OwnRecipeTitle(Language.En, "Shared pie", TranslationStatus.Machine)])
    {
        IsOwn = isOwn,
    };

    private static CatalogueIndex Index() => new TestCatalogue()
        .Recipe("shared", Course.Dessert, "x", ["b"], origin: Origin.User)
        .Index();

    // ---------------------------------------------------------------- ratings

    private static RateRecipeHandler RateHandler(FakeOwnRecipeCards cards, FakeRecipeRatingStore store) =>
        new(store, cards, Index(), new RecipeRatingCache(), TestCaller.At(RoleLevel.User), new FixedUtcClock(Now));

    [Fact]
    public async Task TheAuthorsOwnCard_BlocksTheSelfRating()
    {
        var cards = new FakeOwnRecipeCards();
        cards.Cards.Add((Me, Card(isOwn: true)));

        var ex = await Should.ThrowAsync<StateConflictException>(
            () => RateHandler(cards, new FakeRecipeRatingStore()).HandleAsync(new RateRecipeCommand(SharedRecipe, 5), Token));

        ex.Code.ShouldBe("rating-own-recipe");
    }

    [Fact]
    public async Task AColleaguesSharedCard_DoesNotBlockTheRating()
    {
        var cards = new FakeOwnRecipeCards();
        cards.Cards.Add((Me, Card(isOwn: false)));
        var store = new FakeRecipeRatingStore();

        await RateHandler(cards, store).HandleAsync(new RateRecipeCommand(SharedRecipe, 4), Token);

        store.Votes[(Me, SharedRecipe)].ShouldBe((byte)4);
    }

    // ---------------------------------------------------------------- saves

    private static SaveRecipeHandler SaveHandler(FakeSavedItemsStore store, FakeOwnRecipeCards cards, TestCaller caller) =>
        new(store, cards, Index(), new SavedItemsPlanSync(store, caller, new FixedUtcClock(Now)), new PlanLimitsOptions());

    [Fact]
    public async Task AnOwnRecipe_IsExemptFromTheSavedCap()
    {
        var store = new FakeSavedItemsStore();
        var cards = new FakeOwnRecipeCards();
        cards.Cards.Add((Me, Card(isOwn: true)));

        await SaveHandler(store, cards, TestCaller.At(RoleLevel.User)).HandleAsync(new SavedRecipeCommand(SharedRecipe), Token);

        store.LastRecipeLimit.ShouldBeNull();
    }

    [Theory]
    [InlineData(RoleLevel.User, 1)]
    [InlineData(RoleLevel.Pro, 49)]
    [InlineData(RoleLevel.Premium, 99)]
    public async Task AColleaguesSharedRecipe_CountsAgainstTheTierCap(RoleLevel level, int cap)
    {
        var store = new FakeSavedItemsStore();
        var cards = new FakeOwnRecipeCards();
        cards.Cards.Add((Me, Card(isOwn: false)));

        await SaveHandler(store, cards, TestCaller.At(level)).HandleAsync(new SavedRecipeCommand(SharedRecipe), Token);

        store.LastRecipeLimit.ShouldBe(cap);
    }
}
