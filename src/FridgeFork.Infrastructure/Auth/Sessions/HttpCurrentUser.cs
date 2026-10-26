using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.Sessions;

/// <summary>
/// <see cref="ICurrentUser"/> from the validated access token of the current request (claims only, never the body or
/// URL). The ops key is compared in constant time.
/// </summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor, IOptions<AuthOptions> options) : ICurrentUser
{
    public const int MinOpsKeyLength = 32;

    private HttpContext? Context => accessor.HttpContext;

    public bool IsAuthenticated => Context?.User.Identity?.IsAuthenticated == true;

    public Guid? UserId => ClaimGuid(AuthClaims.Subject);

    public Guid? SessionId => ClaimGuid(AuthClaims.Session);

    public bool HasMultiFactor => IsAuthenticated && Context!.User.HasClaim(AuthClaims.AuthMethod, AuthMethods.MultiFactor);

    public bool HasOpsKey => IsValidOpsKey(Context?.Request.Headers[AuthPolicies.OpsKeyHeader].ToString(), options.Value.OpsKey);

    public string? IpAddress => Context?.Connection.RemoteIpAddress?.ToString();

    public bool IsInRole(string role) => IsAuthenticated && Context!.User.IsInRole(role);

    /// <summary>True when <paramref name="presented"/> equals a configured key of at least 32 characters.</summary>
    public static bool IsValidOpsKey(string? presented, string? configured)
    {
        if (string.IsNullOrEmpty(presented) || string.IsNullOrEmpty(configured) || configured.Length < MinOpsKeyLength)
        {
            return false;
        }

        // Hash both sides first, so the comparison time depends on neither length nor content.
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(presented)),
            SHA256.HashData(Encoding.UTF8.GetBytes(configured)));
    }

    private Guid? ClaimGuid(string type) =>
        IsAuthenticated && Guid.TryParse(Context!.User.FindFirst(type)?.Value, out var id) ? id : null;
}
