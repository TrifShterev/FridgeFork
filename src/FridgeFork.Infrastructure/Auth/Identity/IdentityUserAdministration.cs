using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Users;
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
    RoleManager<IdentityRole<Guid>> roles,
    FridgeForkDbContext db,
    IUserContentEraser contentEraser,
    TimeProvider timeProvider) : IUserAdministration, Application.Abstractions.Companies.ICompanyAdminRoles
{
    /// <summary>Every role name on the ladder.</summary>
    private static readonly string[] LadderRoles =
        [.. Enum.GetValues<RoleLevel>().SelectMany(Roles.StoredRolesFor).Distinct(StringComparer.Ordinal)];

    public async Task<ManagedUserPage> ListAsync(ManagedUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var accounts = db.Users.AsNoTracking();
        accounts = query.Status switch
        {
            UserStatusFilter.Deleted => accounts.Where(u => u.DeletedAt != null),
            UserStatusFilter.All => accounts,
            _ => accounts.Where(u => u.DeletedAt == null),
        };

        if (query.OrganizationId is { } organizationId)
        {
            accounts = accounts.Where(u => u.OrganizationId == organizationId);
        }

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
        var organizations = await OrganizationNamesAsync(page.Select(u => u.OrganizationId), cancellationToken);
        return new ManagedUserPage([.. page.Select(u => Map(u, roles, organizations))], total);
    }

    public async Task<ManagedUser?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return null;
        }

        return Map(
            user,
            await RolesOfAsync([userId], cancellationToken),
            await OrganizationNamesAsync([user.OrganizationId], cancellationToken));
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
                    OrganizationId = user.OrganizationId,
                };

                var created = await users.CreateAsync(account, user.Password);
                if (!created.Succeeded)
                {
                    await transaction.RollbackAsync(ct);
                    return CreateUserResult.Failed(Classify(created.Errors), [.. created.Errors.Select(e => e.Code)]);
                }

                // A company admin also holds the CompanyAdmin role (outside the ladder), and only inside an organization.
                IReadOnlyList<string> stored = user.CompanyAdmin && user.OrganizationId is not null
                    ? [.. Roles.StoredRolesFor(user.Level), Roles.CompanyAdmin]
                    : Roles.StoredRolesFor(user.Level);
                await EnsureRolesExistAsync(stored);
                Throw(await users.AddToRolesAsync(account, stored));
                await transaction.CommitAsync(ct);

                return CreateUserResult.Created(
                    Map(account, stored, await OrganizationNamesAsync([account.OrganizationId], CancellationToken.None)));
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
                    await EnsureRolesExistAsync(add);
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

                return await MapAsync(account);
            },
            cancellationToken);
    }

    public async Task<ManagedUser?> SoftDeleteAsync(Guid userId, Guid deletedBy, DateTime nowUtc, CancellationToken cancellationToken)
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

                // Idempotent: the first DeletedAt / DeletedBy stay. The lockout is (re)applied either way, so a deleted
                // account is always refused by the "disabled account" rule of every sign-in path.
                if (account.DeletedAt is null)
                {
                    account.DeletedAt = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
                    account.DeletedBy = deletedBy;
                }

                account.LockoutEnabled = true;
                account.LockoutEnd = DateTimeOffset.MaxValue;
                Throw(await users.UpdateSecurityStampAsync(account));
                await transaction.CommitAsync(ct);

                return await MapAsync(account);
            },
            cancellationToken);
    }

    public async Task<ManagedUser?> RestoreAsync(Guid userId, CancellationToken cancellationToken)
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

                if (account.DeletedAt is not null)
                {
                    account.DeletedAt = null;
                    account.DeletedBy = null;
                    account.LockoutEnd = null;
                    account.AccessFailedCount = 0;
                    account.FailedLoginWindowStartedAt = null;
                    Throw(await users.UpdateSecurityStampAsync(account));
                }

                await transaction.CommitAsync(ct);
                return await MapAsync(account);
            },
            cancellationToken);
    }

    public async Task<EraseUserResult> EraseAsync(Guid userId, CancellationToken cancellationToken)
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
                    return EraseUserResult.Of(EraseUserOutcome.NotFound);
                }

                if (account.DeletedAt is null)
                {
                    return EraseUserResult.Of(EraseUserOutcome.NotDeleted);
                }

                // Same context, same transaction: the eraser never begins or commits one.
                var content = await contentEraser.EraseUserContentAsync(userId, ct);
                if (content.HasAdminHistory)
                {
                    await transaction.RollbackAsync(ct);
                    return EraseUserResult.Of(EraseUserOutcome.HasAdminHistory);
                }

                var keys = new List<string>(content.ImageKeys);
                if (account.AvatarKind == AvatarKind.Upload && !string.IsNullOrEmpty(account.AvatarImageKey))
                {
                    keys.Add(account.AvatarImageKey);
                }

                // The remaining graph cascades (or is set to null) with the AspNetUsers row.
                Throw(await users.DeleteAsync(account));
                await transaction.CommitAsync(ct);

                return new EraseUserResult(EraseUserOutcome.Erased, keys, content.RecipesAnonymised, content.RecipesDeleted);
            },
            cancellationToken);
    }

    public async Task<ManagedUser?> SetCompanyAdminAsync(Guid userId, bool isCompanyAdmin, CancellationToken cancellationToken)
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

                // Only the CompanyAdmin role changes: the ladder roles, the expiry and the organization stay.
                var current = await users.GetRolesAsync(account);
                var holds = current.Contains(Roles.CompanyAdmin, StringComparer.OrdinalIgnoreCase);
                if (isCompanyAdmin && !holds)
                {
                    await EnsureRolesExistAsync([Roles.CompanyAdmin]);
                    Throw(await users.AddToRoleAsync(account, Roles.CompanyAdmin));
                }
                else if (!isCompanyAdmin && holds)
                {
                    var stored = current.First(r => string.Equals(r, Roles.CompanyAdmin, StringComparison.OrdinalIgnoreCase));
                    Throw(await users.RemoveFromRoleAsync(account, stored));
                }

                if (isCompanyAdmin != holds)
                {
                    Throw(await users.UpdateSecurityStampAsync(account));
                }

                await transaction.CommitAsync(ct);
                return await MapAsync(account);
            },
            cancellationToken);
    }

    /// <summary>
    /// Creates any missing Identity role among <paramref name="names"/> (idempotent). The importer normally creates the
    /// ladder roles (create-admin, seed); a database that never saw it must not turn a valid ladder role into a 500.
    /// </summary>
    private async Task EnsureRolesExistAsync(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            if (!await roles.RoleExistsAsync(name))
            {
                Throw(await roles.CreateAsync(new IdentityRole<Guid>(name) { Id = Guid.NewGuid() }));
            }
        }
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

    /// <summary>The names of the organizations among <paramref name="organizationIds"/> (nulls ignored), by id; one query at most.</summary>
    private async Task<Dictionary<Guid, string>> OrganizationNamesAsync(IEnumerable<Guid?> organizationIds, CancellationToken cancellationToken)
    {
        var ids = organizationIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await db.Organizations.AsNoTracking()
            .Where(o => ids.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => o.Name, cancellationToken);
    }

    /// <summary>Maps a tracked account with its current roles and organization name.</summary>
    private async Task<ManagedUser> MapAsync(ApplicationUser account) =>
        Map(
            account,
            await users.GetRolesAsync(account),
            await OrganizationNamesAsync([account.OrganizationId], CancellationToken.None));

    private static ManagedUser Map(ApplicationUser user, Dictionary<Guid, List<string>> roles, Dictionary<Guid, string> organizations) =>
        Map(user, roles.TryGetValue(user.Id, out var held) ? held : [], organizations);

    private static ManagedUser Map(ApplicationUser user, IEnumerable<string> roles, Dictionary<Guid, string> organizations) => new(
        user.Id,
        user.Email ?? user.UserName ?? string.Empty,
        user.DisplayName,
        [.. roles.Order(StringComparer.Ordinal)],
        user.ProExpiresAt is { } expires ? DateTime.SpecifyKind(expires, DateTimeKind.Utc) : null,
        user.TwoFactorEnabled,
        DateTime.SpecifyKind(user.CreatedAt, DateTimeKind.Utc),
        user.LockoutEnd,
        user.RequestedPlan,
        user.PlanRequestedAt is { } requested ? DateTime.SpecifyKind(requested, DateTimeKind.Utc) : null,
        user.DeletedAt is { } deleted ? DateTime.SpecifyKind(deleted, DateTimeKind.Utc) : null,
        user.OrganizationId,
        user.OrganizationId is { } organizationId && organizations.TryGetValue(organizationId, out var name) ? name : null);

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
