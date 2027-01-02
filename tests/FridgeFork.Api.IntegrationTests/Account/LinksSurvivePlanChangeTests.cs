using System.Net;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// E-mailed links (confirmation, password reset) survive a change between consumer plans, and keep their own limits:
/// single use, dead after a password change, dead after their lifetime.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed partial class LinksSurvivePlanChangeTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string NewPassword = "New-Correct-Password-9!";

    [GeneratedRegex(@"reset-password\?uid=(?<uid>[0-9a-fA-F-]{36})&token=(?<token>[^\s]+)")]
    private static partial Regex ResetLink();

    private async Task<(Guid UserId, string Token)> RequestResetLinkAsync(string email)
    {
        using var forgot = await App.PostAsync("/api/v1/auth/password/forgot", new { email });
        forgot.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var mail = App.Emails.Sent.Last(m => m.To == email && m.TextBody.Contains("reset-password", StringComparison.Ordinal));
        var match = ResetLink().Match(mail.TextBody);
        match.Success.ShouldBeTrue(mail.TextBody);
        return (Guid.Parse(match.Groups["uid"].Value), Uri.UnescapeDataString(match.Groups["token"].Value));
    }

    private Task<HttpResponseMessage> ResetAsync(Guid userId, string token, string password = NewPassword) =>
        App.PostAsync("/api/v1/auth/password/reset", new { userId, token, newPassword = password });

    private async Task SetRoleAsync(Guid userId, RoleLevel level)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserAdministration>();
        var expires = level == RoleLevel.User ? (DateTime?)null : App.Clock.GetUtcNow().UtcDateTime.AddMonths(1);
        (await users.SetRoleAsync(userId, level, expires, clearPlanRequest: false, Token)).ShouldNotBeNull();
    }

    private static async Task ShouldBeNoContentAsync(HttpResponseMessage response) =>
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));

    [Theory]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public async Task TheConfirmationLink_StillWorks_AfterThePlanChanged(RoleLevel level)
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var (userId, token) = ConfirmationLinkOf(registered.Email);
        await SetRoleAsync(userId, level);

        using var confirmed = await ConfirmAsync(userId, token);

        await ShouldBeNoContentAsync(confirmed);
        (await StoredUserAsync(userId)).EmailConfirmed.ShouldBeTrue();
    }

    [Fact]
    public async Task TheLinks_StillWork_AfterAPurchase()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["Billing:CheckoutEnabled"] = "true" });
        var registered = await RegisterAsync();
        var confirmation = ConfirmationLinkOf(registered.Email);
        var reset = await RequestResetLinkAsync(registered.Email);
        using var quoted = await App.PostAsync(
            "/api/v1/me/billing/checkout-quote", new { plan = "proYearly", methodGroup = "autoRenew", country = "BG" }, registered.AccessToken);
        quoted.StatusCode.ShouldBe(HttpStatusCode.OK, await quoted.Content.ReadAsStringAsync(Token));
        var wording = (await TestApp.JsonAsync(quoted)).GetProperty("wordingVersion").GetString();
        using var started = await App.PostAsync(
            "/api/v1/me/billing/checkout",
            new { plan = "proYearly", methodGroup = "autoRenew", country = "BG", wordingVersion = wording },
            registered.AccessToken);
        started.StatusCode.ShouldBe(HttpStatusCode.OK, await started.Content.ReadAsStringAsync(Token));
        var checkoutId = (await TestApp.JsonAsync(started)).GetProperty("checkoutId").GetString();
        using var completed = await App.PostAsync($"/api/v1/billing/fake/checkout/{checkoutId}/complete", new { outcome = "paid" });
        completed.StatusCode.ShouldBe(HttpStatusCode.OK, await completed.Content.ReadAsStringAsync(Token));
        (await StoredUserAsync(registered.UserId)).ProExpiresAt.ShouldNotBeNull("the purchase changed the plan");

        using var confirmed = await ConfirmAsync(confirmation.UserId, confirmation.Token);
        using var changed = await ResetAsync(reset.UserId, reset.Token);

        var outcome = $"confirm: {(int)confirmed.StatusCode}, reset: {(int)changed.StatusCode} {await changed.Content.ReadAsStringAsync(Token)}";
        confirmed.StatusCode.ShouldBe(HttpStatusCode.NoContent, outcome);
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, outcome);
    }

    [Theory]
    [InlineData(RoleLevel.User, RoleLevel.Pro)]
    [InlineData(RoleLevel.Pro, RoleLevel.Premium)]
    [InlineData(RoleLevel.Pro, RoleLevel.User)]
    public async Task TheResetLink_StillWorksOnce_AfterThePlanChanged(RoleLevel before, RoleLevel after)
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        if (before != RoleLevel.User)
        {
            await SetRoleAsync(registered.UserId, before);
        }

        var (userId, token) = await RequestResetLinkAsync(registered.Email);
        await SetRoleAsync(userId, after);

        using var reset = await ResetAsync(userId, token);
        await ShouldBeNoContentAsync(reset);
        using var again = await ResetAsync(userId, token, "Another-Correct-Password-9!");
        await again.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
    }

    // ---------------------------------------------------------------- guards: they pass today and must keep passing

    [Fact]
    public async Task Guard_TheResetLink_WorksOnce()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var (userId, token) = await RequestResetLinkAsync(registered.Email);

        using var reset = await ResetAsync(userId, token);
        using var again = await ResetAsync(userId, token, "Another-Correct-Password-9!");

        await ShouldBeNoContentAsync(reset);
        await again.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
    }

    [Fact]
    public async Task Guard_TheResetLink_DiesAfterAPasswordChange()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var (userId, token) = await RequestResetLinkAsync(registered.Email);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
            (await users.ChangePasswordAsync(user, registered.Password, "Changed-Correct-Password-9!")).Succeeded.ShouldBeTrue();
        }

        using var reset = await ResetAsync(userId, token);

        await reset.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
    }

    [Fact]
    public async Task Guard_TheResetLink_ExpiresAfterItsLifetime()
    {
        // The token provider reads the real clock, so the lifetime is shortened for this test instead of moving time.
        var lifetime = TimeSpan.FromSeconds(2);
        await StartAccountAsync(configureServices: services =>
            services.PostConfigure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = lifetime));
        var registered = await RegisterAsync();
        var (userId, token) = await RequestResetLinkAsync(registered.Email);
        await Task.Delay(lifetime + TimeSpan.FromSeconds(1), Token);

        using var reset = await ResetAsync(userId, token);

        await reset.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
    }

    [Fact]
    public async Task Guard_TheResetLink_LivesOneHour()
    {
        await StartAccountAsync();

        App.Factory.Services.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan
            .ShouldBe(TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task Guard_AnAdminPlanChange_StillEndsTheUsersSessions()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        await EnsureRolesAsync(Roles.StoredRolesFor(RoleLevel.Pro).ToArray());

        using var change = await PutAsync($"/api/v1/admin/users/{registered.UserId}/role", new { role = "pro" }, admin.AccessToken);
        change.StatusCode.ShouldBe(HttpStatusCode.OK, await change.Content.ReadAsStringAsync(Token));

        using var access = await App.GetAsync("/api/v1/me", registered.AccessToken);
        using var refresh = await App.RefreshAsync(registered.RefreshToken);
        access.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
