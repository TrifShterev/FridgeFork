using System.Security.Claims;
using System.Security.Cryptography;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FridgeFork.Infrastructure.Auth.Tokens;

/// <summary>
/// The HMAC-SHA256 key that signs and validates access tokens. From <c>Auth:Jwt:SigningKey</c> (base64, at least 32
/// bytes). In Development and Testing an unset key is replaced by a random per-process key (tokens then die with the
/// process; the refresh cookie gets a new one). Anywhere else an unset or short key fails start-up
/// (<see cref="AuthStartupCheck"/>).
/// </summary>
public sealed partial class JwtSigningKey
{
    public const int MinKeyBytes = 32;

    public JwtSigningKey(IOptions<AuthOptions> options, IHostEnvironment environment, ILogger<JwtSigningKey> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        var configured = options.Value.Jwt.SigningKey;
        byte[]? bytes = null;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            bytes = new byte[configured.Length];
            if (!Convert.TryFromBase64String(configured.Trim(), bytes, out var written) || written < MinKeyBytes)
            {
                throw new InvalidOperationException($"Auth:Jwt:SigningKey must be base64 of at least {MinKeyBytes} bytes.");
            }

            bytes = bytes[..written];
        }
        else if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            bytes = RandomNumberGenerator.GetBytes(64);
            LogEphemeralKey(logger);
        }
        else
        {
            throw new InvalidOperationException("Auth:Jwt:SigningKey is not configured (set it as a secret / environment variable).");
        }

        Key = new SymmetricSecurityKey(bytes) { KeyId = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16] };
    }

    public SymmetricSecurityKey Key { get; }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auth:Jwt:SigningKey is not set; using a random per-process signing key (Development/Testing only)")]
    private static partial void LogEphemeralKey(ILogger logger);
}

/// <summary>Issues 15-minute access tokens (see <see cref="IAccessTokenIssuer"/> for the claims).</summary>
public sealed class JwtAccessTokenIssuer(
    JwtSigningKey signingKey,
    IOptions<AuthOptions> options,
    AuthSettings settings,
    TimeProvider timeProvider) : IAccessTokenIssuer
{
    private readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };

    public AccessToken Issue(UserAccount user, Guid sessionId, IReadOnlyCollection<string> authMethods)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(authMethods);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expires = now + settings.AccessTokenLifetime;

        var claims = new List<Claim>
        {
            new(AuthClaims.Subject, user.Id.ToString()),
            new(AuthClaims.Session, sessionId.ToString()),
            new(AuthClaims.TokenId, Guid.NewGuid().ToString("N")),
        };
        claims.AddRange(user.Roles.Select(role => new Claim(AuthClaims.Role, role)));
        claims.AddRange(authMethods.Select(method => new Claim(AuthClaims.AuthMethod, method)));

        var jwt = options.Value.Jwt;
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity(claims),
            SigningCredentials = new SigningCredentials(signingKey.Key, SecurityAlgorithms.HmacSha256),
        });

        return new AccessToken(token, expires);
    }
}
