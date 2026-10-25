using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace FridgeFork.Api.Middleware;

/// <summary>
/// Maps Application exceptions to Problem Details with fixed status codes and stable type URIs. Anything else is
/// left to the default handler (500 <c>server-error</c>, no exception text). Exception messages are never sent.
/// </summary>
internal sealed partial class ApiExceptionHandler(
    IProblemDetailsService problemDetails,
    IStringLocalizer<ProblemMessages> localizer,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public const int CatalogueRetryAfterSeconds = 5;

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal);
        (int Status, string Type, string Title, string? Detail)? mapped = exception switch
        {
            CatalogueNotReadyException => (StatusCodes.Status503ServiceUnavailable, ProblemTypes.CatalogueNotReady,
                ProblemMessages.TitleCatalogueNotReady, ProblemMessages.DetailCatalogueNotReady),
            ConcurrencyConflictException => (StatusCodes.Status412PreconditionFailed, ProblemTypes.PreconditionFailed,
                ProblemMessages.TitlePreconditionFailed, null),
            CountMismatchException mismatch => Count(mismatch, extensions),
            StateConflictException conflict => Conflict(conflict, extensions),
            EntityNotFoundException => (StatusCodes.Status404NotFound, ProblemTypes.NotFound, ProblemMessages.TitleNotFound, null),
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

        httpContext.Response.StatusCode = problem.Status;
        var details = new ProblemDetails
        {
            Status = problem.Status,
            Type = problem.Type,
            Title = localizer[problem.Title].Value,
            Detail = problem.Detail is null ? null : localizer[problem.Detail].Value,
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

    private static (int, string, string, string?) Count(CountMismatchException mismatch, Dictionary<string, object?> extensions)
    {
        extensions["expectedCount"] = mismatch.Expected;
        extensions["actualCount"] = mismatch.Actual;
        return (StatusCodes.Status409Conflict, ProblemTypes.CountMismatch, ProblemMessages.TitleCountMismatch, ProblemMessages.DetailCountMismatch);
    }

    private static (int, string, string, string?) Conflict(StateConflictException conflict, Dictionary<string, object?> extensions)
    {
        extensions["code"] = conflict.Code;
        return (StatusCodes.Status409Conflict, ProblemTypes.Conflict, ProblemMessages.TitleConflict, null);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Mapped {ExceptionType} to HTTP {StatusCode}")]
    private static partial void LogMapped(ILogger logger, string exceptionType, int statusCode);
}
