using FridgeFork.Api.Localization;
using FridgeFork.Application.Common;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace FridgeFork.Api.Http;

/// <summary>
/// Stable Problem Details <c>type</c> URIs. Clients branch on the last path segment (never on <c>title</c>, which is
/// localized). The URIs identify the problem; they are not required to resolve.
/// <para>
/// The constants below are written against the default <see cref="Base"/>. On the wire, <see cref="Problems.Customize"/>
/// rebases them onto <c>{App:PublicWebBaseUrl}/problems/</c> when that setting is configured (read lazily, so test hosts
/// can override it); without it the default base stays.
/// </para>
/// </summary>
internal static class ProblemTypes
{
    public const string Base = "https://fridgefork.app/problems/";

    /// <summary>
    /// <paramref name="type"/> with <see cref="Base"/> replaced by <c>{publicWebBaseUrl}/problems/</c>; unchanged when
    /// <paramref name="publicWebBaseUrl"/> is null (not configured) or the type is not one of ours.
    /// </summary>
    public static string Rebase(string type, string? publicWebBaseUrl)
    {
        ArgumentNullException.ThrowIfNull(type);
        return publicWebBaseUrl is null || !type.StartsWith(Base, StringComparison.Ordinal)
            ? type
            : publicWebBaseUrl.TrimEnd('/') + "/problems/" + type[Base.Length..];
    }

    public const string BadRequest = Base + "bad-request";
    public const string Validation = Base + "validation";
    public const string Unauthorized = Base + "unauthorized";
    public const string Forbidden = Base + "forbidden";
    public const string NotFound = Base + "not-found";
    public const string MethodNotAllowed = Base + "method-not-allowed";
    public const string Conflict = Base + "conflict";
    public const string CountMismatch = Base + "count-mismatch";
    public const string PreconditionFailed = Base + "precondition-failed";
    public const string PayloadTooLarge = Base + "payload-too-large";
    public const string UnsupportedMediaType = Base + "unsupported-media-type";
    public const string TooManyRequests = Base + "too-many-requests";
    public const string MonthlyCap = Base + "monthly-cap";
    public const string Prelaunch = Base + "prelaunch";
    public const string CatalogueNotReady = Base + "catalogue-not-ready";
    public const string ServerError = Base + "server-error";
    public const string ServiceUnavailable = Base + "service-unavailable";
    public const string PreconditionRequired = Base + "precondition-required";

    // User-submitted recipes (/me/recipes, /admin/submissions).
    public const string UnsupportedLanguage = Base + "unsupported-language";
    public const string UserRecipeLimit = Base + "user-recipe-limit";
    public const string TranslationFailed = Base + "translation-failed";

    // Recipe comments (/recipes/{id}/comments, /me/comments).
    public const string CommentLimit = Base + "comment-limit";
    public const string CommentUnavailable = Base + "comment-unavailable";

    // Sign-in (POST /auth/*).
    public const string InvalidCredentials = Base + "invalid-credentials";
    public const string InvalidCode = Base + "invalid-code";
    public const string InvalidChallenge = Base + "invalid-challenge";
    public const string TurnstileFailed = Base + "turnstile-failed";
    public const string SessionExpired = Base + "session-expired";
    public const string LockedOut = Base + "locked-out";
    public const string InvalidOrigin = Base + "invalid-origin";

    // Self-service security changes (/me/2fa/*): the current password or code was wrong (400; the session is fine).
    public const string WrongPassword = Base + "wrong-password";
    public const string WrongCode = Base + "wrong-code";

    // SMS 2FA (hidden): too many SMS codes asked for (429 with Retry-After).
    public const string SmsSendLimit = Base + "sms-send-limit";

    // Password reset (POST /auth/password/reset).
    public const string InvalidToken = Base + "invalid-token";

    // Contact form (POST /contact): the mail transport failed, nothing was sent (503; try again later).
    public const string EmailUnavailable = Base + "email-unavailable";

    // SnapMyFridge (/me/fridge/scans): the daily scan limit (429 with Retry-After), and photo analysis unavailable (AI failure
    // after the fallback, or the monthly cap; 503 with Retry-After; no quota used).
    public const string ScanQuotaExceeded = Base + "scan-quota-exceeded";
    public const string ScanUnavailable = Base + "scan-unavailable";
    public const string InvalidImage = Base + "invalid-image";

    // Plan limits: the recipe or menu spins of the rolling 24-hour window are used up (POST /suggestions; 429 with
    // Retry-After). The saved-items cap is a 409 `conflict` with `code` = `saved-limit-reached`.
    public const string SpinQuotaExceeded = Base + "spin-quota-exceeded";

    // Billing: the payment provider (Stripe) failed or refused a call (502; nothing was charged by that request).
    public const string PaymentProviderError = Base + "payment-provider-error";

    // Billing: another change of the same subscription (usually a webhook) is still being saved (503 with Retry-After and
    // `code` = `billing-busy`): the same request can be sent again in a moment.
    public const string BillingBusy = Base + "billing-busy";

    // Billing: the provider's tax set-up is incomplete (Stripe Tax not activated), so no VAT-inclusive quote or checkout
    // is possible until an operator fixes it (503; nothing was charged).
    public const string TaxNotConfigured = Base + "tax-not-configured";

    // Billing: the provider cannot tax or bill the chosen billing country (e.g. US needs a postcode; 400 with `code` =
    // `billing-country-unsupported`; nothing was charged): choose another billing country.
    public const string BillingCountryUnsupported = Base + "billing-country-unsupported";

    /// <summary>The generic type and title key for a status code.</summary>
    public static (string Type, string TitleKey) ForStatus(int status) => status switch
    {
        StatusCodes.Status400BadRequest => (BadRequest, ProblemMessages.TitleBadRequest),
        StatusCodes.Status401Unauthorized => (Unauthorized, ProblemMessages.TitleUnauthorized),
        StatusCodes.Status403Forbidden => (Forbidden, ProblemMessages.TitleForbidden),
        StatusCodes.Status404NotFound => (NotFound, ProblemMessages.TitleNotFound),
        StatusCodes.Status405MethodNotAllowed => (MethodNotAllowed, ProblemMessages.TitleMethodNotAllowed),
        StatusCodes.Status409Conflict => (Conflict, ProblemMessages.TitleConflict),
        StatusCodes.Status412PreconditionFailed => (PreconditionFailed, ProblemMessages.TitlePreconditionFailed),
        StatusCodes.Status413PayloadTooLarge => (PayloadTooLarge, ProblemMessages.TitlePayloadTooLarge),
        StatusCodes.Status415UnsupportedMediaType => (UnsupportedMediaType, ProblemMessages.TitleUnsupportedMediaType),
        StatusCodes.Status428PreconditionRequired => (PreconditionRequired, ProblemMessages.TitlePreconditionRequired),
        StatusCodes.Status429TooManyRequests => (TooManyRequests, ProblemMessages.TitleTooManyRequests),
        StatusCodes.Status503ServiceUnavailable => (ServiceUnavailable, ProblemMessages.TitleServiceUnavailable),
        >= 500 => (ServerError, ProblemMessages.TitleServerError),
        _ => (Base + status.ToString(System.Globalization.CultureInfo.InvariantCulture), ProblemMessages.TitleBadRequest),
    };
}

/// <summary>Builds localized Problem Details results. <c>traceId</c> is added by the Problem Details service.</summary>
internal static class Problems
{
    public static ProblemHttpResult Create(
        HttpContext context,
        int status,
        string type,
        string titleKey,
        string? detailKey = null,
        IDictionary<string, object?>? extensions = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var localizer = context.RequestServices.GetRequiredService<IStringLocalizer<ProblemMessages>>();
        var problem = new ProblemDetails
        {
            Status = status,
            Type = type,
            Title = localizer[titleKey].Value,
            Detail = detailKey is null ? null : localizer[detailKey].Value,
            Instance = context.Request.Path,
        };

        if (extensions is not null)
        {
            foreach (var (key, value) in extensions)
            {
                problem.Extensions[key] = value;
            }
        }

        return TypedResults.Problem(problem);
    }

    public static ProblemHttpResult NotFound(HttpContext context, string titleKey = ProblemMessages.TitleNotFound) =>
        Create(context, StatusCodes.Status404NotFound, ProblemTypes.NotFound, titleKey);

    /// <summary>
    /// Fills in what framework-generated problems (404 for unknown routes, binding 400s, unhandled 500s) lack:
    /// our stable type URI, a localized title and the request path. Problems that already carry one of our type
    /// URIs keep their title. Every one of our type URIs is then rebased onto <c>App:PublicWebBaseUrl</c>
    /// (<see cref="ProblemTypes.Rebase"/>), read lazily from the registered <see cref="AppOptions"/>.
    /// </summary>
    public static void Customize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problem = context.ProblemDetails;
        problem.Instance ??= context.HttpContext.Request.Path;
        var publicBase = context.HttpContext.RequestServices.GetService<AppOptions>()?.NormalizedBaseUrl();
        var rebasedPrefix = publicBase is null ? null : publicBase + "/problems/";
        var isOurs = problem.Type is { } current
            && (current.StartsWith(ProblemTypes.Base, StringComparison.Ordinal)
                || (rebasedPrefix is not null && current.StartsWith(rebasedPrefix, StringComparison.Ordinal)));
        if (!isOurs)
        {
            FillIn(context, problem);
        }

        problem.Type = ProblemTypes.Rebase(problem.Type!, publicBase);
    }

    private static void FillIn(ProblemDetailsContext context, ProblemDetails problem)
    {
        var status = problem.Status ?? context.HttpContext.Response.StatusCode;
        var (type, titleKey) = problem is HttpValidationProblemDetails
            ? (ProblemTypes.Validation, ProblemMessages.TitleValidation)
            : ProblemTypes.ForStatus(status);

        var localizer = context.HttpContext.RequestServices.GetRequiredService<IStringLocalizer<ProblemMessages>>();
        problem.Type = type;
        problem.Title = localizer[titleKey];

        // Never echo framework or exception text to clients.
        problem.Detail = null;
        problem.Extensions.Remove("exception");
    }
}
