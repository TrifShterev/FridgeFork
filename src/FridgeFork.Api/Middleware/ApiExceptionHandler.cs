using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Admin.Ai;
using FridgeFork.Application.Admin.Nutrition;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Spins;
using FridgeFork.Application.Vision;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Application.Users.Auth;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace FridgeFork.Api.Middleware;

/// <summary>
/// Maps Application exceptions (and Development-only binding exceptions) to Problem Details with fixed status codes
/// and stable type URIs. Anything else is left to the default handler (500 <c>server-error</c>, no exception text).
/// Exception messages are never sent.
/// </summary>
internal sealed partial class ApiExceptionHandler(
    IProblemDetailsService problemDetails,
    IStringLocalizer<ProblemMessages> localizer,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public const int CatalogueRetryAfterSeconds = 5;

    /// <summary>Retry-After of a failed translation retry (503 <c>translation-failed</c>).</summary>
    public const int TranslationRetryAfterSeconds = 60;

    /// <summary>Retry-After when no vision model could analyse a fridge photo (503 <c>scan-unavailable</c>).</summary>
    public const int ScanRetryAfterSeconds = 30;

    /// <summary>Retry-After while another change of the same subscription is being saved (503 <c>billing-busy</c>).</summary>
    public const int BillingBusyRetryAfterSeconds = 5;

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is ValidationException validation)
        {
            return await WriteValidationAsync(httpContext, validation);
        }

        if (exception is AiConfigRejectedException rejected)
        {
            return await WriteAiRejectedAsync(httpContext, rejected);
        }

        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal);
        (int Status, string Type, string Title, string? Detail)? mapped = exception switch
        {
            CatalogueNotReadyException => (StatusCodes.Status503ServiceUnavailable, ProblemTypes.CatalogueNotReady,
                ProblemMessages.TitleCatalogueNotReady, ProblemMessages.DetailCatalogueNotReady),
            ConcurrencyConflictException => (StatusCodes.Status412PreconditionFailed, ProblemTypes.PreconditionFailed,
                ProblemMessages.TitlePreconditionFailed, null),
            CountMismatchException mismatch => Count(mismatch, extensions),
            SubmissionLimitException limit => SubmissionLimit(limit, extensions),
            CommentLimitException commentLimit => CommentLimit(commentLimit, extensions),
            CommentUnavailableException => CommentUnavailable(extensions),
            SmsSendLimitException smsLimit => SmsSendLimit(smsLimit, extensions),
            ScanQuotaExceededException scanQuota => ScanQuota(scanQuota, extensions),
            SpinQuotaExceededException spinQuota => SpinQuota(spinQuota, extensions),
            SavedLimitReachedException savedLimit => SavedLimit(savedLimit, extensions),
            CompanyUserLimitReachedException companyLimit => CompanyUserLimit(companyLimit, extensions),
            PlannerHorizonExceededException horizon => PlannerHorizon(horizon, extensions),
            ScanUnavailableException scanUnavailable => ScanUnavailable(scanUnavailable.RetryAfter, extensions),
            AiAdminUnavailableException aiUnavailable => AiUnavailable(aiUnavailable, extensions),
            NutritionReviewUnavailableException => NutritionReviewUnavailable(extensions),
            FridgeVisionUnavailableException => ScanUnavailable(TimeSpan.FromSeconds(ScanRetryAfterSeconds), extensions),
            UnsupportedLanguageException unsupported => Unsupported(unsupported, extensions),
            TranslationFailedException => (StatusCodes.Status503ServiceUnavailable, ProblemTypes.TranslationFailed,
                ProblemMessages.TitleTranslationFailed, ProblemMessages.DetailTranslationFailed),
            PaymentTaxNotConfiguredException => TaxNotConfigured(extensions),
            PaymentCountryUnsupportedException => CountryUnsupported(extensions),
            PaymentProviderException => PaymentProvider(extensions),
            BillingBusyException => BillingBusy(extensions),
            RefundExceedsRemainingException exceeds => RefundExceeds(exceeds, extensions),
            BusinessSubscriptionEndingException ending => BusinessSubscriptionEnding(ending, extensions),
            WebhookSignatureException => (StatusCodes.Status400BadRequest, ProblemTypes.BadRequest, ProblemMessages.TitleBadRequest, null),
            StateConflictException conflict => Conflict(conflict, extensions),
            ActionForbiddenException forbidden => Forbidden(forbidden, extensions),
            ImageRejectedException image => Image(image, extensions),
            EntityNotFoundException => (StatusCodes.Status404NotFound, ProblemTypes.NotFound, ProblemMessages.TitleNotFound, null),
            AccessDeniedException { IsAuthenticated: false } => (StatusCodes.Status401Unauthorized, ProblemTypes.Unauthorized,
                ProblemMessages.TitleUnauthorized, null),
            AccessDeniedException => (StatusCodes.Status403Forbidden, ProblemTypes.Forbidden, ProblemMessages.TitleForbidden, null),
            PreconditionRequiredException => (StatusCodes.Status428PreconditionRequired, ProblemTypes.PreconditionRequired,
                ProblemMessages.TitlePreconditionRequired, ProblemMessages.DetailPreconditionRequired),
            // Binding failures (malformed JSON, missing required members, oversized body). Minimal APIs throw these
            // only in Development (RouteHandlerOptions.ThrowOnBadRequest); elsewhere they answer the same status
            // directly. Mapping them keeps Development at 400/413 instead of 500.
            BadHttpRequestException badRequest => BadRequest(badRequest),
            _ => null,
        };

        if (mapped is not { } problem)
        {
            return false;
        }

        LogMapped(logger, exception.GetType().Name, problem.Status);
        if (exception is CatalogueNotReadyException)
        {
            httpContext.Response.Headers.RetryAfter = CatalogueRetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is BillingBusyException)
        {
            httpContext.Response.Headers.RetryAfter = BillingBusyRetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is TranslationFailedException)
        {
            httpContext.Response.Headers.RetryAfter = TranslationRetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is SmsSendLimitException smsLimitHit)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds(smsLimitHit.RetryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is ScanQuotaExceededException scanQuotaHit)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds(scanQuotaHit.RetryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is SpinQuotaExceededException spinQuotaHit)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds(spinQuotaHit.RetryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is ScanUnavailableException scanUnavailableHit)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds(scanUnavailableHit.RetryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is FridgeVisionUnavailableException)
        {
            httpContext.Response.Headers.RetryAfter = ScanRetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is CommentLimitException commentLimitHit)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds(commentLimitHit.RetryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        httpContext.Response.StatusCode = problem.Status;
        var details = new ProblemDetails
        {
            Status = problem.Status,
            Type = problem.Type,
            Title = localizer[problem.Title].Value,
            Detail = exception is BusinessSubscriptionEndingException { EndsAtUtc: { } endsAt }
                ? localizer[ProblemMessages.DetailBusinessSubscriptionEnding, endsAt.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture)].Value
                : problem.Detail is null ? null : localizer[problem.Detail].Value,
            Instance = httpContext.Request.Path,
        };
        foreach (var (key, value) in extensions)
        {
            details.Extensions[key] = value;
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = details,
            Exception = exception,
        });
    }

    /// <summary>A rule only the handler can check (e.g. a step number that is not part of the recipe): 400 <c>validation</c>.</summary>
    private async ValueTask<bool> WriteValidationAsync(HttpContext httpContext, ValidationException validation)
    {
        LogMapped(logger, nameof(ValidationException), StatusCodes.Status400BadRequest);
        var errors = validation.Errors
            .GroupBy(e => JsonNames.CamelCasePath(e.PropertyName), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        var details = new HttpValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Type = ProblemTypes.Validation,
            Title = localizer[ProblemMessages.TitleValidation].Value,
            Instance = httpContext.Request.Path,
        };
        if (ValidationCodes.CodeOf(validation.Errors) is { } code)
        {
            details.Extensions["code"] = code;
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = details,
            Exception = validation,
        });
    }

    /// <summary>
    /// An AI Management change the rules refuse: 422 <c>validation</c> with the field errors, <c>code</c>
    /// (<c>ai-model-incompatible</c>, <c>ai-model-not-tested</c>, <c>ai-model-unknown</c>, <c>ai-model-not-in-catalogue</c>) and,
    /// for compatibility errors, every finding in <c>issues</c>.
    /// </summary>
    private async ValueTask<bool> WriteAiRejectedAsync(HttpContext httpContext, AiConfigRejectedException rejected)
    {
        LogMapped(logger, nameof(AiConfigRejectedException), StatusCodes.Status422UnprocessableEntity);
        var errors = rejected.Errors
            .GroupBy(e => e.Field, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Message).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        httpContext.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        var details = new HttpValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Type = ProblemTypes.Validation,
            Title = localizer[ProblemMessages.TitleValidation].Value,
            Instance = httpContext.Request.Path,
        };
        details.Extensions["code"] = rejected.Code;
        if (rejected.Issues.Count > 0)
        {
            details.Extensions["issues"] = rejected.Issues;
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = details,
            Exception = rejected,
        });
    }

    /// <summary>The AI configuration or the provider's catalogue cannot be read: 503 with <c>code</c>.</summary>
    private static (int, string, string, string?) AiUnavailable(AiAdminUnavailableException unavailable, Dictionary<string, object?> extensions)
    {
        extensions["code"] = unavailable.Code;
        return (StatusCodes.Status503ServiceUnavailable, ProblemTypes.ServiceUnavailable, ProblemMessages.TitleServiceUnavailable, null);
    }

    /// <summary>A port of the nutrition review is not registered yet: 503 <c>nutrition-review-unavailable</c>.</summary>
    private static (int, string, string, string?) NutritionReviewUnavailable(Dictionary<string, object?> extensions)
    {
        extensions["code"] = NutritionReviewUnavailableException.ProblemCode;
        return (StatusCodes.Status503ServiceUnavailable, ProblemTypes.ServiceUnavailable, ProblemMessages.TitleServiceUnavailable, null);
    }

    private static (int, string, string, string?) Count(CountMismatchException mismatch, Dictionary<string, object?> extensions)
    {
        extensions["expectedCount"] = mismatch.Expected;
        extensions["actualCount"] = mismatch.Actual;
        return (StatusCodes.Status409Conflict, ProblemTypes.CountMismatch, ProblemMessages.TitleCountMismatch, ProblemMessages.DetailCountMismatch);
    }

    private static (int, string, string, string?) SubmissionLimit(SubmissionLimitException limit, Dictionary<string, object?> extensions)
    {
        extensions["limit"] = limit.Limit;
        return (StatusCodes.Status429TooManyRequests, ProblemTypes.UserRecipeLimit, ProblemMessages.TitleUserRecipeLimit, ProblemMessages.DetailUserRecipeLimit);
    }

    private static (int, string, string, string?) CommentLimit(CommentLimitException limit, Dictionary<string, object?> extensions)
    {
        extensions["code"] = CommentProblemCodes.CommentLimit;
        extensions["limit"] = limit.Limit;
        extensions["windowMinutes"] = limit.WindowMinutes;
        extensions["retryAfterSeconds"] = RetryAfterSeconds(limit.RetryAfter);
        return (StatusCodes.Status429TooManyRequests, ProblemTypes.CommentLimit, ProblemMessages.TitleCommentLimit, ProblemMessages.DetailCommentLimit);
    }

    private static (int, string, string, string?) CommentUnavailable(Dictionary<string, object?> extensions)
    {
        extensions["code"] = CommentProblemCodes.CommentUnavailable;
        return (StatusCodes.Status409Conflict, ProblemTypes.CommentUnavailable, ProblemMessages.TitleCommentUnavailable, null);
    }

    /// <summary>Whole seconds, rounded up, at least 1.</summary>
    private static int RetryAfterSeconds(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));

    private static (int, string, string, string?) Unsupported(UnsupportedLanguageException unsupported, Dictionary<string, object?> extensions)
    {
        extensions["detectedLanguage"] = unsupported.DetectedLanguage;
        return (StatusCodes.Status422UnprocessableEntity, ProblemTypes.UnsupportedLanguage, ProblemMessages.TitleUnsupportedLanguage, ProblemMessages.DetailUnsupportedLanguage);
    }

    private static (int, string, string, string?) BadRequest(BadHttpRequestException badRequest)
    {
        var status = badRequest.StatusCode is >= 400 and < 500 ? badRequest.StatusCode : StatusCodes.Status400BadRequest;
        var (type, titleKey) = ProblemTypes.ForStatus(status);
        return (status, type, titleKey, null);
    }

    private static (int, string, string, string?) Forbidden(ActionForbiddenException forbidden, Dictionary<string, object?> extensions)
    {
        extensions["code"] = forbidden.Code;
        var detail = forbidden.Code switch
        {
            ForbiddenCodes.TwoFactorSmsNotAllowedForRole => ProblemMessages.DetailTwoFactorSmsNotAllowedForRole,
            ForbiddenCodes.FeatureRequiresPro => ProblemMessages.DetailFeatureRequiresPro,
            ForbiddenCodes.FeatureDisabled => ProblemMessages.DetailFeatureDisabled,
            ForbiddenCodes.FeatureInBeta => ProblemMessages.DetailFeatureInBeta,
            _ => null,
        };
        var title = forbidden.Code == ForbiddenCodes.FeatureInBeta ? ProblemMessages.TitleFeatureInBeta : ProblemMessages.TitleForbidden;
        return (StatusCodes.Status403Forbidden, ProblemTypes.Forbidden, title, detail);
    }

    private static (int, string, string, string?) ScanQuota(ScanQuotaExceededException limit, Dictionary<string, object?> extensions)
    {
        extensions["code"] = ScanProblemCodes.ScanQuotaExceeded;
        extensions["limit"] = limit.Limit;
        extensions["used"] = limit.Used;
        extensions["resetsAt"] = limit.ResetsAt;
        extensions["retryAfterSeconds"] = RetryAfterSeconds(limit.RetryAfter);
        return (StatusCodes.Status429TooManyRequests, ProblemTypes.ScanQuotaExceeded, ProblemMessages.TitleScanQuotaExceeded, ProblemMessages.DetailScanQuotaExceeded);
    }

    private static (int, string, string, string?) SpinQuota(SpinQuotaExceededException limit, Dictionary<string, object?> extensions)
    {
        extensions["code"] = SpinProblemCodes.SpinQuotaExceeded;
        extensions["section"] = SpinRules.WireName(limit.Section);
        extensions["limit"] = limit.Limit;
        extensions["used"] = limit.Used;
        extensions["resetsAt"] = limit.ResetsAt;
        extensions["retryAfterSeconds"] = RetryAfterSeconds(limit.RetryAfter);
        return (StatusCodes.Status429TooManyRequests, ProblemTypes.SpinQuotaExceeded, ProblemMessages.TitleSpinQuotaExceeded, ProblemMessages.DetailSpinQuotaExceeded);
    }

    private static (int, string, string, string?) SavedLimit(SavedLimitReachedException limit, Dictionary<string, object?> extensions)
    {
        extensions["code"] = SavedProblemCodes.SavedLimitReached;
        extensions["kind"] = limit.KindName;
        extensions["limit"] = limit.Limit;
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, ProblemMessages.TitleSavedLimitReached, null);
    }

    private static (int, string, string, string?) CompanyUserLimit(CompanyUserLimitReachedException limit, Dictionary<string, object?> extensions)
    {
        extensions["code"] = CompanyProblemCodes.CompanyUserLimitReached;
        extensions["limit"] = limit.Limit;
        extensions["used"] = limit.Used;
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, ProblemMessages.TitleCompanyUserLimitReached, null);
    }

    private static (int, string, string, string?) PlannerHorizon(PlannerHorizonExceededException horizon, Dictionary<string, object?> extensions)
    {
        extensions["code"] = KitchenProblemCodes.PlannerHorizonExceeded;
        extensions["plannerDaysAhead"] = horizon.DaysAhead;
        extensions["lastPlannableDate"] = horizon.LastPlannableDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, ProblemMessages.TitlePlannerHorizonExceeded, null);
    }

    private static (int, string, string, string?) ScanUnavailable(TimeSpan retryAfter, Dictionary<string, object?> extensions)
    {
        extensions["code"] = ScanProblemCodes.ScanUnavailable;
        extensions["retryAfterSeconds"] = RetryAfterSeconds(retryAfter);
        return (StatusCodes.Status503ServiceUnavailable, ProblemTypes.ScanUnavailable, ProblemMessages.TitleScanUnavailable, ProblemMessages.DetailScanUnavailable);
    }

    private static (int, string, string, string?) SmsSendLimit(SmsSendLimitException limit, Dictionary<string, object?> extensions)
    {
        extensions["code"] = "sms-send-limit";
        extensions["retryAfterSeconds"] = RetryAfterSeconds(limit.RetryAfter);
        return (StatusCodes.Status429TooManyRequests, ProblemTypes.SmsSendLimit, ProblemMessages.TitleSmsSendLimit, ProblemMessages.DetailSmsSendLimit);
    }

    private static (int, string, string, string?) Image(ImageRejectedException image, Dictionary<string, object?> extensions)
    {
        extensions["code"] = image.Code;
        return image.Rejection switch
        {
            ImageRejection.TooLarge => (StatusCodes.Status413PayloadTooLarge, ProblemTypes.PayloadTooLarge, ProblemMessages.TitlePayloadTooLarge, null),
            ImageRejection.Empty => (StatusCodes.Status400BadRequest, ProblemTypes.BadRequest, ProblemMessages.TitleBadRequest, null),
            ImageRejection.Invalid when image.InvalidIsBadRequest =>
                (StatusCodes.Status400BadRequest, ProblemTypes.InvalidImage, ProblemMessages.TitleInvalidImage, null),
            _ => (StatusCodes.Status415UnsupportedMediaType, ProblemTypes.UnsupportedMediaType, ProblemMessages.TitleUnsupportedMediaType, null),
        };
    }

    private static (int, string, string, string?) PaymentProvider(Dictionary<string, object?> extensions)
    {
        extensions["code"] = BillingProblemCodes.PaymentProviderError;
        return (StatusCodes.Status502BadGateway, ProblemTypes.PaymentProviderError, ProblemMessages.TitlePaymentProviderError, null);
    }

    private static (int, string, string, string?) BillingBusy(Dictionary<string, object?> extensions)
    {
        extensions["code"] = BillingProblemCodes.BillingBusy;
        return (StatusCodes.Status503ServiceUnavailable, ProblemTypes.BillingBusy, ProblemMessages.TitleBillingBusy, null);
    }

    /// <summary>The provider's tax set-up is incomplete (operator fix; the gateway logged a warning). No Retry-After: it is not transient.</summary>
    private static (int, string, string, string?) TaxNotConfigured(Dictionary<string, object?> extensions)
    {
        extensions["code"] = BillingProblemCodes.TaxNotConfigured;
        return (StatusCodes.Status503ServiceUnavailable, ProblemTypes.TaxNotConfigured, ProblemMessages.TitleTaxNotConfigured, ProblemMessages.DetailTaxNotConfigured);
    }

    /// <summary>The provider cannot tax or bill the chosen billing country (a user fix: pick another country). Nothing was charged.</summary>
    private static (int, string, string, string?) CountryUnsupported(Dictionary<string, object?> extensions)
    {
        extensions["code"] = BillingProblemCodes.BillingCountryUnsupported;
        return (StatusCodes.Status400BadRequest, ProblemTypes.BillingCountryUnsupported,
            ProblemMessages.TitleBillingCountryUnsupported, ProblemMessages.DetailBillingCountryUnsupported);
    }

    private static (int, string, string, string?) RefundExceeds(RefundExceedsRemainingException exceeds, Dictionary<string, object?> extensions)
    {
        extensions["code"] = BillingProblemCodes.RefundExceedsRemaining;
        extensions["remaining"] = exceeds.Remaining;
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, ProblemMessages.TitleConflict, null);
    }

    /// <summary>The cancelled Business subscription still runs: 409 with <c>endsAt</c> (UTC), when a new link becomes possible.</summary>
    private static (int, string, string, string?) BusinessSubscriptionEnding(BusinessSubscriptionEndingException ending, Dictionary<string, object?> extensions)
    {
        extensions["code"] = BillingProblemCodes.BusinessSubscriptionEnding;
        extensions["endsAt"] = Utc.From(ending.EndsAtUtc);
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, ProblemMessages.TitleBusinessSubscriptionEnding, null);
    }

    private static (int, string, string, string?) Conflict(StateConflictException conflict, Dictionary<string, object?> extensions)
    {
        extensions["code"] = conflict.Code;
        var title = conflict.Code switch
        {
            FridgeProblemCodes.FridgeFull => ProblemMessages.TitleFridgeFull,
            ScanProblemCodes.ScanAlreadyConfirmed => ProblemMessages.TitleScanAlreadyConfirmed,
            ScanProblemCodes.ScanNotConfirmable => ProblemMessages.TitleScanNotConfirmable,
            UserProblemCodes.UserHasAdminHistory => ProblemMessages.TitleUserHasAdminHistory,
            KitchenProblemCodes.MealPlanDayFull => ProblemMessages.TitleMealPlanDayFull,
            FridgeProblemCodes.FridgeNameTaken => ProblemMessages.TitleFridgeNameTaken,
            FridgeProblemCodes.MainFridge => ProblemMessages.TitleMainFridge,
            RatingProblemCodes.RatingOwnRecipe => ProblemMessages.TitleRatingOwnRecipe,
            BillingProblemCodes.OrganizationSubscription => ProblemMessages.TitleOrganizationSubscription,
            BillingProblemCodes.NoCompanyAdmin => ProblemMessages.TitleNoCompanyAdmin,
            CompanyProblemCodes.LastOwnerWithSubscription => ProblemMessages.TitleLastOwnerWithSubscription,
            BillingProblemCodes.BusinessSubscriptionExists => ProblemMessages.TitleBusinessSubscriptionExists,
            BillingProblemCodes.NoBusinessSubscription => ProblemMessages.TitleNoBusinessSubscription,
            BillingProblemCodes.OrganizationInactive => ProblemMessages.TitleOrganizationInactive,
            _ => ProblemMessages.TitleConflict,
        };
        var detail = conflict.Code == CompanyProblemCodes.LastOwnerWithSubscription ? ProblemMessages.DetailLastOwnerWithSubscription : null;
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, title, detail);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Mapped {ExceptionType} to HTTP {StatusCode}")]
    private static partial void LogMapped(ILogger logger, string exceptionType, int statusCode);
}
