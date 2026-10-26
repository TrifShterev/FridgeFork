using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Importer.Seeding;

/// <summary>
/// Creates an Admin, or promotes an existing user to Admin. No authenticator is enrolled: the admin enrols TOTP at first
/// login. The password never comes from a command-line argument: it is read from stdin when input is redirected,
/// otherwise from a masked prompt. For an existing user the password is left alone unless <c>resetPassword</c> is set.
/// </summary>
internal static class CreateAdminCommand
{
    public static async Task<int> RunAsync(string target, string email, string? displayName, bool resetPassword, TextWriter log, CancellationToken ct)
    {
        await using var provider = IdentitySupport.Build(target);
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        await IdentitySupport.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());

        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            var password = ReadPassword(confirm: true);
            user = new ApplicationUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = displayName ?? email,
                CreatedAt = DateTime.UtcNow,
            };
            IdentitySupport.Throw(await users.CreateAsync(user, password), "create admin " + email);
            log.WriteLine($"created admin {email}");
        }
        else
        {
            if (displayName is not null && user.DisplayName != displayName)
            {
                user.DisplayName = displayName;
                IdentitySupport.Throw(await users.UpdateAsync(user), "update display name");
            }

            if (resetPassword)
            {
                var password = ReadPassword(confirm: true);
                if (await users.HasPasswordAsync(user))
                {
                    IdentitySupport.Throw(await users.RemovePasswordAsync(user), "remove old password");
                }

                IdentitySupport.Throw(await users.AddPasswordAsync(user, password), "set password");
                log.WriteLine("password reset");
            }

            log.WriteLine($"admin {email} already exists");
        }

        if (!await users.IsInRoleAsync(user, Roles.Admin))
        {
            IdentitySupport.Throw(await users.AddToRoleAsync(user, Roles.Admin), "add the Admin role");
            log.WriteLine("Admin role granted");
        }

        log.WriteLine(await users.GetTwoFactorEnabledAsync(user)
            ? "TOTP is already enrolled."
            : "No TOTP enrolled: the admin enrols an authenticator at first login.");
        return 0;
    }

    private static string ReadPassword(bool confirm)
    {
        if (Console.IsInputRedirected)
        {
            var line = Console.In.ReadLine();
            if (string.IsNullOrEmpty(line))
            {
                throw new InvalidOperationException("No password on stdin.");
            }

            return line;
        }

        var first = Prompt("Password: ");
        if (confirm && Prompt("Repeat password: ") != first)
        {
            throw new InvalidOperationException("The passwords do not match.");
        }

        return first;
    }

    private static string Prompt(string text)
    {
        Console.Error.Write(text);
        var builder = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                return builder.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                builder.Append(key.KeyChar);
            }
        }
    }
}
