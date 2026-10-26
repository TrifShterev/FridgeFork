namespace FridgeFork.Infrastructure.Auth;

/// <summary>Claim types of FridgeFork access tokens (JWT names; inbound claim mapping is off).</summary>
public static class AuthClaims
{
    public const string Subject = "sub";
    public const string Session = "sid";
    public const string Role = "role";
    public const string AuthMethod = "amr";
    public const string TokenId = "jti";
}

/// <summary>Authorization policy names.</summary>
public static class AuthPolicies
{
    /// <summary>Any signed-in user.</summary>
    public const string User = "user";

    /// <summary>The Admin role, signed in with TOTP (<c>amr=mfa</c>).</summary>
    public const string Admin = "admin";

    /// <summary><see cref="Admin"/>, or the deploy pipeline's ops key (<c>X-Ops-Key</c>).</summary>
    public const string AdminOrOpsKey = "admin-or-ops-key";

    /// <summary>The header that carries the ops key.</summary>
    public const string OpsKeyHeader = "X-Ops-Key";
}
