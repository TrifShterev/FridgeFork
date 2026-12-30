using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace FridgeFork.Infrastructure.Auth.External;

/// <summary>
/// The <c>Auth:External</c> configuration section. Google and Facebook are switched on only when both their ClientId and their
/// ClientSecret are set, Apple only when all four of its values are (user-secrets locally, environment variables / Container
/// Apps secrets when deployed; never the repo).
/// </summary>
public sealed class ExternalAuthOptions
{
    public const string SectionName = "Auth:External";

    /// <summary><c>Auth:External:Google:ClientId</c> / <c>ClientSecret</c> (Google Cloud console → OAuth client, type Web).</summary>
    public ExternalProviderOptions Google { get; set; } = new();

    /// <summary><c>Auth:External:Facebook:ClientId</c> (the App ID) / <c>ClientSecret</c> (the App Secret).</summary>
    public ExternalProviderOptions Facebook { get; set; } = new();

    /// <summary><c>Auth:External:Apple:{ClientId,TeamId,KeyId,PrivateKey}</c>.</summary>
    public AppleProviderOptions Apple { get; set; } = new();

    /// <summary>
    /// Tests only: all three providers are played by <see cref="FakeExternalHandler"/>, without a network, whatever else is
    /// configured. Allowed only in the <c>Testing</c> environment: anywhere else it stops start-up.
    /// </summary>
    public bool Fake { get; set; }

    /// <summary>The switched-on providers, in the fixed order Google, Facebook, Apple.</summary>
    public IReadOnlyList<ExternalProvider> Enabled() =>
        Fake
            ? Enum.GetValues<ExternalProvider>()
            : [.. new[]
                {
                    (Provider: ExternalProvider.Google, Google.IsConfigured),
                    (Provider: ExternalProvider.Facebook, Facebook.IsConfigured),
                    (Provider: ExternalProvider.Apple, Apple.IsConfigured),
                }
                .Where(p => p.IsConfigured)
                .Select(p => p.Provider)];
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

    /// <summary>Link mode only (see <see cref="IsLink"/>): the account and the session that asked to connect the provider.</summary>
    public const string LinkUserItem = "ff.link.user";
    public const string LinkSessionItem = "ff.link.session";

    /// <summary>Apple's refresh token, in the encrypted external cookie between the callback and <c>/complete</c>.</summary>
    public const string RefreshTokenItem = "ff.refresh";

    /// <summary>
    /// The provider's redirect URI path (register <c>{origin}/api/v1/auth/external/{google|facebook|apple}/callback</c> in the
    /// provider's console). The provider handler itself serves it.
    /// </summary>
    public static string CallbackPath(ExternalProvider provider) => $"{BasePath}/{provider.RouteName()}/callback";

    /// <summary>The properties of a challenge: come back to <see cref="CompletePath"/> with the language and a safe next path.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="language">The web app's language to come back to.</param>
    /// <param name="next">Where to go after signing in.</param>
    /// <param name="link">Set when the round-trip connects the provider to an account instead of signing in.</param>
    public static AuthenticationProperties ChallengeProperties(ExternalProvider provider, Language language, string? next, ExternalLinkTicket? link = null)
    {
        var properties = new AuthenticationProperties { RedirectUri = CompletePath };
        properties.Items[ProviderItem] = provider.RouteName();
        properties.Items[LanguageItem] = language.ToCode();
        if (ExternalSignInRedirects.SafeNext(next) is { } safe)
        {
            properties.Items[NextItem] = safe;
        }

        if (link is not null)
        {
            properties.Items[LinkUserItem] = link.UserId.ToString("N");
            properties.Items[LinkSessionItem] = link.SessionId.ToString("N");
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

    /// <summary>True when the round-trip connects a provider to an account: it must never sign anyone in.</summary>
    public static bool IsLink(AuthenticationProperties? properties) => properties?.Items.ContainsKey(LinkUserItem) == true;

    /// <summary>Who asked to connect the provider, or null (not link mode, or unreadable).</summary>
    public static ExternalLinkTicket? LinkOf(AuthenticationProperties? properties) =>
        properties is not null
        && properties.Items.TryGetValue(LinkUserItem, out var user) && Guid.TryParse(user, out var userId)
        && properties.Items.TryGetValue(LinkSessionItem, out var session) && Guid.TryParse(session, out var sessionId)
        && properties.Items.TryGetValue(ProviderItem, out var name) && ExternalProviders.TryParse(name, out var provider)
            ? new ExternalLinkTicket(userId, sessionId, provider)
            : null;

    /// <summary>
    /// The only claims that leave a provider's callback: the provider key, the name (or given and family name) and the e-mail,
    /// the last one only when <paramref name="emailIsVerified"/>. Sign-up marks the account's e-mail as confirmed, so an
    /// address the provider does not vouch for is dropped here and the outcome is <c>external-email-missing</c>.
    /// </summary>
    internal static ClaimsPrincipal Minimal(ClaimsPrincipal? principal, ExternalProvider provider, bool emailIsVerified)
    {
        var identity = new ClaimsIdentity(provider.SchemeName());
        Add(ClaimTypes.NameIdentifier, principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Add(ClaimTypes.Email, emailIsVerified ? principal?.FindFirst(ClaimTypes.Email)?.Value : null);
        Add(ClaimTypes.Name, principal?.FindFirst(ClaimTypes.Name)?.Value is { Length: > 0 } name
            ? name
            : string.Join(' ', new[] { ClaimTypes.GivenName, ClaimTypes.Surname }.Select(type => principal?.FindFirst(type)?.Value).Where(part => !string.IsNullOrWhiteSpace(part))));
        return new ClaimsPrincipal(identity);

        void Add(string type, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                identity.AddClaim(new Claim(type, value));
            }
        }
    }

    /// <summary>
    /// The identity in an authenticated external cookie: the provider (from the round-trip's properties), the provider key
    /// (<see cref="ClaimTypes.NameIdentifier"/>), the e-mail, the name and Apple's refresh token. Null when anything essential is missing.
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
        var refreshToken = result.Properties!.Items.TryGetValue(RefreshTokenItem, out var token) ? token : null;
        return new ExternalIdentity(
            provider,
            key,
            string.IsNullOrEmpty(email) || email.Length > 256 ? null : email,
            string.IsNullOrEmpty(displayName) ? null : displayName[..Math.Min(displayName.Length, ProfileLimits.MaxDisplayNameLength)],
            string.IsNullOrEmpty(refreshToken) || refreshToken.Length > ExternalIdentity.MaxRefreshTokenLength ? null : refreshToken);
    }

    /// <summary>
    /// Registers the external cookie and, for each configured provider, its OAuth handler (Google, Facebook, Apple). A provider
    /// without all its keys is not registered at all, so its routes answer 404 and <c>GET /auth/providers</c> leaves it out.
    /// With <c>Auth:External:Fake</c> (Testing only) fake handlers take the place of all three.
    /// </summary>
    public static IServiceCollection AddExternalLogins(
        this IServiceCollection services,
        AuthenticationBuilder authentication,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var options = configuration.GetSection(ExternalAuthOptions.SectionName).Get<ExternalAuthOptions>() ?? new ExternalAuthOptions();
        if (options.Fake && !environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException(
                "Auth:External:Fake lets anyone sign in as anyone: it is allowed only in the Testing environment. Remove it.");
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton<IExternalLoginProviders>(new ConfiguredExternalLoginProviders(options.Enabled()));
        services.TryAddSingleton<IExternalSignUpTickets, DataProtectionExternalSignUpTickets>();
        services.TryAddSingleton<IExternalLinkTickets, DataProtectionExternalLinkTickets>();
        services.TryAddScoped<IExternalRefreshTokens, ExternalRefreshTokenStore>();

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

        if (options.Fake)
        {
            services.TryAddSingleton<FakeExternalTokenRevocation>();
            services.TryAddSingleton<IExternalTokenRevocation>(provider => provider.GetRequiredService<FakeExternalTokenRevocation>());
            foreach (var provider in options.Enabled())
            {
                authentication.AddRemoteScheme<FakeExternalOptions, FakeExternalHandler>(provider.SchemeName(), provider.SchemeName(), fake =>
                {
                    fake.Provider = provider;
                    fake.SignInScheme = CookieScheme;
                    fake.CallbackPath = CallbackPath(provider);
                    fake.SaveTokens = false;
                    fake.Events.OnRemoteFailure = OnRemoteFailureAsync;
                });
            }

            return services;
        }

        services.AddHttpClient<IExternalTokenRevocation, AppleTokenRevocation>(http => http.Timeout = AppleTokenRevocation.Timeout);

        if (options.Google.IsConfigured)
        {
            authentication.AddGoogle(ExternalProvider.Google.SchemeName(), google =>
            {
                google.ClientId = options.Google.ClientId!;
                google.ClientSecret = options.Google.ClientSecret!;
                google.SignInScheme = CookieScheme;
                google.CallbackPath = CallbackPath(ExternalProvider.Google);
                google.SaveTokens = false;
                // The user info answer (v3) says email_verified, as a bool or as text; anything but true counts as not verified.
                google.Events.OnCreatingTicket = context =>
                {
                    context.Principal = Minimal(context.Principal, ExternalProvider.Google, IsTrue(context.User, "email_verified"));
                    return Task.CompletedTask;
                };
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
                // Facebook only returns confirmed e-mails and sends no flag.
                facebook.Events.OnCreatingTicket = context =>
                {
                    context.Principal = Minimal(context.Principal, ExternalProvider.Facebook, emailIsVerified: true);
                    return Task.CompletedTask;
                };
                facebook.Events.OnRemoteFailure = OnRemoteFailureAsync;
            });
        }

        if (options.Apple.IsConfigured)
        {
            var privateKey = options.Apple.PrivateKeyPem();
            authentication.AddApple(ExternalProvider.Apple.SchemeName(), apple =>
            {
                // The package asks for openid, name and email, so Apple answers with a cross-site form POST (form_post), and it
                // validates the ID token (signature, issuer, audience, expiry) after the code exchange.
                apple.ClientId = options.Apple.ClientId!;
                apple.TeamId = options.Apple.TeamId!;
                apple.KeyId = options.Apple.KeyId!;
                apple.GenerateClientSecret = true;
                apple.ClientSecretExpiresAfter = TimeSpan.FromDays(1);
                apple.PrivateKey = (_, _) => Task.FromResult(privateKey.AsMemory());
                apple.SignInScheme = CookieScheme;
                apple.CallbackPath = CallbackPath(ExternalProvider.Apple);
                // Not SaveTokens: it would put the access and ID token in the cookie too. OnCreatingTicket keeps the refresh token.
                apple.SaveTokens = false;
                // Browsers send no Lax cookie with a cross-site POST. (Also the framework's default; the flow depends on it.)
                apple.CorrelationCookie.SameSite = SameSiteMode.None;
                apple.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                apple.Events.OnCreatingTicket = OnCreatingAppleTicketAsync;
                apple.Events.OnRemoteFailure = OnRemoteFailureAsync;
            });
        }

        return services;
    }

    /// <summary>
    /// What Apple's answer adds: the ID token's claims (mapped by the package, <c>email_verified</c> as the text <c>true</c>), the
    /// name from the first sign-in's form (the package does not read it) and the refresh token.
    /// </summary>
    private static async Task OnCreatingAppleTicketAsync(OAuthCreatingTicketContext context)
    {
        var emailIsVerified = bool.TryParse(context.Principal?.FindFirst("email_verified")?.Value, out var verified) && verified;
        var principal = Minimal(context.Principal, ExternalProvider.Apple, emailIsVerified);
        if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(context.HttpContext.RequestAborted);
            if (ApplePostedUser.NameIn(form[ApplePostedUser.FormField]) is { } name && !principal.HasClaim(c => c.Type == ClaimTypes.Name))
            {
                ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(ClaimTypes.Name, name));
            }
        }

        context.Principal = principal;
        if (!string.IsNullOrEmpty(context.RefreshToken))
        {
            context.Properties.Items[RefreshTokenItem] = context.RefreshToken;
        }
    }

    /// <summary>True when the JSON property is <c>true</c> or the text <c>"true"</c>.</summary>
    private static bool IsTrue(JsonElement json, string property) =>
        json.ValueKind == JsonValueKind.Object
        && json.TryGetProperty(property, out var value)
        && (value.ValueKind == JsonValueKind.True
            || (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed) && parsed));

    /// <summary>
    /// A cancelled or failed remote sign-in goes back to the web login with <c>error=external-failed</c>, and a failed connect
    /// round-trip to the account page with <c>linkError=external-failed</c> (never an error page).
    /// </summary>
    private static async Task OnRemoteFailureAsync(RemoteFailureContext context)
    {
        var baseUrl = context.HttpContext.RequestServices.GetService<AppOptions>()?.NormalizedBaseUrl();
        if (baseUrl is not null)
        {
            var properties = context.Properties ?? await PropertiesFromStateAsync(context);
            var target = IsLink(properties)
                ? LoginLinkRedirects.For(LoginLinkStatus.Failed, provider: null, baseUrl, LanguageOf(properties))
                : ExternalSignInRedirects.For(new ExternalSignInOutcome(ExternalSignInStatus.Failed), baseUrl, LanguageOf(properties), next: null);
            context.Response.Redirect(target.AbsoluteUri);
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }

        context.HandleResponse();
    }

    /// <summary>
    /// The framework drops the round-trip's properties when a handler throws (a refused code, an invalid ID token); the
    /// encrypted state of the request still has them (the query, or the form when Apple posts). Null when it has none.
    /// </summary>
    private static async Task<AuthenticationProperties?> PropertiesFromStateAsync(RemoteFailureContext context)
    {
        if (context.Options is not OAuthOptions oauth)
        {
            return null;
        }

        try
        {
            string? state = context.Request.HasFormContentType
                ? (await context.Request.ReadFormAsync(context.HttpContext.RequestAborted))["state"]
                : context.Request.Query["state"];
            return string.IsNullOrEmpty(state) ? null : oauth.StateDataFormat.Unprotect(state);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // The form itself is what could not be read.
            return null;
        }
    }
}

/// <summary>The providers switched on at start-up.</summary>
public sealed class ConfiguredExternalLoginProviders(IReadOnlyList<ExternalProvider> enabled) : IExternalLoginProviders
{
    public IReadOnlyList<ExternalProvider> Enabled { get; } = enabled;
}

/// <summary>
/// <see cref="IExternalSignUpTickets"/> with ASP.NET Core Data Protection (time-limited, 15 minutes, its own purpose).
/// The ticket is opaque base64url; its contents (provider, key, e-mail, name, Apple's refresh token) are encrypted and authenticated.
/// </summary>
public sealed class DataProtectionExternalSignUpTickets(IDataProtectionProvider provider, TimeProvider timeProvider) : IExternalSignUpTickets
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private const string Purpose = "FridgeFork.Auth.ExternalSignUp.v1";

    private sealed record Payload(ExternalProvider P, string K, string? E, string? N, string? R = null);

    public string Issue(ExternalIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var json = JsonSerializer.Serialize(new Payload(identity.Provider, identity.ProviderKey, identity.Email, identity.DisplayName, identity.RefreshToken));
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
                : new ExternalIdentity(payload.P, payload.K, payload.E, payload.N, payload.R);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private ITimeLimitedDataProtector Protector() => provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}

/// <summary>
/// <see cref="IExternalLinkTickets"/> with ASP.NET Core Data Protection (time-limited, 5 minutes, its own purpose, so a
/// sign-up ticket or a sign-in challenge never works as one).
/// </summary>
public sealed class DataProtectionExternalLinkTickets(IDataProtectionProvider provider, TimeProvider timeProvider) : IExternalLinkTickets
{
    private const string Purpose = "FridgeFork.Auth.ExternalLink.v1";

    public TimeSpan Lifetime => TimeSpan.FromMinutes(5);

    public string Issue(ExternalLinkTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return Protector().Protect(JsonSerializer.Serialize(ticket), timeProvider.GetUtcNow() + Lifetime);
    }

    public ExternalLinkTicket? Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var ticket = JsonSerializer.Deserialize<ExternalLinkTicket>(Protector().Unprotect(value, out var expiration));
            return ticket is null || expiration < timeProvider.GetUtcNow() || !Enum.IsDefined(ticket.Provider) ? null : ticket;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private ITimeLimitedDataProtector Protector() => provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}
