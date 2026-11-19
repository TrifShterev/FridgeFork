namespace FridgeFork.Domain.Common;

/// <summary>
/// The role levels, ordered: each level inherits everything below it (SuperAdmin ⊃ Admin ⊃ Premium ⊃ Pro ⊃ User).
/// <see cref="None"/> is a caller with no recognised role (a guest).
/// </summary>
public enum RoleLevel
{
    None = 0,
    User = 1,
    Pro = 2,
    Premium = 3,
    Admin = 4,
    SuperAdmin = 5,
}

/// <summary>Role names. The roles themselves are ASP.NET Core Identity roles, kept in Persistence.</summary>
public static class Roles
{
    public const string User = "User";
    public const string Pro = "Pro";
    public const string Premium = "Premium";
    public const string Admin = "Admin";
    public const string SuperAdmin = "SuperAdmin";

    /// <summary>
    /// The company administrator of an organization. Orthogonal to the ladder: it is <b>not</b> part of
    /// <see cref="LevelOf"/>, <see cref="StoredRolesFor"/> or <see cref="RoleLevel"/>. A company admin also holds the
    /// Premium ladder roles, so every "at least Admin" check keeps excluding them.
    /// </summary>
    public const string CompanyAdmin = "CompanyAdmin";

    /// <summary>True when <paramref name="roles"/> contains <see cref="CompanyAdmin"/> (case-insensitive).</summary>
    public static bool IsCompanyAdmin(IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return roles.Any(r => string.Equals(r, CompanyAdmin, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The highest level held by a set of Identity role names (compared case-insensitively).
    /// An empty set, or only unknown names, gives <see cref="RoleLevel.None"/>.
    /// </summary>
    public static RoleLevel LevelOf(IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);

        var level = RoleLevel.None;
        foreach (var role in roles)
        {
            var held = LevelOfRole(role);
            if (held > level)
            {
                level = held;
            }
        }

        return level;
    }

    /// <summary>True when the highest level held by <paramref name="roles"/> is at least <paramref name="level"/>.</summary>
    public static bool AtLeast(IEnumerable<string> roles, RoleLevel level) => LevelOf(roles) >= level;

    /// <summary>
    /// The Identity roles stored on an account at <paramref name="level"/>:
    /// SuperAdmin → [SuperAdmin, Admin]; Admin → [Admin]; Premium → [Premium, Pro, User]; Pro → [Pro, User]; User → [User]; None → [].
    /// </summary>
    public static IReadOnlyList<string> StoredRolesFor(RoleLevel level) => level switch
    {
        RoleLevel.SuperAdmin => [SuperAdmin, Admin],
        RoleLevel.Admin => [Admin],
        RoleLevel.Premium => [Premium, Pro, User],
        RoleLevel.Pro => [Pro, User],
        RoleLevel.User => [User],
        _ => [],
    };

    private static RoleLevel LevelOfRole(string? role) => role switch
    {
        null => RoleLevel.None,
        _ when role.Equals(SuperAdmin, StringComparison.OrdinalIgnoreCase) => RoleLevel.SuperAdmin,
        _ when role.Equals(Admin, StringComparison.OrdinalIgnoreCase) => RoleLevel.Admin,
        _ when role.Equals(Premium, StringComparison.OrdinalIgnoreCase) => RoleLevel.Premium,
        _ when role.Equals(Pro, StringComparison.OrdinalIgnoreCase) => RoleLevel.Pro,
        _ when role.Equals(User, StringComparison.OrdinalIgnoreCase) => RoleLevel.User,
        _ => RoleLevel.None,
    };
}
