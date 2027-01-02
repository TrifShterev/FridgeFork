using FridgeFork.Api.Auth;
using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Account;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Legal;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Api.Middleware;
using FridgeFork.Application.Users.Security;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Auth.External;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using System.Text.Json;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Self-service accounts: sign-up (e-mail + password, or Google / Facebook / Apple), e-mail confirmation, the Pro prices, the
/// profile, the avatar (with the public media route), the Pro request and self-service 2FA. Every <c>/auth</c> and
/// <c>/me</c> response is <c>no-store</c>. Sign-up is behind the launch switch; signing in with a provider is not.
/// </summary>
internal static class AccountEndpoints
{
    public const string PlansTag = "Plans";
    public const string MediaTag = "Media";

    /// <summary>The avatar request limit: the 5 MB file plus multipart overhead. The file itself is checked against 5 MB.</summary>
    public const long MaxAvatarRequestBytes = 6 * 1024 * 1024;

    public static RouteGroupBuilder MapAccounts(this RouteGroupBuilder v1)
    {
        MapSignUp(v1);
        MapExternal(v1);
        MapMyAccount(v1);
        MapPublic(v1);
        return v1;
    }

    private static void MapSignUp(RouteGroupBuilder v1)
    {
        var auth = v1.MapGroup("/auth")
            .WithTags(AuthEndpoints.AuthTag)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        var signUp = auth.MapGroup(string.Empty).RequireLaunched();

        signUp.MapPost("/register", async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> (
                RegisterRequest request,
                RegisterHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<RegisterRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("Register")
            .WithSummary("Sign up with e-mail and password")
            .WithDescription(
                "Creates a free `user` account and signs it in (the refresh cookie is set; same `SessionResponse` as login). " +
                "Required: `email`, `password` (10–128 characters with a lower-case and an upper-case letter, a digit and a " +
                "symbol), `displayName`, `phone` (`+`, digits, spaces, brackets, dashes; 7+ digits), `countryCode` (ISO " +
                "3166-1 alpha-2, e.g. `FI`), all four `consents` `true` with `consents.version` = the current `legalVersion` " +
                $"(`{LegalDocuments.CurrentVersion}`), `language` and `turnstileToken`. " +
                "Optional: `addressLine`, `city`, `postCode`, `avatarPresetId` (one of the 12 " +
                "presets). `plan` = `proMonthly`/`proYearly`/`premiumMonthly`/`premiumYearly` is stored as a pending request " +
                "(`requestedPlan`); the account " +
                "stays free until a SuperAdmin activates the plan. A confirmation link is e-mailed (`emailConfirmed` is false " +
                "until it is opened; writing recipes needs it). Errors: 400 `validation` (field errors keyed by JSON path, " +
                "e.g. `consents.privacy`), 400 `turnstile-failed`, 409 `code` = `email-taken`, 403 `prelaunch` before launch.");

        signUp.MapPost("/register/external", async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> (
                ExternalRegisterRequest request,
                RegisterExternalHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<ExternalRegisterRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RegisterExternal")
            .WithSummary("Finish signing up after Google, Facebook or Apple")
            .WithDescription(
                "The same body as `POST /auth/register` with `ticket` (the sign-up page's `ext` value) instead of `email` and " +
                "`password`; `countryCode` is required here too (the wizard asks for it before the account is created). " +
                "The provider's e-mail becomes the account's e-mail and counts as confirmed; the login is linked " +
                "(later sign-ins go through the provider; no password). Signs the user in. Expired or invalid ticket " +
                "(15 minutes): 400 `invalid-token` (start again with the provider). 409 `code` = `email-taken` or " +
                "`external-login-taken`.");

        signUp.MapPost("/external/ticket", Results<Ok<ExternalTicketResponse>, ProblemHttpResult> (
                ExternalTicketRequest request,
                ReadExternalTicketHandler handler,
                HttpContext context) =>
                AuthEndpoints.Complete(context, handler.Handle(request)))
            .WithValidation<ExternalTicketRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .WithName("ReadExternalSignUpTicket")
            .WithSummary("What an external sign-up ticket holds")
            .WithDescription(
                "For the sign-up wizard's `?ext=` mode: the provider (`google`, `facebook` or `apple`), the e-mail (read-only) and the provider's name (to " +
                "prefill). Invalid or expired: 400 `invalid-token`.");

        auth.MapPost("/email/confirm", async Task<Results<NoContent, ProblemHttpResult>> (
                ConfirmEmailRequest request,
                ConfirmEmailHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var failure = await handler.HandleAsync(request, cancellationToken);
                return failure is { } value ? AuthEndpoints.Fail(context, value, null) : TypedResults.NoContent();
            })
            .WithValidation<ConfirmEmailRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .WithName("ConfirmEmail")
            .WithSummary("Confirm the e-mail with the link from the confirmation e-mail")
            .WithDescription(
                "Send the link's `uid` as `userId` and its `token` as is; no sign-in needed. 204 on success, also when it " +
                "was already confirmed. Invalid or expired link (3 days): 400 `invalid-token` (resend it from the account).");

        auth.MapGet("/providers", (GetExternalProvidersHandler handler) => TypedResults.Ok(handler.Handle()))
            .WithName("GetExternalProviders")
            .WithSummary("The external sign-in providers that are switched on")
            .WithDescription("`providers`: any of `google`, `facebook`, `apple`, in this order, or empty. Show a provider's button only when it is listed.");
    }

    private static void MapExternal(RouteGroupBuilder v1)
    {
        var external = v1.MapGroup("/auth/external")
            .WithTags(AuthEndpoints.AuthTag)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        external.MapGet("/{provider}/start", async Task<Results<ChallengeHttpResult, RedirectHttpResult, ValidationProblem, ProblemHttpResult>> (
                string provider,
                [FromQuery(Name = "lang")] string? lang,
                [FromQuery(Name = "next")] string? next,
                [FromQuery(Name = "link")] bool? link,
                IExternalLoginProviders providers,
                IExternalLinkTickets linkTickets,
                AppOptions app,
                HttpContext context) =>
            {
                var query = new ExternalStartQuery(provider, lang, next);
                if (await ValidationFilter<ExternalStartQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                if (!ExternalProviders.TryParse(provider, out var chosen) || !providers.Enabled.Contains(chosen))
                {
                    return Problems.NotFound(context);
                }

                var language = LanguageCodes.TryParse(lang, out var requested) ? requested : context.GetRequestLanguage();
                if (link == true)
                {
                    // Connecting works only in the browser that asked: its cookie names the account, the session and the provider.
                    if (linkTickets.Read(ExternalLinkCookies.Take(context)) is { } ticket && ticket.Provider == chosen)
                    {
                        return TypedResults.Challenge(ExternalAuth.ChallengeProperties(chosen, language, next: null, ticket), [chosen.SchemeName()]);
                    }

                    return app.NormalizedBaseUrl() is { } webUrl
                        ? TypedResults.Redirect(LoginLinkRedirects.For(LoginLinkStatus.Failed, chosen, webUrl, language).AbsoluteUri)
                        : NoWebUrl(context);
                }

                return TypedResults.Challenge(ExternalAuth.ChallengeProperties(chosen, language, next), [chosen.SchemeName()]);
            })
            .Produces(StatusCodes.Status302Found)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("StartExternalSignIn")
            .WithSummary("Go to Google, Facebook or Apple to sign in or sign up (browser navigation)")
            .WithDescription(
                "Navigate the browser here (a link, not a fetch): 302 to the provider. `provider` = `google`, `facebook` or `apple`; 404 " +
                "when it is not switched on (`GET /auth/providers`). `lang` = the web app's language to come back to; `next` = " +
                "a local path such as `/en/fridge` (anything else is ignored). The provider returns to " +
                "`/api/v1/auth/external/{provider}/callback` (register that redirect URI with the provider), then to " +
                "`/api/v1/auth/external/complete`, which redirects to the web app. `link=true` is set by the `startUrl` of " +
                "`POST /me/logins/{provider}/link` (connect a provider to the signed-in account); without that request's cookie " +
                "it redirects to the account page with `linkError=external-failed`.");

        external.MapGet("/complete", async Task<Results<RedirectHttpResult, ProblemHttpResult>> (
                ExternalSignInHandler handler,
                CompleteLoginLinkHandler linkHandler,
                AppOptions app,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var result = await context.AuthenticateAsync(ExternalAuth.CookieScheme);
                var language = ExternalAuth.LanguageOf(result.Properties);
                if (ExternalAuth.IsLink(result.Properties))
                {
                    // Connecting a provider: whatever the outcome, no session, no refresh cookie and no sign-up.
                    var link = ExternalAuth.LinkOf(result.Properties);
                    var status = await linkHandler.HandleAsync(link, ExternalAuth.IdentityOf(result), cancellationToken);
                    await context.SignOutAsync(ExternalAuth.CookieScheme);
                    return app.NormalizedBaseUrl() is { } webUrl
                        ? TypedResults.Redirect(LoginLinkRedirects.For(status, link?.Provider, webUrl, language).AbsoluteUri)
                        : NoWebUrl(context);
                }

                var next = ExternalAuth.NextOf(result.Properties);
                var outcome = await handler.HandleAsync(ExternalAuth.IdentityOf(result), cancellationToken);
                await context.SignOutAsync(ExternalAuth.CookieScheme);

                if (app.NormalizedBaseUrl() is not { } baseUrl)
                {
                    return NoWebUrl(context);
                }

                if (outcome.Cookie is not null)
                {
                    RefreshCookies.Write(context.Response, outcome.Cookie);
                }

                return TypedResults.Redirect(ExternalSignInRedirects.For(outcome, baseUrl, language, next).AbsoluteUri);
            })
            .Produces(StatusCodes.Status302Found)
            .WithName("CompleteExternalSignIn")
            .WithSummary("End of an external provider's round-trip (browser navigation)")
            .WithDescription(
                "Reached by the browser after the provider; never call it yourself. Always 302 to the web app " +
                "(`{web}/{lang}/...`): `auth/external/done?next=` when signed in (the refresh cookie is set: call " +
                "`POST /auth/refresh`), `login?challenge=` when the account has 2FA (send the code to `/auth/login/2fa`), " +
                "`signup?ext=` for a new user, or `login?error=` `external-email-exists` (the e-mail belongs to an account: " +
                "sign in with the password), `external-refused` (admin or disabled accounts), `external-email-missing` (none, " +
                "or one Google or Apple does not call verified), `locked-out` or `external-failed`. When the round-trip connects " +
                "a provider (`POST /me/logins/{provider}/link`) it goes to `account?tab=security` with `linked=` or " +
                "`linkError=` instead and signs nobody in. No access or refresh token is ever put in a URL.");
    }

    /// <summary>503: `App:PublicWebBaseUrl` is not configured, so there is no web app to go back to.</summary>
    private static ProblemHttpResult NoWebUrl(HttpContext context) =>
        Problems.Create(context, StatusCodes.Status503ServiceUnavailable, ProblemTypes.ServiceUnavailable,
            Localization.ProblemMessages.TitleServiceUnavailable);

    private static void MapMyAccount(RouteGroupBuilder v1)
    {
        var me = v1.MapGroup("/me")
            .WithTags(AuthEndpoints.MeTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        me.MapGet("/profile", async (GetProfileHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetMyProfile")
            .WithSummary("My profile")
            .WithDescription("Name, phone and address fields of the signed-in user (and the e-mail, read-only).");

        me.MapPut("/profile", async (UpdateProfileRequest request, UpdateProfileHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<UpdateProfileRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UpdateMyProfile")
            .WithSummary("Change my profile")
            .WithDescription(
                "Replaces every field: `displayName` and `phone` are required (the sign-up rules), `addressLine`, `city`, " +
                "`postCode` and `countryCode` may be null to clear. Returns the stored profile (the phone normalised to `+` " +
                "and digits, the country upper-case). While SMS two-factor is on, changing `phone` is 409 `code` = " +
                "`phone-used-for-two-factor`.");

        me.MapDelete(string.Empty, async Task<Results<NoContent, ProblemHttpResult>> (
                [FromBody] DeleteMyAccountRequest request,
                DeleteMyAccountHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await handler.HandleAsync(request, cancellationToken) is { } failure)
                {
                    return AuthEndpoints.Fail(context, failure.Failure, failure.LockoutEnd);
                }

                RefreshCookies.Clear(context.Response);
                return TypedResults.NoContent();
            })
            .WithValidation<DeleteMyAccountRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .AllowPendingLegalAcceptance()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("DeleteMyAccount")
            .WithSummary("Delete my account")
            .WithDescription(
                "JSON body `{ \"password\": \"...\" }` (accounts without a password send `{}`). Accounts with a " +
                "password (`hasPassword`) must send it: missing → 400 " +
                "`validation`; wrong → 400 `wrong-password` (counts toward the sign-in throttle; 429 `locked-out` with " +
                "`Retry-After` when it locks). Accounts without a password send `{}` but must have signed in within the last " +
                "10 minutes, else 403 `code` = `reauthentication-required`. Admin, SuperAdmin and Owner accounts: 403 `code` = " +
                "`account-not-deletable`. The account is deleted (it can no longer sign in; a SuperAdmin may restore or erase " +
                "it), every session ends at once (this one too), the refresh cookie is cleared and `users.self-delete` is " +
                "audited. The user's public recipes stay on the site without a byline; recipes waiting for approval leave the " +
                "queue. A Pro or Premium plan that renews is stopped first: it ends with the paid period (a free trial " +
                "without a charge; after a failed payment at once), nothing is refunded, and an e-mail confirms it. Within the " +
                "withdrawal period the customer can still withdraw with `POST /withdrawals`. 502 `payment-provider-error`: the " +
                "renewal could not be stopped and nothing is deleted; try again later. " +
                "Allowed while legal documents wait for acceptance. 204: clear the session in the app (no " +
                "`POST /auth/logout` needed).");

        me.MapGet("/export", async (
                ExportMyDataHandler handler,
                IOptions<HttpJsonOptions> jsonOptions,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var document = await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.ContentDisposition = $"attachment; filename=\"{document.FileName()}\"";
                return TypedResults.Json(document, ExportJson(jsonOptions.Value), "application/json; charset=utf-8");
            })
            .RequireRateLimiting(RateLimits.DataExport)
            .Produces<UserDataExportDocument>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("ExportMyData")
            .WithSummary("Download my data")
            .WithDescription(
                "GDPR access and portability: everything the signed-in account owns, as one JSON file (`Content-Disposition: " +
                "attachment; filename=\"fridgefork-data-YYYY-MM-DD.json\"`, the UTC date; `no-store`). `data` holds the " +
                "profile, every fridge with its items (hidden ones included, `hidden` = true), saved recipes and menus, " +
                "custom menus, cookbooks, the meal plan, the shopping list, the account's own recipes with every " +
                "translation, comments, SnapMyFridge scans (no photos) and legal acceptances. Product and recipe names are " +
                "in the request language (`?lang` / `Accept-Language`; Bulgarian where there is no translation). Never " +
                "contains a password hash, authenticator key, recovery code or token. Audited as `account.data-exported`. " +
                "Any signed-in account, also while legal documents wait for acceptance. At most 5 an hour per account (429 " +
                "with `Retry-After`). 404 when the account no longer exists.");

        me.MapPut("/plan-request", async (PlanRequestRequest request, RequestPlanHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<PlanRequestRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("UpdateMyPlanRequest")
            .WithSummary("Ask for Pro or Premium, change the plan, or cancel the request")
            .WithDescription(
                "`plan` = `proMonthly`, `proYearly`, `premiumMonthly` or `premiumYearly` stores a pending request (no payment " +
                "yet: a SuperAdmin activates it); " +
                "`free` cancels it. Admin accounts already have every paid feature: 403 `code` = `plan-not-applicable`. " +
                "Returns the signed-in user (`requestedPlan`, `planRequestedAt`).");

        me.MapPut("/plan", async (ChangeMyPlanRequest request, ChangeMyPlanHandler handler, CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(request, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithValidation<ChangeMyPlanRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("DowngradeMyPlan")
            .WithSummary("Cancel my plan or move from Premium down to Pro")
            .WithDescription(
                "Takes effect at once (confirm in the app first). `plan` = `free` cancels Pro or Premium; `pro` moves Premium " +
                "down to Pro and keeps the plan's end date. Only accounts whose plan is Pro or Premium right now: anyone else " +
                "(free, an expired plan, Admin and above) gets 403 `code` = `plan-not-applicable`. A target that is not below " +
                "the current plan (`pro` from Pro) is 400 `validation`. Every other session of the account ends; call " +
                "`POST /auth/refresh` next so the access token carries the new plan. Saved recipes and menus over the new " +
                "plan are hidden (kept) and return on a later upgrade. 204.");

        me.MapPost("/legal-acceptance", async (AcceptLegalDocumentsRequest request, AcceptLegalDocumentsHandler handler, CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(request, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithValidation<AcceptLegalDocumentsRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .AllowPendingLegalAcceptance()
            .WithName("AcceptLegalDocuments")
            .WithSummary("Accept the changed Terms of Use / Privacy Notice")
            .WithDescription(
                "Send `pendingLegal` from `GET /me` back as is: `version` = the current `legalVersion` (otherwise 400 " +
                "`validation` with `code` = `legal-version-mismatch`) and `documents` = exactly `pendingLegal.documents` " +
                "(`terms`, `conduct`, `contentLicence`, `privacy`; any order; otherwise 400 `validation` on `documents` with " +
                "`code` = `legal-documents-mismatch`). Records each document as accepted now. Nothing pending: 204 and nothing " +
                "is recorded. While `pendingLegal` is set, every other write under `/me` and `/admin` answers 403 `forbidden` " +
                "with `code` = `legal-acceptance-required`; reads keep working. Reload `GET /me` afterwards " +
                "(`pendingLegal` becomes null). 204.");

        me.MapPost("/avatar", async Task<Results<Ok<CurrentUserDto>, ValidationProblem>> (
                IFormFile? file,
                UploadAvatarHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                await using var content = file?.OpenReadStream() ?? Stream.Null;
                var command = new UploadAvatarCommand(content, file?.Length ?? 0);
                if (await ValidationFilter<UploadAvatarCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxAvatarRequestBytes))
            .RequireRateLimiting(RateLimits.Upload)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .WithName("UploadMyAvatar")
            .WithSummary("Upload a photo as my avatar")
            .WithDescription(
                "`multipart/form-data` with one file in the field `file`: JPEG, PNG or WebP (checked by the file's signature, " +
                "not its name or type), at most 5 MB. The photo is re-encoded (EXIF and GPS removed) to a 256 px square WebP " +
                "under a new random URL; the previous upload is deleted. Errors: 400 `validation` (no or empty file), 413 " +
                "`code` = `image-too-large`, 415 `code` = `unsupported-image` or `invalid-image`. 20 uploads an hour. Returns " +
                "the signed-in user (`avatar.url`).");

        me.MapPut("/avatar/preset", async (SetAvatarPresetRequest request, SetAvatarPresetHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<SetAvatarPresetRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .WithName("SetMyAvatarPreset")
            .WithSummary("Use a preset avatar")
            .WithDescription(
                "`presetId`: `tomato`, `avocado`, `carrot`, `egg`, `lemon`, `mushroom`, `pepper`, `broccoli`, `strawberry`, " +
                "`cheese`, `croissant` or `chef-hat` (400 otherwise). A previous upload is deleted. Returns the signed-in user.");

        me.MapDelete("/avatar", async (RemoveAvatarHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .RequireRateLimiting(RateLimits.Account)
            .WithName("RemoveMyAvatar")
            .WithSummary("Remove my avatar")
            .WithDescription("Back to the initial (`avatar.kind` = `none`); a previous upload is deleted. Returns the signed-in user.");

        me.MapPost("/email/confirm/resend", async (ResendEmailConfirmationHandler handler, HttpContext context, CancellationToken cancellationToken) =>
            {
                await handler.HandleAsync(context.GetExplicitRequestLanguage(), cancellationToken);
                return TypedResults.Accepted((string?)null);
            })
            .RequireRateLimiting(RateLimits.EmailConfirmation)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ResendEmailConfirmation")
            .WithSummary("E-mail the confirmation link again")
            .WithDescription(
                "202 (empty). At most one e-mail per 2 minutes (extra requests are accepted quietly) and 5 requests per 15 " +
                "minutes. Already confirmed: 409 `code` = `email-already-confirmed`. The e-mail's language: `?lang`, then " +
                "`Accept-Language`, then the account's.");

        me.MapPost("/2fa/start", async Task<Results<Ok<EnrolmentResponse>, ProblemHttpResult>> (
                StartTwoFactorRequest request,
                StartTwoFactorHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<StartTwoFactorRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("StartMyTwoFactor")
            .WithSummary("Start turning on two-factor authentication")
            .WithDescription(
                "Accounts with a password (`hasPassword`) send it: wrong → 400 `wrong-password` (counts toward the sign-in " +
                "throttle; 429 `locked-out` with `Retry-After` when it locks). Accounts without a password send `{}` but must " +
                "have signed in within the last 10 minutes, else 403 `code` = `reauthentication-required` (sign in again). " +
                "Returns the shared key and the `otpauth://` URI for the QR code (the same until confirmed). Already on: 409 " +
                "`code` = `two-factor-already-enabled`.");

        me.MapPost("/2fa/confirm", async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult>> (
                TotpCodeRequest request,
                ConfirmTwoFactorHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<TotpCodeRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ConfirmMyTwoFactor")
            .WithSummary("Turn on two-factor authentication with a first code")
            .WithDescription(
                "Turns 2FA on and returns 10 recovery codes: show them once (they are stored hashed). Every other session " +
                "of the account ends; this one stays. From the next sign-in a code is required. Wrong code: 400 " +
                "`wrong-code`. 409 `code` = `two-factor-not-started` (call `/me/2fa/start` first) or " +
                "`two-factor-already-enabled`.");

        me.MapPost("/2fa/disable", async Task<Results<Ok<CurrentUserDto>, ProblemHttpResult>> (
                DisableTwoFactorRequest request,
                DisableTwoFactorHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<DisableTwoFactorRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DisableMyTwoFactor")
            .WithSummary("Turn off two-factor authentication")
            .WithDescription(
                "Send exactly one of `code` (an authenticator code or an unused recovery code) and `password`. The " +
                "authenticator key and the recovery codes are dropped and every other session ends. Admin and SuperAdmin " +
                "accounts must keep 2FA: 403 `code` = `two-factor-required-for-role`. Off already: 409 `code` = " +
                "`two-factor-not-enabled`. Wrong code / password: 400 `wrong-code` / `wrong-password`. Returns the " +
                "signed-in user.");

        me.MapPost("/2fa/recovery-codes", async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult>> (
                TotpCodeRequest request,
                RegenerateRecoveryCodesHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<TotpCodeRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RegenerateMyRecoveryCodes")
            .WithSummary("Get new recovery codes")
            .WithDescription(
                "With a current authenticator code: replaces the recovery codes with 10 new ones (the old ones stop " +
                "working). Admins too. 2FA off: 409 `code` = `two-factor-not-enabled`. Wrong code: 400 `wrong-code`.");

        me.MapPost("/2fa/sms/start", async Task<Results<Ok<SmsCodeSentResponse>, ProblemHttpResult>> (
                StartTwoFactorRequest request,
                StartSmsEnrolmentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .RequireSmsTwoFactor()
            .WithValidation<StartTwoFactorRequest>()
            .RequireRateLimiting(RateLimits.Sms)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("StartMySmsTwoFactor")
            .WithSummary("Start turning on SMS two-factor authentication")
            .WithDescription(
                "Not available yet: 404 while SMS two-factor is switched off. User and Pro accounts only (Admin and above: 403 " +
                "`code` = `two-factor-sms-not-allowed-for-role`). Proves who is asking like `/me/2fa/start` (the password, or a " +
                "sign-in in the last 10 minutes for accounts without a password), then texts a 6-digit code to the profile's " +
                "phone and returns the masked number. At most 3 codes per 15 minutes, 30 s apart: 429 `sms-send-limit` with " +
                "`Retry-After`. No phone number: 409 `code` = `phone-number-missing`. Already on: 409 `code` = " +
                "`two-factor-already-enabled`. Wrong password: 400 `wrong-password`.");

        me.MapPost("/2fa/sms/confirm", async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult>> (
                SmsCodeRequest request,
                ConfirmSmsEnrolmentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                AuthEndpoints.Complete(context, await handler.HandleAsync(request, cancellationToken)))
            .RequireSmsTwoFactor()
            .WithValidation<SmsCodeRequest>()
            .RequireRateLimiting(RateLimits.Auth)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ConfirmMySmsTwoFactor")
            .WithSummary("Turn on SMS two-factor authentication with the texted code")
            .WithDescription(
                "Not available yet: 404 while SMS two-factor is switched off. Marks the phone number confirmed, turns 2FA on " +
                "with SMS codes and returns 10 recovery codes (show them once). Every other session of the account ends. From " +
                "the next sign-in, ask for a code with `POST /auth/login/2fa/sms/send`. Wrong or expired code: 400 " +
                "`wrong-code`. Same 403 / 409 rules as `/me/2fa/sms/start`.");
    }

    private static void MapPublic(RouteGroupBuilder v1)
    {
        v1.MapGet("/plans", async Task<Results<Ok<PlansResponse>, ValidationProblem>> (
                [FromQuery(Name = "country")] string? country,
                GetPlansHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new GetPlansQuery(context.GetExplicitRequestLanguage(), country);
                if (await ValidationFilter<GetPlansQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                // The answer depends on the caller (account region, their Shop the Fork switch) and the language: never a
                // shared cache. no-cache: the browser revalidates every time, so an Admin switch (Shop the Fork, checkout)
                // or a price-region change shows on the next request.
                context.Response.Headers.CacheControl = "private, no-cache";
                context.Response.Headers.Vary = "Authorization, Accept-Language";
                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithTags(PlansTag)
            .WithName("GetPlans")
            .WithSummary("Plan prices and limits")
            .WithDescription(
                "The Pro, Premium and Business prices of one price `region` (`europe` or `bulgaria`) in `currency`. Each " +
                "plan price has `taxInclusive`: Pro and Premium `price` is the **gross amount, VAT included** " +
                "(`taxInclusive` true; `pricesIncludeVat`, kept for them, is true): show it as is (\"incl. VAT\"). Business " +
                "`price` is **net, VAT excluded** (`taxInclusive` false): show \"excl. VAT\"; VAT is added where it applies " +
                "(e.g. Finland 25.5 %; reverse charge 0 % for an EU company with a VAT id). Format with " +
                "`Intl.NumberFormat`. Region: a signed-in caller gets their account's `priceRegion` (set once at " +
                "registration from the sign-up country; `?country` is ignored); a guest gets the region of `?country` " +
                "(two letters, e.g. the country picked in the sign-up wizard: `BG` → `bulgaria`), else of the request " +
                "language (`?lang`, then `Accept-Language`: `bg` → `bulgaria`), else `europe`. No IP lookup. Each plan " +
                "price: `price` per `period` (`month` or `year`), `monthlyEquivalent` (the yearly price ÷ 12, rounded to " +
                "cents) and `savePercent` (yearly vs 12 monthly payments, rounded half away from zero; 0 for monthly). " +
                "`businessMonthly` / `businessYearly` are per kitchen (B2B, sold to organizations). `trialDays`: the free " +
                "trial of a first paid plan. `limits`: per plan (`free`, `pro`, `premium`, `business`) `recipeSpins`, " +
                "`menuSpins` and `snapPhotos` per rolling 24 hours, `savedRecipes` and `savedMenus`, `customMenus` (named, " +
                "user-built menus) and `cookbooks` the account may keep, `plannerDaysAhead` (how many days after today the " +
                "meal planner accepts) and `extraFridges` (named fridges besides the main fridge); null = unlimited, 0 = not " +
                "included. Read every benefit number from here. `snapFridgeAvailable`: the plans include SnapMyFridge today " +
                "(false while it is switched off or in a limited beta; then do not list it as a benefit). " +
                "`shopTheForkEnabled`: \"Shop the Fork\" (the Smart Shopping Basket) is switched on for the caller, so show " +
                "its comparison row; signed in = the caller's effective switch (same as `capabilities.smartBasketEnabled` " +
                "on `GET /me`), guest = the global switch (Admin-saved, else configuration). Sent with `Cache-Control: " +
                "private, no-cache` (revalidated on every request, so a switch or region change shows at once) and " +
                "varies by `Authorization` and `Accept-Language`. Bad `country`: " +
                "400. Public, never behind the launch switch.");

        v1.MapGet("/media/{**key}", async Task<Results<FileStreamHttpResult, ProblemHttpResult>> (
                string key,
                GetMediaHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var image = await handler.HandleAsync(new MediaQuery(key), cancellationToken);
                if (image is null)
                {
                    return Problems.NotFound(context);
                }

                var headers = context.Response.Headers;
                headers.CacheControl = "public, max-age=31536000, immutable";
                headers.XContentTypeOptions = "nosniff";
                headers["Cross-Origin-Resource-Policy"] = "same-site";
                return TypedResults.Stream(image.Content, image.ContentType);
            })
            .Produces(StatusCodes.Status200OK, contentType: "image/webp")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithTags(MediaTag)
            .WithName("GetMedia")
            .WithSummary("A stored image (avatars and recipe photos)")
            .WithDescription(
                "Serves an image by its key, e.g. `avatars/{32 hex}.webp` (the `avatar.url` of `GET /me`) or " +
                "`recipes/{32 hex}.webp` (the `imageUrl` of a recipe card or page). Keys are random and " +
                "never reused, so the response is cached for a year (`immutable`). Anything that is not a well-formed key, " +
                "or an unknown key: 404. Public.");
    }

    private static JsonSerializerOptions? exportJson;

    /// <summary>The API's JSON options (camelCase, enums as strings), indented so the download is readable. Built once.</summary>
    private static JsonSerializerOptions ExportJson(HttpJsonOptions options) =>
        exportJson ??= new JsonSerializerOptions(options.SerializerOptions) { WriteIndented = true };
}
