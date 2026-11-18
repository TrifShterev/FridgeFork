using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>
/// The recipe page's access rule (<see cref="GetRecipeHandler"/>): a user recipe that is not listed (private, pending or
/// rejected) is served to its author and to Admin and above, and to nobody else; a catalogue recipe that is not listed is
/// never served to anyone but still 404s for guests. <c>isMine</c> and the byline come from the reader's record.
/// </summary>
public sealed class GetRecipeAccessTests
{
    private static readonly Guid Author = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Stranger = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid RecipeId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private sealed class StubReader(RecipeDetailRecord record) : IRecipeDetailReader
    {
        public Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken) =>
            Task.FromResult(record.Slug == slug ? record : null);
    }

    private static RecipeDetailRecord Record(Origin origin, Visibility visibility, string? authorName = "Cook Two", Guid? authorId = null) => new(
        RecipeId,
        "soup",
        origin,
        visibility,
        Course.Starter,
        "x",
        20,
        null,
        null,
        Difficulty.Easy,
        2,
        null,
        null,
        new Dictionary<Language, TranslationStatus>
        {
            [Language.Bg] = TranslationStatus.Source,
            [Language.En] = TranslationStatus.Machine,
            [Language.Fi] = TranslationStatus.Machine,
        },
        new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        new RecipeDetailText(Language.En, "Soup", null, [], []))
    {
        AuthorId = origin == Origin.User ? authorId ?? Author : null,
        AuthorName = authorName,
    };

    private static async Task<RecipeDetailDto?> GetAsync(RecipeDetailRecord record, ICurrentUser caller)
    {
        var handler = new GetRecipeHandler(new StubReader(record), new CatalogueIndex(TimeProvider.System), caller);
        return await handler.HandleAsync(new GetRecipeQuery("soup", null), Language.En, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public async Task TheAuthor_OpensTheirOwnUnlistedRecipe_AndIsMarkedAsTheOwner(Visibility visibility)
    {
        var dto = await GetAsync(Record(Origin.User, visibility), TestCaller.At(RoleLevel.User, Author));

        dto.ShouldNotBeNull();
        dto.Visibility.ShouldBe(visibility);
        dto.IsMine.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public async Task AGuest_IsNotShownAnUnlistedUserRecipe(Visibility visibility)
    {
        (await GetAsync(Record(Origin.User, visibility), TestCaller.Guest)).ShouldBeNull();
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public async Task AnotherUser_IsNotShownAnUnlistedUserRecipe_LikeAnUnknownOne(Visibility visibility)
    {
        (await GetAsync(Record(Origin.User, visibility), TestCaller.At(RoleLevel.Premium, Stranger))).ShouldBeNull();
    }

    [Theory]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task AnAdmin_IsShownAnUnlistedUserRecipe_ButIsNotMarkedAsTheOwner(RoleLevel level)
    {
        var dto = await GetAsync(Record(Origin.User, Visibility.Private), TestCaller.At(level));

        dto.ShouldNotBeNull();
        dto.IsMine.ShouldBeFalse();
    }

    [Fact]
    public async Task AnAdmin_IsNotShownAnUnlistedCatalogueRecipe()
    {
        (await GetAsync(Record(Origin.Catalogue, Visibility.Private), TestCaller.At(RoleLevel.SuperAdmin))).ShouldBeNull();
    }

    [Fact]
    public async Task AuthorOfAPrivateCatalogueRecipe_Is404_BecauseOnlyUserRecipesHaveAnAuthorRule()
    {
        (await GetAsync(Record(Origin.Catalogue, Visibility.Private, authorId: Author), TestCaller.At(RoleLevel.User, Author))).ShouldBeNull();
    }

    [Fact]
    public async Task APublicUserRecipe_IsShownToAGuest_WithItsByline()
    {
        var dto = await GetAsync(Record(Origin.User, Visibility.Public, authorName: "Cook Two"), TestCaller.Guest);

        dto.ShouldNotBeNull();
        dto.AuthorName.ShouldBe("Cook Two");
        dto.IsMine.ShouldBeFalse();
    }

    [Fact]
    public async Task AnAuthorWhoseAccountWasDeleted_HasNoByline_EvenOnTheirOwnPublicRecipe()
    {
        // The reader leaves AuthorName null once the account is soft-deleted; the handler passes null through.
        var dto = await GetAsync(Record(Origin.User, Visibility.Public, authorName: null), TestCaller.Guest);

        dto.ShouldNotBeNull();
        dto.AuthorName.ShouldBeNull();
    }

    [Fact]
    public async Task AGuest_IsNeverMarkedAsTheOwner()
    {
        var dto = await GetAsync(Record(Origin.User, Visibility.Public), TestCaller.Guest);

        dto.ShouldNotBeNull().IsMine.ShouldBeFalse();
    }
}
