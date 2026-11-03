using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Importer.Seeding;

/// <summary>
/// Creates an Admin or SuperAdmin, or promotes an existing user to that level (<c>role</c>: Admin or SuperAdmin; SuperAdmin
/// grants both SuperAdmin and Admin). With <c>renameFrom</c> the account found by that e-mail is moved to <c>email</c>
/// (e-mail and user name), keeping its id, password, authenticator key and 2FA flag. No authenticator is enrolled for a new
/// account: the admin enrols TOTP at first login. The password never comes from a command-line argument: it is read from
/// stdin when input is redirected, otherwise from a masked prompt. For an existing user the password is left alone unless
/// <c>resetPassword</c> is set.
/// </summary>
internal static class CreateAdminCommand
{
    public static async Task<int> RunAsync(
        string target,
        string email,
        string? displayName,
        bool resetPassword,
        string? role,
        string? renameFrom,
        TextWriter log,
        CancellationToken ct)
    {
        if (!TryParseLevel(role, out var level))
        {
            await Console.Error.WriteLineAsync($"Invalid --role '{role}': use Admin or SuperAdmin.");
            return 1;
        }

        await using var provider = IdentitySupport.Build(target);
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        await IdentitySupport.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());

        var user = await users.FindByEmailAsync(email);
        if (!string.IsNullOrWhiteSpace(renameFrom))
        {
            var renamed = await RenameAsync(users, renameFrom.Trim(), email, user, log);
            if (renamed is null)
            {
                return 1;
            }

            user = renamed;
        }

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
            log.WriteLine($"created account {email}");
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

        var granted = new List<string>();
        foreach (var name in Roles.StoredRolesFor(level))
        {
            if (!await users.IsInRoleAsync(user, name))
            {
                IdentitySupport.Throw(await users.AddToRoleAsync(user, name), $"add the {name} role");
                granted.Add(name);
            }
        }

        log.WriteLine(granted.Count > 0
            ? $"Roles granted: {string.Join(", ", granted)}."
            : $"Roles already held: {string.Join(", ", Roles.StoredRolesFor(level))}. Nothing to grant.");

        log.WriteLine(await users.GetTwoFactorEnabledAsync(user)
            ? "TOTP is already enrolled."
            : "No TOTP enrolled: the admin enrols an authenticator at first login.");
        return 0;
    }

    private static bool TryParseLevel(string? role, out RoleLevel level)
    {
        level = RoleLevel.None;
        if (string.IsNullOrWhiteSpace(role))
        {
            level = RoleLevel.Admin;
            return true;
        }

        if (role.Trim().Equals(Roles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            level = RoleLevel.Admin;
        }
        else if (role.Trim().Equals(Roles.SuperAdmin, StringComparison.OrdinalIgnoreCase))
        {
            level = RoleLevel.SuperAdmin;
        }

        return level != RoleLevel.None;
    }

    /// <summary>
    /// Moves the account found by <paramref name="oldEmail"/> to <paramref name="newEmail"/> (e-mail and user name), keeping its
    /// id, password hash, authenticator key and 2FA flag. Returns null after writing the reason when it cannot be done.
    /// </summary>
    private static async Task<ApplicationUser?> RenameAsync(
        UserManager<ApplicationUser> users,
        string oldEmail,
        string newEmail,
        ApplicationUser? existingAtNewEmail,
        TextWriter log)
    {
        var old = await users.FindByEmailAsync(oldEmail) ?? await users.FindByNameAsync(oldEmail);
        if (old is null)
        {
            await Console.Error.WriteLineAsync($"Cannot rename: no account with e-mail '{oldEmail}' was found.");
            return null;
        }

        var sameAddress = string.Equals(oldEmail, newEmail, StringComparison.OrdinalIgnoreCase);
        var takenBy = existingAtNewEmail ?? await users.FindByNameAsync(newEmail);
        if (takenBy is not null && takenBy.Id != old.Id)
        {
            await Console.Error.WriteLineAsync($"Cannot rename: '{newEmail}' already belongs to a different account.");
            return null;
        }

        if (sameAddress || (string.Equals(old.Email, newEmail, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(old.UserName, newEmail, StringComparison.OrdinalIgnoreCase)))
        {
            log.WriteLine($"Account already uses {newEmail}: no rename needed.");
            return old;
        }

        IdentitySupport.Throw(await users.SetEmailAsync(old, newEmail), "set the e-mail");
        IdentitySupport.Throw(await users.SetUserNameAsync(old, newEmail), "set the user name");

        // SetEmailAsync clears the confirmation; the new address belongs to the same trusted person.
        old.EmailConfirmed = true;
        IdentitySupport.Throw(await users.UpdateAsync(old), "confirm the e-mail");

        log.WriteLine($"Renamed account {oldEmail} -> {newEmail} (password and authenticator kept unless --reset-password).");
        return old;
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
