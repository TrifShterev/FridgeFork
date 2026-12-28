using System.Security.Claims;

namespace FridgeFork.Infrastructure.Auth;

/// <summary>Claim types of FridgeFork access tokens (JWT names; inbound claim mapping is off).</summary>
public static class AuthClaims
{
    public const string Subject = "sub";
    public const string Session = "sid";
    public const string Role = "role";
    public const string AuthMethod = "amr";
    public const string TokenId = "jti";

    /// <summary>The role claim values of <paramref name="principal"/> (for <c>Roles.AtLeast</c> ladder checks).</summary>
    public static IEnumerable<string> RolesOf(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.FindAll(Role).Select(claim => claim.Value);
    }
}

/// <summary>
/// Authorization policy names. Role policies follow the ladder (SuperAdmin ⊃ Admin ⊃ Pro ⊃ User): each is "at least
/// level X", so a higher level always passes a lower level's policy.
/// </summary>
public static class AuthPolicies
{
    /// <summary>Any signed-in user.</summary>
    public const string User = "user";

    /// <summary>
    /// At least Pro on the ladder (Pro, Premium, Admin, SuperAdmin). An expired Pro or Premium has no <c>Pro</c> claim.
    /// </summary>
    public const string Pro = "pro";

    /// <summary>
    /// At least Premium on the ladder (Premium, Admin, SuperAdmin). An expired Premium has no <c>Premium</c> claim.
    /// </summary>
    public const string Premium = "premium";

    /// <summary>At least Admin (Admin, SuperAdmin), signed in with TOTP (<c>amr=mfa</c>).</summary>
    public const string Admin = "admin";

    /// <summary>SuperAdmin, signed in with TOTP (<c>amr=mfa</c>).</summary>
    public const string SuperAdmin = "superadmin";

    /// <summary>
    /// A company administrator: signed in and holding the <c>CompanyAdmin</c> role claim. <b>No</b> <c>amr=mfa</c> (company
    /// admins have normal user security) and <b>not</b> on the ladder: Admins and the SuperAdmin do not pass it unless they
    /// also hold the role. Guards <c>/api/v1/company/*</c>; every handler re-reads the organization from the database
    /// (<c>CompanyAccess.RequireCompanyAdminAsync</c>).
    /// </summary>
    public const string CompanyAdmin = "companyadmin";

    /// <summary><see cref="Admin"/>, or the deploy pipeline's ops key (<c>X-Ops-Key</c>).</summary>
    public const string AdminOrOpsKey = "admin-or-ops-key";

    /// <summary>
    /// The ops key only (<c>X-Ops-Key</c>), for the scheduled jobs (<c>/ops/jobs/*</c>). An admin's token is not enough, and
    /// without a configured key nobody passes.
    /// </summary>
    public const string OpsKey = "ops-key";

    /// <summary>The header that carries the ops key.</summary>
    public const string OpsKeyHeader = "X-Ops-Key";
}
