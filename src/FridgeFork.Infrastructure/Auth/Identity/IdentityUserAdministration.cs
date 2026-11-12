using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IUserAdministration"/> over ASP.NET Core Identity. Reads query the Identity tables of the request's
/// <see cref="FridgeForkDbContext"/> (no tracking); writes go through <see cref="UserManager{TUser}"/> (password
/// validators and hashing, normalization, security stamps) inside one transaction, wrapped in the context's execution
/// strategy (the SQL Server provider retries on transient failures).
/// </summary>
public sealed class IdentityUserAdministration(
    UserManager<ApplicationUser> users,
    FridgeForkDbContext db,
    TimeProvider timeProvider) : IUserAdministration
{
    /// <summary>Every role name on the ladder.</summary>
    private static readonly string[] LadderRoles =
        [.. Enum.GetValues<RoleLevel>().SelectMany(Roles.StoredRolesFor).Distinct(StringComparer.Ordinal)];

    public async Task<ManagedUserPage> ListAsync(ManagedUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var accounts = db.Users.AsNoTracking();

        if (query.Text is { Length: > 0 } text)
        {
            accounts = accounts.Where(u => (u.Email != null && u.Email.Contains(text))
                || (u.DisplayName != null && u.DisplayName.Contains(text)));
        }

        if (query.Level is { } level)
        {
            // Exactly this level: holds a role of the level and none of a higher one.
            var atLevel = LadderRoles.Where(r => Roles.LevelOf([r]) == level).ToList();
            var above = LadderRoles.Where(r => Roles.LevelOf([r]) > level).ToList();
            accounts = accounts.Where(u =>
                db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && atLevel.Contains(r.Name!)))
                && !db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && above.Contains(r.Name!))));
        }

        if (query.PlanRequest is PlanRequestFilter.Any)
        {
            accounts = accounts.Where(u => u.RequestedPlan != RequestedPlan.None);
        }
        else if (query.PlanRequest is { } filter)
        {
            // Every other filter value is named after the RequestedPlan it selects. A plan the stored enum does not
            // know (yet) matches nobody.
            accounts = Enum.TryParse<RequestedPlan>(filter.ToString(), ignoreCase: false, out var wanted) && Enum.IsDefined(wanted)
                ? accounts.Where(u => u.RequestedPlan == wanted)
                : accounts.Where(u => false);
        }

        var total = await accounts.CountAsync(cancellationToken);
        var page = await accounts
            .OrderBy(u => u.NormalizedEmail)
            .ThenBy(u => u.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var roles = await RolesOfAsync([.. page.Select(u => u.Id)], cancellationToken);
        return new ManagedUserPage([.. page.Select(u => Map(u, roles))], total);
    }

    public async Task<ManagedUser?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return null;
        }

        return Map(user, await RolesOfAsync([userId], cancellationToken));
    }

    public async Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var account = new ApplicationUser
                {
                    Id = Guid.NewGuid(),
                    UserName = user.Email,
                    Email = user.Email,
                    EmailConfirmed = true,
                    DisplayName = user.DisplayName,
                    CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
                    ProExpiresAt = PlanLevels.HasPlanExpiry(user.Level) ? user.ProExpiresAt : null,
                };

                var created = await users.CreateAsync(account, user.Password);
                if (!created.Succeeded)
                {
                    await transaction.RollbackAsync(ct);
                    return CreateUserResult.Failed(Classify(created.Errors), [.. created.Errors.Select(e => e.Code)]);
                }

                var stored = Roles.StoredRolesFor(user.Level);
                Throw(await users.AddToRolesAsync(account, stored));
                await transaction.CommitAsync(ct);

                return CreateUserResult.Created(Map(account, stored));
            },
            cancellationToken);
    }

    public async Task<ManagedUser?> SetRoleAsync(Guid userId, RoleLevel level, DateTime? proExpiresAt, bool clearPlanRequest, CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var account = await users.FindByIdAsync(userId.ToString());
                if (account is null)
                {
                    return null;
                }

                var target = Roles.StoredRolesFor(level);
                var current = await users.GetRolesAsync(account);
                var remove = current.Where(r => LadderRoles.Contains(r, StringComparer.OrdinalIgnoreCase)
                    && !target.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
                var add = target.Where(r => !current.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();

                if (remove.Count > 0)
                {
                    Throw(await users.RemoveFromRolesAsync(account, remove));
                }

                if (add.Count > 0)
                {
                    Throw(await users.AddToRolesAsync(account, add));
                }

                account.ProExpiresAt = PlanLevels.HasPlanExpiry(level) ? proExpiresAt : null;
                if (clearPlanRequest)
                {
                    account.RequestedPlan = RequestedPlan.None;
                    account.PlanRequestedAt = null;
                }

                Throw(await users.UpdateSecurityStampAsync(account));
                await transaction.CommitAsync(ct);

                return Map(account, await users.GetRolesAsync(account));
            },
            cancellationToken);
    }

    private async Task<Dictionary<Guid, List<string>>> RolesOfAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
        {
            return [];
        }

        var rows = await (
                from userRole in db.UserRoles.AsNoTracking()
                join role in db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                where userIds.Contains(userRole.UserId)
                select new { userRole.UserId, role.Name })
            .ToListAsync(cancellationToken);

        return rows
            .Where(r => r.Name is not null)
            .GroupBy(r => r.UserId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Name!).Order(StringComparer.Ordinal).ToList());
    }

    private static ManagedUser Map(ApplicationUser user, Dictionary<Guid, List<string>> roles) =>
        Map(user, roles.TryGetValue(user.Id, out var held) ? held : []);

    private static ManagedUser Map(ApplicationUser user, IEnumerable<string> roles) => new(
        user.Id,
        user.Email ?? user.UserName ?? string.Empty,
        user.DisplayName,
        [.. roles.Order(StringComparer.Ordinal)],
        user.ProExpiresAt is { } expires ? DateTime.SpecifyKind(expires, DateTimeKind.Utc) : null,
        user.TwoFactorEnabled,
        DateTime.SpecifyKind(user.CreatedAt, DateTimeKind.Utc),
        user.LockoutEnd,
        user.RequestedPlan,
        user.PlanRequestedAt is { } requested ? DateTime.SpecifyKind(requested, DateTimeKind.Utc) : null);

    /// <summary>Identity's error codes → why the account could not be created.</summary>
    private static CreateUserFailure Classify(IEnumerable<IdentityError> errors)
    {
        var codes = errors.Select(e => e.Code).ToList();
        if (codes.Any(c => c is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName)))
        {
            return CreateUserFailure.EmailTaken;
        }

        return codes.Any(c => c.StartsWith("Password", StringComparison.Ordinal))
            ? CreateUserFailure.InvalidPassword
            : CreateUserFailure.InvalidEmail;
    }

    private static void Throw(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity update failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        }
    }
}
