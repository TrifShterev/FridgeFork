using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Admin.Organizations;

// ---------------------------------------------------------------- Contracts

/// <summary>Organization list input (<c>GET /api/v1/admin/organizations</c>).</summary>
/// <param name="Q">Free text (max 100 chars) matched against the name and the registry id (also its normalized form).</param>
/// <param name="Status"><c>active</c> (default), <c>deactivated</c> or <c>all</c>.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record OrganizationListRequest(string? Q, OrganizationStatusFilter? Status, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxTextLength = 100;
}

/// <summary>Rules for <see cref="OrganizationListRequest"/>.</summary>
public sealed class OrganizationListRequestValidator : AbstractValidator<OrganizationListRequest>
{
    public OrganizationListRequestValidator()
    {
        RuleFor(r => r.Q).MaximumLength(OrganizationListRequest.MaxTextLength).PlainTextLine();
        RuleFor(r => r.Status).IsInEnum().When(r => r.Status is not null);
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, OrganizationListRequest.MaxPageSize).When(r => r.PageSize is not null);
    }
}

/// <summary>An organization (company) in the list.</summary>
/// <param name="Id">The organization id.</param>
/// <param name="Name">The company name (plain text; names may repeat).</param>
/// <param name="RegistryId">The official registry id (EIK, VAT number or Y-tunnus) as typed.</param>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code, or null.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="DeactivatedAt">When it was deactivated (UTC), or null while active.</param>
/// <param name="IsActive">False when deactivated: its company tools are closed.</param>
/// <param name="MemberCount">Members that are not soft-deleted (Owners included).</param>
/// <param name="CompanyAdminCount">Members that are not soft-deleted and are Owners.</param>
public sealed record OrganizationDto(
    Guid Id,
    string Name,
    string RegistryId,
    string? CountryCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeactivatedAt,
    bool IsActive,
    int MemberCount,
    int CompanyAdminCount)
{
    internal static OrganizationDto From(OrganizationSummary summary) => new(
        summary.Id,
        summary.Name,
        summary.RegistryId,
        summary.CountryCode,
        Utc.From(summary.CreatedAt),
        Utc.From(summary.DeactivatedAt),
        summary.IsActive,
        summary.MemberCount,
        summary.CompanyAdminCount);
}

/// <summary>A page of organizations.</summary>
/// <param name="Items">The page, ordered by name.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Organizations matching the query.</param>
public sealed record OrganizationListResponse(IReadOnlyList<OrganizationDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>An Owner of an organization (names with <c>companyAdmin</c> or <c>company-admin</c> mean the Owner; show people "Owner").</summary>
/// <param name="UserId">The account id (manage it under <c>/admin/organizations/{id}/company-admins/{userId}</c>).</param>
/// <param name="Email">The e-mail.</param>
/// <param name="DisplayName">The display name, or null.</param>
/// <param name="DeletedAt">When the account was soft-deleted (UTC), or null.</param>
/// <param name="UserLimit">
/// How many live accounts this Owner may create (0–10000; change it with <c>PUT .../user-limit</c>).
/// </param>
/// <param name="UsersCreated">
/// Live (not soft-deleted) accounts that count as this Owner's users: the ones it created and the ones it took over from a
/// former Owner. May be above <c>userLimit</c> after a restore, a lowered limit or an Owner change; that only blocks new
/// creations.
/// </param>
public sealed record CompanyAdminDto(Guid UserId, string Email, string? DisplayName, DateTimeOffset? DeletedAt, int UserLimit, int UsersCreated)
{
    internal static CompanyAdminDto From(CompanyAdminRecord admin, CompanyUserQuota quota) =>
        new(admin.UserId, admin.Email, admin.DisplayName, Utc.From(admin.DeletedAt), quota.Limit, quota.Used);
}

/// <summary>One organization in full (<c>GET /api/v1/admin/organizations/{id}</c>).</summary>
/// <param name="Id">The organization id.</param>
/// <param name="Name">The company name.</param>
/// <param name="RegistryId">The registry id as typed.</param>
/// <param name="NormalizedRegistryId">The registry id upper-cased without spaces, <c>-</c> and <c>.</c> (unique).</param>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code, or null.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
/// <param name="DeactivatedAt">When it was deactivated (UTC), or null while active.</param>
/// <param name="IsActive">False when deactivated.</param>
/// <param name="MemberCount">Members that are not soft-deleted (Owners included).</param>
/// <param name="DeletedMemberCount">Soft-deleted members (they still keep the organization from being deleted).</param>
/// <param name="CompanyAdmins">Its Owners, soft-deleted ones included, by e-mail.</param>
/// <param name="Plan"><c>none</c> or <c>business</c> (set by the Business subscription; stays <c>business</c> after it ends).</param>
/// <param name="BusinessKitchens">Paid kitchens of the Business plan, or null.</param>
/// <param name="BusinessExpiresAt">When the Business access ends (UTC; trial or period end + grace), or null.</param>
/// <param name="VatNumber">The EU VAT number with its country prefix, normalized (<c>DE123456789</c>), or null.</param>
public sealed record OrganizationDetailDto(
    Guid Id,
    string Name,
    string RegistryId,
    string NormalizedRegistryId,
    string? CountryCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeactivatedAt,
    bool IsActive,
    int MemberCount,
    int DeletedMemberCount,
    IReadOnlyList<CompanyAdminDto> CompanyAdmins,
    Domain.Organizations.OrganizationPlan Plan = Domain.Organizations.OrganizationPlan.None,
    int? BusinessKitchens = null,
    DateTimeOffset? BusinessExpiresAt = null,
    string? VatNumber = null)
{
    internal static OrganizationDetailDto From(OrganizationDetail detail, IReadOnlyDictionary<Guid, CompanyUserQuota> quotas) => new(
        detail.Id,
        detail.Name,
        detail.RegistryId,
        detail.NormalizedRegistryId,
        detail.CountryCode,
        Utc.From(detail.CreatedAt),
        Utc.From(detail.UpdatedAt),
        Utc.From(detail.DeactivatedAt),
        detail.IsActive,
        detail.MemberCount,
        detail.DeletedMemberCount,
        [.. detail.CompanyAdmins.Select(a => CompanyAdminDto.From(a, quotas.TryGetValue(a.UserId, out var quota) ? quota : CompanyUserQuota.None))],
        detail.Plan,
        detail.BusinessKitchens,
        Utc.From(detail.BusinessExpiresAt),
        detail.VatNumber);
}

/// <summary>A new organization, or its new values (<c>POST</c> / <c>PUT /api/v1/admin/organizations</c>).</summary>
/// <param name="Name">The company name: 1–120 characters of one-line plain text (trimmed). Names may repeat.</param>
/// <param name="RegistryId">
/// The official registry id (EIK, VAT number or Y-tunnus): 1–32 characters of one-line plain text, stored as typed.
/// Unique after normalization (upper case; spaces, <c>-</c> and <c>.</c> removed): 409 <c>registry-id-taken</c>.
/// </param>
/// <param name="CountryCode">An ISO 3166-1 alpha-2 country code (two letters, stored upper-case), or null.</param>
/// <param name="VatNumber">
/// The EU VAT number, or null or blank for none (a <c>PUT</c> without it removes the stored one). Needs an EU
/// <paramref name="CountryCode"/>, and must start with that country's prefix (the country code; Greece <c>EL</c>) and have its
/// format, e.g. <c>DE123456789</c>. Stored in upper case without spaces, <c>.</c>, <c>-</c> and <c>/</c>.
/// </param>
public sealed record OrganizationWriteRequest(string Name, string RegistryId, string? CountryCode, string? VatNumber = null);

/// <summary>Rules for <see cref="OrganizationWriteRequest"/>.</summary>
public sealed class OrganizationWriteRequestValidator : AbstractValidator<OrganizationWriteRequest>
{
    public const int MaxNameLength = 120;
    public const int MaxRegistryIdLength = 32;

    public OrganizationWriteRequestValidator()
    {
        RuleFor(r => r.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("'name' must not be empty.");
        RuleFor(r => r.Name).Must(n => n.Trim().Length <= MaxNameLength)
            .WithMessage($"'name' must be at most {MaxNameLength} characters.").PlainTextLine().When(r => r.Name is not null);
        RuleFor(r => r.RegistryId)
            .Must(id => !string.IsNullOrWhiteSpace(id) && OrganizationRegistryId.Normalize(id).Length > 0)
            .WithMessage("'registryId' must contain letters or digits.");
        RuleFor(r => r.RegistryId).Must(id => id.Trim().Length <= MaxRegistryIdLength)
            .WithMessage($"'registryId' must be at most {MaxRegistryIdLength} characters.").PlainTextLine().When(r => r.RegistryId is not null);
        RuleFor(r => r.CountryCode).Matches(@"\A[A-Za-z]{2}\z").WithMessage("'countryCode' must be two letters (ISO 3166-1 alpha-2).")
            .When(r => r.CountryCode is not null);
        RuleFor(r => r.VatNumber).Must((r, vatNumber) => VatNumberMessages.Check(vatNumber, r.CountryCode) is null)
            .WithMessage(r => VatNumberMessages.Check(r.VatNumber, r.CountryCode) ?? string.Empty);
    }
}

/// <summary>An organization update: the route's id and the body.</summary>
/// <param name="OrganizationId">The organization (route).</param>
/// <param name="Body">The new values.</param>
public sealed record UpdateOrganizationCommand(Guid OrganizationId, OrganizationWriteRequest Body);

/// <summary>Rules for <see cref="UpdateOrganizationCommand"/> (the body is validated on its own).</summary>
public sealed class UpdateOrganizationCommandValidator : AbstractValidator<UpdateOrganizationCommand>
{
    public UpdateOrganizationCommandValidator()
    {
        RuleFor(c => c.OrganizationId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>An organization from the route (get, deactivate, reactivate, delete).</summary>
/// <param name="OrganizationId">The organization.</param>
public sealed record OrganizationIdCommand(Guid OrganizationId);

/// <summary>Rules for <see cref="OrganizationIdCommand"/>.</summary>
public sealed class OrganizationIdCommandValidator : AbstractValidator<OrganizationIdCommand>
{
    public OrganizationIdCommandValidator()
    {
        RuleFor(c => c.OrganizationId).NotEmpty();
    }
}

/// <summary>A new Owner account (<c>POST /api/v1/admin/organizations/{id}/company-admins</c>).</summary>
/// <param name="Email">E-mail, also the sign-in name (max 256). Counts as confirmed.</param>
/// <param name="DisplayName">Display name (max 80, plain text), or null.</param>
/// <param name="Password">
/// The first password: 10–128 characters, checked against the password policy. Never echoed, logged or audited; hand it
/// over on a secure channel.
/// </param>
/// <param name="UserLimit">
/// Required: how many live accounts this Owner may create, 0–10000. Soft-deleting a member frees a seat. Change
/// it later with <c>PUT .../company-admins/{userId}/user-limit</c>.
/// </param>
/// <param name="CountryCode">
/// The account's country (ISO 3166-1 alpha-2), or null. Stored as its profile country and sets its price region once
/// (<c>BG</c> → <c>bulgaria</c>, anything else or none → <c>europe</c>).
/// </param>
public sealed record CreateCompanyAdminRequest(
    string Email,
    string? DisplayName,
    string Password,
    [property: System.Text.Json.Serialization.JsonRequired] int UserLimit,
    string? CountryCode = null)
{
    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"CreateCompanyAdminRequest {{ UserLimit = {UserLimit} }}";
}

/// <summary>Rules for <see cref="CreateCompanyAdminRequest"/>.</summary>
public sealed class CreateCompanyAdminRequestValidator : AbstractValidator<CreateCompanyAdminRequest>
{
    public CreateCompanyAdminRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(CreateUserRequestValidator.MaxEmailLength).EmailAddress().PlainTextLine();
        RuleFor(r => r.DisplayName).MaximumLength(CreateUserRequestValidator.MaxDisplayNameLength).PlainTextLine()
            .When(r => r.DisplayName is not null);
        RuleFor(r => r.Password).NotEmpty()
            .MinimumLength(CreateUserRequestValidator.MinPasswordLength)
            .MaximumLength(CreateUserRequestValidator.MaxPasswordLength);
        RuleFor(r => r.UserLimit).InclusiveBetween(CompanyUserLimits.Min, CompanyUserLimits.Max);
        RuleFor(r => r.CountryCode).Matches(@"\A[A-Za-z]{2}\z").When(r => r.CountryCode is not null)
            .WithMessage("'countryCode' must be an ISO 3166-1 alpha-2 code.");
    }
}

/// <summary>The body of <c>PUT /api/v1/admin/organizations/{id}/company-admins/{userId}/user-limit</c>.</summary>
/// <param name="UserLimit">
/// How many live accounts the Owner may create, 0–10000. A value below the current count is allowed: it only
/// blocks new creations.
/// </param>
public sealed record SetCompanyUserLimitRequest([property: System.Text.Json.Serialization.JsonRequired] int UserLimit);

/// <summary>Rules for <see cref="SetCompanyUserLimitRequest"/>.</summary>
public sealed class SetCompanyUserLimitRequestValidator : AbstractValidator<SetCompanyUserLimitRequest>
{
    public SetCompanyUserLimitRequestValidator()
    {
        RuleFor(r => r.UserLimit).InclusiveBetween(CompanyUserLimits.Min, CompanyUserLimits.Max);
    }
}

/// <summary>An Owner's new user limit: the route's ids and the body.</summary>
/// <param name="OrganizationId">The organization (route).</param>
/// <param name="UserId">The Owner (route; never trusted).</param>
/// <param name="Body">The new limit.</param>
public sealed record SetCompanyUserLimitCommand(Guid OrganizationId, Guid UserId, SetCompanyUserLimitRequest Body);

/// <summary>Rules for <see cref="SetCompanyUserLimitCommand"/> (the body is validated on its own).</summary>
public sealed class SetCompanyUserLimitCommandValidator : AbstractValidator<SetCompanyUserLimitCommand>
{
    public SetCompanyUserLimitCommandValidator()
    {
        RuleFor(c => c.OrganizationId).NotEmpty();
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.UserLimit).InclusiveBetween(CompanyUserLimits.Min, CompanyUserLimits.Max)
            .OverridePropertyName("userLimit").When(c => c.Body is not null);
    }
}

/// <summary>An Owner to create in an organization: the route's id and the body.</summary>
/// <param name="OrganizationId">The organization (route).</param>
/// <param name="Body">The account.</param>
public sealed record CreateCompanyAdminCommand(Guid OrganizationId, CreateCompanyAdminRequest Body)
{
    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"CreateCompanyAdminCommand {{ OrganizationId = {OrganizationId} }}";
}

/// <summary>Rules for <see cref="CreateCompanyAdminCommand"/> (the body is validated on its own).</summary>
public sealed class CreateCompanyAdminCommandValidator : AbstractValidator<CreateCompanyAdminCommand>
{
    public CreateCompanyAdminCommandValidator()
    {
        RuleFor(c => c.OrganizationId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>An Owner to revoke (<c>DELETE /api/v1/admin/organizations/{id}/company-admins/{userId}</c>).</summary>
/// <param name="OrganizationId">The organization (route).</param>
/// <param name="UserId">The Owner (route).</param>
public sealed record RevokeCompanyAdminCommand(Guid OrganizationId, Guid UserId);

/// <summary>Rules for <see cref="RevokeCompanyAdminCommand"/>.</summary>
public sealed class RevokeCompanyAdminCommandValidator : AbstractValidator<RevokeCompanyAdminCommand>
{
    public RevokeCompanyAdminCommandValidator()
    {
        RuleFor(c => c.OrganizationId).NotEmpty();
        RuleFor(c => c.UserId).NotEmpty();
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>Shared pieces of the organization handlers.</summary>
internal static class OrganizationWrites
{
    public static string? Country(string? countryCode) =>
        string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();

    public static void ThrowUnlessDone(OrganizationWriteOutcome outcome, Guid organizationId)
    {
        switch (outcome)
        {
            case OrganizationWriteOutcome.Done:
                return;
            case OrganizationWriteOutcome.RegistryIdTaken:
                throw new StateConflictException(CompanyProblemCodes.RegistryIdTaken, "Another organization has this registry id.");
            case OrganizationWriteOutcome.NotEmpty:
                throw new StateConflictException(CompanyProblemCodes.OrganizationNotEmpty, "The organization still has members.");
            default:
                throw new EntityNotFoundException("Organization", organizationId.ToString());
        }
    }

    public static string Json(Dictionary<string, object?> details) => JsonSerializer.Serialize(details);

    /// <summary>The organization in full, with each Owner's seat quota (one batch read), or 404.</summary>
    public static async Task<OrganizationDetailDto> ReadAsync(
        IOrganizationStore store,
        ICompanyAdminRoles companyAdmins,
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        var detail = await store.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        var quotas = await companyAdmins.GetCompanyUserQuotasAsync(detail.CompanyAdmins.Select(a => a.UserId), cancellationToken);
        return OrganizationDetailDto.From(detail, quotas);
    }
}

/// <summary>Use case: list organizations (SuperAdmin), filtered by text and status, paged.</summary>
public sealed class ListOrganizationsHandler(IOrganizationStore store, ICurrentUser caller)
{
    public async Task<OrganizationListResponse> HandleAsync(OrganizationListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireSuperAdmin();
        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? OrganizationListRequest.DefaultPageSize;
        var text = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();
        var result = await store.ListAsync(
            new OrganizationQuery(text, request.Status ?? OrganizationStatusFilter.Active, page, pageSize),
            cancellationToken);
        return new OrganizationListResponse([.. result.Items.Select(OrganizationDto.From)], page, pageSize, result.TotalCount);
    }
}

/// <summary>Use case: one organization with its Owners (SuperAdmin). 404 when unknown.</summary>
public sealed class GetOrganizationHandler(IOrganizationStore store, ICompanyAdminRoles companyAdmins, ICurrentUser caller)
{
    public async Task<OrganizationDetailDto> HandleAsync(OrganizationIdCommand query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireSuperAdmin();
        return await OrganizationWrites.ReadAsync(store, companyAdmins, query.OrganizationId, cancellationToken);
    }
}

/// <summary>
/// Use case: create an organization (SuperAdmin). 409 <c>registry-id-taken</c> when another organization has the same
/// normalized registry id. Audited (<c>organizations.create</c>). Returns the new organization.
/// </summary>
public sealed class CreateOrganizationHandler(IOrganizationStore store, ICompanyAdminRoles companyAdmins, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<OrganizationDetailDto> HandleAsync(OrganizationWriteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        var id = Guid.CreateVersion7();
        var name = request.Name.Trim();
        var registryId = request.RegistryId.Trim();
        var country = OrganizationWrites.Country(request.CountryCode);
        var vatNumber = EuVatNumber.Normalize(request.VatNumber); // no customer at the payment provider yet: the first checkout brings it along
        var outcome = await store.CreateAsync(
            new NewOrganization(id, name, registryId, country, actor.ActorId, timeProvider.GetUtcNow().UtcDateTime, vatNumber),
            cancellationToken);
        OrganizationWrites.ThrowUnlessDone(outcome, id);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.OrganizationCreate,
                "Organization",
                id.ToString(),
                actor.Ip,
                OrganizationWrites.Json(new(StringComparer.Ordinal)
                {
                    ["name"] = name,
                    ["registryId"] = registryId,
                    ["countryCode"] = country,
                    ["vatNumber"] = vatNumber,
                })),
            cancellationToken);

        return await OrganizationWrites.ReadAsync(store, companyAdmins, id, cancellationToken);
    }
}

/// <summary>
/// Use case: change an organization's name, registry id, country and VAT number (SuperAdmin), active or deactivated. 404
/// unknown; 409 <c>registry-id-taken</c>. Audited (<c>organizations.update</c>, values before and after) when something changed.
/// <para>
/// A changed VAT number goes to the payment provider first (<see cref="OrganizationVatNumbers"/>), then the organization is
/// saved, so FridgeFork never shows a number the invoices do not use. A number the provider refuses is a 400 on
/// <c>vatNumber</c>, another provider failure a 502; both save nothing. When the save then fails, saving again finishes it.
/// </para>
/// </summary>
public sealed partial class UpdateOrganizationHandler(
    IOrganizationStore store,
    ICompanyAdminRoles companyAdmins,
    OrganizationVatNumbers vatNumbers,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    ILogger<UpdateOrganizationHandler> logger)
{
    public async Task<OrganizationDetailDto> HandleAsync(UpdateOrganizationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var before = await store.GetAsync(command.OrganizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", command.OrganizationId.ToString());

        var name = command.Body.Name.Trim();
        var registryId = command.Body.RegistryId.Trim();
        var country = OrganizationWrites.Country(command.Body.CountryCode);
        var vatNumber = EuVatNumber.Normalize(command.Body.VatNumber);
        var vatNumberChanged = !string.Equals(before.VatNumber, vatNumber, StringComparison.Ordinal);
        await SaveAsync(
            new OrganizationUpdate(command.OrganizationId, name, registryId, country, timeProvider.GetUtcNow().UtcDateTime, vatNumber),
            vatNumberChanged,
            cancellationToken);

        var changed = vatNumberChanged
            || !string.Equals(before.Name, name, StringComparison.Ordinal)
            || !string.Equals(before.RegistryId, registryId, StringComparison.Ordinal)
            || !string.Equals(before.CountryCode, country, StringComparison.Ordinal);
        if (changed)
        {
            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    AuditActions.OrganizationUpdate,
                    "Organization",
                    command.OrganizationId.ToString(),
                    actor.Ip,
                    OrganizationWrites.Json(new(StringComparer.Ordinal)
                    {
                        ["nameBefore"] = before.Name,
                        ["name"] = name,
                        ["registryIdBefore"] = before.RegistryId,
                        ["registryId"] = registryId,
                        ["countryCodeBefore"] = before.CountryCode,
                        ["countryCode"] = country,
                        ["vatNumberBefore"] = before.VatNumber,
                        ["vatNumber"] = vatNumber,
                    })),
                cancellationToken);
        }

        return await OrganizationWrites.ReadAsync(store, companyAdmins, command.OrganizationId, cancellationToken);
    }

    /// <summary>The payment provider first (when the VAT number changed), then the database.</summary>
    private async Task SaveAsync(OrganizationUpdate update, bool vatNumberChanged, CancellationToken cancellationToken)
    {
        VatNumberChange? atProvider = null;
        if (vatNumberChanged)
        {
            try
            {
                atProvider = await vatNumbers.ChangeAsync(update.OrganizationId, update.VatNumber, cancellationToken);
            }
            catch (PaymentVatNumberRejectedException)
            {
                throw new ValidationException([new ValidationFailure("vatNumber", VatNumberMessages.Refused)]);
            }
        }

        OrganizationWriteOutcome outcome;
        try
        {
            // The provider has the new number now: a closed browser tab must not stop the save.
            outcome = await store.UpdateAsync(update, atProvider is null ? cancellationToken : CancellationToken.None);
        }
        catch (Exception ex) when (atProvider is not null)
        {
            // Not undone: the save may have reached the database, and saving again then ends right in both cases.
            LogNotSaved(logger, ex, update.OrganizationId);
            throw;
        }

        if (outcome != OrganizationWriteOutcome.Done && atProvider is not null)
        {
            await vatNumbers.UndoAsync(update.OrganizationId, atProvider);
        }

        OrganizationWrites.ThrowUnlessDone(outcome, update.OrganizationId);
    }

    [LoggerMessage(Level = LogLevel.Error, Message =
        "The payment provider has the changed VAT number of organization {OrganizationId}, but saving the organization failed. Save it again")]
    private static partial void LogNotSaved(ILogger logger, Exception exception, Guid organizationId);
}

/// <summary>Shared body of the deactivate and reactivate use cases.</summary>
internal static class OrganizationActivation
{
    public static async Task<OrganizationDetailDto> SetAsync(
        IOrganizationStore store,
        ICompanyAdminRoles companyAdmins,
        IAuditLogWriter audit,
        ActorContext actor,
        Guid organizationId,
        bool active,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var before = await store.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        OrganizationWrites.ThrowUnlessDone(await store.SetActiveAsync(organizationId, active, actor.ActorId, nowUtc, cancellationToken), organizationId);
        if (before.IsActive != active)
        {
            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    active ? AuditActions.OrganizationReactivate : AuditActions.OrganizationDeactivate,
                    "Organization",
                    organizationId.ToString(),
                    actor.Ip,
                    OrganizationWrites.Json(new(StringComparer.Ordinal) { ["name"] = before.Name })),
                cancellationToken);
        }

        return await OrganizationWrites.ReadAsync(store, companyAdmins, organizationId, cancellationToken);
    }
}

/// <summary>
/// Use case: deactivate an organization (SuperAdmin). Its company tools close at once (403 <c>company-inactive</c>);
/// members, their plans and shared recipes stay. Idempotent (no audit row when it already was). 404 unknown. Audited
/// (<c>organizations.deactivate</c>).
/// </summary>
public sealed class DeactivateOrganizationHandler(IOrganizationStore store, ICompanyAdminRoles companyAdmins, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<OrganizationDetailDto> HandleAsync(OrganizationIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        return await OrganizationActivation.SetAsync(
            store, companyAdmins, audit, actor, command.OrganizationId, active: false, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }
}

/// <summary>
/// Use case: reactivate an organization (SuperAdmin). Idempotent (no audit row when it already was active). 404 unknown.
/// Audited (<c>organizations.reactivate</c>).
/// </summary>
public sealed class ReactivateOrganizationHandler(IOrganizationStore store, ICompanyAdminRoles companyAdmins, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<OrganizationDetailDto> HandleAsync(OrganizationIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        return await OrganizationActivation.SetAsync(
            store, companyAdmins, audit, actor, command.OrganizationId, active: true, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }
}

/// <summary>
/// Use case: delete an organization that has no members at all, soft-deleted ones included (SuperAdmin). 404 unknown;
/// 409 <c>organization-not-empty</c>. Audited (<c>organizations.delete</c>).
/// </summary>
public sealed class DeleteOrganizationHandler(IOrganizationStore store, IAuditLogWriter audit, ICurrentUser caller)
{
    public async Task HandleAsync(OrganizationIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var before = await store.GetAsync(command.OrganizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", command.OrganizationId.ToString());
        OrganizationWrites.ThrowUnlessDone(await store.DeleteIfEmptyAsync(command.OrganizationId, cancellationToken), command.OrganizationId);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.OrganizationDelete,
                "Organization",
                command.OrganizationId.ToString(),
                actor.Ip,
                OrganizationWrites.Json(new(StringComparer.Ordinal)
                {
                    ["name"] = before.Name,
                    ["registryId"] = before.RegistryId,
                })),
            cancellationToken);
    }
}

/// <summary>
/// Use case: create an Owner account in an organization (SuperAdmin). The account is a member of the organization
/// with the Premium plan (no expiry) and the <c>CompanyAdmin</c> role, and a confirmed e-mail. It signs in like any user
/// (no forced 2FA, no admin idle timeout). 404 unknown organization; 409 <c>email-taken</c>; 400 on <c>password</c> when
/// the policy rejects it. The required user limit (0–10000) is stored on the account, and the account records the
/// SuperAdmin as its creator. When the organization had no live Owner, the new one takes over the users of the former Owners
/// (in the same transaction) and the Business subscription (<see cref="BusinessHolderSync"/>). Audited (<c>company-admins.create</c> with <c>userLimit</c>; never the e-mail or password).
/// </summary>
public sealed class CreateCompanyAdminHandler(
    IOrganizationStore organizations,
    IUserAdministration users,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    Application.Users.PlansOptions? plans = null,
    BusinessHolderSync? holders = null)
{
    public async Task<AdminUserDto> HandleAsync(CreateCompanyAdminCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var organization = await organizations.GetAsync(command.OrganizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", command.OrganizationId.ToString());

        var body = command.Body;
        var displayName = string.IsNullOrWhiteSpace(body.DisplayName) ? null : body.DisplayName.Trim();
        var result = await users.CreateAsync(
            new NewManagedUser(
                body.Email.Trim(),
                displayName,
                RoleLevel.Premium,
                body.Password,
                null,
                organization.Id,
                CompanyAdmin: true,
                CreatedBy: actor.ActorId,
                CompanyUserLimit: body.UserLimit,
                CountryCode: Application.Users.PriceRegions.NormalizeCountry(body.CountryCode),
                PriceRegion: (plans ?? new Application.Users.PlansOptions()).RegionForCountry(Application.Users.PriceRegions.NormalizeCountry(body.CountryCode))),
            cancellationToken);
        var user = CompanyUserCreation.Require(result);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.CompanyAdminCreate,
                "User",
                user.Id.ToString(),
                actor.Ip,
                OrganizationWrites.Json(new(StringComparer.Ordinal)
                {
                    ["organizationId"] = organization.Id,
                    ["role"] = "premium",
                    ["userLimit"] = body.UserLimit,
                })),
            cancellationToken);

        if (holders is not null)
        {
            _ = await holders.EnsureAsync(organization.Id, CancellationToken.None); // the account is saved: finish
        }

        return AdminUserDto.From(user, timeProvider.GetUtcNow());
    }
}

/// <summary>
/// Use case: change how many live accounts an Owner may create (SuperAdmin). 404 unless the account is an
/// Owner of this organization; 409 <c>user-deleted</c> when it is soft-deleted. Any value 0–10000 is allowed, also one
/// below the current count (that only blocks new creations). Sessions stay. Audited
/// (<c>company-admins.user-limit-changed</c>, <c>from</c> and <c>to</c>) only when the value changed. Returns the Owner
/// with its quota.
/// </summary>
public sealed class SetCompanyUserLimitHandler(
    ICompanyDirectory directory,
    IUserAdministration users,
    ICompanyAdminRoles companyAdmins,
    IAuditLogWriter audit,
    ICurrentUser caller)
{
    public async Task<CompanyAdminDto> HandleAsync(SetCompanyUserLimitCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        if (!await directory.IsMemberAsync(command.OrganizationId, command.UserId, cancellationToken))
        {
            throw new EntityNotFoundException("User", command.UserId.ToString());
        }

        var target = await users.FindAsync(command.UserId, cancellationToken);
        if (target is null || target.OrganizationId != command.OrganizationId || !target.IsCompanyAdmin)
        {
            throw new EntityNotFoundException("User", command.UserId.ToString());
        }

        if (target.IsDeleted)
        {
            throw new StateConflictException(UserProblemCodes.UserDeleted, "The account is soft-deleted.");
        }

        var limit = command.Body.UserLimit;
        var before = await companyAdmins.SetCompanyUserLimitAsync(command.UserId, limit, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());

        if (before != limit)
        {
            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    AuditActions.CompanyAdminUserLimitChanged,
                    "User",
                    command.UserId.ToString(),
                    actor.Ip,
                    OrganizationWrites.Json(new(StringComparer.Ordinal)
                    {
                        ["organizationId"] = command.OrganizationId,
                        ["from"] = before,
                        ["to"] = limit,
                    })),
                cancellationToken);
        }

        var quotas = await companyAdmins.GetCompanyUserQuotasAsync([command.UserId], cancellationToken);
        var quota = quotas.TryGetValue(command.UserId, out var found) ? found : new CompanyUserQuota(limit, 0);
        return new CompanyAdminDto(target.Id, target.Email, target.DisplayName, Utc.From(target.DeletedAt), quota.Limit, quota.Used);
    }
}

/// <summary>The outcome of creating a company account: the account, or the problem to answer.</summary>
internal static class CompanyUserCreation
{
    public static ManagedUser Require(CreateUserResult result)
    {
        switch (result.Failure)
        {
            case CreateUserFailure.EmailTaken:
                throw new StateConflictException(UserProblemCodes.EmailTaken, "The e-mail is already used.");
            case CreateUserFailure.InvalidPassword:
                throw new ValidationException(
                    result.ErrorCodes.Select(code => new ValidationFailure("password", $"The password does not meet the password rules ({code}).")));
            case CreateUserFailure.InvalidEmail:
                throw new ValidationException([new ValidationFailure("email", "The e-mail cannot be used as a sign-in name.")]);
            case CreateUserFailure.CompanyUserLimitReached:
                var quota = result.Quota ?? CompanyUserQuota.None;
                throw new CompanyUserLimitReachedException(quota.Limit, quota.Used);
        }

        return result.User ?? throw new InvalidOperationException("The account was not created.");
    }
}
