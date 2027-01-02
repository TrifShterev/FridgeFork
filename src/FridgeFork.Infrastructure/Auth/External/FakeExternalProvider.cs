using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.External;

/// <summary>Options of a fake provider: the real remote-authentication options plus which provider it plays.</summary>
public sealed class FakeExternalOptions : RemoteAuthenticationOptions
{
    public FakeExternalOptions() => Events = new RemoteAuthenticationEvents();

    public ExternalProvider Provider { get; set; }
}

/// <summary>
/// A provider without a network, for tests only (<c>Auth:External:Fake=true</c>, <c>Testing</c> environment only). It derives from
/// the framework's <see cref="RemoteAuthenticationHandler{TOptions}"/>, so the correlation cookie, the encrypted state, the
/// callback path, the external cookie and the failure event are the production ones. Only the provider's page is missing: the
/// challenge redirects straight to the callback, and the "answer" is the cookie <see cref="CookieName"/>, holding the
/// URL-encoded JSON of <see cref="Answer"/>:
/// <c>{ "outcome": "success" | "cancel", "sub", "email", "emailVerified", "name" }</c>. No cookie, or an unreadable one, is a
/// failed sign-in. The redirects are paths, not absolute URLs, so the browser stays on the origin it used (the web app's proxy).
/// The callback also takes the state as a form post, the way Apple sends it.
/// </summary>
public sealed class FakeExternalHandler(
    IOptionsMonitor<FakeExternalOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IDataProtectionProvider dataProtection) : RemoteAuthenticationHandler<FakeExternalOptions>(options, logger, encoder)
{
    public const string CookieName = "ff-fake-external";

    private const string StateField = "state";

    /// <summary>What the fake provider answers.</summary>
    /// <param name="Outcome"><c>success</c>, or <c>cancel</c> (the person pressed Cancel).</param>
    /// <param name="Sub">The provider's user id; required for <c>success</c>.</param>
    /// <param name="Email">The e-mail, or null.</param>
    /// <param name="EmailVerified">Google and Apple: only <c>true</c> lets the e-mail through. Ignored for Facebook.</param>
    /// <param name="Name">The name, or null.</param>
    public sealed record Answer(string? Outcome, string? Sub, string? Email, bool? EmailVerified, string? Name)
    {
        public override string ToString() => $"Answer {{ Outcome = {Outcome} }}";
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        if (string.IsNullOrEmpty(properties.RedirectUri))
        {
            properties.RedirectUri = OriginalPathBase + OriginalPath + Request.QueryString;
        }

        GenerateCorrelationId(properties);
        Response.Redirect(QueryHelpers.AddQueryString(OriginalPathBase + Options.CallbackPath, StateField, StateFormat().Protect(properties)));
        return Task.CompletedTask;
    }

    protected override async Task<HandleRequestResult> HandleRemoteAuthenticateAsync()
    {
        var state = HttpMethods.IsPost(Request.Method)
            ? (await Request.ReadFormAsync(Context.RequestAborted))[StateField]
            : Request.Query[StateField];
        if (StateFormat().Unprotect(state) is not { } properties)
        {
            return HandleRequestResult.Fail("The state was missing or invalid.");
        }

        if (!ValidateCorrelationId(properties))
        {
            return HandleRequestResult.Fail("Correlation failed.", properties);
        }

        var answer = ReadAnswer();
        if (answer?.Outcome == "cancel")
        {
            var denied = await HandleAccessDeniedErrorAsync(properties);
            return denied.None ? HandleRequestResult.Fail("Access was denied.", properties) : denied;
        }

        if (answer is not { Outcome: "success", Sub.Length: > 0 })
        {
            return HandleRequestResult.Fail($"The {CookieName} cookie is missing or invalid.", properties);
        }

        var identity = new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, answer.Sub), new(ClaimTypes.Email, answer.Email ?? string.Empty), new(ClaimTypes.Name, answer.Name ?? string.Empty)],
            Scheme.Name);
        if (Options.Provider == ExternalProvider.Apple)
        {
            properties.Items[ExternalAuth.RefreshTokenItem] = "fake-apple-refresh-" + RandomNumberGenerator.GetHexString(16, lowercase: true);
        }

        var emailIsVerified = Options.Provider == ExternalProvider.Facebook || answer.EmailVerified == true;
        return HandleRequestResult.Success(new AuthenticationTicket(
            ExternalAuth.Minimal(new ClaimsPrincipal(identity), Options.Provider, emailIsVerified), properties, Scheme.Name));
    }

    /// <summary>The answer cookie (ASP.NET Core has URL-decoded its value already).</summary>
    private Answer? ReadAnswer()
    {
        if (Request.Cookies[CookieName] is not { Length: > 0 } json)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Answer>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private PropertiesDataFormat StateFormat() =>
        new(dataProtection.CreateProtector(typeof(FakeExternalHandler).FullName!, Scheme.Name, "v1"));
}

/// <summary>
/// <see cref="IExternalTokenRevocation"/> of the fake provider: no network. Tests resolve it from the container (singleton) to
/// see what was revoked (<see cref="Revoked"/>) and to make Apple unreachable (<see cref="Fails"/>).
/// </summary>
public sealed class FakeExternalTokenRevocation : IExternalTokenRevocation
{
    private const int MaxKept = 100;

    private readonly ConcurrentQueue<(ExternalProvider Provider, string RefreshToken)> _revoked = new();

    /// <summary>The successful revocations, oldest first (the last 100).</summary>
    public IReadOnlyList<(ExternalProvider Provider, string RefreshToken)> Revoked => [.. _revoked];

    /// <summary>While true, every revocation fails, as when Apple refuses or cannot be reached.</summary>
    public bool Fails { get; set; }

    public Task<bool> RevokeAsync(ExternalProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        if (Fails)
        {
            return Task.FromResult(false);
        }

        _revoked.Enqueue((provider, refreshToken));
        while (_revoked.Count > MaxKept)
        {
            _revoked.TryDequeue(out _);
        }

        return Task.FromResult(true);
    }
}
