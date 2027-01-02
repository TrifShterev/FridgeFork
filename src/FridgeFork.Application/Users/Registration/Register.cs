using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Registration;

/// <summary>Sign-up with e-mail and password (<c>POST /api/v1/auth/register</c>).</summary>
/// <param name="Email">E-mail, also the sign-in name (max 256).</param>
/// <param name="Password">10–128 characters with a lower-case and an upper-case letter, a digit and a symbol. Never logged.</param>
/// <param name="DisplayName">Name (max 80, plain text).</param>
/// <param name="Phone">Phone (<c>+</c>, digits, spaces, brackets, dashes; 7+ digits; max 20). Stored as <c>+</c> and digits.</param>
/// <param name="AddressLine">Street address (max 200), optional.</param>
/// <param name="City">City (max 100), optional.</param>
/// <param name="PostCode">Postcode (max 20), optional.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2 (e.g. <c>BG</c>), required.</param>
/// <param name="AvatarPresetId">A preset avatar id (<c>tomato</c>, <c>avocado</c>, ...), optional. Upload a photo after sign-up with <c>POST /me/avatar</c>.</param>
/// <param name="Plan"><c>free</c>, <c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or <c>premiumYearly</c>. A paid plan is stored as a request; the account starts as a free <c>user</c>.</param>
/// <param name="Consents">The four agreements (each <c>true</c>) and the documents' version.</param>
/// <param name="Language">The UI language (<c>bg</c>, <c>en</c>, <c>fi</c>): remembered, and the confirmation e-mail's language.</param>
/// <param name="TurnstileToken">The Cloudflare Turnstile widget's token.</param>
public sealed record RegisterRequest(
    string Email,
    string Password,
    string DisplayName,
    string Phone,
    string? AddressLine,
    string? City,
    string? PostCode,
    string CountryCode,
    string? AvatarPresetId,
    PlanChoice Plan,
    ConsentsDto Consents,
    Language? Language,
    string TurnstileToken) : ISignUpInput
{
    public override string ToString() => $"RegisterRequest {{ Plan = {Plan} }}";
}

/// <summary>Rules for <see cref="RegisterRequest"/>.</summary>
public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        Include(new SignUpInputValidator());
        RuleFor(r => r.Email).NotEmpty().MaximumLength(LoginRequestValidator.MaxEmailLength).EmailAddress().PlainTextLine();
        RuleFor(r => r.Password).StrongPassword();
    }
}

/// <summary>Sign-up after an external provider (<c>POST /api/v1/auth/register/external</c>): the e-mail comes from the ticket.</summary>
/// <param name="Ticket">The <c>ext</c> value of the sign-up page URL (valid 15 minutes).</param>
/// <param name="DisplayName">Name (max 80, plain text).</param>
/// <param name="Phone">Phone, as in <c>POST /auth/register</c>.</param>
/// <param name="AddressLine">Street address, optional.</param>
/// <param name="City">City, optional.</param>
/// <param name="PostCode">Postcode, optional.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2 (e.g. <c>FI</c>), required.</param>
/// <param name="AvatarPresetId">A preset avatar id, optional.</param>
/// <param name="Plan"><c>free</c>, <c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or <c>premiumYearly</c>.</param>
/// <param name="Consents">The four agreements and the version.</param>
/// <param name="Language">The UI language.</param>
/// <param name="TurnstileToken">The Turnstile token.</param>
public sealed record ExternalRegisterRequest(
    string Ticket,
    string DisplayName,
    string Phone,
    string? AddressLine,
    string? City,
    string? PostCode,
    string CountryCode,
    string? AvatarPresetId,
    PlanChoice Plan,
    ConsentsDto Consents,
    Language? Language,
    string TurnstileToken) : ISignUpInput
{
    public override string ToString() => $"ExternalRegisterRequest {{ Plan = {Plan} }}";
}

/// <summary>Rules for <see cref="ExternalRegisterRequest"/>.</summary>
public sealed class ExternalRegisterRequestValidator : AbstractValidator<ExternalRegisterRequest>
{
    public const int MaxTicketLength = 4096;

    public ExternalRegisterRequestValidator()
    {
        Include(new SignUpInputValidator());
        RuleFor(r => r.Ticket).NotEmpty().MaximumLength(MaxTicketLength);
    }
}

/// <summary>
/// The steps both sign-ups share: Turnstile, create (account + <c>User</c> role + consents [+ external login], one
/// transaction), audit <c>user.registered</c> (plan and provider only, never the e-mail or phone), the confirmation
/// e-mail (when the e-mail is not confirmed yet; best effort), then a session (the user is signed in at once).
/// </summary>
public sealed class RegistrationFlow(
    IUserRegistrations registrations,
    IUserAccounts accounts,
    ITurnstileVerifier turnstile,
    AuthSessionIssuer sessions,
    EmailConfirmationSender confirmation,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    ExternalGrants grants,
    PlansOptions? plans = null)
{
    public async Task<AuthResult<SessionResponse>> RunAsync(
        ISignUpInput input,
        string email,
        string? password,
        ExternalIdentity? external,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!await turnstile.VerifyAsync(input.TurnstileToken, caller.IpAddress, cancellationToken))
        {
            return AuthResult<SessionResponse>.Fail(AuthFailure.TurnstileFailed);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var language = input.Language ?? LanguageCodes.Default;
        var plan = input.Plan.ToRequestedPlan();
        var fields = input.ToFields();

        // The price region is fixed here, once, from the required sign-up country (BG → Bulgaria, else Europe); a later
        // profile edit never changes it.
        var priceRegion = (plans ?? new PlansOptions()).RegionForCountry(fields.CountryCode);
        var result = await registrations.CreateAsync(
            new NewRegistration(
                email.Trim(),
                password,
                EmailConfirmed: external is not null,
                fields,
                input.AvatarPresetId,
                plan,
                language,
                LegalDocuments.AllConsents,
                LegalDocuments.CurrentVersion,
                now,
                external is null ? null : new ExternalLoginLink(external.Provider.SchemeName(), external.ProviderKey, external.Provider.SchemeName()),
                priceRegion),
            cancellationToken);

        switch (result.Failure)
        {
            case RegistrationFailure.EmailTaken:
                throw new StateConflictException(AccountProblemCodes.EmailTaken, "The e-mail is already used.");
            case RegistrationFailure.ExternalLoginTaken:
                throw new StateConflictException(AccountProblemCodes.ExternalLoginTaken, "The external login is already linked.");
            case RegistrationFailure.InvalidPassword:
                throw new ValidationException(
                    result.ErrorCodes.Select(code => new ValidationFailure("password", $"The password does not meet the password rules ({code}).")));
            case RegistrationFailure.InvalidEmail:
                throw new ValidationException([new ValidationFailure("email", "The e-mail cannot be used as a sign-in name.")]);
        }

        var userId = result.UserId ?? throw new InvalidOperationException("The account was not created.");
        var user = await accounts.FindByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("The new account could not be read.");
        if (external is not null)
        {
            await grants.KeepAsync(userId, external);
        }

        await audit.WriteAsync(
            new AuditEntry(
                userId,
                AuditActions.UserRegistered,
                "User",
                userId.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["plan"] = JsonNamingPolicy.CamelCase.ConvertName(input.Plan.ToString()),
                    ["provider"] = external is null ? "password" : external.Provider.RouteName(),
                    ["avatar"] = input.AvatarPresetId is null ? "none" : "preset",
                    ["consentVersion"] = LegalDocuments.CurrentVersion,
                })),
            cancellationToken);

        if (!user.EmailConfirmed)
        {
            await confirmation.TrySendAsync(user.Id, user.Email, language, cancellationToken);
        }

        var session = await sessions.StartAsync(user, cancellationToken);
        await AuthAudit.WriteAsync(audit, caller, AuditActions.Login, user.Id, null, cancellationToken, user.Roles,
            method: external is null ? "register" : external.Provider.RouteName());
        return session;
    }
}

/// <summary>
/// Use case: sign up with e-mail and password. Before launch only admins get here (launch filter). A taken e-mail is
/// 409 <c>email-taken</c> (Turnstile and the <c>auth</c> rate limit make probing expensive, as with the admin's create).
/// The account is a free <c>user</c> with an unconfirmed e-mail; a confirmation link is e-mailed.
/// </summary>
public sealed class RegisterHandler(RegistrationFlow flow)
{
    public Task<AuthResult<SessionResponse>> HandleAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return flow.RunAsync(request, request.Email, request.Password, external: null, cancellationToken);
    }
}

/// <summary>
/// Use case: finish signing up after Google, Facebook or Apple. The ticket must be valid (400 <c>invalid-token</c> otherwise);
/// its e-mail counts as confirmed and the login is linked (Apple's refresh token in the ticket is stored with it). No password:
/// the user signs in with the provider.
/// </summary>
public sealed class RegisterExternalHandler(RegistrationFlow flow, IExternalSignUpTickets tickets)
{
    public Task<AuthResult<SessionResponse>> HandleAsync(ExternalRegisterRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var identity = tickets.Read(request.Ticket);
        if (identity?.Email is not { Length: > 0 } email)
        {
            return Task.FromResult(AuthResult<SessionResponse>.Fail(AuthFailure.InvalidToken));
        }

        return flow.RunAsync(request, email, password: null, identity, cancellationToken);
    }
}

/// <summary>The sign-up ticket (<c>POST /api/v1/auth/external/ticket</c>).</summary>
/// <param name="Ticket">The <c>ext</c> value of the sign-up page URL.</param>
public sealed record ExternalTicketRequest(string Ticket)
{
    public override string ToString() => "ExternalTicketRequest { }";
}

/// <summary>Rules for <see cref="ExternalTicketRequest"/>.</summary>
public sealed class ExternalTicketRequestValidator : AbstractValidator<ExternalTicketRequest>
{
    public ExternalTicketRequestValidator()
    {
        RuleFor(r => r.Ticket).NotEmpty().MaximumLength(ExternalRegisterRequestValidator.MaxTicketLength);
    }
}

/// <summary>What the sign-up wizard shows after an external provider.</summary>
/// <param name="Provider"><c>google</c>, <c>facebook</c> or <c>apple</c>.</param>
/// <param name="Email">The e-mail the provider returned (the account's e-mail; not editable).</param>
/// <param name="DisplayName">The provider's name, to prefill the name field, or null.</param>
public sealed record ExternalTicketResponse(ExternalProvider Provider, string Email, string? DisplayName);

/// <summary>Use case: read a sign-up ticket. Invalid or expired (15 minutes): <see cref="AuthFailure.InvalidToken"/>.</summary>
public sealed class ReadExternalTicketHandler(IExternalSignUpTickets tickets)
{
    public AuthResult<ExternalTicketResponse> Handle(ExternalTicketRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var identity = tickets.Read(request.Ticket);
        return identity?.Email is { Length: > 0 } email
            ? AuthResult<ExternalTicketResponse>.Ok(new ExternalTicketResponse(identity.Provider, email, identity.DisplayName))
            : AuthResult<ExternalTicketResponse>.Fail(AuthFailure.InvalidToken);
    }
}

/// <summary>Use case: the external providers that are switched on (<c>GET /api/v1/auth/providers</c>).</summary>
public sealed class GetExternalProvidersHandler(IExternalLoginProviders providers)
{
    public ExternalProvidersResponse Handle() => new([.. providers.Enabled.Order()]);
}

/// <summary>The external sign-in providers that are switched on.</summary>
/// <param name="Providers"><c>google</c>, <c>facebook</c>, <c>apple</c>, in this order; empty when none is configured (hide the buttons).</param>
public sealed record ExternalProvidersResponse(IReadOnlyList<ExternalProvider> Providers);
