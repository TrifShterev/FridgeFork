using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>The Data Protection key ring lives in the database (T1.1): what one host issues, another accepts.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class SharedKeyRingTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HttpClient ClientOf(DbApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    [Fact]
    public async Task TokensOfOneHost_AreAcceptedByASecond_AlsoAfterTheFirstIsGone()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var claims = new BusinessCheckoutClaims(Guid.NewGuid(), Guid.NewGuid(), 3, BillingPeriod.Monthly);
        var identity = new ExternalIdentity(default, "key-1", "ring@example.test", "Ring");

        string reset;
        string checkoutLink;
        string ticket;
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            reset = (await services.GetRequiredService<IPasswordResets>().CreateTokenAsync(user.Id, Token)).ShouldNotBeNull();
            checkoutLink = services.GetRequiredService<IBusinessCheckoutTokens>().Issue(claims, App.Clock.GetUtcNow().UtcDateTime.AddDays(1));
            ticket = services.GetRequiredService<IExternalSignUpTickets>().Issue(identity);
        }

        var challenge = await App.StartAdminLoginAsync(admin);

        await using var second = new DbApiFactory(Database);
        using var client = ClientOf(second);
        await using (var scope = second.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IBusinessCheckoutTokens>().Validate(checkoutLink).ShouldBe(claims);
        }

        await App.DisposeAsync();

        await using (var scope = second.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IBusinessCheckoutTokens>().Validate(checkoutLink).ShouldBe(claims);
            scope.ServiceProvider.GetRequiredService<IExternalSignUpTickets>().Read(ticket).ShouldBe(identity);
        }

        using var signIn = await client.PostAsJsonAsync(
            "/api/v1/auth/login/2fa", new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) }, Token);
        using var password = await client.PostAsJsonAsync(
            "/api/v1/auth/password/reset", new { userId = user.Id, token = reset, newPassword = "New-Correct-Password-9!" }, Token);

        signIn.StatusCode.ShouldBe(HttpStatusCode.OK, await signIn.Content.ReadAsStringAsync(Token));
        password.StatusCode.ShouldBe(HttpStatusCode.NoContent, await password.Content.ReadAsStringAsync(Token));
        await using var db = Database.CreateDbContext();
        (await db.DataProtectionKeys.AnyAsync(Token)).ShouldBeTrue("the ring is stored in the database, not on this machine");
    }
}
