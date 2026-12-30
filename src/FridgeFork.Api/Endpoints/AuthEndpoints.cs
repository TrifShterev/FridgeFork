using System.Globalization;
using FluentValidation;
using FridgeFork.Api.Auth;
using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Phase 2 auth core: password sign-in (with Turnstile), the TOTP step, admin authenticator enrolment, refresh-token
/// rotation and sign-out, plus <c>GET /me</c>. Never behind the launch switch. Every response is <c>no-store</c>.
/// <para>
/// Sign-in flow: <c>POST /auth/login</c> → <c>signedIn</c> (users without 2FA), <c>twoFactorRequired</c> (send the code
/// to <c>/auth/login/2fa</c>) or <c>enrolmentRequired</c> (admins without an authenticator:
/// <c>/auth/2fa/enrol/start</c>, then <c>/auth/2fa/enrol/confirm</c>). A session is the access token in the body plus
/// the refresh cookie.
/// </para>
/// </summary>
internal static class AuthEndpoints
{
    public const string AuthTag = "Auth";
    public const string MeTag = "Me";

    public static RouteGroupBuilder MapAuth(this RouteGroupBuilder v1)
    {
        var auth = v1.MapGroup("/auth")
            .WithTags(AuthTag)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/login", async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> (
                LoginRequest request,
                LoginHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<LoginRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("Login")
            .WithSummary("Sign in with e-mail and password")
            .WithDescription(
                "Checks the Turnstile token, then the password. Failed passwords and codes are throttled progressively: " +
                "the 5th failure within 24 hours of the first one, and every failure after it, locks the account for a " +
                "delay that doubles every 5 failures (30 s, 1 min, 2 min, ... up to 24 h). While locked: 429 `locked-out` " +
                "with `Retry-After` (seconds to wait); such attempts are not counted. Wrong e-mail or password: 401 `invalid-credentials` " +
                "(never says which). Failed bot check: 400 `turnstile-failed`. On `signedIn` the refresh cookie is set; " +
                "admins always continue with `twoFactorRequired` or `enrolmentRequired`.");

        auth.MapPost("/login/2fa", async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> (
                TwoFactorCodeRequest request,
                LoginTwoFactorHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<TwoFactorCodeRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("LoginTwoFactor")
            .WithSummary("Finish signing in with a TOTP code")
            .WithDescription(
                "Sends the 6-digit authenticator code (or an unused recovery code, `XXXXX-XXXXX`) with the `challenge.token` " +
                "from `POST /auth/login` (or from the `challenge` of an external sign-in). A code works " +
                "once. Wrong code: 401 `invalid-code` (counts toward the same throttle as passwords; when it locks the account, 429 `locked-out` with `Retry-After`). Expired challenge (5 minutes): 401 " +
                "`invalid-challenge`. Success sets the refresh cookie.");

        auth.MapPost("/login/2fa/sms/send", async Task<Results<Ok<SmsCodeSentResponse>, ProblemHttpResult>> (
                ChallengeRequest request,
                SendLoginSmsCodeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .RequireSmsTwoFactor()
            .WithValidation<ChallengeRequest>()
            .RequireRateLimiting(RateLimits.Sms)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SendLoginSmsCode")
            .WithSummary("Text the sign-in code (accounts with SMS two-factor)")
            .WithDescription(
                "Not available yet: 404 while SMS two-factor is switched off. With the `challenge.token` from `POST /auth/login` " +
                "of an account whose second factor is SMS, texts a 6-digit code to the profile's phone; send it to " +
                "`POST /auth/login/2fa`. Returns the masked number. At most 3 codes per challenge, 30 s apart, and 10 an hour " +
                "per account: 429 `sms-send-limit` with `Retry-After`. Invalid or expired challenge, or an account without SMS " +
                "two-factor: 401 `invalid-challenge`. Admin accounts: 403 `code` = `two-factor-sms-not-allowed-for-role`. " +
                "While locked out: 429 `locked-out`. No phone number: 409 `code` = `phone-number-missing`.");

        auth.MapPost("/2fa/enrol/start",async Task<Results<Ok<EnrolmentResponse>, ProblemHttpResult>> (
                ChallengeRequest request,
                StartEnrolmentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<ChallengeRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("StartTwoFactorEnrolment")
            .WithSummary("Get the authenticator key to enrol (admins at first sign-in)")
            .WithDescription(
                "With the enrolment `challenge.token` from `POST /auth/login`, returns the shared key and the " +
                "`otpauth://` URI to show as a QR code. Calling it again before confirming returns the same key.");

        auth.MapPost("/2fa/enrol/confirm", async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> (
                TwoFactorCodeRequest request,
                ConfirmEnrolmentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<TwoFactorCodeRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ConfirmTwoFactorEnrolment")
            .WithSummary("Confirm the authenticator with a first code and sign in")
            .WithDescription("Turns on 2FA, signs the admin in and sets the refresh cookie. Wrong code: 401 `invalid-code`.");

        auth.MapPost("/refresh", async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> (
                RefreshSessionHandler handler,
                IValidator<RefreshSessionCommand> validator,
                OriginCheck origin,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (!origin.IsAllowed(context.Request))
                {
                    return Problems.Create(context, StatusCodes.Status403Forbidden, ProblemTypes.InvalidOrigin, ProblemMessages.TitleInvalidOrigin);
                }

                var command = new RefreshSessionCommand(RefreshCookies.Read(context.Request) ?? string.Empty);
                if (!(await validator.ValidateAsync(command, cancellationToken)).IsValid)
                {
                    return Fail(context, AuthFailure.SessionExpired, null);
                }

                return Complete(context, await handler.HandleAsync(command, cancellationToken));
            })
            .RequireRateLimiting(RateLimits.AuthSession)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("RefreshSession")
            .WithSummary("Rotate the refresh cookie and get a new access token")
            .WithDescription(
                "Uses the HttpOnly refresh cookie (no body). The cookie is replaced on every call. Presenting an old one " +
                "again revokes the whole session (reuse detection), except shortly after it was replaced (30 seconds by " +
                "default) while no newer one was used; never for admins. Admin sessions end after 30 minutes without a " +
                "request. Any failure: 401 `session-expired` and the cookie is cleared. The `Origin` header must be the " +
                "web app's (403 `invalid-origin`). Call it once at app start and after a 401; never in parallel.");

        auth.MapPost("/logout", async (LogoutHandler handler, HttpContext context, CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(cancellationToken);
                RefreshCookies.Clear(context.Response);
                return TypedResults.NoContent();
            })
            .RequireRateLimiting(RateLimits.AuthSession)
            .WithName("Logout")
            .WithSummary("Sign out")
            .WithDescription(
                "Revokes the session of the bearer token (its access tokens stop working at once) and clears the refresh " +
                "cookie. Idempotent: without a valid token it only clears the cookie.");

        auth.MapPost("/password/forgot", async (
                ForgotPasswordRequest request,
                ForgotPasswordHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(new ForgotPasswordCommand(request.Email, context.GetExplicitRequestLanguage()), cancellationToken);
                return TypedResults.Accepted((string?)null);
            })
            .WithValidation<ForgotPasswordRequest>()
            .RequireRateLimiting(RateLimits.PasswordReset)
            .WithName("ForgotPassword")
            .WithSummary("E-mail a password reset link")
            .WithDescription(
                "Always 202 with an empty body, whether or not an account uses the e-mail (no account enumeration). When it " +
                "does, and the account is not disabled, a link `{web}/{lang}/reset-password?uid={userId}&token={token}` is " +
                "e-mailed; it works for 1 hour and once. The e-mail's language is `?lang`, then `Accept-Language`, then the " +
                "account's preferred language, then `bg`. At most one e-mail per account per 2 minutes (extra requests are " +
                "ignored quietly). 5 requests per 15 minutes per IP, then 429 `too-many-requests` with `Retry-After`. Works " +
                "before launch too.");

        auth.MapPost("/password/reset", async Task<Results<NoContent, ProblemHttpResult>> (
                ResetPasswordRequest request,
                ResetPasswordHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var failure = await handler.HandleAsync(request, cancellationToken);
                return failure is { } value ? Fail(context, value, null) : TypedResults.NoContent();
            })
            .WithValidation<ResetPasswordRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .WithName("ResetPassword")
            .WithSummary("Set a new password with a reset link")
            .WithDescription(
                "Send the link's `uid` as `userId` and its `token` as is. Success: 204; every session of the account ends " +
                "(sign in again), a lockout is cleared, and two-factor stays on (admins still need their TOTP code). Invalid, " +
                "expired or used link: 400 `invalid-token`. A password the policy rejects (10–128 characters; upper- and " +
                "lower-case letters, a digit and a symbol): 400 `validation` with errors on `newPassword`; the link still " +
                "works.");

        v1.MapGet("/me", async (GetCurrentUserHandler handler, HttpContext context, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.HandleAsync(cancellationToken));
            })
            .RequireAuthorization(AuthPolicies.User)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetCurrentUser")
            .WithTags(MeTag)
            .WithSummary("The signed-in user")
            .WithDescription(
                "Id, e-mail, display name, effective roles, whether 2FA is on, the role level (`user` < `pro` < `premium` < `admin` < " +
                "`superAdmin`), `proExpiresAt` and `capabilities`: what the account may do (use these instead of comparing " +
                "roles; the server checks every one again), `emailConfirmed` (writing recipes needs it), `avatar` " +
                "(`kind` none/preset/upload, `presetId`, `url`), `requestedPlan` / `planRequestedAt` (a pending plan request), " +
                "`hasPassword`, `externalLogins` (`google`, `facebook`, `apple`), `legalVersion` (the documents in force) and " +
                "`acceptedLegalVersion`, and `pendingLegal`: null when up to date, otherwise `{ version, documents }` with the " +
                "changed documents (`terms`, `conduct`, `contentLicence`, `privacy`) the user has not accepted yet. While it is " +
                "set, every write under `/me` and `/admin` answers 403 `code` = `legal-acceptance-required`: show the documents " +
                "and send them to `POST /me/legal-acceptance`. `paymentFailedAt`: when a charge of the account's running " +
                "subscription failed (for a company admin: of the company's Business subscription), else null: show an " +
                "app-wide \"payment failed\" banner while set (the provider retries and access continues; the pay link is " +
                "`payInvoiceUrl` on `GET /me/subscription`, or `GET /company/business` for a company admin). An expired " +
                "Pro or Premium is a `user`. Guests: 401.");

        return v1;
    }

    internal static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }

    /// <summary>Writes the refresh cookie (when the step issued one) and the value, or the failure.</summary>
    internal static Results<Ok<T>, ProblemHttpResult> Complete<T>(HttpContext context, AuthResult<T> result)
        where T : class
    {
        if (!result.Succeeded || result.Value is null)
        {
            return Fail(context, result.Failure ?? AuthFailure.InvalidCredentials, result.LockoutEnd);
        }

        if (result.Cookie is not null)
        {
            RefreshCookies.Write(context.Response, result.Cookie);
        }

        return TypedResults.Ok(result.Value);
    }

    internal static ProblemHttpResult Fail(HttpContext context, AuthFailure failure, DateTimeOffset? lockoutEnd)
    {
        switch (failure)
        {
            case AuthFailure.LockedOut:
                var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                // Clamped to the longest throttle (24 h): a disabled or soft-deleted account is locked until
                // DateTimeOffset.MaxValue, which must not overflow the int (or reveal the disable).
                var maxSeconds = context.RequestServices.GetRequiredService<AuthSettings>().MaxLockoutDuration.TotalSeconds;
                var seconds = lockoutEnd is { } end
                    ? (int)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 1, Math.Max(1, maxSeconds))
                    : 60;
                context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                return Problems.Create(context, StatusCodes.Status429TooManyRequests, ProblemTypes.LockedOut,
                    ProblemMessages.TitleLockedOut, ProblemMessages.DetailLockedOut);
            case AuthFailure.TurnstileFailed:
                return Problems.Create(context, StatusCodes.Status400BadRequest, ProblemTypes.TurnstileFailed, ProblemMessages.TitleTurnstileFailed);
            case AuthFailure.InvalidCode:
                return Problems.Create(context, StatusCodes.Status401Unauthorized, ProblemTypes.InvalidCode, ProblemMessages.TitleInvalidCode);
            case AuthFailure.InvalidChallenge:
                return Problems.Create(context, StatusCodes.Status401Unauthorized, ProblemTypes.InvalidChallenge, ProblemMessages.TitleInvalidChallenge);
            case AuthFailure.InvalidToken:
                return Problems.Create(context, StatusCodes.Status400BadRequest, ProblemTypes.InvalidToken,
                    ProblemMessages.TitleInvalidToken, ProblemMessages.DetailInvalidToken);
            case AuthFailure.WrongPassword:
                return Problems.Create(context, StatusCodes.Status400BadRequest, ProblemTypes.WrongPassword, ProblemMessages.TitleWrongPassword);
            case AuthFailure.WrongCode:
                return Problems.Create(context, StatusCodes.Status400BadRequest, ProblemTypes.WrongCode, ProblemMessages.TitleWrongCode);
            case AuthFailure.SessionExpired:
                RefreshCookies.Clear(context.Response);
                return Problems.Create(context, StatusCodes.Status401Unauthorized, ProblemTypes.SessionExpired, ProblemMessages.TitleSessionExpired);
            default:
                return Problems.Create(context, StatusCodes.Status401Unauthorized, ProblemTypes.InvalidCredentials, ProblemMessages.TitleInvalidCredentials);
        }
    }
}
