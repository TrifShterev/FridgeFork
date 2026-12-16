using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IUserRegistrations"/> over <see cref="UserManager{TUser}"/> and the request's <see cref="FridgeForkDbContext"/>
/// (the same instance Identity's stores use): the account, its <c>User</c> role, the external login and the
/// <c>UserConsent</c> rows are written in one transaction, inside the context's execution strategy.
/// </summary>
public sealed class IdentityUserRegistrations(
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole<Guid>> roles,
    FridgeForkDbContext db) : IUserRegistrations
{
    public async Task<RegistrationResult> CreateAsync(NewRegistration registration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (registration.ExternalLogin is { } login
            && await users.FindByLoginAsync(login.Provider, login.ProviderKey) is not null)
        {
            return RegistrationResult.Failed(RegistrationFailure.ExternalLoginTaken);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    var profile = registration.Profile;
                    var account = new ApplicationUser
                    {
                        Id = Guid.NewGuid(),
                        UserName = registration.Email,
                        Email = registration.Email,
                        EmailConfirmed = registration.EmailConfirmed,
                        DisplayName = profile.DisplayName,
                        PhoneNumber = profile.Phone,
                        AddressLine = profile.AddressLine,
                        City = profile.City,
                        PostCode = profile.PostCode,
                        CountryCode = profile.CountryCode,
                        PriceRegion = Enum.IsDefined(registration.PriceRegion) ? registration.PriceRegion : Domain.Billing.PriceRegion.Europe,
                        AvatarKind = registration.AvatarPresetId is null ? AvatarKind.None : AvatarKind.Preset,
                        AvatarPresetId = registration.AvatarPresetId,
                        RequestedPlan = registration.RequestedPlan,
                        PlanRequestedAt = registration.RequestedPlan == RequestedPlan.None ? null : registration.NowUtc,
                        PreferredLanguage = registration.PreferredLanguage,
                        CreatedAt = registration.NowUtc,
                    };

                    var created = registration.Password is null
                        ? await users.CreateAsync(account)
                        : await users.CreateAsync(account, registration.Password);
                    if (!created.Succeeded)
                    {
                        await transaction.RollbackAsync(ct);
                        return RegistrationResult.Failed(Classify(created.Errors), [.. created.Errors.Select(e => e.Code)]);
                    }

                    // The importer creates the ladder roles (create-admin, seed); a database that never saw it still gets the User role.
                    foreach (var role in Roles.StoredRolesFor(RoleLevel.User))
                    {
                        if (!await roles.RoleExistsAsync(role))
                        {
                            Throw(await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() }));
                        }
                    }

                    Throw(await users.AddToRolesAsync(account, Roles.StoredRolesFor(RoleLevel.User)));

                    if (registration.ExternalLogin is { } external)
                    {
                        var linked = await users.AddLoginAsync(account, new UserLoginInfo(external.Provider, external.ProviderKey, external.DisplayName));
                        if (!linked.Succeeded)
                        {
                            await transaction.RollbackAsync(ct);
                            return RegistrationResult.Failed(RegistrationFailure.ExternalLoginTaken, [.. linked.Errors.Select(e => e.Code)]);
                        }
                    }

                    db.UserConsents.AddRange(registration.Consents.Select(kind => new UserConsent
                    {
                        Id = Guid.NewGuid(),
                        UserId = account.Id,
                        Kind = kind,
                        DocumentVersion = registration.ConsentVersion,
                        AcceptedAt = registration.NowUtc,
                    }));
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return RegistrationResult.Created(account.Id);
                },
                cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Lost a race on the unique user name / login index: someone registered the same e-mail or login at the same moment.
            db.ChangeTracker.Clear();
            return registration.ExternalLogin is { } raced && await users.FindByLoginAsync(raced.Provider, raced.ProviderKey) is not null
                ? RegistrationResult.Failed(RegistrationFailure.ExternalLoginTaken)
                : RegistrationResult.Failed(RegistrationFailure.EmailTaken);
        }
    }

    /// <summary>Identity's error codes → why the account could not be created.</summary>
    private static RegistrationFailure Classify(IEnumerable<IdentityError> errors)
    {
        var codes = errors.Select(e => e.Code).ToList();
        if (codes.Any(c => c is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName)))
        {
            return RegistrationFailure.EmailTaken;
        }

        return codes.Any(c => c.StartsWith("Password", StringComparison.Ordinal))
            ? RegistrationFailure.InvalidPassword
            : RegistrationFailure.InvalidEmail;
    }

    private static void Throw(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity update failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        }
    }
}

/// <summary>
/// <see cref="IUserConsents"/> over the request's <see cref="FridgeForkDbContext"/>: reads the account's distinct accepted
/// (document, version) pairs and appends new <c>UserConsent</c> rows (never updates or deletes one).
/// </summary>
public sealed class IdentityUserConsents(FridgeForkDbContext db) : IUserConsents
{
    public async Task<IReadOnlyList<AcceptedConsent>> GetAcceptedAsync(Guid userId, CancellationToken cancellationToken) =>
        await ReadAcceptedAsync(db, userId, cancellationToken);

    public async Task RecordAsync(Guid userId, IReadOnlyList<ConsentKind> documents, string version, DateTime acceptedAtUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (documents.Count == 0)
        {
            return;
        }

        db.UserConsents.AddRange(documents.Distinct().Select(kind => new UserConsent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Kind = kind,
            DocumentVersion = version,
            AcceptedAt = acceptedAtUtc,
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>One small grouped query: each distinct (document, version) of the account with its newest acceptance time.</summary>
    internal static async Task<IReadOnlyList<AcceptedConsent>> ReadAcceptedAsync(FridgeForkDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.UserConsents
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .GroupBy(c => new { c.Kind, c.DocumentVersion })
            .Select(g => new { g.Key.Kind, g.Key.DocumentVersion, AcceptedAt = g.Max(c => c.AcceptedAt) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new AcceptedConsent(r.Kind, r.DocumentVersion, DateTime.SpecifyKind(r.AcceptedAt, DateTimeKind.Utc)))];
    }
}

/// <summary><see cref="IUserProfiles"/> over <see cref="UserManager{TUser}"/> (concurrency stamp checked on every write).</summary>
public sealed class IdentityUserProfiles(UserManager<ApplicationUser> users) : IUserProfiles
{
    public async Task<ProfileRecord?> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        return user is null
            ? null
            : new ProfileRecord(
                user.Email ?? user.UserName ?? string.Empty,
                user.DisplayName,
                user.PhoneNumber,
                user.AddressLine,
                user.City,
                user.PostCode,
                user.CountryCode);
    }

    public async Task<bool> UpdateAsync(Guid userId, ProfileFields profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return false;
        }

        // A changed phone number is no longer verified (nothing verifies phones yet, but keep Identity's meaning honest).
        if (!string.Equals(user.PhoneNumber, profile.Phone, StringComparison.Ordinal))
        {
            user.PhoneNumberConfirmed = false;
        }

        user.DisplayName = profile.DisplayName;
        user.PhoneNumber = profile.Phone;
        user.AddressLine = profile.AddressLine;
        user.City = profile.City;
        user.PostCode = profile.PostCode;
        user.CountryCode = profile.CountryCode;
        Throw(await users.UpdateAsync(user));
        return true;
    }

    public async Task<string?> SetAvatarAsync(Guid userId, AvatarKind kind, string? presetId, string? imageKey, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new EntityNotFoundException("User", userId.ToString());
        var previous = user.AvatarImageKey;
        user.AvatarKind = kind;
        user.AvatarPresetId = kind == AvatarKind.Preset ? presetId : null;
        user.AvatarImageKey = kind == AvatarKind.Upload ? imageKey : null;
        Throw(await users.UpdateAsync(user));
        return previous;
    }

    public async Task SetRequestedPlanAsync(Guid userId, RequestedPlan plan, DateTime? requestedAtUtc, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new EntityNotFoundException("User", userId.ToString());
        user.RequestedPlan = plan;
        user.PlanRequestedAt = plan == RequestedPlan.None ? null : requestedAtUtc;
        Throw(await users.UpdateAsync(user));
    }

    private static void Throw(IdentityResult result)
    {
        if (result.Succeeded)
        {
            return;
        }

        if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
        {
            throw new ConcurrencyConflictException();
        }

        throw new InvalidOperationException("Identity update failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
    }
}
