using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Infrastructure.Auth.DataProtection;
using FridgeFork.Infrastructure.Auth.External;
using FridgeFork.Infrastructure.Auth.Identity;
using FridgeFork.Infrastructure.Auth.Sessions;
using FridgeFork.Infrastructure.Auth.Tokens;
using FridgeFork.Infrastructure.Auth.Turnstile;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FridgeFork.Infrastructure.Auth;

/// <summary>The application-api DI seam for <c>Infrastructure/Auth</c>.</summary>
public static class AuthServiceCollectionExtensions
{
    /// <summary>
    /// Registers ASP.NET Core Identity (core, over <see cref="FridgeForkDbContext"/>: lockout enabled for progressive sign-in throttling, see
    /// <see cref="LoginThrottlePolicy"/>; passwords of
    /// 10+ chars, authenticator tokens, 1-hour password-reset tokens), JWT bearer authentication (15-minute HS256 tokens, session checks), Data
    /// Protection (key ring in the database, see <see cref="DataProtectionKeyRing"/>), the Turnstile verifier and the auth ports of
    /// <c>Application/Abstractions/Auth</c>. Touches no database and no secret while registering: the signing key and
    /// the Turnstile secret are read when first used, and <see cref="AuthStartupCheck"/> fails start-up when they (or the
    /// Key Vault key for the key ring) are missing outside Development/Testing.
    /// </summary>
    public static IServiceCollection AddAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var settings = configuration.GetSection(AuthOptions.SectionName).Get<AuthSettings>() ?? new AuthSettings();
        services.TryAddSingleton(settings);
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddOptions<AuthOptions>().Bind(configuration.GetSection(AuthOptions.SectionName));
        services.AddOptions<TurnstileOptions>().Bind(configuration.GetSection(TurnstileOptions.SectionName));

        // Identity: user and role stores over domain-data's context (no schema of our own).
        services.AddDataProtectionKeyRing(configuration);
        services.AddIdentityCore<ApplicationUser>(identity =>
            {
                identity.User.RequireUniqueEmail = true;
                identity.Password.RequiredLength = 10;
                // Lockout is on for every account, but Identity's fixed "N failures → fixed lockout" (MaxFailedAccessAttempts,
                // DefaultLockoutTimeSpan) is never triggered: IdentityUserAccounts counts failures itself and sets LockoutEnd
                // from LoginThrottlePolicy (progressive delays in a 24-hour window); it never calls AccessFailedAsync.
                identity.Lockout.AllowedForNewUsers = true;
                // E-mail confirmation links use their own provider (3 days), not the 1-hour password-reset lifespan.
                identity.Tokens.EmailConfirmationTokenProvider = EmailConfirmationTokenProviderOptions.ProviderName;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<FridgeForkDbContext>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<EmailConfirmationTokenProvider>(EmailConfirmationTokenProviderOptions.ProviderName);

        // Only the Data Protection token provider ("Default": password reset, and e-mail confirmation/change once they
        // exist) reads this lifespan. The authenticator (TOTP) provider and the sign-in challenge tokens are unaffected.
        services.Configure<DataProtectionTokenProviderOptions>(tokens => tokens.TokenLifespan = PasswordResetPolicy.TokenLifetime);

        // Ports.
        services.TryAddSingleton<JwtSigningKey>();
        services.TryAddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.TryAddSingleton<IChallengeTokens, DataProtectionChallengeTokens>();
        services.TryAddSingleton<ISessionActivity, InMemorySessionActivity>();
        services.TryAddSingleton<TotpReplayGuard>();
        services.TryAddScoped<ICurrentUser, HttpCurrentUser>();
        services.TryAddScoped<IUserAccounts, IdentityUserAccounts>();
        services.TryAddScoped<IRefreshTokenStore, EfRefreshTokenStore>();
        services.TryAddScoped<IUserAdministration, IdentityUserAdministration>();
        services.TryAddScoped<FridgeFork.Application.Abstractions.Companies.ICompanyAdminRoles, IdentityUserAdministration>();
        services.TryAddScoped<IPasswordResets, IdentityPasswordResets>();
        services.TryAddScoped<IEmailConfirmations, IdentityEmailConfirmations>();
        services.TryAddScoped<IUserRegistrations, IdentityUserRegistrations>();
        services.TryAddScoped<IUserProfiles, IdentityUserProfiles>();
        services.TryAddScoped<IUserLogins, IdentityUserLogins>();
        services.TryAddScoped<IUserConsents, IdentityUserConsents>();

        var isLocal = environment.IsDevelopment() || environment.IsEnvironment("Testing");

        // Turnstile: Fake by default in Development and Testing, Cloudflare elsewhere.
        var turnstile = configuration.GetSection(TurnstileOptions.SectionName).Get<TurnstileOptions>() ?? new TurnstileOptions();
        var provider = turnstile.Provider
            ?? (isLocal ? TurnstileProvider.Fake : TurnstileProvider.Cloudflare);
        if (provider == TurnstileProvider.Cloudflare)
        {
            services.AddHttpClient<ITurnstileVerifier, CloudflareTurnstileVerifier>(http => http.Timeout = TimeSpan.FromSeconds(10));
        }
        else
        {
            services.TryAddSingleton<ITurnstileVerifier, FakeTurnstileVerifier>();
        }

        services.AddSingleton(new AuthStartupCheck.Requirements(
            TurnstileSecretRequired: provider == TurnstileProvider.Cloudflare,
            KeyRingEncryptionRequired: !isLocal));
        services.AddHostedService<AuthStartupCheck>();

        // JWT bearer: claims keep their JWT names (sub, role, amr, sid).
        var authentication = services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Google / Facebook / Apple (each only when its Auth:External:{Provider}:* keys are set) and the short-lived external
        // cookie they sign into. The JWT bearer stays the default scheme.
        services.AddExternalLogins(authentication, configuration, environment);
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<JwtSigningKey, IOptions<AuthOptions>>((bearer, key, auth) =>
            {
                bearer.MapInboundClaims = false;
                bearer.SaveToken = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = auth.Value.Jwt.Issuer,
                    ValidAudience = auth.Value.Jwt.Audience,
                    IssuerSigningKey = key.Key,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireExpirationTime = true,
                    RequireSignedTokens = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = AuthClaims.Subject,
                    RoleClaimType = AuthClaims.Role,
                };
                bearer.Events = new JwtBearerEvents { OnTokenValidated = SessionTokenValidation.OnTokenValidatedAsync };
            });

        // Last: AddAuthentication() above registers the framework's blocking preload again.
        services.UseBackgroundKeyRingWarmup();

        return services;
    }
}

/// <summary>
/// Fails start-up (except inside the build-time OpenAPI generator) when the JWT signing key is
/// missing or invalid outside Development/Testing, when Cloudflare Turnstile is selected without a secret, when Apple sign-in is
/// configured with a private key that cannot be read (the message never holds the key), or when the Data Protection keys would be stored unencrypted outside Development/Testing (no <c>DataProtection:KeyVaultKeyId</c>).
/// It checks configuration only: no database or Key Vault call.
/// </summary>
public sealed class AuthStartupCheck(IServiceProvider services, AuthStartupCheck.Requirements requirements) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (IsOpenApiGeneration)
        {
            return Task.CompletedTask;
        }

        _ = services.GetRequiredService<JwtSigningKey>();
        if (requirements.TurnstileSecretRequired
            && string.IsNullOrWhiteSpace(services.GetRequiredService<IOptions<TurnstileOptions>>().Value.SecretKey))
        {
            throw new InvalidOperationException("Turnstile:SecretKey is not configured (or set Turnstile:Provider=Fake outside production).");
        }

        if (services.GetRequiredService<ExternalAuthOptions>() is { Fake: false, Apple.IsConfigured: true } external
            && external.Apple.FindKeyProblem() is { } keyProblem)
        {
            throw new InvalidOperationException(keyProblem);
        }

        DataProtectionKeyRing.Check(services, requirements.KeyRingEncryptionRequired);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>True inside the build-time OpenAPI generator, which starts the host without any secrets.</summary>
    public static bool IsOpenApiGeneration =>
        string.Equals(System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name, "GetDocument.Insider", StringComparison.Ordinal);

    /// <summary>What must be configured.</summary>
    public sealed record Requirements(bool TurnstileSecretRequired, bool KeyRingEncryptionRequired);
}
