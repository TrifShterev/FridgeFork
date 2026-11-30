using FluentValidation;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Site;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Localization;

namespace FridgeFork.Api.Http;

/// <summary>
/// Validates the endpoint argument of type <typeparamref name="T"/> with its FluentValidation validator and answers
/// 400 <c>validation</c> Problem Details (errors keyed by camelCase property path) when it fails.
/// </summary>
internal sealed class ValidationFilter<T> : IEndpointFilter
    where T : class
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValidateAsync(context, next, context.Arguments.OfType<T>().FirstOrDefault());
    }

    /// <summary>Validates <paramref name="argument"/> (e.g. built from <c>[AsParameters]</c>) and continues or answers 400.</summary>
    public static async ValueTask<object?> ValidateAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next, T? argument)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (argument is null)
        {
            return await next(context);
        }

        return await CheckAsync(context.HttpContext, argument) ?? await next(context);
    }

    /// <summary>
    /// Validates a model the endpoint composed itself (route + header + body): null when valid, otherwise the 400
    /// <c>validation</c> result to return.
    /// </summary>
    public static async Task<ValidationProblem?> CheckAsync(HttpContext httpContext, T model)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var validator = httpContext.RequestServices.GetRequiredService<IValidator<T>>();
        var result = await validator.ValidateAsync(model, httpContext.RequestAborted);
        if (result.IsValid)
        {
            return null;
        }

        var errors = result.Errors
            .GroupBy(e => JsonNames.CamelCasePath(e.PropertyName), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        var localizer = httpContext.RequestServices.GetRequiredService<IStringLocalizer<ProblemMessages>>();
        return TypedResults.ValidationProblem(
            errors,
            title: localizer[ProblemMessages.TitleValidation],
            type: ProblemTypes.Validation,
            instance: httpContext.Request.Path,
            extensions: ValidationCodes.ExtensionsFor(result.Errors));
    }
}

/// <summary>
/// Validation failures that carry a stable <c>code</c> for clients to branch on (e.g. <c>legal-documents-mismatch</c>):
/// the first such code goes into the 400 problem's <c>code</c> extension.
/// </summary>
internal static class ValidationCodes
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        FridgeFork.Application.Users.Legal.LegalProblemCodes.DocumentsMismatch,
        FridgeFork.Application.Users.Legal.LegalProblemCodes.VersionMismatch,
        FridgeFork.Application.Billing.BillingProblemCodes.ConsentWordingOutdated,
        FridgeFork.Application.Billing.BillingProblemCodes.PrepaidYearlyOnly,
    };

    /// <summary>The first known code among <paramref name="failures"/>, or null.</summary>
    public static string? CodeOf(IEnumerable<FluentValidation.Results.ValidationFailure> failures) =>
        failures.Select(f => f.ErrorCode).FirstOrDefault(code => code is not null && Known.Contains(code));

    /// <summary><c>{ "code": ... }</c> when a failure carries a known code; otherwise null.</summary>
    public static Dictionary<string, object?>? ExtensionsFor(IEnumerable<FluentValidation.Results.ValidationFailure> failures) =>
        CodeOf(failures) is { } code ? new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code } : null;
}

/// <summary>JSON (camelCase) names of C# property paths, for validation error keys and messages.</summary>
internal static class JsonNames
{
    /// <summary>"Items[0].ProductId" → "items[0].productId".</summary>
    public static string CamelCasePath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        var segments = path.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length > 0 && char.IsUpper(segment[0]))
            {
                segments[i] = char.ToLowerInvariant(segment[0]) + segment[1..];
            }
        }

        return string.Join('.', segments);
    }
}

/// <summary>
/// The launch switch: while <see cref="LaunchSettings.IsPublic"/> is false, answers non-admins with 403
/// <c>prelaunch</c> Problem Details. Put on every guest and registration endpoint (not on site-status, health or auth).
/// <see cref="EndpointFilterExtensions.RequireLaunched"/> with <c>allowSignedIn</c> lets every signed-in account through
/// (endpoints that signed-in features need before launch, such as the product picker of the recipe form).
/// </summary>
internal sealed class PrelaunchFilter(LaunchSettings launch, bool allowSignedIn) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var user = context.HttpContext.User;
        if (launch.IsPublic || user.IsInRole(Roles.Admin) || (allowSignedIn && user.Identity?.IsAuthenticated == true))
        {
            return await next(context);
        }

        return Problems.Create(
            context.HttpContext,
            StatusCodes.Status403Forbidden,
            ProblemTypes.Prelaunch,
            ProblemMessages.TitlePrelaunch,
            ProblemMessages.DetailPrelaunch);
    }
}

internal static class EndpointFilterExtensions
{
    /// <summary>Validates the <typeparamref name="T"/> argument with FluentValidation and documents the 400.</summary>
    public static RouteHandlerBuilder WithValidation<T>(this RouteHandlerBuilder builder)
        where T : class =>
        builder.AddEndpointFilter<ValidationFilter<T>>().ProducesValidationProblem();

    /// <summary>
    /// Applies the launch switch to every endpoint of the group and documents the 403. With
    /// <paramref name="allowSignedIn"/> every signed-in account passes too (not only admins).
    /// </summary>
    public static RouteGroupBuilder RequireLaunched(this RouteGroupBuilder group, bool allowSignedIn = false) =>
        group.AddEndpointFilterFactory((factory, next) =>
            {
                var filter = new PrelaunchFilter(factory.ApplicationServices.GetRequiredService<LaunchSettings>(), allowSignedIn);
                return invocation => filter.InvokeAsync(invocation, next);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden);
}

/// <summary>
/// The hidden SMS 2FA switch (<c>TwoFactor:Sms:Enabled</c>): while off, the endpoint answers 404 <c>not-found</c> as if it
/// did not exist. Read per request, so test hosts can override it.
/// </summary>
internal static class SmsTwoFactorFilter
{
    public static RouteHandlerBuilder RequireSmsTwoFactor(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter(async (context, next) =>
            {
                var options = context.HttpContext.RequestServices.GetRequiredService<FridgeFork.Application.Users.Auth.TwoFactorSmsOptions>();
                return options.Enabled ? await next(context) : Problems.NotFound(context.HttpContext);
            })
            .ProducesProblem(StatusCodes.Status404NotFound);
}
