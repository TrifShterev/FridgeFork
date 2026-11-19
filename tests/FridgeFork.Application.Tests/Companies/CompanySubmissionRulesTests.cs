using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.UserSubmissions;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;
using static FridgeFork.Application.Tests.Companies.CompanyTestData;

namespace FridgeFork.Application.Tests.Companies;

/// <summary>
/// The company admin's decisions on user recipes (<c>ApproveCompanySubmissionHandler</c> and friends): a recipe that becomes
/// private is theirs to decide, the company admin's OWN private recipe included; a public request (or none, which counts as
/// public) stays with the Admins (403 <c>company-public-approval-forbidden</c>); a recipe of another organization is 404.
/// The audit details carry <c>scope</c> = <c>company</c> and the organization id. Pure: fakes record the moderation.
/// </summary>
public sealed class CompanySubmissionRulesTests
{
    private static readonly Guid RecipeId = Guid.Parse("dddddddd-0000-0000-0000-0000000000f1");
    private static readonly byte[] Row = [1, 2, 3, 4, 5, 6, 7, 8];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- fakes

    private sealed class FakeAdminRecipes(AdminRecipeRecord? record) : IAdminRecipeStore
    {
        public Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken) =>
            Task.FromResult(record is not null && recipeId == record.Id ? record : null);

        public Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeUserRecipes : IUserRecipeStore
    {
        public List<UserRecipeModeration> Moderations { get; } = [];

        public List<UserRecipeVisibilityDecline> Declines { get; } = [];

        public Task<RecipeVersion> SetModerationAsync(UserRecipeModeration command, CancellationToken cancellationToken)
        {
            Moderations.Add(command);
            return Task.FromResult(new RecipeVersion(Row, new Dictionary<Language, byte[]>()));
        }

        public Task<RecipeVersion> DeclineVisibilityRequestAsync(UserRecipeVisibilityDecline command, CancellationToken cancellationToken)
        {
            Declines.Add(command);
            return Task.FromResult(new RecipeVersion(Row, new Dictionary<Language, byte[]>()));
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

        public Task DeleteAsync(UserRecipeDelete command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DiscardAsync(Guid recipeId, Guid authorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<UserSubmissionPage> ListPendingAsync(int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountPendingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>The organization scope of recipes: the ids of the recipes whose author is in each organization.</summary>
    private sealed class FakeSubmissionScope(Guid organizationId, params Guid[] recipes) : ICompanySubmissionReader
    {
        public Task<UserSubmissionPage> ListPendingPrivateAsync(Guid organization, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsInOrganizationAsync(Guid organization, Guid recipeId, CancellationToken cancellationToken) =>
            Task.FromResult(organization == organizationId && recipes.Contains(recipeId));
    }

    private sealed class EmptyCatalogueReader : ICatalogueReader
    {
        public Task<CatalogueSnapshot> ReadAllAsync(CancellationToken cancellationToken) => Task.FromResult(CatalogueSnapshot.Empty);

        public Task<CatalogueSnapshot> ReadRecipesAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            Task.FromResult(CatalogueSnapshot.Empty);
    }

    private sealed record Rig(
        FakeUserRecipes Store,
        ApproveCompanySubmissionHandler Approve,
        RejectCompanySubmissionHandler Reject,
        DeclineCompanyVisibilityChangeHandler Decline);

    /// <summary>A company whose admin and member exist; the recipe's author is in the caller's organization unless <paramref name="inScope"/> is false.</summary>
    private static Rig Build(AdminRecipeRecord? record, bool inScope = true, Guid? callerId = null)
    {
        var store = new FakeUserRecipes();
        var recipes = new FakeAdminRecipes(record);
        var scope = new FakeSubmissionScope(inScope ? OrgId : OtherOrgId, RecipeId);
        var directory = FakeCompanyDirectory.ForActiveCompany();
        var caller = CompanyAdminCaller(callerId);
        var index = new CatalogueIndexUpdater(
            new CatalogueIndexRefresher(new EmptyCatalogueReader(), new CatalogueIndex(TimeProvider.System)),
            NullLogger<CatalogueIndexUpdater>.Instance);
        return new Rig(
            store,
            new ApproveCompanySubmissionHandler(store, recipes, scope, directory, index, caller),
            new RejectCompanySubmissionHandler(store, recipes, scope, directory, caller),
            new DeclineCompanyVisibilityChangeHandler(store, recipes, scope, directory, caller));
    }

    private static AdminRecipeRecord UserRecipe(Visibility visibility, Visibility? requested, Guid? author = null) =>
        new(RecipeId, "member-recipe", null, null, ClassificationStatus.Unclassified, null, null, 30, 2, [], [], [])
        {
            Origin = Origin.User,
            AuthorId = author ?? MemberId,
            Visibility = visibility,
            RequestedVisibility = requested,
            RowVersion = Row,
        };

    private static string Tag() => RecipeVersionTag.Format(new RecipeVersion(Row, new Dictionary<Language, byte[]>()));

    private static ApproveUserRecipeCommand ApproveCommand(string? ifMatch = "") => new(RecipeId, ifMatch == "" ? Tag() : ifMatch);

    private static RejectUserRecipeCommand RejectCommand() => new(RecipeId, Tag(), new RejectUserRecipeRequest("Please add the steps."));

    private static DeclineVisibilityChangeCommand DeclineCommand() => new(RecipeId, Tag(), new DeclineVisibilityChangeRequest("Keep it public."));

    // ---------------------------------------------------------------- approve: private is allowed

    [Theory]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    [InlineData(Visibility.Public)]
    public async Task ARecipeThatAsksToBePrivate_IsApproved_AsPrivate(Visibility current)
    {
        var rig = Build(UserRecipe(current, Visibility.Private));

        await rig.Approve.HandleAsync(ApproveCommand(), Token);

        var moderation = rig.Store.Moderations.ShouldHaveSingleItem();
        moderation.NewVisibility.ShouldBe(Visibility.Private);
        moderation.Action.ShouldBe(AuditActions.UserRecipeApprove);
    }

    [Fact]
    public async Task TheCompanyAdminsOwnPrivateRecipe_IsApproved_ByThemselves()
    {
        // The author is the caller: the company admin approves their own private recipe.
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private, author: CompanyAdminId));

        await rig.Approve.HandleAsync(ApproveCommand(), Token);

        rig.Store.Moderations.ShouldHaveSingleItem().NewVisibility.ShouldBe(Visibility.Private);
    }

    [Fact]
    public async Task TheApproval_IsAudited_WithTheCompanyScopeAndTheOrganization()
    {
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private));

        await rig.Approve.HandleAsync(ApproveCommand(), Token);

        var details = JsonDocument.Parse(rig.Store.Moderations.Single().AuditDetailsJson).RootElement;
        details.GetProperty("scope").GetString().ShouldBe("company");
        details.GetProperty("organizationId").GetGuid().ShouldBe(OrgId);
        details.GetProperty("visibility").GetString().ShouldBe("private");
        rig.Store.Moderations.Single().Actor.ActorId.ShouldBe(CompanyAdminId);
    }

    // ---------------------------------------------------------------- the public / null / private-to-public refusals

    [Theory]
    [InlineData(Visibility.Pending, Visibility.Public)]
    [InlineData(Visibility.Pending, null)]
    [InlineData(Visibility.Rejected, null)]
    [InlineData(Visibility.Private, Visibility.Public)]
    public async Task APublicRequest_OrNone_StaysWithTheAdmins_403(Visibility current, Visibility? requested)
    {
        var rig = Build(UserRecipe(current, requested));

        var approve = await Should.ThrowAsync<ActionForbiddenException>(() => rig.Approve.HandleAsync(ApproveCommand(), Token));
        var reject = await Should.ThrowAsync<ActionForbiddenException>(() => rig.Reject.HandleAsync(RejectCommand(), Token));

        approve.Code.ShouldBe("company-public-approval-forbidden");
        reject.Code.ShouldBe(CompanyProblemCodes.PublicApprovalForbidden);
        rig.Store.Moderations.ShouldBeEmpty();
    }

    [Fact]
    public async Task APrivateToPublicRequest_CannotBeDeclinedByTheCompanyAdmin_403()
    {
        var rig = Build(UserRecipe(Visibility.Private, Visibility.Public));

        var ex = await Should.ThrowAsync<ActionForbiddenException>(() => rig.Decline.HandleAsync(DeclineCommand(), Token));

        ex.Code.ShouldBe("company-public-approval-forbidden");
        rig.Store.Declines.ShouldBeEmpty();
    }

    [Fact]
    public async Task APublicToPrivateRequest_CanBeDeclined_AndIsAuditedAsCompanyScope()
    {
        var rig = Build(UserRecipe(Visibility.Public, Visibility.Private));

        await rig.Decline.HandleAsync(DeclineCommand(), Token);

        var decline = rig.Store.Declines.ShouldHaveSingleItem();
        decline.Action.ShouldBe(AuditActions.UserRecipeDeclineVisibility);
        JsonDocument.Parse(decline.AuditDetailsJson).RootElement.GetProperty("scope").GetString().ShouldBe("company");
    }

    [Fact]
    public async Task DecliningWhenNoRequestIsOpen_Is409()
    {
        var rig = Build(UserRecipe(Visibility.Public, null));

        var ex = await Should.ThrowAsync<StateConflictException>(() => rig.Decline.HandleAsync(DeclineCommand(), Token));

        ex.Code.ShouldBe("no-visibility-request");
    }

    [Fact]
    public async Task ARejection_OfAPrivateRequest_IsAudited_WithTheCompanyScope()
    {
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private));

        await rig.Reject.HandleAsync(RejectCommand(), Token);

        var moderation = rig.Store.Moderations.ShouldHaveSingleItem();
        moderation.NewVisibility.ShouldBe(Visibility.Rejected);
        moderation.Note.ShouldBe("Please add the steps.");
        JsonDocument.Parse(moderation.AuditDetailsJson).RootElement.GetProperty("organizationId").GetGuid().ShouldBe(OrgId);
    }

    // ---------------------------------------------------------------- scope and preconditions

    [Fact]
    public async Task ARecipeOfAnotherOrganization_Is404_ForEveryDecision()
    {
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private), inScope: false);

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Approve.HandleAsync(ApproveCommand(), Token));
        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Reject.HandleAsync(RejectCommand(), Token));
        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Decline.HandleAsync(DeclineCommand(), Token));
        rig.Store.Moderations.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnknownRecipe_Is404()
    {
        var rig = Build(null);

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Approve.HandleAsync(ApproveCommand(), Token));
    }

    [Fact]
    public async Task AMissingIfMatch_IsRefused_BeforeAnyWrite()
    {
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private));

        await Should.ThrowAsync<PreconditionRequiredException>(() => rig.Approve.HandleAsync(ApproveCommand(null), Token));
        rig.Store.Moderations.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMalformedIfMatch_IsAConflict_BeforeAnyWrite()
    {
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private));

        await Should.ThrowAsync<ConcurrencyConflictException>(() => rig.Approve.HandleAsync(ApproveCommand("\"nonsense\""), Token));
        rig.Store.Moderations.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARevokedCompanyAdmin_CannotDecide_403_AndNothingIsWritten()
    {
        var rig = Build(UserRecipe(Visibility.Pending, Visibility.Private), callerId: Guid.NewGuid());

        await Should.ThrowAsync<AccessDeniedException>(() => rig.Approve.HandleAsync(ApproveCommand(), Token));
        rig.Store.Moderations.ShouldBeEmpty();
    }
}
