using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The persistence contracts of the company ports against a real SQL Server, called directly (no HTTP): the organization store
/// (registry id uniqueness after normalization, idempotent state changes, delete blocked by soft-deleted members), the company
/// directory (always the database now), the fridge item store (hidden or foreign fridge is not found, the active pointer stays),
/// the submission scope and the own-recipe card reader (<c>IsOwn</c> and which colleague recipes qualify).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyStoreContractTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static NewOrganization Org(string registryId, string name = "Contract Co") =>
        new(Guid.NewGuid(), name, registryId, null, Guid.NewGuid(), DateTime.UtcNow);

    private async Task SetUserAsync(Guid userId, Action<ApplicationUser> change)
    {
        await using var db = Database.CreateDbContext();
        var user = await db.Users.SingleAsync(u => u.Id == userId, Token);
        change(user);
        await db.SaveChangesAsync(Token);
    }

    // ---------------------------------------------------------------- organization store

    [Fact]
    public async Task Create_IsRefused_WhenTheNormalizedRegistryIdIsTaken()
    {
        await StartSeededAsync();

        var first = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().CreateAsync(Org("2757634-1"), Token));
        var second = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().CreateAsync(Org("27576341"), Token));
        var third = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().CreateAsync(Org(" 2757.634-1 "), Token));

        first.ShouldBe(OrganizationWriteOutcome.Done);
        second.ShouldBe(OrganizationWriteOutcome.RegistryIdTaken);
        third.ShouldBe(OrganizationWriteOutcome.RegistryIdTaken);
    }

    [Fact]
    public async Task Update_AgainstItsOwnRegistryId_IsFine_AgainstAnotherOrganizationsId_IsRefused()
    {
        await StartSeededAsync();
        var store = (Func<IServiceProvider, IOrganizationStore>)(sp => sp.GetRequiredService<IOrganizationStore>());
        var a = Org("AAA-1");
        var b = Org("BBB-2");
        await WithScopeAsync(sp => store(sp).CreateAsync(a, Token));
        await WithScopeAsync(sp => store(sp).CreateAsync(b, Token));

        var own = await WithScopeAsync(sp => store(sp).UpdateAsync(new OrganizationUpdate(a.Id, "Renamed", "aaa 1", "FI", DateTime.UtcNow), Token));
        var clash = await WithScopeAsync(sp => store(sp).UpdateAsync(new OrganizationUpdate(a.Id, "Renamed", "bbb.2", null, DateTime.UtcNow), Token));
        var missing = await WithScopeAsync(sp => store(sp).UpdateAsync(new OrganizationUpdate(Guid.NewGuid(), "x", "ZZZ-9", null, DateTime.UtcNow), Token));

        own.ShouldBe(OrganizationWriteOutcome.Done);
        clash.ShouldBe(OrganizationWriteOutcome.RegistryIdTaken);
        missing.ShouldBe(OrganizationWriteOutcome.NotFound);
    }

    [Fact]
    public async Task SetActive_IsIdempotent_AndKeepsTheFirstDeactivationStamp()
    {
        await StartSeededAsync();
        var organizationId = await App.CreateOrganizationAsync();
        var actor = Guid.NewGuid();
        var first = DateTime.UtcNow.AddMinutes(-10);
        var later = DateTime.UtcNow;

        var one = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().SetActiveAsync(organizationId, false, actor, first, Token));
        var two = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().SetActiveAsync(organizationId, false, actor, later, Token));

        one.ShouldBe(OrganizationWriteOutcome.Done);
        two.ShouldBe(OrganizationWriteOutcome.Done);
        await using var db = Database.CreateDbContext();
        var row = await db.Organizations.AsNoTracking().SingleAsync(o => o.Id == organizationId, Token);
        row.DeactivatedAt.ShouldNotBeNull().ShouldBe(first, TimeSpan.FromSeconds(1));

        var back = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().SetActiveAsync(organizationId, true, actor, later, Token));
        back.ShouldBe(OrganizationWriteOutcome.Done);
        (await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().SetActiveAsync(Guid.NewGuid(), true, actor, later, Token)))
            .ShouldBe(OrganizationWriteOutcome.NotFound);
    }

    [Fact]
    public async Task DeleteIfEmpty_IsBlockedBySoftDeletedMembers_AndNotFoundForUnknownIds()
    {
        await StartSeededAsync();
        var organizationId = await App.CreateOrganizationAsync();
        var member = await App.CreateOrganizationMemberAsync(organizationId);
        await SetUserAsync(member.Id, u => u.DeletedAt = DateTime.UtcNow);

        var blocked = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().DeleteIfEmptyAsync(organizationId, Token));
        await SetUserAsync(member.Id, u => u.OrganizationId = null);
        var done = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().DeleteIfEmptyAsync(organizationId, Token));
        var missing = await WithScopeAsync(sp => sp.GetRequiredService<IOrganizationStore>().DeleteIfEmptyAsync(Guid.NewGuid(), Token));

        blocked.ShouldBe(OrganizationWriteOutcome.NotEmpty);
        done.ShouldBe(OrganizationWriteOutcome.Done);
        missing.ShouldBe(OrganizationWriteOutcome.NotFound);
    }

    // ---------------------------------------------------------------- company directory

    [Fact]
    public async Task TheCompanyAdminContext_IsNull_AfterRevoke_ForASoftDeletedAdmin_AndForAMember()
    {
        await StartSeededAsync();
        var organizationId = await App.CreateOrganizationAsync("Dir Co");
        var admin = await App.CreateCompanyAdminAsync(organizationId);
        var deleted = await App.CreateCompanyAdminAsync(organizationId);
        var revoked = await App.CreateCompanyAdminAsync(organizationId);
        var member = await App.CreateOrganizationMemberAsync(organizationId);
        await SetUserAsync(deleted.Id, u => u.DeletedAt = DateTime.UtcNow);
        await WithScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            (await users.RemoveFromRoleAsync((await users.FindByIdAsync(revoked.Id.ToString()))!, Roles.CompanyAdmin)).Succeeded.ShouldBeTrue();
            return 0;
        });

        async Task<CompanyAdminContext?> ContextOf(Guid id) =>
            await WithScopeAsync(sp => sp.GetRequiredService<ICompanyDirectory>().GetCompanyAdminContextAsync(id, Token));

        var context = await ContextOf(admin.Id);
        context.ShouldNotBeNull();
        context.OrganizationId.ShouldBe(organizationId);
        context.OrganizationName.ShouldBe("Dir Co");
        context.OrganizationActive.ShouldBeTrue();
        (await ContextOf(deleted.Id)).ShouldBeNull();
        (await ContextOf(revoked.Id)).ShouldBeNull();
        (await ContextOf(member.Id)).ShouldBeNull();
        (await ContextOf(Guid.NewGuid())).ShouldBeNull();
    }

    [Fact]
    public async Task ADeactivatedOrganization_StillGivesAContext_ButInactive()
    {
        await StartSeededAsync();
        var organizationId = await App.CreateOrganizationAsync(active: false);
        var admin = await App.CreateCompanyAdminAsync(organizationId);

        var context = await WithScopeAsync(sp => sp.GetRequiredService<ICompanyDirectory>().GetCompanyAdminContextAsync(admin.Id, Token));

        context.ShouldNotBeNull().OrganizationActive.ShouldBeFalse();
        var membership = await WithScopeAsync(sp => sp.GetRequiredService<ICompanyDirectory>().OrganizationOfAsync(admin.Id, Token));
        membership.ShouldNotBeNull();
        membership.IsActive.ShouldBeFalse();
        membership.IsCompanyAdmin.ShouldBeTrue();
    }

    [Fact]
    public async Task ShareOrganization_IsFalse_ForADeletedAuthor_ADifferentOrganization_OrNoOrganization()
    {
        await StartSeededAsync();
        var orgA = await App.CreateOrganizationAsync();
        var orgB = await App.CreateOrganizationAsync();
        var viewer = await App.CreateOrganizationMemberAsync(orgA);
        var colleague = await App.CreateOrganizationMemberAsync(orgA);
        var deletedColleague = await App.CreateOrganizationMemberAsync(orgA);
        var stranger = await App.CreateOrganizationMemberAsync(orgB);
        var loner = await App.CreateUserAsync();
        var loner2 = await App.CreateUserAsync();
        await SetUserAsync(deletedColleague.Id, u => u.DeletedAt = DateTime.UtcNow);

        async Task<bool> Shares(Guid a, Guid b) =>
            await WithScopeAsync(sp => sp.GetRequiredService<ICompanyDirectory>().ShareOrganizationAsync(a, b, Token));

        (await Shares(viewer.Id, colleague.Id)).ShouldBeTrue();
        (await Shares(viewer.Id, deletedColleague.Id)).ShouldBeFalse();
        (await Shares(viewer.Id, stranger.Id)).ShouldBeFalse();
        (await Shares(viewer.Id, loner.Id)).ShouldBeFalse();
        (await Shares(loner.Id, viewer.Id)).ShouldBeFalse();
        (await Shares(loner.Id, loner2.Id)).ShouldBeFalse();
        (await Shares(viewer.Id, Guid.NewGuid())).ShouldBeFalse();
    }

    [Fact]
    public async Task IsMember_IncludesSoftDeletedAccounts_AndExcludesOtherOrganizations()
    {
        await StartSeededAsync();
        var orgA = await App.CreateOrganizationAsync();
        var orgB = await App.CreateOrganizationAsync();
        var member = await App.CreateOrganizationMemberAsync(orgA);
        var deleted = await App.CreateOrganizationMemberAsync(orgA);
        await SetUserAsync(deleted.Id, u => u.DeletedAt = DateTime.UtcNow);

        async Task<bool> IsMember(Guid org, Guid user) =>
            await WithScopeAsync(sp => sp.GetRequiredService<ICompanyDirectory>().IsMemberAsync(org, user, Token));

        (await IsMember(orgA, member.Id)).ShouldBeTrue();
        (await IsMember(orgA, deleted.Id)).ShouldBeTrue();
        (await IsMember(orgB, member.Id)).ShouldBeFalse();
        (await IsMember(orgA, Guid.NewGuid())).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- fridge item store

    private async Task<(Guid UserId, Guid Main, Guid Extra)> FridgesOfAsync(Guid userId)
    {
        await using var db = Database.CreateDbContext();
        var fridges = await db.Fridges.AsNoTracking().Where(f => f.UserId == userId).ToListAsync(Token);
        return (userId, fridges.Single(f => f.IsMain).Id, fridges.SingleOrDefault(f => !f.IsMain)?.Id ?? Guid.Empty);
    }

    [Fact]
    public async Task TheFridgeItemStore_DoesNotFindAHiddenOrForeignFridge_AndNeverMovesTheActivePointer()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var other = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        await AddToOwnFridgeAsync(member.Session.AccessToken, ShoppingSeed.Egg);
        await CreateExtraFridgeAsync(member.Session.AccessToken, "Second");
        await AddToOwnFridgeAsync(other.Session.AccessToken, ShoppingSeed.Milk);
        var (_, main, extra) = await FridgesOfAsync(member.User.Id);
        var (_, otherMain, _) = await FridgesOfAsync(other.User.Id);
        await using (var db = Database.CreateDbContext())
        {
            await db.Fridges.Where(f => f.Id == extra).ExecuteUpdateAsync(s => s.SetProperty(f => f.HiddenAt, DateTime.UtcNow), Token);
        }

        var addition = new[] { new FridgeAddition(ShoppingSeed.Basil, null, null, FridgeItemSource.Manual) };
        IFridgeItemStore Store(IServiceProvider sp) => sp.GetRequiredService<IFridgeItemStore>();

        (await WithScopeAsync(sp => Store(sp).ListAsync(member.User.Id, extra, Token))).ShouldBeNull();
        (await WithScopeAsync(sp => Store(sp).ListAsync(member.User.Id, otherMain, Token))).ShouldBeNull();
        (await WithScopeAsync(sp => Store(sp).AddAsync(member.User.Id, extra, addition, 100, Token))).ShouldBeNull();
        (await WithScopeAsync(sp => Store(sp).AddAsync(member.User.Id, otherMain, addition, 100, Token))).ShouldBeNull();
        (await WithScopeAsync(sp => Store(sp).UpdateAsync(member.User.Id, otherMain, ShoppingSeed.Milk, new FridgeItemPatch(null, true, null), Token)))
            .ShouldBe(FridgeItemWriteOutcome.FridgeNotFound);
        (await WithScopeAsync(sp => Store(sp).RemoveAsync(member.User.Id, otherMain, ShoppingSeed.Milk, Token)))
            .ShouldBe(FridgeItemWriteOutcome.FridgeNotFound);

        await using var check = Database.CreateDbContext();
        (await check.UserFridgeItems.AsNoTracking().CountAsync(i => i.FridgeId == otherMain, Token)).ShouldBe(1);
        (await check.Fridges.AsNoTracking().SingleAsync(f => f.Id == main, Token)).IsActive.ShouldBeTrue();
    }

    [Fact]
    public async Task AddingToTheNonActiveFridge_LeavesIsActiveAsItWas()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        await CreateExtraFridgeAsync(member.Session.AccessToken, "Second");
        var (_, main, extra) = await FridgesOfAsync(member.User.Id);

        var outcome = await WithScopeAsync(sp => sp.GetRequiredService<IFridgeItemStore>().AddAsync(
            member.User.Id,
            extra,
            [new FridgeAddition(ShoppingSeed.Basil, null, null, FridgeItemSource.Manual)],
            100,
            Token));

        outcome.ShouldNotBeNull().Added.ShouldBe(1);
        await using var db = Database.CreateDbContext();
        (await db.Fridges.AsNoTracking().SingleAsync(f => f.Id == main, Token)).IsActive.ShouldBeTrue();
        (await db.Fridges.AsNoTracking().SingleAsync(f => f.Id == extra, Token)).IsActive.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- submissions scope

    [Fact]
    public async Task TheSubmissionScope_IncludesTheCompanyAdminsOwnRecipe_AndExcludesOtherOrganizationsAndDeletedAuthors()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var member = await MemberAsync(tenant.OrganizationId);
        var deleted = await MemberAsync(tenant.OrganizationId);
        var own = await AddOwnRecipeAsync(tenant.Admin.Id, "boss-own");
        var colleague = await AddOwnRecipeAsync(member.User.Id, "member-own");
        var foreign = await AddOwnRecipeAsync(other.Admin.Id, "foreign-own");
        var deletedAuthors = await AddOwnRecipeAsync(deleted.User.Id, "deleted-own");
        await SetUserAsync(deleted.User.Id, u => u.DeletedAt = DateTime.UtcNow);

        async Task<bool> InScope(Guid recipe) =>
            await WithScopeAsync(sp => sp.GetRequiredService<ICompanySubmissionReader>().IsInOrganizationAsync(tenant.OrganizationId, recipe, Token));

        (await InScope(own)).ShouldBeTrue();
        (await InScope(colleague)).ShouldBeTrue();
        (await InScope(foreign)).ShouldBeFalse();
        (await InScope(deletedAuthors)).ShouldBeFalse();
        (await InScope(ShoppingSeed.Soup)).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- own-recipe card reader

    [Fact]
    public async Task TheOwnRecipeCardReader_MarksTheViewersOwnCards_AndReturnsOnlyColleaguesApprovedPrivateRecipes()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var viewer = await MemberAsync(tenant.OrganizationId);
        var colleague = await MemberAsync(tenant.OrganizationId);
        var deletedColleague = await MemberAsync(tenant.OrganizationId);
        var foreign = await MemberAsync(other.OrganizationId);

        var ownPrivate = await AddOwnRecipeAsync(viewer.User.Id, "own-private", Visibility.Private);
        var ownPublic = await AddOwnRecipeAsync(viewer.User.Id, "own-public", Visibility.Public);
        var sharedPrivate = await AddOwnRecipeAsync(colleague.User.Id, "shared-private", Visibility.Private);
        var colleaguePublic = await AddOwnRecipeAsync(colleague.User.Id, "colleague-public", Visibility.Public);
        var colleaguePending = await AddOwnRecipeAsync(colleague.User.Id, "colleague-pending", Visibility.Pending);
        var colleagueRejected = await AddOwnRecipeAsync(colleague.User.Id, "colleague-rejected", Visibility.Rejected);
        var deletedPrivate = await AddOwnRecipeAsync(deletedColleague.User.Id, "deleted-private", Visibility.Private);
        var foreignPrivate = await AddOwnRecipeAsync(foreign.User.Id, "foreign-private", Visibility.Private);
        await SetUserAsync(deletedColleague.User.Id, u => u.DeletedAt = DateTime.UtcNow);
        Guid[] ids = [ownPrivate, ownPublic, sharedPrivate, colleaguePublic, colleaguePending, colleagueRejected, deletedPrivate, foreignPrivate];

        var cards = await WithScopeAsync(sp => sp.GetRequiredService<IOwnRecipeCardReader>().GetApprovedAsync(viewer.User.Id, ids, Token));

        var byId = cards.ToDictionary(c => c.Id);
        byId.Keys.ShouldBe([ownPrivate, ownPublic, sharedPrivate], ignoreOrder: true);
        byId[ownPrivate].IsOwn.ShouldBeTrue();
        byId[ownPublic].IsOwn.ShouldBeTrue();
        byId[sharedPrivate].IsOwn.ShouldBeFalse();
        byId[sharedPrivate].Visibility.ShouldBe(Visibility.Private);
    }

    [Fact]
    public async Task AnAccountWithoutAnOrganization_NeverGetsAColleaguesCard()
    {
        var tenant = await StartTenantAsync();
        var colleague = await MemberAsync(tenant.OrganizationId);
        var loner = await OutsiderAsync(RoleLevel.User);
        var shared = await AddOwnRecipeAsync(colleague.User.Id, "shared-private", Visibility.Private);

        var cards = await WithScopeAsync(sp => sp.GetRequiredService<IOwnRecipeCardReader>().GetApprovedAsync(loner.User.Id, [shared], Token));

        cards.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCompanyRecipeReader_ListsOnlyColleaguesApprovedPrivateRecipes_NewestFirst()
    {
        var tenant = await StartTenantAsync();
        var viewer = await MemberAsync(tenant.OrganizationId);
        var colleague = await MemberAsync(tenant.OrganizationId);
        var first = await AddOwnRecipeAsync(colleague.User.Id, "first-shared", Visibility.Private);
        await Task.Delay(30, Token);
        var second = await AddOwnRecipeAsync(colleague.User.Id, "second-shared", Visibility.Private);
        await AddOwnRecipeAsync(viewer.User.Id, "my-own", Visibility.Private);
        await AddOwnRecipeAsync(colleague.User.Id, "pending-one", Visibility.Pending);

        var page = await WithScopeAsync(sp => sp.GetRequiredService<ICompanyRecipeReader>().ListSharedAsync(viewer.User.Id, 1, 25, Token));

        page.TotalCount.ShouldBe(2);
        page.Items.Select(i => i.Card.Id).ShouldBe([second, first]);
        page.Items.ShouldAllBe(i => !i.Card.IsOwn && i.AuthorId == colleague.User.Id);
    }
}
