using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Companies;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Companies.CompanyTestData;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>
/// The recipe page's company rule (<see cref="GetRecipeHandler"/>): an approved <b>Private</b> user recipe is also served to the
/// author's colleagues (<c>isCompanyShared</c>), never a Pending or Rejected one, never to an outsider, a guest, or when the
/// two do not share an organization (the directory decides, from the database).
/// </summary>
public sealed class GetRecipeAccessCompanyTests
{
    private static readonly Guid RecipeId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private sealed class StubReader(RecipeDetailRecord record) : IRecipeDetailReader
    {
        public Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken) =>
            Task.FromResult(record.Slug == slug ? record : null);
    }

    private static RecipeDetailRecord Record(Origin origin, Visibility visibility, Guid authorId) => new(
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
        AuthorId = origin == Origin.User ? authorId : null,
        AuthorName = "Colleague",
    };

    private static FakeCompanyDirectory Colleagues()
    {
        var directory = new FakeCompanyDirectory();
        directory.Sharing.Add((CompanyAdminId, MemberId));
        directory.Sharing.Add((MemberId, CompanyAdminId));
        return directory;
    }

    private static Task<RecipeDetailDto?> GetAsync(RecipeDetailRecord record, ICurrentUser caller, FakeCompanyDirectory? directory = null) =>
        new GetRecipeHandler(new StubReader(record), new CatalogueIndex(TimeProvider.System), caller, companies: directory)
            .HandleAsync(new GetRecipeQuery("soup", null), Language.En, TestContext.Current.CancellationToken);

    [Fact]
    public async Task AColleague_OpensAnApprovedPrivateRecipe_MarkedAsCompanyShared()
    {
        var dto = await GetAsync(Record(Origin.User, Visibility.Private, MemberId), TestCaller.At(RoleLevel.User, CompanyAdminId), Colleagues());

        dto.ShouldNotBeNull();
        dto.IsCompanyShared.ShouldBeTrue();
        dto.IsMine.ShouldBeFalse();
        dto.Visibility.ShouldBe(Visibility.Private);
    }

    [Fact]
    public async Task TheAuthor_OpensTheirOwnPrivateRecipe_NotMarkedAsCompanyShared()
    {
        var dto = await GetAsync(Record(Origin.User, Visibility.Private, MemberId), TestCaller.At(RoleLevel.User, MemberId), Colleagues());

        dto.ShouldNotBeNull();
        dto.IsMine.ShouldBeTrue();
        dto.IsCompanyShared.ShouldBeFalse();
    }

    [Fact]
    public async Task AnOutsider_Is404_LikeAnUnknownRecipe()
    {
        (await GetAsync(Record(Origin.User, Visibility.Private, MemberId), TestCaller.At(RoleLevel.Premium, OutsiderId), Colleagues())).ShouldBeNull();
    }

    [Fact]
    public async Task AGuest_Is404()
    {
        (await GetAsync(Record(Origin.User, Visibility.Private, MemberId), TestCaller.Guest, Colleagues())).ShouldBeNull();
    }

    [Theory]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public async Task AColleague_NeverSeesAPendingOrRejectedRecipe(Visibility visibility)
    {
        (await GetAsync(Record(Origin.User, visibility, MemberId), TestCaller.At(RoleLevel.User, CompanyAdminId), Colleagues())).ShouldBeNull();
    }

    [Fact]
    public async Task AColleague_AfterTheAuthorWasDeleted_Is404()
    {
        // The directory reports "no longer sharing" once the author is soft-deleted.
        (await GetAsync(Record(Origin.User, Visibility.Private, MemberId), TestCaller.At(RoleLevel.User, CompanyAdminId), new FakeCompanyDirectory()))
            .ShouldBeNull();
    }

    [Fact]
    public async Task WithoutADirectory_ThePrivateRecipeStaysHidden()
    {
        (await GetAsync(Record(Origin.User, Visibility.Private, MemberId), TestCaller.At(RoleLevel.User, CompanyAdminId))).ShouldBeNull();
    }

    [Fact]
    public async Task ACatalogueRecipe_IsNeverCompanyShared()
    {
        (await GetAsync(Record(Origin.Catalogue, Visibility.Private, MemberId), TestCaller.At(RoleLevel.User, CompanyAdminId), Colleagues())).ShouldBeNull();
    }

    [Fact]
    public async Task APublicRecipe_IsNotMarkedAsCompanyShared_EvenForAColleague()
    {
        var dto = await GetAsync(Record(Origin.User, Visibility.Public, MemberId), TestCaller.At(RoleLevel.User, CompanyAdminId), Colleagues());

        dto.ShouldNotBeNull();
        dto.IsCompanyShared.ShouldBeFalse();
    }
}
