using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Infrastructure.Auth.External;

/// <summary>
/// The <c>Auth:External</c> configuration section. A provider is switched on only when both its ClientId and its
/// ClientSecret are set (user-secrets locally, environment variables / Container Apps secrets when deployed; never the repo).
/// </summary>
public sealed class ExternalAuthOptions
{
    public const string SectionName = "Auth:External";

    /// <summary><c>Auth:External:Google:ClientId</c> / <c>ClientSecret</c> (Google Cloud console → OAuth client, type Web).</summary>
    public ExternalProviderOptions Google { get; set; } = new();

    /// <summary><c>Auth:External:Facebook:ClientId</c> (the App ID) / <c>ClientSecret</c> (the App Secret).</summary>
    public ExternalProviderOptions Facebook { get; set; } = new();

    /// <summary>The configured providers.</summary>
    public IReadOnlyList<ExternalProvider> Enabled() =>
        [.. new[] { (ExternalProvider.Google, Google), (ExternalProvider.Facebook, Facebook) }
            .Where(p => p.Item2.IsConfigured)
            .Select(p => p.Item1)];
}

/// <summary>One provider's OAuth client.</summary>
public sealed class ExternalProviderOptions
{
    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>Names and paths of the external sign-in.</summary>
public static class ExternalAuth
{
    /// <summary>
    /// The short-lived cookie scheme the provider handlers sign into after the remote round-trip. It authorizes
    /// nothing: <c>GET /auth/external/complete</c> reads it once and deletes it.
    /// </summary>
    public const string CookieScheme = "ff_external";

    public const string CookieName = "__Secure-ff-external";

    /// <summary>All external routes live under this path; the cookie is scoped to it.</summary>
    public const string BasePath = "/api/v1/auth/external";

    /// <summary>Where the provider handler sends the browser after a successful remote sign-in.</summary>
    public const string CompletePath = BasePath + "/complete";

    /// <summary>Authentication-property items carried through the round-trip.</summary>
    public const string ProviderItem = "ff.provider";
    public const string LanguageItem = "ff.lang";
    public const string NextItem = "ff.next";

    /// <summary>
    /// The provider's redirect URI path (register <c>{origin}/api/v1/auth/external/{google|facebook}/callback</c> in the
    /// provider's console). The provider handler itself serves it.
    /// </summary>
    public static string CallbackPath(ExternalProvider provider) => $"{BasePath}/{provider.RouteName()}/callback";

    /// <summary>The properties of a challenge: come back to <see cref="CompletePath"/> with the language and a safe next path.</summary>
    public static AuthenticationProperties ChallengeProperties(ExternalProvider provider, Language language, string? next)
    {
        var properties = new AuthenticationProperties { RedirectUri = CompletePath };
        properties.Items[ProviderItem] = provider.RouteName();
        properties.Items[LanguageItem] = language.ToCode();
        if (ExternalSignInRedirects.SafeNext(next) is { } safe)
        {
            properties.Items[NextItem] = safe;
        }

        return properties;
    }

    /// <summary>The language of a round-trip (default Bulgarian).</summary>
    public static Language LanguageOf(AuthenticationProperties? properties) =>
        properties?.Items.TryGetValue(LanguageItem, out var code) == true && LanguageCodes.TryParse(code, out var language)
            ? language
            : LanguageCodes.Default;

    /// <summary>The safe next path of a round-trip, or null.</summary>
    public static string? NextOf(AuthenticationProperties? properties) =>
        properties?.Items.TryGetValue(NextItem, out var next) == true ? ExternalSignInRedirects.SafeNext(next) : null;

    /// <summary>
    /// The identity in an authenticated external cookie: the provider (from the round-trip's properties), the provider key
    /// (<see cref="ClaimTypes.NameIdentifier"/>), the e-mail and the name. Null when anything essential is missing.
    /// </summary>
    public static ExternalIdentity? IdentityOf(AuthenticateResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Succeeded || result.Principal is not { } principal)
        {
            return null;
        }

        var providerName = result.Properties?.Items.TryGetValue(ProviderItem, out var name) == true ? name : null;
        var key = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!ExternalProviders.TryParse(providerName, out var provider) || string.IsNullOrWhiteSpace(key) || key.Length > 128)
        {
            return null;
        }

        var email = principal.FindFirst(ClaimTypes.Email)?.Value?.Trim();
        var displayName = principal.FindFirst(ClaimTypes.Name)?.Value?.Trim();
        return new ExternalIdentity(
            provider,
            key,
            string.IsNullOrEmpty(email) || email.Length > 256 ? null : email,
            string.IsNullOrEmpty(displayName) ? null : displayName[..Math.Min(displayName.Length, ProfileLimits.MaxDisplayNameLength)]);
    }

    /// <summary>
    /// Registers the external cookie and, for each configured provider, its OAuth handler (Google, Facebook). A provider
    /// without both keys is not registered at all, so its routes answer 404 and <c>GET /auth/providers</c> leaves it out.
    /// </summary>
    public static IServiceCollection AddExternalLogins(this IServiceCollection services, AuthenticationBuilder authentication, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(ExternalAuthOptions.SectionName).Get<ExternalAuthOptions>() ?? new ExternalAuthOptions();
        services.TryAddSingleton<IExternalLoginProviders>(new ConfiguredExternalLoginProviders(options.Enabled()));
        services.TryAddSingleton<IExternalSignUpTickets, DataProtectionExternalSignUpTickets>();

        authentication.AddCookie(CookieScheme, cookie =>
        {
            cookie.Cookie.Name = CookieName;
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            // Lax, not Strict: the cookie is set on the provider's redirect back (a cross-site navigation) and must come
            // along on the next same-chain redirect to /complete.
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.Cookie.Path = BasePath;
            cookie.Cookie.IsEssential = true;
            cookie.ExpireTimeSpan = TimeSpan.FromMinutes(10);
            cookie.SlidingExpiration = false;
            cookie.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            cookie.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        if (options.Google.IsConfigured)
        {
            authentication.AddGoogle(ExternalProvider.Google.SchemeName(), google =>
            {
                google.ClientId = options.Google.ClientId!;
                google.ClientSecret = options.Google.ClientSecret!;
                google.SignInScheme = CookieScheme;
                google.CallbackPath = CallbackPath(ExternalProvider.Google);
                google.SaveTokens = false;
                google.Events.OnRemoteFailure = OnRemoteFailureAsync;
            });
        }

        if (options.Facebook.IsConfigured)
        {
            authentication.AddFacebook(ExternalProvider.Facebook.SchemeName(), facebook =>
            {
                facebook.AppId = options.Facebook.ClientId!;
                facebook.AppSecret = options.Facebook.ClientSecret!;
                facebook.SignInScheme = CookieScheme;
                facebook.CallbackPath = CallbackPath(ExternalProvider.Facebook);
                facebook.SaveTokens = false;
                facebook.Events.OnRemoteFailure = OnRemoteFailureAsync;
            });
        }

        return services;
    }

    /// <summary>A cancelled or failed remote sign-in goes back to the web login with <c>error=external-failed</c> (never an error page).</summary>
    private static Task OnRemoteFailureAsync(RemoteFailureContext context)
    {
        var baseUrl = context.HttpContext.RequestServices.GetService<AppOptions>()?.NormalizedBaseUrl();
        if (baseUrl is not null)
        {
            var target = ExternalSignInRedirects.For(
                new ExternalSignInOutcome(ExternalSignInStatus.Failed), baseUrl, LanguageOf(context.Properties), next: null);
            context.Response.Redirect(target.AbsoluteUri);
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }

        context.HandleResponse();
        return Task.CompletedTask;
    }
}

/// <summary>The providers switched on at start-up.</summary>
public sealed class ConfiguredExternalLoginProviders(IReadOnlyList<ExternalProvider> enabled) : IExternalLoginProviders
{
    public IReadOnlyList<ExternalProvider> Enabled { get; } = enabled;
}

/// <summary>
/// <see cref="IExternalSignUpTickets"/> with ASP.NET Core Data Protection (time-limited, 15 minutes, its own purpose).
/// The ticket is opaque base64url; its contents (provider, key, e-mail, name) are encrypted and authenticated.
/// </summary>
public sealed class DataProtectionExternalSignUpTickets(IDataProtectionProvider provider, TimeProvider timeProvider) : IExternalSignUpTickets
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private const string Purpose = "FridgeFork.Auth.ExternalSignUp.v1";

    private sealed record Payload(ExternalProvider P, string K, string? E, string? N);

    public string Issue(ExternalIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var json = JsonSerializer.Serialize(new Payload(identity.Provider, identity.ProviderKey, identity.Email, identity.DisplayName));
        return Protector().Protect(json, timeProvider.GetUtcNow() + Lifetime);
    }

    public ExternalIdentity? Read(string ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket))
        {
            return null;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<Payload>(Protector().Unprotect(ticket, out var expiration));
            return payload is null || expiration < timeProvider.GetUtcNow() || string.IsNullOrWhiteSpace(payload.K) || !Enum.IsDefined(payload.P)
                ? null
                : new ExternalIdentity(payload.P, payload.K, payload.E, payload.N);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private ITimeLimitedDataProtector Protector() => provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}
