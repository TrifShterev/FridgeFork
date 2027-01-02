using FridgeFork.Api.Auth;
using FridgeFork.Api.Http;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Auth.External;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The account page's connected sign-in methods (<c>/me/logins</c>): list, connect and disconnect Google, Facebook and Apple.
/// Connecting is a browser round-trip that starts here and continues at <c>/auth/external/{provider}/start?link=true</c>
/// (<see cref="AccountEndpoints"/>). Every response is <c>no-store</c>.
/// </summary>
internal static class ConnectedLoginEndpoints
{
    public static RouteGroupBuilder MapConnectedLogins(this RouteGroupBuilder v1)
    {
        var logins = v1.MapGroup("/me/logins")
            .WithTags(AuthEndpoints.MeTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        logins.MapGet(string.Empty, async (GetConnectedLoginsHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetMyLogins")
            .WithSummary("My sign-in methods")
            .WithDescription(
                "`hasPassword`, and `methods`: every provider that is switched on plus any other one still connected, in the " +
                "order `google`, `facebook`, `apple`. `linked`: connected to this account. `canLink`: offer \"Connect\" (false " +
                "for Admin and SuperAdmin accounts, which cannot sign in with a provider, and while the account's e-mail is not " +
                "confirmed: `emailConfirmed` of `GET /me`). `canUnlink`: offer \"Disconnect\" " +
                "(false for the last way to sign in). Which login is connected is not told: no e-mail and no provider id.");

        logins.MapPost("/{provider}/link", async Task<Results<Ok<LinkLoginResponse>, ValidationProblem, ProblemHttpResult>> (
                string provider,
                LinkLoginRequest request,
                StartLoginLinkHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new LinkLoginCommand(provider, request.Password, request.Lang);
                if (await ValidationFilter<LinkLoginCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var result = await handler.HandleAsync(command, cancellationToken);
                if (result.Value is not { } start)
                {
                    return AuthEndpoints.Fail(context, result.Failure!.Value, result.LockoutEnd);
                }

                ExternalLinkCookies.Write(context.Response, start);
                return TypedResults.Ok(new LinkLoginResponse(
                    $"{ExternalAuth.BasePath}/{start.Provider.RouteName()}/start?lang={command.Lang!.Value.ToCode()}&link=true"));
            })
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("LinkMyLogin")
            .WithSummary("Connect a sign-in provider")
            .WithDescription(
                "Body `{ \"password\": \"...\", \"lang\": \"en\" }`. Accounts with a password (`hasPassword`) must send it: missing " +
                "→ 400 `validation`; wrong → 400 `wrong-password` (counts toward the sign-in throttle; 429 `locked-out` with " +
                "`Retry-After` when it locks). Accounts without one must have signed in within the last 10 minutes, else 403 " +
                "`code` = `reauthentication-required`. Then navigate the same browser to `startUrl` (not a fetch); an HttpOnly " +
                "cookie sent with this response makes it work once, for 5 minutes, in this browser only. The round-trip ends " +
                "on the web app at `/{lang}/account?tab=security` with `linked={provider}`, or `linkError=` " +
                "`external-login-taken` (another FridgeFork account uses that login), `external-provider-linked` (another " +
                "account of this provider is connected already), `external-refused` (admin or disabled account, or an unconfirmed e-mail) or " +
                "`external-failed` (cancelled, failed, expired, or signed out meanwhile). It never signs anyone in. The " +
                "provider's e-mail does not have to match. Errors here: 403 `code` = `external-login-not-allowed-for-role` " +
                "(Admin and SuperAdmin) or `email-not-confirmed` (confirm the account's e-mail first; checked before the " +
                "password), 404 when the provider is not switched on, 409 `code` = `external-provider-linked`.");

        logins.MapDelete("/{provider}", async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> (
                string provider,
                [FromBody] UnlinkLoginRequest request,
                UnlinkLoginHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UnlinkLoginCommand(provider, request.Password);
                if (await ValidationFilter<UnlinkLoginCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return await handler.HandleAsync(command, cancellationToken) is { } failure
                    ? AuthEndpoints.Fail(context, failure.Failure, failure.LockoutEnd)
                    : TypedResults.NoContent();
            })
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("UnlinkMyLogin")
            .WithSummary("Disconnect a sign-in provider")
            .WithDescription(
                "JSON body `{ \"password\": \"...\" }` (accounts without a password send `{}`), checked as in " +
                "`POST /me/logins/{provider}/link`. 409 `code` = `last-sign-in-method` when neither a password nor another " +
                "connected provider that is switched on would remain: set a password with \"Forgot password\" or connect " +
                "another provider first. Every other session of the account ends; this one stays. For Apple the sign-in is " +
                "also revoked at Apple. Not connected: 404. 204.");

        return v1;
    }
}
