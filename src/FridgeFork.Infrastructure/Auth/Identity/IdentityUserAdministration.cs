using System.Linq.Expressions;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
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
/// <para>
/// <b>Parallel writes.</b> What billing webhooks call (<c>SetRoleAsync</c>, <see cref="MarkTrialUsedAsync"/>) and every Owner
/// change takes an update lock on the account's row at the start of the transaction and reads the account after it. Nobody else can change the row until the commit, so these saves never lose against a profile
/// save, a sign-in counter or another webhook; and because they renew the concurrency stamp, a save that read the account
/// before them is refused instead of overwriting the new plan.
/// </para>
/// <para>
/// <b>Owners.</b> What can add or remove a live Owner of an organization first locks the organization's row
/// (<see cref="LockOrganizationAsync"/>), then the accounts by ascending id: see <see cref="ICompanyAdminRoles"/>. No
/// transaction here writes the organization's row, so the foreign key checks of other account saves are not held up.
/// </para>
/// </summary>
public sealed class IdentityUserAdministration(
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole<Guid>> roles,
    FridgeForkDbContext db,
    IUserContentEraser contentEraser,
    IBillingStore billing,
    TimeProvider timeProvider) : IUserAdministration, ICompanyAdminRoles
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
                var firstOwner = false;
                if (isCompanyAdmin)
                {
                    _ = await LockOrganizationAsync(user.OrganizationId!.Value, ct);
                    firstOwner = !await LiveOwnersOf(user.OrganizationId.Value).AnyAsync(ct);
                }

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

                // An Owner also holds the CompanyAdmin role (outside the ladder), and only inside an organization.
                IReadOnlyList<string> stored = isCompanyAdmin
                    ? [.. Roles.StoredRolesFor(user.Level), Roles.CompanyAdmin]
                    : Roles.StoredRolesFor(user.Level);
                await EnsureRolesExistAsync(stored);
                Throw(await users.AddToRolesAsync(account, stored));
                if (firstOwner)
                {
                    _ = await MoveUsersOfFormerOwnersAsync(user.OrganizationId!.Value, account.Id, ct);
                }

                await transaction.CommitAsync(ct);

                return CreateUserResult.Created(
                    Map(account, stored, await OrganizationNamesAsync([account.OrganizationId], CancellationToken.None)));
            },
            cancellationToken);
    }

    public Task<ManagedUser?> SetRoleAsync(Guid userId, RoleLevel level, DateTime? proExpiresAt, bool clearPlanRequest, CancellationToken cancellationToken) =>
        ChangeRoleAsync(userId, _ => (level, proExpiresAt, clearPlanRequest, null), cancellationToken);

    public Task<ManagedUser?> SetRoleAsync(Guid userId, Func<ManagedUser, RoleChange?> decide, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);
        return ChangeRoleAsync(
            userId,
            account => decide(account) is { } change ? (change.Level, change.ProExpiresAt, change.ClearPlanRequest, change.Audit) : null,
            cancellationToken);
    }

    private async Task<ManagedUser?> ChangeRoleAsync(
        Guid userId,
        Func<ManagedUser, (RoleLevel Level, DateTime? ProExpiresAt, bool ClearPlanRequest, AuditEntry? Audit)?> decide,
        CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var account = await FindLockedAsync(userId, ct);
                if (account is null)
                {
                    return null;
                }

                var current = await users.GetRolesAsync(account);
                if (decide(Map(account, current, [])) is not { } change)
                {
                    return await MapAsync(account);
                }

                var (level, proExpiresAt, clearPlanRequest, audit) = change;
                await SetLadderRolesAsync(account, current, level);
                account.ProExpiresAt = PlanLevels.HasPlanExpiry(level) ? proExpiresAt : null;
                if (clearPlanRequest)
                {
                    account.RequestedPlan = RequestedPlan.None;
                    account.PlanRequestedAt = null;
                }

                if (audit is not null)
                {
                    AddAudit(audit);
                }

                // A new security stamp kills every token sent by e-mail before (password reset). That is wanted when admin
                // rights are given or taken, not when a payment changes the plan while the user still holds such a link.
                // Sessions end through the refresh tokens either way. UpdateAsync renews the concurrency stamp too.
                var staff = Roles.LevelOf(current) >= RoleLevel.Admin || level >= RoleLevel.Admin;
                Throw(staff ? await users.UpdateSecurityStampAsync(account) : await users.UpdateAsync(account));
                await transaction.CommitAsync(ct);

                return await MapAsync(account);
            },
            cancellationToken);
    }

    private async Task SetLadderRolesAsync(ApplicationUser account, IList<string> current, RoleLevel level)
    {
        var target = Roles.StoredRolesFor(level);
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
    }

    /// <summary>Adds an audit row to the current transaction (saved with the next change).</summary>
    private void AddAudit(AuditEntry entry) =>
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = entry.ActorId,
            Action = entry.Action,
            TargetType = entry.TargetType,
            TargetId = entry.TargetId,
            Ip = entry.Ip,
            At = timeProvider.GetUtcNow().UtcDateTime,
            DetailsJson = entry.DetailsJson,
        });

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
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var account = await FindLockedAsync(userId, ct);
                if (account is null || account.TrialUsedAt is not null)
                {
                    return false;
                }

                account.TrialUsedAt = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
                Throw(await users.UpdateAsync(account));
                await transaction.CommitAsync(ct);
                return true;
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

                var organizationId = await LockOrganizationOfAsync(userId, ct);
                var account = await FindLockedAsync(userId, ct);
                if (account is null)
                {
                    return null;
                }

                // Idempotent: the first DeletedAt / DeletedBy stay. The lockout is (re)applied either way, so a deleted
                // account is always refused by the "disabled account" rule of every sign-in path.
                if (account.DeletedAt is null)
                {
                    if (organizationId is { } organization && await users.IsInRoleAsync(account, Roles.CompanyAdmin))
                    {
                        await EnsureOwnerRemainsAsync(organization, leaving: userId, ct);
                    }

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

                _ = await LockOrganizationOfAsync(userId, ct);
                var account = await FindLockedAsync(userId, ct);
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

                var organizationId = await LockOrganizationOfAsync(userId, ct);
                var account = await FindLockedAsync(userId, ct);
                if (account is null)
                {
                    return EraseUserResult.Of(EraseUserOutcome.NotFound);
                }

                if (account.DeletedAt is null)
                {
                    return EraseUserResult.Of(EraseUserOutcome.NotDeleted);
                }

                if (organizationId is { } organization)
                {
                    await LeaveCompanyAsync(organization, account, ct);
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

    public async Task<OwnerChangeResult> ChangeOwnersAsync(OwnerChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.NameUserId == change.RevokeUserId)
        {
            throw new ArgumentException("An Owner change needs somebody to name or to revoke, and not the same person for both.", nameof(change));
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                if (!await LockOrganizationAsync(change.OrganizationId, ct))
                {
                    throw new EntityNotFoundException("Organization", change.OrganizationId.ToString());
                }

                Dictionary<Guid, ApplicationUser> accounts = [];
                foreach (var id in new[] { change.NameUserId, change.RevokeUserId }.OfType<Guid>().Order())
                {
                    accounts[id] = await FindLockedAsync(id, ct) is { } account && account.OrganizationId == change.OrganizationId
                        ? account
                        : throw new EntityNotFoundException("User", id.ToString());
                }

                var named = change.NameUserId is { } namedId ? accounts[namedId] : null;
                var former = change.RevokeUserId is { } formerId ? accounts[formerId] : null;
                var namedRoles = named is null ? [] : await users.GetRolesAsync(named);
                var naming = named is not null && !IsOwner(namedRoles);
                var revoking = former is not null && IsOwner(await users.GetRolesAsync(former));
                if (named?.DeletedAt is not null)
                {
                    throw new StateConflictException(UserProblemCodes.UserDeleted, "The account is soft-deleted.");
                }

                if (Roles.LevelOf(namedRoles) >= RoleLevel.Admin)
                {
                    throw new ActionForbiddenException(UserProblemCodes.UserNotManageable, "An administrator cannot be a company's Owner.");
                }

                if (named is null && !revoking)
                {
                    throw new EntityNotFoundException("User", former!.Id.ToString());
                }

                // Who takes over: the named Owner, else the longest-serving one who stays.
                var ownersBefore = await ListLiveOwnersAsync(change.OrganizationId, ct);
                List<Guid> ownersAfter = [.. ownersBefore.Where(id => id != former?.Id)];
                if (named is not null && !ownersAfter.Contains(named.Id))
                {
                    ownersAfter.Add(named.Id);
                }

                var successor = BusinessHolder.FirstLive(ownersAfter, named?.Id);
                var subscriptions = await billing.ListOrganizationSubscriptionsAsync(change.OrganizationId, ct);
                if (successor is null && subscriptions.Any(s => BillingPlans.IsRunning(s.Status)))
                {
                    throw LastOwner();
                }

                var levelBefore = named is null ? (RoleLevel?)null : Roles.LevelOf(namedRoles);
                var limitBefore = named?.CompanyUserLimit;
                var moved = 0;
                IReadOnlyList<Guid> formerSessions = [], namedSessions = [];
                if (revoking)
                {
                    former!.CompanyUserLimit = null;
                    if (successor is not null && former.CreatedBy != successor)
                    {
                        former.CreatedBy = successor; // an ordinary user of the company now, and so one of the successor's
                        moved++;
                    }

                    Throw(await users.RemoveFromRoleAsync(former, Roles.CompanyAdmin));
                    Throw(await users.UpdateSecurityStampAsync(former));
                    formerSessions = await RevokeRefreshTokensAsync(former.Id, ct);
                }

                if (named is not null && naming)
                {
                    named.CompanyUserLimit = change.UserLimit;
                    named.CreatedBy = change.ActorId; // an Owner is nobody's user
                    named.ProExpiresAt = null;
                    named.RequestedPlan = RequestedPlan.None;
                    named.PlanRequestedAt = null;
                    await SetLadderRolesAsync(named, namedRoles, RoleLevel.Premium);
                    await EnsureRolesExistAsync([Roles.CompanyAdmin]);
                    Throw(await users.AddToRoleAsync(named, Roles.CompanyAdmin));
                    Throw(await users.UpdateSecurityStampAsync(named));
                    namedSessions = await RevokeRefreshTokensAsync(named.Id, ct);
                }
                else if (named is not null && limitBefore != change.UserLimit)
                {
                    named.CompanyUserLimit = change.UserLimit;
                    Throw(await users.UpdateAsync(named));
                }

                // Bulk updates last: they renew the concurrency stamps of rows that could be tracked above.
                if (revoking && successor is { } heir)
                {
                    moved += await MoveUsersAsync(change.OrganizationId, u => u.CreatedBy == former!.Id, heir, ct);
                }

                if (naming && ownersBefore.Count == 0)
                {
                    moved += await MoveUsersOfFormerOwnersAsync(change.OrganizationId, named!.Id, ct);
                }

                // Also when nobody is new: a repeated call brings back rows whose holder is not a live Owner.
                var subscriptionsMoved = BusinessHolder.NextHolder(subscriptions, ownersAfter, named?.Id) is { } holder
                    ? await billing.MoveOrganizationSubscriptionsAsync(change.OrganizationId, holder, timeProvider.GetUtcNow().UtcDateTime, ct)
                    : 0;

                if (naming || revoking || subscriptionsMoved > 0 || (named is not null && limitBefore != change.UserLimit))
                {
                    foreach (var entry in change.Audit(new OwnerChangeFacts(
                        naming, levelBefore, limitBefore, revoking, successor, moved, subscriptionsMoved, namedSessions.Count, formerSessions.Count)))
                    {
                        AddAudit(entry);
                    }

                    await db.SaveChangesAsync(ct);
                }

                await transaction.CommitAsync(ct);
                return new OwnerChangeResult(subscriptionsMoved, [.. formerSessions, .. namedSessions]);
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ListLiveOwnersAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var owners = await LiveOwnersOf(organizationId)
            .AsNoTracking()
            .Select(u => new { u.Id, u.CreatedAt })
            .ToListAsync(cancellationToken);
        if (owners.Count < 2)
        {
            return [.. owners.Select(o => o.Id)];
        }

        // The roles table has no dates: the audit log knows since when. Owners from before it count from their account on.
        var targets = owners.Select(o => o.Id.ToString()).ToList();
        var since = (await db.AuditLogs
                .AsNoTracking()
                .Where(a => (a.Action == AuditActions.CompanyAdminCreate || a.Action == AuditActions.CompanyAdminAssign)
                    && a.TargetId != null && targets.Contains(a.TargetId))
                .GroupBy(a => a.TargetId!)
                .Select(g => new { UserId = g.Key, At = g.Max(a => a.At) })
                .ToListAsync(cancellationToken))
            .ToDictionary(a => a.UserId, a => a.At, StringComparer.OrdinalIgnoreCase);
        return [.. owners
            .OrderBy(o => since.TryGetValue(o.Id.ToString(), out var at) ? at : o.CreatedAt)
            .ThenBy(o => o.Id)
            .Select(o => o.Id)];
    }

    public async Task<int?> SetCompanyUserLimitAsync(Guid userId, int limit, CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<int?>(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // The same row lock as the seat check of CreateAsync: a limit change and a creation never interleave. Somebody
                // who lost the role meanwhile gets no limit any more.
                var account = await FindLockedAsync(userId, ct);
                if (account is null || !await users.IsInRoleAsync(account, Roles.CompanyAdmin))
                {
                    return null;
                }

                var before = account.CompanyUserLimit ?? 0;
                account.CompanyUserLimit = limit;
                Throw(await users.UpdateAsync(account));
                await transaction.CommitAsync(ct);
                return before;
            },
            cancellationToken);
    }

    private static bool IsOwner(IEnumerable<string> roles) => roles.Contains(Roles.CompanyAdmin, StringComparer.OrdinalIgnoreCase);

    private static StateConflictException LastOwner() => new(
        CompanyProblemCodes.LastOwnerWithSubscription,
        "The company's Business subscription is running and nobody else is an Owner. Make another user the Owner first.");

    private IQueryable<ApplicationUser> LiveOwnersOf(Guid organizationId) =>
        db.Users.Where(u => u.OrganizationId == organizationId
            && u.DeletedAt == null
            && db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.CompanyAdmin)));

    /// <summary>409 when <paramref name="leaving"/> is the last live Owner and a Business subscription runs. Call it under the organization's lock.</summary>
    private async Task EnsureOwnerRemainsAsync(Guid organizationId, Guid leaving, CancellationToken cancellationToken)
    {
        if (!await LiveOwnersOf(organizationId).AnyAsync(u => u.Id != leaving, cancellationToken)
            && (await billing.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken)).Any(s => BillingPlans.IsRunning(s.Status)))
        {
            throw LastOwner();
        }
    }

    /// <summary>
    /// A (soft-deleted) account is about to be erased. An Owner, or a former one who still holds the Business subscription, may
    /// not go while it runs and nobody is there to take it (409). The users they still have become the longest-serving Owner's:
    /// the erase would leave them without anybody.
    /// </summary>
    private async Task LeaveCompanyAsync(Guid organizationId, ApplicationUser account, CancellationToken cancellationToken)
    {
        var holds = (await billing.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken)).Any(s => s.UserId == account.Id);
        if (holds || await users.IsInRoleAsync(account, Roles.CompanyAdmin))
        {
            await EnsureOwnerRemainsAsync(organizationId, leaving: account.Id, cancellationToken);
        }

        if ((await ListLiveOwnersAsync(organizationId, cancellationToken)) is [var heir, ..])
        {
            _ = await MoveUsersAsync(organizationId, u => u.CreatedBy == account.Id, heir, cancellationToken);
        }
    }

    /// <summary>
    /// The organization had no live Owner: the members another member created (only an Owner can, so a former one) become the
    /// users of <paramref name="owner"/>. Members created by staff stay as they are.
    /// </summary>
    private Task<int> MoveUsersOfFormerOwnersAsync(Guid organizationId, Guid owner, CancellationToken cancellationToken) =>
        MoveUsersAsync(
            organizationId,
            u => u.CreatedBy != null && u.CreatedBy != owner && db.Users.Any(c => c.Id == u.CreatedBy && c.OrganizationId == organizationId),
            owner,
            cancellationToken);

    /// <summary>
    /// Makes members of the organization users of <paramref name="owner"/> (<c>CreatedBy</c>); returns how many. Soft-deleted
    /// ones too: they count again once restored. Renews the concurrency stamps, so a save that read one of the accounts earlier
    /// cannot put the former Owner back.
    /// </summary>
    private Task<int> MoveUsersAsync(
        Guid organizationId, Expression<Func<ApplicationUser, bool>> which, Guid owner, CancellationToken cancellationToken)
    {
        var stamp = Guid.NewGuid().ToString();
        return db.Users
            .Where(u => u.OrganizationId == organizationId && u.Id != owner)
            .Where(which)
            .ExecuteUpdateAsync(
                set => set.SetProperty(u => u.CreatedBy, owner).SetProperty(u => u.ConcurrencyStamp, stamp),
                cancellationToken);
    }

    /// <summary>
    /// Revokes the account's refresh tokens inside the current transaction, which holds its row lock (as the refresh token store
    /// does), and returns their sessions.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> RevokeRefreshTokensAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var tokens = db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null);
        var sessions = await tokens.Select(t => t.FamilyId).Distinct().ToListAsync(cancellationToken);
        _ = await tokens.ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);
        return sessions;
    }

    /// <summary>
    /// Takes an update lock on the organization's row until the current transaction ends; false when it does not exist. The
    /// first lock of every transaction that can change who its live Owners are. Parameterized SQL.
    /// </summary>
    private async Task<bool> LockOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) =>
        (await db.Database
            .SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Organizations] WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE [Id] = {organizationId}")
            .ToListAsync(cancellationToken)).Count > 0;

    /// <summary>
    /// Locks the organization the account belongs to and returns its id, or null without one. Read before the account's own lock:
    /// an account never changes its organization.
    /// </summary>
    private async Task<Guid?> LockOrganizationOfAsync(Guid userId, CancellationToken cancellationToken)
    {
        var organizationId = await db.Users.Where(u => u.Id == userId).Select(u => u.OrganizationId).FirstOrDefaultAsync(cancellationToken);
        if (organizationId is { } id)
        {
            _ = await LockOrganizationAsync(id, cancellationToken);
        }

        return organizationId;
    }

    public async Task<IReadOnlyDictionary<Guid, CompanyUserQuota>> GetCompanyUserQuotasAsync(
        IEnumerable<Guid> companyAdminIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(companyAdminIds);
        var ids = companyAdminIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, CompanyUserQuota>();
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

        return rows.ToDictionary(r => r.Id, r => new CompanyUserQuota(r.Limit, r.Used));
    }

    /// <summary>
    /// The creator's seat quota, read under an update lock on its <c>AspNetUsers</c> row held until the transaction ends,
    /// so concurrent creations by the same creator (and limit changes) run one after another: the count below always sees
    /// the accounts committed before. An unknown creator or a stored null limit counts as 0 (fail closed).
    /// </summary>
    private async Task<CompanyUserQuota> LockedQuotaAsync(Guid creatorId, CancellationToken cancellationToken)
    {
        var limit = await LockAccountRowAsync(creatorId, cancellationToken) ?? 0;
        var used = await db.Users.CountAsync(u => u.CreatedBy == creatorId && u.DeletedAt == null, cancellationToken);
        return new CompanyUserQuota(limit, used);
    }

    /// <summary>
    /// The account, read <b>after</b> its row was locked until the current transaction ends, so the copy cannot be stale. Call
    /// it first in the transaction, with an empty change tracker (a tracked copy would be returned as it is). Null when the
    /// account does not exist.
    /// </summary>
    private async Task<ApplicationUser?> FindLockedAsync(Guid userId, CancellationToken cancellationToken) =>
        await LockAccountRowAsync(userId, cancellationToken) is null ? null : await users.FindByIdAsync(userId.ToString());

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
