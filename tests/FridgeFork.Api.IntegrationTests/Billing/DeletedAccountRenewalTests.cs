using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// A deleted account must not keep paying: every deletion path stops the renewal at the period end, without a refund. When the
/// provider cannot be reached, nothing is deleted. A permanent erase keeps the billing rows.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class DeletedAccountRenewalTests(SqlServerFixture database) : DeletedAccountTestBase(database)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACustomerWhoDeletesTheAccount_KeepsThePeriod_WithoutRenewal_AndGetsOneEmail(bool trial)
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync(trial: trial);
        (await StoredUserAsync(user.Id)).ProExpiresAt!.Value.ShouldBeGreaterThan(row.CurrentPeriodEnd!.Value, "set-up: with the grace");
        var money = await MoneyAsync(row.Id);

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        (await StoredUserAsync(user.Id)).DeletedAt.ShouldNotBeNull();
        await ShouldBeStoppedAtPeriodEndAsync(row, user.Id);
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(row.CurrentPeriodEnd, "the exact period end, without grace");
        (await MoneyAsync(row.Id)).ShouldBe(money);
        (await RefundsAsync(row.Id)).ShouldBeEmpty();
        var mail = DeletionMails(user.Email).ShouldHaveSingleItem();
        OffersWithdrawal(mail).ShouldBe(!trial, "only a paid first period has money to give back");
        mail.ShouldContain(row.Id.ToString("D"));
    }

    [Fact]
    public async Task AnAccountSoftDeletedByAnAdmin_IsStoppedAtThePeriodEnd()
    {
        await StartDeletionAsync();
        var (user, _, _, row) = await CustomerAsync();
        var admin = await AdminAsync();

        await ShouldBeNoContentAsync(await AdminDeleteAsync(user.Id, admin));

        (await StoredUserAsync(user.Id)).DeletedAt.ShouldNotBeNull();
        await ShouldBeStoppedAtPeriodEndAsync(row, admin.UserId);
        DeletionMails(user.Email).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AMemberSoftDeletedByACompanyOwner_IsStoppedAtThePeriodEnd()
    {
        await StartDeletionAsync();
        var (user, _, _, row) = await CustomerAsync();
        var owner = await OwnerOfAsync(user.Id);

        await ShouldBeNoContentAsync(await App.SendAsync(HttpMethod.Delete, $"/api/v1/company/users/{user.Id}", bearer: owner.AccessToken));

        (await StoredUserAsync(user.Id)).DeletedAt.ShouldNotBeNull();
        await ShouldBeStoppedAtPeriodEndAsync(row, owner.UserId);
        DeletionMails(user.Email).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task APermanentEraseOfADeletedAccountThatStillRenews_StopsIt_WithoutAnEmail_AndKeepsTheBillingRows()
    {
        await StartDeletionAsync();
        var (user, _, _, row) = await CustomerAsync();
        var superAdmin = await SuperAdminAsync();
        await SoftDeleteInDbAsync(user.Id, superAdmin.UserId);

        await ShouldBeNoContentAsync(await EraseAsync(user.Id, superAdmin));

        (await DbAsync(db => db.Users.AnyAsync(u => u.Id == user.Id, Token))).ShouldBeFalse("the account is erased");
        await ShouldBeStoppedAtPeriodEndAsync(row, superAdmin.UserId);
        (await MoneyAsync(row.Id)).ShouldNotBeEmpty();
        (await DbAsync(db => db.ImmediateStartConsents.CountAsync(c => c.SubscriptionId == row.Id, Token))).ShouldBeGreaterThan(0);
        DeletionMails(user.Email).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("own")]
    [InlineData("admin")]
    [InlineData("owner")]
    [InlineData("erase")]
    public async Task WhenTheProviderCannotBeReached_TheDeletionIs502_AndTheAccountStays(string path)
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync();
        var actor = path switch
        {
            "admin" => await AdminAsync(),
            "owner" => await OwnerOfAsync(user.Id),
            "erase" => await SuperAdminAsync(),
            _ => session,
        };
        if (path == "erase")
        {
            await SoftDeleteInDbAsync(user.Id, actor.UserId);
        }

        ForbidCancelCalls();

        using var response = path switch
        {
            "own" => await DeleteOwnAsync(user, session),
            "admin" => await AdminDeleteAsync(user.Id, actor),
            "owner" => await App.SendAsync(HttpMethod.Delete, $"/api/v1/company/users/{user.Id}", bearer: actor.AccessToken),
            _ => await EraseAsync(user.Id, actor),
        };

        await response.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        var stored = await StoredUserAsync(user.Id);
        (stored.DeletedAt is null).ShouldBe(path != "erase", "nothing more is deleted or erased");
        (await RowAsync(row.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        (await StopAuditsAsync()).ShouldBeEmpty();
        DeletionMails(user.Email).ShouldBeEmpty();
        if (path != "erase")
        {
            using var me = await App.GetAsync(Me, session.AccessToken);
            me.StatusCode.ShouldBe(HttpStatusCode.OK, "the session still works");
            using var refresh = await App.RefreshAsync(session.RefreshToken);
            refresh.StatusCode.ShouldBe(HttpStatusCode.OK, "the session can still be refreshed");
        }
    }

    /// <summary>An unreachable provider already fails the read that comes before the cancellation.</summary>
    [Fact]
    public async Task WhenTheSubscriptionCannotBeReadAtTheProvider_TheDeletionIs502_AndTheAccountStays()
    {
        await StartDeletionAsync();
        var (user, session, _, _) = await CustomerAsync();
        CancelNowFault.Arm(nameof(IPaymentGateway.GetSubscriptionAsync), () => new PaymentProviderUnreachableException());

        using var response = await DeleteOwnAsync(user, session);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        (await StoredUserAsync(user.Id)).DeletedAt.ShouldBeNull();
    }

    /// <summary>
    /// A company Owner with this account as a member. The product cannot make a member with a personal plan (members cannot
    /// buy, accounts never join a company), so the organization is set in the database.
    /// </summary>
    private async Task<ApiSession> OwnerOfAsync(Guid userId)
    {
        var organizationId = await App.CreateOrganizationAsync();
        var owner = await App.LoginAsync(await App.CreateCompanyAdminAsync(organizationId));
        await DbAsync(db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.OrganizationId, organizationId), Token));
        return owner;
    }
}
