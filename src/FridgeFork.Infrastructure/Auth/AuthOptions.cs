namespace FridgeFork.Infrastructure.Auth;

/// <summary>
/// The <c>Auth</c> configuration section. Secrets (<see cref="JwtOptions.SigningKey"/>, <see cref="OpsKey"/>) come from
/// user-secrets locally and from environment variables / Container Apps secrets when deployed, never from the repo.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Access-token signing and validation.</summary>
    public JwtOptions Jwt { get; set; } = new();

    /// <summary>
    /// The deploy pipeline's key for <c>GET /admin/go-live-status</c> (header <c>X-Ops-Key</c>). At least 32 characters;
    /// unset or shorter = no ops access.
    /// </summary>
    public string? OpsKey { get; set; }

    /// <summary>The issuer name shown in authenticator apps.</summary>
    public string AuthenticatorIssuer { get; set; } = "FridgeFork";
}

/// <summary>The <c>Auth:Jwt</c> section.</summary>
public sealed class JwtOptions
{
    public string Issuer { get; set; } = "fridgefork-api";

    public string Audience { get; set; } = "fridgefork-web";

    /// <summary>
    /// Base64 HMAC-SHA256 key of at least 32 bytes (<c>Auth__Jwt__SigningKey</c>). Required outside Development and
    /// Testing, where a random per-process key is used when it is unset.
    /// </summary>
    public string? SigningKey { get; set; }
}

/// <summary>The <c>Turnstile</c> configuration section (Cloudflare's bot check on sign-in).</summary>
public sealed class TurnstileOptions
{
    public const string SectionName = "Turnstile";

    /// <summary>
    /// <c>Fake</c> (every token passes) or <c>Cloudflare</c>. Defaults to Fake in Development and Testing, Cloudflare
    /// everywhere else.
    /// </summary>
    public TurnstileProvider? Provider { get; set; }

    /// <summary>The Turnstile secret key (<c>Turnstile__SecretKey</c>). Required for the Cloudflare provider.</summary>
    public string? SecretKey { get; set; }

    public Uri SiteVerifyUrl { get; set; } = new("https://challenges.cloudflare.com/turnstile/v0/siteverify");
}

/// <summary>Turnstile verification provider.</summary>
public enum TurnstileProvider
{
    Fake = 0,
    Cloudflare = 1,
}
