using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Auth;

[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class PasswordRecoveryTests(SqlServerFixture database) : DatabaseTest(database)
{
    [Fact]
    public async Task ForgotPassword_ExistingAndUnknownAccounts_ReturnTheSameAcceptedResponse()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var existing = await App.PostAsync("/api/v1/auth/password/forgot", new { email = user.Email });
        using var unknown = await App.PostAsync(
            "/api/v1/auth/password/forgot",
            new { email = $"missing-{Guid.NewGuid():N}@example.test" });

        existing.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        unknown.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await existing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        (await unknown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    public async Task ForgotPassword_InvalidEmail_ReturnsValidationProblem(string email)
    {
        await StartAsync();

        using var response = await App.PostAsync("/api/v1/auth/password/forgot", new { email });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("email");
    }

    [Fact]
    public async Task ResetPassword_ValidTokenChangesPasswordEndsSessionsAndRejectsTokenReuse()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<IPasswordResets>();
        var token = (await resets.CreateTokenAsync(user.Id, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        using var reset = await App.PostAsync(
            "/api/v1/auth/password/reset",
            new { userId = user.Id, token, newPassword = "New-Correct-Password-9!" });

        reset.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await App.AuditAsync("auth.password-changed")).ShouldHaveSingleItem();

        using var oldSession = await App.GetAsync("/api/v1/me", session.AccessToken);
        oldSession.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var oldPassword = await App.LoginRawAsync(user.Email, user.Password);
        oldPassword.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var newPassword = await App.LoginRawAsync(user.Email, "New-Correct-Password-9!");
        newPassword.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var reused = await App.PostAsync(
            "/api/v1/auth/password/reset",
            new { userId = user.Id, token, newPassword = "Another-Correct-Password-9!" });
        await reused.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
    }

    [Fact]
    public async Task ResetPassword_WeakPasswordKeepsTokenUsable()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<IPasswordResets>();
        var token = (await resets.CreateTokenAsync(user.Id, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        using var weak = await App.PostAsync(
            "/api/v1/auth/password/reset",
            new { userId = user.Id, token, newPassword = "weak" });
        (await weak.ShouldBeValidationProblemAsync()).ShouldContain("newPassword");

        using var valid = await App.PostAsync(
            "/api/v1/auth/password/reset",
            new { userId = user.Id, token, newPassword = "Valid-Correct-Password-9!" });
        valid.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
}
