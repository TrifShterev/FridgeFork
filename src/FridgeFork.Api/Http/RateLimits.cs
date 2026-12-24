using System.Globalization;
using System.Threading.RateLimiting;
using FridgeFork.Api.Localization;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.RateLimiting;

namespace FridgeFork.Api.Http;

/// <summary>
/// Request rate limits, per client IP or per signed-in user, fixed windows (one minute unless noted). An endpoint opts
/// in with <c>.RequireRateLimiting(RateLimits.X)</c> (the standard <see cref="EnableRateLimitingAttribute"/> metadata).
/// Over the limit: 429 <c>too-many-requests</c> Problem Details with <c>Retry-After</c>. Limits come from
/// <c>RateLimits:{Policy}:PermitLimit</c>; the defaults below apply except in Testing, where they default to 1,000 so
/// integration tests don't trip them (a test that checks a limit sets it explicitly).
/// <para>
/// The limiter is ours (<see cref="EndpointRateLimiter"/>, a DI singleton the container disposes), not the one
/// <c>AddRateLimiter</c>/<c>UseRateLimiter</c> creates. ASP.NET Core's <c>RateLimitingMiddleware</c> (10.0) builds its
/// endpoint limiter in its constructor and never disposes it; that limiter's 100 ms heartbeat timer then keeps the
/// middleware, the whole pipeline and the service provider reachable after the host stops. With one host per process
/// that is harmless, but every <c>WebApplicationFactory</c> host in a test run stayed in memory. Here the same policies,
/// partitions and limits live in a limiter whose timer stops when the host's container is disposed.
/// </para>
/// <para>
/// Behind Cloudflare / Container Apps the client IP comes from the forwarded headers of trusted proxies
/// (<see cref="TrustedProxies"/>). <c>ForwardedHeaders:Enabled</c> must be on there, or every caller shares the proxy's bucket.
/// </para>
/// </summary>
internal static class RateLimits
{
    /// <summary>Sign-in steps: login, the TOTP step and enrolment. Default 10 a minute per IP.</summary>
    public const string Auth = "auth";

    /// <summary>Refresh and logout. Default 30 a minute per IP.</summary>
    public const string AuthSession = "auth-session";

    /// <summary>
    /// Forgot password (the e-mail sender). Default 5 per 15 minutes per IP (<c>RateLimits:PasswordReset:PermitLimit</c>);
    /// each account also gets at most one e-mail per 2 minutes, enforced quietly by the use case.
    /// </summary>
    public const string PasswordReset = "password-reset";

    /// <summary>
    /// Translation retries of user recipes (each one is an AI call that the daily submission limit does not count). Default 10
    /// an hour per signed-in user (<c>RateLimits:TranslationRetry:PermitLimit</c>), per IP for anonymous callers.
    /// </summary>
    public const string TranslationRetry = "translation-retry";

    /// <summary>
    /// Confirmation e-mails resent from the account. Default 5 per 15 minutes per signed-in user
    /// (<c>RateLimits:EmailConfirmation:PermitLimit</c>); each account also gets at most one e-mail per 2 minutes, quietly.
    /// </summary>
    public const string EmailConfirmation = "email-confirmation";

    /// <summary>
    /// Image uploads (avatar, admin recipe photos; one shared budget). Default 20 an hour per signed-in user
    /// (<c>RateLimits:Upload:PermitLimit</c>).
    /// </summary>
    public const string Upload = "upload";

    /// <summary>
    /// Account changes that are cheap to repeat but should not be hammered (profile, avatar preset, Pro request). Default 30
    /// a minute per signed-in user (<c>RateLimits:Account:PermitLimit</c>).
    /// </summary>
    public const string Account = "account";

    /// <summary>
    /// SMS code sends (SMS 2FA enrolment and sign-in; each one costs money). Default 5 per 15 minutes per signed-in user, per
    /// IP for the sign-in step (<c>RateLimits:Sms:PermitLimit</c>). The use cases also cap sends per challenge and per account.
    /// </summary>
    public const string Sms = "sms";

    /// <summary>
    /// The contact form (each message is an e-mail to the team). Default 5 an hour per IP
    /// (<c>RateLimits:Contact:PermitLimit</c>); Turnstile guards it too.
    /// </summary>
    public const string Contact = "contact";

    /// <summary>
    /// SnapMyFridge photo scans (each one is an AI vision call): the burst limit for every tier, on top of the daily quota.
    /// Default 6 a minute per signed-in user (<c>RateLimits:FridgeScan:PermitLimit</c>).
    /// </summary>
    public const string FridgeScan = "fridge-scan";

    /// <summary>
    /// "Download my data" (<c>GET /me/export</c>; each one reads everything the account owns). Default 5 an hour per
    /// signed-in user (<c>RateLimits:DataExport:PermitLimit</c>).
    /// </summary>
    public const string DataExport = "data-export";

    /// <summary>
    /// Starting a checkout (each one creates a provider session) and asking for checkout quotes (each one is a tax
    /// calculation). Default 20 per 15 minutes per signed-in user (<c>RateLimits:Checkout:PermitLimit</c>). The payment
    /// webhook is never rate-limited (the provider retries and must always get through).
    /// </summary>
    public const string Checkout = "checkout";

    /// <summary>
    /// The public withdrawal form (<c>POST /withdrawals</c>; anonymous, may process a refund). Default 5 an hour per IP
    /// (<c>RateLimits:Withdrawal:PermitLimit</c>); Turnstile guards it too.
    /// </summary>
    public const string Withdrawal = "withdrawal";

    /// <summary>
    /// SuperAdmin → AI Management model tests (<c>POST /admin/ai/models/{id}/tests</c>; each one is a paid AI call). Default 20
    /// an hour per signed-in user (<c>RateLimits:AiModelTest:PermitLimit</c>).
    /// </summary>
    public const string AiModelTest = "ai-model-test";

    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PasswordResetWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan OneHour = TimeSpan.FromHours(1);

    private const int TestingPermitLimit = 1000;

    /// <summary>
    /// Registers the <see cref="EndpointRateLimiter"/> singleton. Its limits are read from configuration when it is first
    /// resolved (the pipeline build), so test hosts override them per host; nothing is read or started at registration.
    /// </summary>
    public static IServiceCollection AddFridgeForkRateLimits(this IServiceCollection services)
    {
        services.AddSingleton(provider => new EndpointRateLimiter(Policies(
            provider.GetRequiredService<IConfiguration>(),
            provider.GetRequiredService<IHostEnvironment>())));
        return services;
    }

    /// <summary>Applies the limits (after <c>UseAuthorization</c>, so per-user policies see the signed-in user).</summary>
    public static IApplicationBuilder UseFridgeForkRateLimits(this IApplicationBuilder app) =>
        app.UseMiddleware<EndpointRateLimitingMiddleware>();

    /// <summary>The policies by name: each maps a request to its partition (policy + client IP or user) and limit.</summary>
    internal static Dictionary<string, Func<HttpContext, RateLimitPartition<string>>> Policies(IConfiguration configuration, IHostEnvironment environment)
    {
        var isTesting = environment.IsEnvironment("Testing");
        int Limit(string policy, int fallback) =>
            configuration.GetValue<int?>($"RateLimits:{policy}:PermitLimit") ?? (isTesting ? TestingPermitLimit : fallback);

        var authLimit = Limit("Auth", 10);
        var sessionLimit = Limit("AuthSession", 30);
        var passwordResetLimit = Limit("PasswordReset", 5);
        var translationRetryLimit = Limit("TranslationRetry", 10);
        var emailConfirmationLimit = Limit("EmailConfirmation", 5);
        var uploadLimit = Limit("Upload", 20);
        var accountLimit = Limit("Account", 30);
        var smsLimit = Limit("Sms", 5);
        var contactLimit = Limit("Contact", 5);
        var fridgeScanLimit = Limit("FridgeScan", 6);
        var dataExportLimit = Limit("DataExport", 5);
        var checkoutLimit = Limit("Checkout", 20);
        var withdrawalLimit = Limit("Withdrawal", 5);
        var aiModelTestLimit = Limit("AiModelTest", 20);

        return new Dictionary<string, Func<HttpContext, RateLimitPartition<string>>>(StringComparer.Ordinal)
        {
            [Auth] = context => PerIp(context, Auth, authLimit, OneMinute),
            [AuthSession] = context => PerIp(context, AuthSession, sessionLimit, OneMinute),
            [PasswordReset] = context => PerIp(context, PasswordReset, passwordResetLimit, PasswordResetWindow),
            [TranslationRetry] = context => PerUser(context, TranslationRetry, translationRetryLimit, OneHour),
            [EmailConfirmation] = context => PerUser(context, EmailConfirmation, emailConfirmationLimit, PasswordResetWindow),
            [Upload] = context => PerUser(context, Upload, uploadLimit, OneHour),
            [Account] = context => PerUser(context, Account, accountLimit, OneMinute),
            [Sms] = context => PerUser(context, Sms, smsLimit, PasswordResetWindow),
            [Contact] = context => PerIp(context, Contact, contactLimit, OneHour),
            [FridgeScan] = context => PerUser(context, FridgeScan, fridgeScanLimit, OneMinute),
            [DataExport] = context => PerUser(context, DataExport, dataExportLimit, OneHour),
            [Checkout] = context => PerUser(context, Checkout, checkoutLimit, PasswordResetWindow),
            [Withdrawal] = context => PerIp(context, Withdrawal, withdrawalLimit, OneHour),
            [AiModelTest] = context => PerUser(context, AiModelTest, aiModelTestLimit, OneHour),
        };
    }

    private static RateLimitPartition<string> PerIp(HttpContext context, string policy, int permitLimit, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(
            policy + ":" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });

    private static RateLimitPartition<string> PerUser(HttpContext context, string policy, int permitLimit, TimeSpan window)
    {
        var subject = context.User.Identity?.IsAuthenticated == true ? context.User.FindFirst(AuthClaims.Subject)?.Value : null;
        var key = subject is not null ? "user:" + subject : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        return RateLimitPartition.GetFixedWindowLimiter(
            policy + ":" + key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    }

    /// <summary>The rejection: 429 <c>too-many-requests</c> Problem Details with <c>Retry-After</c> from the failed lease.</summary>
    internal static async ValueTask RejectAsync(HttpContext http, RateLimitLease lease)
    {
        var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        var problem = Problems.Create(http, StatusCodes.Status429TooManyRequests, ProblemTypes.TooManyRequests, ProblemMessages.TitleTooManyRequests);
        await problem.ExecuteAsync(http);
    }
}
