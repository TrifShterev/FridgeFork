using System.Globalization;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using Microsoft.Net.Http.Headers;

namespace FridgeFork.Api.Http;

/// <summary>The language of the current request, and the one the response is actually in.</summary>
internal sealed class RequestLanguageFeature(Language requested)
{
    public Language Requested { get; } = requested;

    /// <summary>Written to <c>Content-Language</c>. Defaults to <see cref="Requested"/>.</summary>
    public Language Served { get; set; } = requested;
}

/// <summary>
/// Resolves the request language: <c>?lang=bg|en|fi</c>, then the best supported <c>Accept-Language</c> entry (by
/// quality; region subtags ignored, so <c>en-GB</c> is English), then <c>bg</c>. An unsupported <c>?lang=</c> value
/// is ignored, not rejected. Sets the UI culture (localized Problem Details and validation messages) and adds
/// <c>Content-Language</c> and <c>Vary: Accept-Language</c> to the response.
/// <para>Registered first in the pipeline, so error responses written by outer middleware are localized too.</para>
/// </summary>
internal sealed class RequestLanguageMiddleware(RequestDelegate next)
{
    public const string QueryKey = "lang";

    public Task InvokeAsync(HttpContext context)
    {
        var feature = new RequestLanguageFeature(Resolve(context.Request));
        context.Features.Set(feature);

        var culture = CultureInfo.GetCultureInfo(feature.Requested.ToCode());
        CultureInfo.CurrentUICulture = culture;

        context.Response.OnStarting(static state =>
        {
            var (httpContext, languageFeature) = ((HttpContext, RequestLanguageFeature))state;
            var headers = httpContext.Response.Headers;
            headers.ContentLanguage = languageFeature.Served.ToCode();
            headers.Append(HeaderNames.Vary, HeaderNames.AcceptLanguage);
            return Task.CompletedTask;
        }, (context, feature));

        return next(context);
    }

    public static Language Resolve(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (LanguageCodes.TryParse(request.Query[QueryKey].ToString(), out var fromQuery))
        {
            return fromQuery;
        }

        var acceptLanguage = request.GetTypedHeaders().AcceptLanguage;
        if (acceptLanguage is { Count: > 0 })
        {
            foreach (var entry in acceptLanguage
                .Where(v => v.Quality is null or > 0)
                .OrderByDescending(v => v.Quality ?? 1))
            {
                if (LanguageCodes.TryParse(entry.Value.Value, out var fromHeader))
                {
                    return fromHeader;
                }
            }
        }

        return LanguageCodes.Default;
    }
}

internal static class RequestLanguageExtensions
{
    /// <summary>The resolved request language (bg when the middleware did not run).</summary>
    public static Language GetRequestLanguage(this HttpContext context) =>
        context.Features.Get<RequestLanguageFeature>()?.Requested ?? LanguageCodes.Default;

    /// <summary>Overrides <c>Content-Language</c>, e.g. when a recipe falls back to its source language.</summary>
    public static void SetServedLanguage(this HttpContext context, Language language)
    {
        if (context.Features.Get<RequestLanguageFeature>() is { } feature)
        {
            feature.Served = language;
        }
    }

    public static IApplicationBuilder UseRequestLanguage(this IApplicationBuilder app) =>
        app.UseMiddleware<RequestLanguageMiddleware>();
}
