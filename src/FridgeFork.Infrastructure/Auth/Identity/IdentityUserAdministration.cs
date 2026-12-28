using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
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
        var plans = await StartedPrepaidPlans.ReadAsync(
            db, page, u => LevelOf(roles, u.Id), timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return new ManagedUserPage(
            [.. page.Select(u => Map(u, roles, organizations) with { StartedPrepaidPlan = plans.GetValueOrDefault(u.Id) })], total);
    }

    public async Task<ManagedUser?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return null;
        }

        var roles = await RolesOfAsync([userId], cancellationToken);
        var plans = await StartedPrepaidPlans.ReadAsync(
            db, [user], u => LevelOf(roles, u.Id), timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return Map(user, roles, await OrganizationNamesAsync([user.OrganizationId], cancellationToken))
            with { StartedPrepaidPlan = plans.GetValueOrDefault(userId) };
    }

    private static RoleLevel LevelOf(Dictionary<Guid, List<string>> roles, Guid userId) =>
        Roles.LevelOf(roles.TryGetValue(userId, out var held) ? held : []);

    public async Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                if (user.EnforceCreatorLimit)
                {
                    var creator = user.CreatedBy
                        ?? throw new InvalidOperationException("Enforcing a creator's user limit needs CreatedBy.");
                    var quota = await LockedQuotaAsync(creator, ct);
                    if (!quota.CanCreate)
                    {
                        await transaction.RollbackAsync(ct);
                        return CreateUserResult.LimitReached(quota);
                    }
                }

                var isCompanyAdmin = user.CompanyAdmin && user.OrganizationId is not null;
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
                    CreatedBy = user.CreatedBy,
                    CompanyUserLimit = isCompanyAdmin ? user.CompanyUserLimit : null,
                    CountryCode = string.IsNullOrWhiteSpace(user.CountryCode) ? null : user.CountryCode.Trim().ToUpperInvariant(),
                    PriceRegion = Enum.IsDefined(user.PriceRegion) ? user.PriceRegion : PriceRegion.Europe,
                };

                var created = await users.CreateAsync(account, user.Password);
                if (!created.Succeeded)
                {
                    await transaction.RollbackAsync(ct);
                    return CreateUserResult.Failed(Classify(created.Errors), [.. created.Errors.Select(e => e.Code)]);
                }

                // A company admin also holds the CompanyAdmin role (outside the ladder), and only inside an organization.
                IReadOnlyList<string> stored = isCompanyAdmin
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

    public async Task<ManagedUser?> SetPriceRegionAsync(Guid userId, PriceRegion region, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(region))
        {
            throw new ArgumentOutOfRangeException(nameof(region), region, "Unknown price region.");
        }

        db.ChangeTracker.Clear();
        var account = await users.FindByIdAsync(userId.ToString());
        if (account is null)
        {
            return null;
        }

        if (account.PriceRegion != region)
        {
            account.PriceRegion = region;
            Throw(await users.UpdateAsync(account));
        }

        return await MapAsync(account);
    }

    public async Task<bool> MarkTrialUsedAsync(Guid userId, DateTime atUtc, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var account = await users.FindByIdAsync(userId.ToString());
        if (account is null || account.TrialUsedAt is not null)
        {
            return false;
        }

        account.TrialUsedAt = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
        Throw(await users.UpdateAsync(account));
        return true;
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

    public async Task<int?> SetCompanyUserLimitAsync(Guid userId, int limit, CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // The same row lock as the seat check of CreateAsync: a limit change and a creation never interleave.
                var before = await LockAccountRowAsync(userId, ct);
                if (before is null)
                {
                    return null;
                }

                await db.Users
                    .Where(u => u.Id == userId)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.CompanyUserLimit, limit), ct);
                await transaction.CommitAsync(ct);
                return before;
            },
            cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, Application.Abstractions.Companies.CompanyUserQuota>> GetCompanyUserQuotasAsync(
        IEnumerable<Guid> companyAdminIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(companyAdminIds);
        var ids = companyAdminIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, Application.Abstractions.Companies.CompanyUserQuota>();
        }

        // One query: the limit of each account and a correlated count of the live accounts it created
        // (IX_AspNetUsers_CreatedBy_DeletedAt).
        var rows = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                Limit = u.CompanyUserLimit ?? 0,
                Used = db.Users.Count(m => m.CreatedBy == u.Id && m.DeletedAt == null),
            })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.Id, r => new Application.Abstractions.Companies.CompanyUserQuota(r.Limit, r.Used));
    }

    /// <summary>
    /// The creator's seat quota, read under an update lock on its <c>AspNetUsers</c> row held until the transaction ends,
    /// so concurrent creations by the same creator (and limit changes) run one after another: the count below always sees
    /// the accounts committed before. An unknown creator or a stored null limit counts as 0 (fail closed).
    /// </summary>
    private async Task<Application.Abstractions.Companies.CompanyUserQuota> LockedQuotaAsync(Guid creatorId, CancellationToken cancellationToken)
    {
        var limit = await LockAccountRowAsync(creatorId, cancellationToken) ?? 0;
        var used = await db.Users.CountAsync(u => u.CreatedBy == creatorId && u.DeletedAt == null, cancellationToken);
        return new Application.Abstractions.Companies.CompanyUserQuota(limit, used);
    }

    /// <summary>
    /// Takes an update lock (UPDLOCK, ROWLOCK, HOLDLOCK; until the current transaction ends) on the account's row and
    /// returns its <c>CompanyUserLimit</c> (null stored = 0), or null when the account does not exist. Parameterized SQL.
    /// </summary>
    private async Task<int?> LockAccountRowAsync(Guid userId, CancellationToken cancellationToken)
    {
        var limits = await db.Database
            .SqlQuery<int>($"SELECT ISNULL([CompanyUserLimit], 0) AS [Value] FROM [AspNetUsers] WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE [Id] = {userId}")
            .ToListAsync(cancellationToken);
        return limits.Count == 0 ? null : limits[0];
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
    private async Task<ManagedUser> MapAsync(ApplicationUser account)
    {
        var stored = await users.GetRolesAsync(account);
        var plans = await StartedPrepaidPlans.ReadAsync(
            db, [account], _ => Roles.LevelOf(stored), timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
        return Map(account, stored, await OrganizationNamesAsync([account.OrganizationId], CancellationToken.None))
            with { StartedPrepaidPlan = plans.GetValueOrDefault(account.Id) };
    }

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
        user.OrganizationId is { } organizationId && organizations.TryGetValue(organizationId, out var name) ? name : null,
        user.PriceRegion);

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
