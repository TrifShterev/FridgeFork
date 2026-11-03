using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users;

/// <summary>
/// The caller's place on the role ladder (SuperAdmin ⊃ Admin ⊃ Pro ⊃ User), from the access token's role claims.
/// Every capability check is "at least level X" (<see cref="Roles.AtLeast"/>); there are no hand-written role lists.
/// An expired Pro never reaches here as Pro: the token issuer leaves the <c>Pro</c> claim out.
/// </summary>
public static class UserAccess
{
    /// <summary>Every role name the ladder knows (the union of <see cref="Roles.StoredRolesFor"/> over all levels).</summary>
    private static readonly string[] KnownRoles =
        [.. Enum.GetValues<RoleLevel>().SelectMany(Roles.StoredRolesFor).Distinct(StringComparer.Ordinal)];

    /// <summary>The ladder roles the caller holds (empty for guests).</summary>
    public static IReadOnlyList<string> RolesOf(this ICurrentUser caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return caller.IsAuthenticated ? [.. KnownRoles.Where(caller.IsInRole)] : [];
    }

    /// <summary>The caller's highest level; <see cref="RoleLevel.None"/> for guests.</summary>
    public static RoleLevel Level(this ICurrentUser caller) => Roles.LevelOf(caller.RolesOf());

    /// <summary>True when the caller is signed in at <paramref name="level"/> or above.</summary>
    public static bool IsAtLeast(this ICurrentUser caller, RoleLevel level) => Roles.AtLeast(caller.RolesOf(), level);

    /// <summary>The signed-in caller's id, or <see cref="AccessDeniedException"/> (401) for guests.</summary>
    public static Guid RequireSignedIn(this ICurrentUser caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!caller.IsAuthenticated || caller.UserId is not { } userId)
        {
            throw new AccessDeniedException(isAuthenticated: false);
        }

        return userId;
    }

    /// <summary>
    /// The caller's id when signed in at <paramref name="level"/> or above. Guests: 401; signed in below the level: 403
    /// (<see cref="AccessDeniedException"/>).
    /// </summary>
    public static Guid RequireLevel(this ICurrentUser caller, RoleLevel level)
    {
        var userId = caller.RequireSignedIn();
        if (!caller.IsAtLeast(level))
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        return userId;
    }
}
