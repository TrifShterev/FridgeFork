using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.UserSubmissions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.UserRecipes;

/// <summary>
/// The admin's approval of a user recipe (<see cref="ApproveUserRecipeHandler"/>): which visibility it gets. An approval
/// gives what the author asked for (<c>RequestedVisibility</c>), kept through a rejection, and Public when nothing was asked.
/// Pure: a fake store records the moderation command, no database.
/// </summary>
public sealed class ApproveUserRecipeTests
{
    private static readonly Guid RecipeId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");
    private static readonly Guid AuthorId = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");
    private static readonly Guid AdminId = Guid.Parse("cccccccc-0000-0000-0000-000000000002");

    // ---------------------------------------------------------------- fakes

    private sealed class AdminCaller : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? UserId { get; } = AdminId;

        public Guid? SessionId => null;

        public bool IsInRole(string role) => role is Roles.Admin or Roles.Pro or Roles.User;

        public bool HasMultiFactor => true;

        public bool HasOpsKey => false;

        public string? IpAddress => null;
    }

    /// <summary>The admin read side: returns one record (or nothing for another id).</summary>
    private sealed class FakeAdminRecipes(AdminRecipeRecord? record) : IAdminRecipeStore
    {
        public Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken) =>
            Task.FromResult(record is not null && recipeId == record.Id ? record : null);

        public Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>The user-recipe write side: records the moderation command and nothing else is used by the handler.</summary>
    private sealed class FakeUserRecipes : IUserRecipeStore
    {
        public List<UserRecipeModeration> Moderations { get; } = [];

        public Task<RecipeVersion> SetModerationAsync(UserRecipeModeration command, CancellationToken cancellationToken)
        {
            Moderations.Add(command);
            return Task.FromResult(new RecipeVersion([1], new Dictionary<Language, byte[]>()));
        }

        public Task<int> CountSubmissionsSinceAsync(Guid userId, DateTime sinceUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RecordSubmissionAsync(Guid userId, Guid? recipeId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid> CreateAsync(UserRecipeCreate command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RecipeVersion> UpdateAsync(UserRecipeUpdate command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AdminRecipeRecord?> GetAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<UserRecipeSummary>> ListByAuthorAsync(Guid authorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RecipeVersion> ReplaceMachineTranslationsAsync(UserRecipeMachineTranslations command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RecipeVersion> RequestVisibilityAsync(UserRecipeVisibilityRequest command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RecipeVersion> DeclineVisibilityRequestAsync(UserRecipeVisibilityDecline command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAsync(UserRecipeDelete command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DiscardAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<UserSubmissionPage> ListPendingAsync(int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountPendingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    // ---------------------------------------------------------------- builders

    /// <summary>A user recipe with the author's requested visibility; the translations are not what this handler checks.</summary>
    private static AdminRecipeRecord UserRecipe(Visibility visibility, Visibility? requested) =>
        new(RecipeId, "author-recipe", null, null, ClassificationStatus.Unclassified, null, null, 30, 2, [], [], [])
        {
            Origin = Origin.User,
            AuthorId = AuthorId,
            Visibility = visibility,
            RequestedVisibility = requested,
            RowVersion = [1, 2, 3, 4, 5, 6, 7, 8],
        };

    private static ApproveUserRecipeHandler Handler(FakeUserRecipes store, AdminRecipeRecord? record)
    {
        var catalogue = new CatalogueIndex(TimeProvider.System);
        var index = new CatalogueIndexUpdater(
            new CatalogueIndexRefresher(new EmptyCatalogueReader(), catalogue),
            NullLogger<CatalogueIndexUpdater>.Instance);
        return new ApproveUserRecipeHandler(store, new FakeAdminRecipes(record), index, new AdminCaller());
    }

    private static ApproveUserRecipeCommand Command() =>
        new(RecipeId, RecipeVersionTag.Format(new RecipeVersion([1, 2, 3, 4, 5, 6, 7, 8], new Dictionary<Language, byte[]>())));

    /// <summary>Reads the <c>visibility</c> the audit row records ("private" or "public").</summary>
    private static string AuditedVisibility(UserRecipeModeration moderation) =>
        JsonDocument.Parse(moderation.AuditDetailsJson).RootElement.GetProperty("visibility").GetString()!;

    private sealed class EmptyCatalogueReader : ICatalogueReader
    {
        public Task<CatalogueSnapshot> ReadAllAsync(CancellationToken cancellationToken) => Task.FromResult(CatalogueSnapshot.Empty);

        public Task<CatalogueSnapshot> ReadRecipesAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            Task.FromResult(CatalogueSnapshot.Empty);
    }

    // ---------------------------------------------------------------- the rule

    [Theory]
    [InlineData(Visibility.Pending, Visibility.Private, Visibility.Private)]
    [InlineData(Visibility.Pending, Visibility.Public, Visibility.Public)]
    [InlineData(Visibility.Pending, null, Visibility.Public)]
    [InlineData(Visibility.Rejected, Visibility.Private, Visibility.Private)]
    [InlineData(Visibility.Rejected, Visibility.Public, Visibility.Public)]
    [InlineData(Visibility.Rejected, null, Visibility.Public)]
    public async Task AnApproval_GivesTheRequestedVisibility_AndPublicWhenNoneWasAsked(Visibility current, Visibility? requested, Visibility expected)
    {
        var store = new FakeUserRecipes();

        await Handler(store, UserRecipe(current, requested)).HandleAsync(Command(), CancellationToken.None);

        var moderation = store.Moderations.Single();
        moderation.NewVisibility.ShouldBe(expected);
        moderation.Note.ShouldBeNull();
        moderation.Action.ShouldBe(AuditActions.UserRecipeApprove);
        AuditedVisibility(moderation).ShouldBe(expected == Visibility.Private ? "private" : "public");
    }

    [Fact]
    public async Task ARejectedPrivateRecipe_IsApprovedAsPrivate_NotAsPublic()
    {
        // The author chose Private, an admin rejected it, then approved it directly: it stays private.
        var store = new FakeUserRecipes();

        await Handler(store, UserRecipe(Visibility.Rejected, Visibility.Private)).HandleAsync(Command(), CancellationToken.None);

        store.Moderations.Single().NewVisibility.ShouldBe(Visibility.Private);
    }

    [Fact]
    public async Task AnApprovedVisibilityChange_SwitchesToTheRequestedVisibility_AsAChange()
    {
        var store = new FakeUserRecipes();

        await Handler(store, UserRecipe(Visibility.Public, Visibility.Private)).HandleAsync(Command(), CancellationToken.None);

        var moderation = store.Moderations.Single();
        moderation.NewVisibility.ShouldBe(Visibility.Private);
        JsonDocument.Parse(moderation.AuditDetailsJson).RootElement.GetProperty("kind").GetString().ShouldBe("visibilityChange");
    }

    [Fact]
    public async Task ANewRecipe_IsAuditedAsANewRecipe()
    {
        var store = new FakeUserRecipes();

        await Handler(store, UserRecipe(Visibility.Pending, Visibility.Private)).HandleAsync(Command(), CancellationToken.None);

        JsonDocument.Parse(store.Moderations.Single().AuditDetailsJson).RootElement.GetProperty("kind").GetString().ShouldBe("newRecipe");
    }

    [Fact]
    public async Task AnUnknownRecipe_IsNotFound_AndNothingIsWritten()
    {
        var store = new FakeUserRecipes();

        await Should.ThrowAsync<EntityNotFoundException>(() => Handler(store, record: null).HandleAsync(Command(), CancellationToken.None));

        store.Moderations.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMissingIfMatch_IsRefused_BeforeAnyWrite()
    {
        var store = new FakeUserRecipes();

        await Should.ThrowAsync<PreconditionRequiredException>(() =>
            Handler(store, UserRecipe(Visibility.Pending, Visibility.Private))
                .HandleAsync(new ApproveUserRecipeCommand(RecipeId, IfMatch: null), CancellationToken.None));

        store.Moderations.ShouldBeEmpty();
    }
}
