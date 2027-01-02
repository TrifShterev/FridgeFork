using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Infrastructure.Auth.Identity;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The limits of the e-mailed confirmation link (old format, three days, e-mail or password change) and what a refused link
/// writes to the log: the reason, never the token or the address.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed partial class EmailedLinkTests(SqlServerFixture database) : AccountTestBase(database)
{
    private readonly ConcurrentQueue<string> _log = new();

    private sealed class CapturingLogger<T>(ConcurrentQueue<string> lines) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue(formatter(state, exception));
    }

    [GeneratedRegex(@"reset-password\?uid=(?<uid>[0-9a-fA-F-]{36})&token=(?<token>[^\s]+)")]
    private static partial Regex ResetLink();

    private async Task<(RegisteredUser User, string Token)> RegisterWithLinkAsync()
    {
        await StartAccountAsync(configureServices: services =>
        {
            services.AddSingleton<ILogger<IdentityEmailConfirmations>>(new CapturingLogger<IdentityEmailConfirmations>(_log));
            services.AddSingleton<ILogger<IdentityPasswordResets>>(new CapturingLogger<IdentityPasswordResets>(_log));
        });
        var registered = await RegisterAsync();
        return (registered, ConfirmationLinkOf(registered.Email).Token);
    }

    private async Task InUsersAsync(Guid userId, Func<UserManager<ApplicationUser>, ApplicationUser, Task<IdentityResult>> change)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        var result = await change(users, user);
        result.Succeeded.ShouldBeTrue(string.Join(", ", result.Errors.Select(e => e.Code)));
    }

    private async Task ShouldBeRefusedAsync(Task<HttpResponseMessage> request, string kind, string reason, string token, string email)
    {
        using var response = await request;
        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        var line = _log.Where(l => l.Contains("link refused", StringComparison.Ordinal)).ShouldHaveSingleItem();
        line.ShouldStartWith(kind);
        line.ShouldContain(reason);
        _log.ShouldAllBe(l => !l.Contains(token, StringComparison.Ordinal) && !l.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("e-mail", "account state changed since it was sent")]
    [InlineData("password", "account state changed since it was sent")]
    [InlineData("three-days", "expired")]
    [InlineData("damaged", "unreadable token or key problem")]
    public async Task ADeadConfirmationLink_IsRefused_AndOnlyTheReasonIsLogged(string cause, string reason)
    {
        var (registered, token) = await RegisterWithLinkAsync();
        switch (cause)
        {
            case "e-mail":
                await InUsersAsync(registered.UserId, (users, user) => users.SetEmailAsync(user, NewEmail()));
                break;
            case "password":
                await InUsersAsync(registered.UserId, (users, user) => users.ChangePasswordAsync(user, registered.Password, "Changed-Correct-Password-9!"));
                break;
            case "three-days":
                App.Clock.Advance(TimeSpan.FromDays(3) + TimeSpan.FromMinutes(5));
                break;
            default:
                token = Convert.ToBase64String(Encoding.UTF8.GetBytes("not a token at all"));
                break;
        }

        await ShouldBeRefusedAsync(ConfirmAsync(registered.UserId, token), "E-mail confirmation link refused", reason, token, registered.Email);
        (await StoredUserAsync(registered.UserId)).EmailConfirmed.ShouldBeFalse();
    }

    [Fact]
    public async Task TheConfirmationLink_StillWorks_ShortlyBeforeThreeDays()
    {
        var (registered, token) = await RegisterWithLinkAsync();
        App.Clock.Advance(TimeSpan.FromDays(3) - TimeSpan.FromMinutes(5));

        using var confirmed = await ConfirmAsync(registered.UserId, token);

        confirmed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await confirmed.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AConfirmationLink_InIdentitysOldFormat_StillWorks()
    {
        var (registered, _) = await RegisterWithLinkAsync();
        string token;
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(registered.UserId.ToString())).ShouldNotBeNull();
            var old = new DataProtectorTokenProvider<ApplicationUser>(
                services.GetRequiredService<IDataProtectionProvider>(),
                services.GetRequiredService<IOptions<EmailConfirmationTokenProviderOptions>>(),
                services.GetRequiredService<ILogger<DataProtectorTokenProvider<ApplicationUser>>>());
            var identity = await old.GenerateAsync(UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, users, user);
            token = WebEncoders.Base64UrlEncode(Convert.FromBase64String(identity)); // the link carries the token bytes as base64url
        }

        using var confirmed = await ConfirmAsync(registered.UserId, token);

        confirmed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await confirmed.Content.ReadAsStringAsync(Token));
        (await StoredUserAsync(registered.UserId)).EmailConfirmed.ShouldBeTrue();
    }

    [Fact]
    public async Task ARefusedResetLink_LogsItsReason_NotTheTokenOrTheAddress()
    {
        var (registered, _) = await RegisterWithLinkAsync();
        using var forgot = await App.PostAsync("/api/v1/auth/password/forgot", new { email = registered.Email });
        var mail = App.Emails.Sent.Last(m => m.TextBody.Contains("reset-password", StringComparison.Ordinal));
        var token = Uri.UnescapeDataString(ResetLink().Match(mail.TextBody).Groups["token"].Value);
        await InUsersAsync(registered.UserId, (users, user) => users.ChangePasswordAsync(user, registered.Password, "Changed-Correct-Password-9!"));

        await ShouldBeRefusedAsync(
            App.PostAsync("/api/v1/auth/password/reset", new { userId = registered.UserId, token, newPassword = "New-Correct-Password-9!" }),
            "Password reset link refused",
            "account state changed since it was sent",
            token,
            registered.Email);
    }
}
