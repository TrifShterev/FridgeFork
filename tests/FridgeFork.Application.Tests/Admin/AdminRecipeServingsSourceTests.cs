using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>
/// The servings source an admin write stores (nutrition plan section 5.6): Admin on create and when an update
/// changes the base servings, null (keep the stored value) when it does not. Pure: fake store and editor.
/// </summary>
public sealed class AdminRecipeServingsSourceTests
{
    private static readonly Guid RecipeId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private sealed class AdminCaller : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? UserId { get; } = Guid.Parse("cccccccc-0000-0000-0000-000000000002");

        public Guid? SessionId => null;

        public bool IsInRole(string role) => role is Roles.Admin or Roles.Pro or Roles.User;

        public bool HasMultiFactor => true;

        public bool HasOpsKey => false;

        public string? IpAddress => null;
    }

    private sealed class FakeStore(AdminRecipeRecord record) : IAdminRecipeStore
    {
        public Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult<AdminRecipeRecord?>(record);

        public Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken) => Task.FromResult<byte[]>([9]);

        public Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeEditor : IAdminRecipeEditor
    {
        public List<AdminRecipeCreate> Creates { get; } = [];

        public List<AdminRecipeUpdate> Updates { get; } = [];

        public Task<IReadOnlySet<Guid>> FindExistingProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(productIds.ToHashSet());

        public Task<Guid> CreateAsync(AdminRecipeCreate command, CancellationToken cancellationToken)
        {
            Creates.Add(command);
            return Task.FromResult(RecipeId);
        }

        public Task UpdateAsync(AdminRecipeUpdate command, CancellationToken cancellationToken)
        {
            Updates.Add(command);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RestoreAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> SetPhotoAsync(AdminRecipePhotoSet command, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<string> ClearPhotoAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.FromResult("recipes/x.webp");
    }

    private static AdminRecipeRecord Record(int servings) =>
        new(
            RecipeId,
            "a-recipe",
            null,
            null,
            ClassificationStatus.Unclassified,
            null,
            null,
            30,
            servings,
            [new AdminRecipeTranslation(Language.Bg, "Title", null, TranslationStatus.Source, null, null, null, [1])],
            [],
            [])
        {
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            RowVersion = [1, 2, 3, 4, 5, 6, 7, 8],
        };

    private static AdminRecipeWriteRequest Body(int servings) =>
        new(servings, 30, null, null, null, null, null, null, null, [new AdminRecipeTextRequest(Language.Bg, "Title", null)], [], []);

    [Fact]
    public async Task Create_StoresServingsSourceAdmin()
    {
        var editor = new FakeEditor();
        var handler = new CreateAdminRecipeHandler(editor, new FakeStore(Record(4)), new CatalogueIndexUpdater(null!, NullLogger<CatalogueIndexUpdater>.Instance), new AdminCaller());

        await handler.HandleAsync(Body(4), CancellationToken.None);

        editor.Creates.ShouldHaveSingleItem().Content.ServingsSource.ShouldBe(ServingsSource.Admin);
    }

    [Theory]
    [InlineData(4, 6, ServingsSource.Admin)]
    [InlineData(4, 1, ServingsSource.Admin)]
    [InlineData(4, 4, null)]
    public async Task Update_StoresAdmin_OnlyWhenTheServingsChanged(int stored, int requested, ServingsSource? expected)
    {
        var record = Record(stored);
        var editor = new FakeEditor();
        var handler = new UpdateAdminRecipeHandler(editor, new FakeStore(record), new CatalogueIndexUpdater(null!, NullLogger<CatalogueIndexUpdater>.Instance), new AdminCaller());

        await handler.HandleAsync(new UpdateAdminRecipeCommand(RecipeId, RecipeVersionTag.Format(RecipeVersion.Of(record)), Body(requested)), CancellationToken.None);

        editor.Updates.ShouldHaveSingleItem().Content.ServingsSource.ShouldBe(expected);
    }
}
