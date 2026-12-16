using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Admin.Users;

/// <summary>A price-region change (<c>PUT /api/v1/admin/users/{id}/price-region</c>).</summary>
/// <param name="Region">The new price list: <c>europe</c> or <c>bulgaria</c>.</param>
public sealed record SetUserPriceRegionRequest(PriceRegion Region);

/// <summary>The price-region change of one account: the route's id and the body.</summary>
/// <param name="UserId">The target account.</param>
/// <param name="Body">The body.</param>
public sealed record SetUserPriceRegionCommand(Guid UserId, SetUserPriceRegionRequest Body);

/// <summary>Rules for <see cref="SetUserPriceRegionCommand"/>.</summary>
public sealed class SetUserPriceRegionCommandValidator : AbstractValidator<SetUserPriceRegionCommand>
{
    public SetUserPriceRegionCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Region).IsInEnum().OverridePropertyName("region").When(c => c.Body is not null);
    }
}

/// <summary>
/// Use case: change an account's price region (the price list its next checkout uses). Admin and above.
/// <list type="bullet">
/// <item>Target rules (<see cref="UserManagementRules"/>): never one's own account (403 <c>cannot-manage-self</c>); an
/// Admin changes accounts below Admin, the SuperAdmin also Admin accounts, never a SuperAdmin; company admins only the
/// SuperAdmin (403 <c>user-not-manageable</c>).</item>
/// <item>Unknown account: 404. A soft-deleted account: 409 <c>user-deleted</c>.</item>
/// <item>A running subscription keeps the price it was bought at; sessions are not touched (the region is not in the
/// token).</item>
/// <item>Idempotent: the same region changes nothing and writes no audit row. Otherwise audited as
/// <c>users.price-region</c> with the region before and after.</item>
/// </list>
/// </summary>
public sealed class SetUserPriceRegionHandler(
    IUserAdministration users,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AdminUserDto> HandleAsync(SetUserPriceRegionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Body);
        var (actor, actorLevel) = caller.RequireUserManager();
        var target = await users.FindAsync(command.UserId, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        UserManagementRules.EnsureCanManage(actor, actorLevel, target);
        if (target.IsDeleted)
        {
            throw new StateConflictException(UserProblemCodes.UserDeleted, "The account is soft-deleted.");
        }

        var now = timeProvider.GetUtcNow();
        var region = command.Body.Region;
        if (target.PriceRegion == region)
        {
            return AdminUserDto.From(target, now);
        }

        var updated = await users.SetPriceRegionAsync(command.UserId, region, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.PriceRegionChanged,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                ManagedRoles.Details(new(StringComparer.Ordinal)
                {
                    ["from"] = target.PriceRegion.WireName(),
                    ["to"] = region.WireName(),
                })),
            cancellationToken);

        return AdminUserDto.From(updated, now);
    }
}
