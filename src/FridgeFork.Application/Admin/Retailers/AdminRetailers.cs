using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Admin.Retailers;

/// <summary>Problem codes of the admin retailer use cases.</summary>
public static class RetailerProblemCodes
{
    /// <summary>Another retailer has the code (409).</summary>
    public const string RetailerCodeTaken = "retailer-code-taken";

    /// <summary>The user or organization already has a grant on the retailer (409).</summary>
    public const string RetailerGrantExists = "retailer-grant-exists";

    /// <summary>The product has no translation in the language, so it cannot hold a search term (409).</summary>
    public const string ProductTranslationMissing = "product-translation-missing";
}

// ---------------------------------------------------------------- Contracts

/// <summary>The input of <c>GET /api/v1/admin/retailers</c>.</summary>
/// <param name="Country">An ISO 3166-1 alpha-2 country filter (two letters, any case), or null for all.</param>
public sealed record AdminRetailerListQuery(string? Country);

/// <summary>Rules for <see cref="AdminRetailerListQuery"/>.</summary>
public sealed class AdminRetailerListQueryValidator : AbstractValidator<AdminRetailerListQuery>
{
    public AdminRetailerListQueryValidator()
    {
        RuleFor(q => q.Country).Matches(RetailerCodes.CountryPattern)
            .WithMessage("'country' must be two letters (ISO 3166-1 alpha-2).")
            .When(q => q.Country is not null);
    }
}

/// <summary>A retailer from the route (get).</summary>
/// <param name="RetailerId">The retailer.</param>
public sealed record RetailerIdQuery(Guid RetailerId);

/// <summary>Rules for <see cref="RetailerIdQuery"/>.</summary>
public sealed class RetailerIdQueryValidator : AbstractValidator<RetailerIdQuery>
{
    public RetailerIdQueryValidator()
    {
        RuleFor(q => q.RetailerId).NotEmpty();
    }
}

/// <summary>A retailer as the admin sees it.</summary>
/// <param name="Id">The retailer id.</param>
/// <param name="Code">Unique lower-case code.</param>
/// <param name="Name">Display name (plain text).</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2.</param>
/// <param name="Kind"><c>consumer</c> or <c>wholesale</c>.</param>
/// <param name="Visibility"><c>public</c> (every Pro user of the country) or <c>restricted</c> (only granted users and organizations).</param>
/// <param name="IsEnabled">False hides it from every user (there is no delete).</param>
/// <param name="SortOrder">Ascending order within the country.</param>
/// <param name="HomeUrl">The https home page.</param>
/// <param name="SearchUrlTemplate">The https search URL with exactly one <c>{q}</c>.</param>
/// <param name="ProductUrlTemplate">The https product URL with exactly one <c>{q}</c>, or null.</param>
/// <param name="SearchLanguage">The language search terms are written in.</param>
/// <param name="Capabilities">What it supports (<c>searchLink</c>; <c>productLink</c> with a product template).</param>
/// <param name="GrantCount">The number of access grants.</param>
/// <param name="CreatedAt">Created (UTC).</param>
/// <param name="UpdatedAt">Last changed (UTC).</param>
public sealed record AdminRetailerDto(
    Guid Id,
    string Code,
    string Name,
    string CountryCode,
    RetailerKind Kind,
    RetailerVisibility Visibility,
    bool IsEnabled,
    int SortOrder,
    string HomeUrl,
    string SearchUrlTemplate,
    string? ProductUrlTemplate,
    Language SearchLanguage,
    IReadOnlyList<RetailerCapability> Capabilities,
    int GrantCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    internal static AdminRetailerDto From(RetailerRecord r) => new(
        r.Id,
        r.Code,
        r.Name,
        r.CountryCode,
        r.Kind,
        r.Visibility,
        r.IsEnabled,
        r.SortOrder,
        r.HomeUrl,
        r.SearchUrlTemplate,
        r.ProductUrlTemplate,
        r.SearchLanguage,
        RetailerCodes.Split(r.Capabilities),
        r.GrantCount,
        Utc.From(r.CreatedAt),
        Utc.From(r.UpdatedAt));
}

/// <summary>The admin's retailer list.</summary>
/// <param name="Items">Every retailer (enabled or not), by country, sort order, name, code.</param>
public sealed record AdminRetailerListResponse(IReadOnlyList<AdminRetailerDto> Items);

/// <summary>A new retailer, or its new values (<c>POST</c> / <c>PUT /api/v1/admin/retailers</c>).</summary>
/// <param name="Code">Unique code: 1–40 letters, digits and single hyphens (stored lower-case). 409 <c>retailer-code-taken</c> when taken.</param>
/// <param name="Name">Display name: 1–80 characters of one-line plain text (trimmed).</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2 (two letters, stored upper-case).</param>
/// <param name="Kind"><c>consumer</c> or <c>wholesale</c>.</param>
/// <param name="Visibility"><c>public</c> or <c>restricted</c>.</param>
/// <param name="IsEnabled">False hides it from every user.</param>
/// <param name="SortOrder">Ascending order within the country, 0–10000 (default 0).</param>
/// <param name="HomeUrl">Absolute https URL without credentials or fragment (max 300); its host must pass <c>ShoppingBasket:AllowedHostSuffixes</c>.</param>
/// <param name="SearchUrlTemplate">https on the same host as <c>homeUrl</c>, exactly one <c>{q}</c> in the query or the last path segment, no credentials or fragment (max 300).</param>
/// <param name="ProductUrlTemplate">Optional, the same rules as the search template; null for none.</param>
/// <param name="SearchLanguage">The language search terms are written in (<c>bg</c>, <c>en</c>, <c>fi</c>).</param>
public sealed record RetailerWriteRequest(
    string Code,
    string Name,
    string CountryCode,
    [property: System.Text.Json.Serialization.JsonRequired] RetailerKind Kind,
    [property: System.Text.Json.Serialization.JsonRequired] RetailerVisibility Visibility,
    [property: System.Text.Json.Serialization.JsonRequired] bool IsEnabled,
    int? SortOrder,
    string HomeUrl,
    string SearchUrlTemplate,
    string? ProductUrlTemplate,
    [property: System.Text.Json.Serialization.JsonRequired] Language SearchLanguage);

/// <summary>
/// Rules for <see cref="RetailerWriteRequest"/>, including the URL rules (<see cref="RetailerUrlRules"/>) and the host
/// allowlist of <see cref="ShoppingBasketOptions"/>.
/// </summary>
public sealed class RetailerWriteRequestValidator : AbstractValidator<RetailerWriteRequest>
{
    public const int MaxNameLength = 80;
    public const int MaxSortOrder = 10_000;

    public RetailerWriteRequestValidator(ShoppingBasketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        RuleFor(r => r.Code).NotEmpty().MaximumLength(RetailerCodes.MaxCodeLength)
            .Matches(RetailerCodes.CodePattern).WithMessage("'code' must be letters, digits and single hyphens.");
        RuleFor(r => r.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("'name' must not be empty.");
        RuleFor(r => r.Name).Must(n => n.Trim().Length <= MaxNameLength)
            .WithMessage($"'name' must be at most {MaxNameLength} characters.").PlainTextLine().When(r => r.Name is not null);
        RuleFor(r => r.CountryCode).NotEmpty().Matches(RetailerCodes.CountryPattern)
            .WithMessage("'countryCode' must be two letters (ISO 3166-1 alpha-2).");
        RuleFor(r => r.Kind).IsInEnum();
        RuleFor(r => r.Visibility).IsInEnum();
        RuleFor(r => r.SearchLanguage).IsInEnum();
        RuleFor(r => r.SortOrder).InclusiveBetween(0, MaxSortOrder).When(r => r.SortOrder is not null);

        RuleFor(r => r.HomeUrl)
            .Must(url => RetailerUrlRules.TryParseHome(url, out _))
            .WithMessage($"'homeUrl' must be an absolute https URL without credentials or fragment (max {RetailerUrlRules.MaxUrlLength}).");
        RuleFor(r => r.HomeUrl)
            .Must(url => RetailerUrlRules.TryParseHome(url, out var home) && RetailerUrlRules.IsHostAllowed(home!.Host, options.HostSuffixes()))
            .WithMessage("'homeUrl' must point to an allowed retailer host (ShoppingBasket:AllowedHostSuffixes).")
            .When(r => RetailerUrlRules.TryParseHome(r.HomeUrl, out _));
        RuleFor(r => r.SearchUrlTemplate)
            .Must((request, template) => RetailerUrlRules.TryParseHome(request.HomeUrl, out var home) && RetailerUrlRules.IsValidTemplate(template, home!))
            .WithMessage("'searchUrlTemplate' must be https on the host of 'homeUrl', with exactly one {q} in the query or the last path segment, and no credentials or fragment.")
            .When(r => RetailerUrlRules.TryParseHome(r.HomeUrl, out _));
        RuleFor(r => r.ProductUrlTemplate)
            .Must((request, template) => RetailerUrlRules.TryParseHome(request.HomeUrl, out var home) && RetailerUrlRules.IsValidTemplate(template, home!))
            .WithMessage("'productUrlTemplate' must be https on the host of 'homeUrl', with exactly one {q} in the query or the last path segment, and no credentials or fragment.")
            .When(r => !string.IsNullOrWhiteSpace(r.ProductUrlTemplate) && RetailerUrlRules.TryParseHome(r.HomeUrl, out _));
    }
}

/// <summary>A retailer update: the route's id and the body.</summary>
/// <param name="RetailerId">The retailer (route).</param>
/// <param name="Body">The new values.</param>
public sealed record UpdateRetailerCommand(Guid RetailerId, RetailerWriteRequest Body);

/// <summary>Rules for <see cref="UpdateRetailerCommand"/> (the body is validated on its own).</summary>
public sealed class UpdateRetailerCommandValidator : AbstractValidator<UpdateRetailerCommand>
{
    public UpdateRetailerCommandValidator()
    {
        RuleFor(c => c.RetailerId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>An access grant as the admin sees it.</summary>
/// <param name="Id">The grant id (revoke it with <c>DELETE .../grants/{grantId}</c>).</param>
/// <param name="RetailerId">The retailer.</param>
/// <param name="UserId">The granted user, or null.</param>
/// <param name="UserEmail">That user's e-mail, or null.</param>
/// <param name="OrganizationId">The granted organization, or null.</param>
/// <param name="OrganizationName">That organization's name, or null.</param>
/// <param name="GrantedAt">When (UTC).</param>
/// <param name="GrantedByUserId">The admin who granted it.</param>
/// <param name="Note">The note (plain text), or null.</param>
public sealed record RetailerGrantDto(
    Guid Id,
    Guid RetailerId,
    Guid? UserId,
    string? UserEmail,
    Guid? OrganizationId,
    string? OrganizationName,
    DateTimeOffset GrantedAt,
    Guid GrantedByUserId,
    string? Note)
{
    internal static RetailerGrantDto From(RetailerGrantRecord g) => new(
        g.Id, g.RetailerId, g.UserId, g.UserEmail, g.OrganizationId, g.OrganizationName, Utc.From(g.GrantedAt), g.GrantedByUserId, g.Note);

    /// <summary>Keeps the e-mail out of logs.</summary>
    public override string ToString() => $"RetailerGrantDto {{ Id = {Id} }}";
}

/// <summary>The grants of a retailer.</summary>
/// <param name="Items">Newest first.</param>
public sealed record RetailerGrantListResponse(IReadOnlyList<RetailerGrantDto> Items);

/// <summary>
/// A new access grant (<c>POST /api/v1/admin/retailers/{id}/grants</c>). Give <b>exactly one</b> of <c>userEmail</c>,
/// <c>userId</c> and <c>organizationId</c>.
/// </summary>
/// <param name="UserEmail">The user's e-mail (max 256), or null.</param>
/// <param name="UserId">The user's id, or null.</param>
/// <param name="OrganizationId">The organization's id (every member, while it is active), or null.</param>
/// <param name="Note">Optional note, max 200 characters of one-line plain text (e.g. "customer number given by the user").</param>
public sealed record AddRetailerGrantRequest(string? UserEmail, Guid? UserId, Guid? OrganizationId, string? Note)
{
    public const int MaxEmailLength = 256;
    public const int MaxNoteLength = 200;

    /// <summary>Keeps the e-mail out of logs.</summary>
    public override string ToString() => $"AddRetailerGrantRequest {{ UserId = {UserId}, OrganizationId = {OrganizationId} }}";
}

/// <summary>Rules for <see cref="AddRetailerGrantRequest"/>.</summary>
public sealed class AddRetailerGrantRequestValidator : AbstractValidator<AddRetailerGrantRequest>
{
    public AddRetailerGrantRequestValidator()
    {
        RuleFor(r => r)
            .Must(r => (string.IsNullOrWhiteSpace(r.UserEmail) ? 0 : 1) + (r.UserId is null ? 0 : 1) + (r.OrganizationId is null ? 0 : 1) == 1)
            .WithMessage("Give exactly one of 'userEmail', 'userId' or 'organizationId'.")
            .OverridePropertyName("target");
        RuleFor(r => r.UserEmail).MaximumLength(AddRetailerGrantRequest.MaxEmailLength).EmailAddress().PlainTextLine()
            .When(r => !string.IsNullOrWhiteSpace(r.UserEmail));
        RuleFor(r => r.UserId).NotEqual(Guid.Empty).When(r => r.UserId is not null);
        RuleFor(r => r.OrganizationId).NotEqual(Guid.Empty).When(r => r.OrganizationId is not null);
        RuleFor(r => r.Note).Must(n => n!.Trim().Length <= AddRetailerGrantRequest.MaxNoteLength)
            .WithMessage($"'note' must be at most {AddRetailerGrantRequest.MaxNoteLength} characters.").PlainTextLine()
            .When(r => r.Note is not null);
    }
}

/// <summary>A grant to add: the route's retailer and the body.</summary>
/// <param name="RetailerId">The retailer (route).</param>
/// <param name="Body">The target.</param>
public sealed record AddRetailerGrantCommand(Guid RetailerId, AddRetailerGrantRequest Body);

/// <summary>Rules for <see cref="AddRetailerGrantCommand"/> (the body is validated on its own).</summary>
public sealed class AddRetailerGrantCommandValidator : AbstractValidator<AddRetailerGrantCommand>
{
    public AddRetailerGrantCommandValidator()
    {
        RuleFor(c => c.RetailerId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>A grant to revoke (<c>DELETE /api/v1/admin/retailers/{id}/grants/{grantId}</c>).</summary>
/// <param name="RetailerId">The retailer (route).</param>
/// <param name="GrantId">The grant (route).</param>
public sealed record RevokeRetailerGrantCommand(Guid RetailerId, Guid GrantId);

/// <summary>Rules for <see cref="RevokeRetailerGrantCommand"/>.</summary>
public sealed class RevokeRetailerGrantCommandValidator : AbstractValidator<RevokeRetailerGrantCommand>
{
    public RevokeRetailerGrantCommandValidator()
    {
        RuleFor(c => c.RetailerId).NotEmpty();
        RuleFor(c => c.GrantId).NotEmpty();
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>Shared pieces of the admin retailer handlers.</summary>
internal static class RetailerWrites
{
    /// <summary>The capability flags the admin form controls; any other flag (set by a Phase 2 connector) is kept.</summary>
    private const RetailerCapabilities FormFlags = RetailerCapabilities.SearchLink | RetailerCapabilities.ProductLink;

    public static RetailerRecord ToRecord(Guid id, RetailerWriteRequest body, RetailerCapabilities existing, DateTime nowUtc)
    {
        var product = string.IsNullOrWhiteSpace(body.ProductUrlTemplate) ? null : body.ProductUrlTemplate.Trim();
        var capabilities = (existing & ~FormFlags)
            | RetailerCapabilities.SearchLink
            | (product is null ? RetailerCapabilities.None : RetailerCapabilities.ProductLink);
        return new RetailerRecord(
            id,
            RetailerCodes.Normalize(body.Code),
            body.Name.Trim(),
            RetailerCodes.NormalizeCountry(body.CountryCode),
            body.Kind,
            body.Visibility,
            body.IsEnabled,
            body.SortOrder ?? 0,
            body.HomeUrl.Trim(),
            body.SearchUrlTemplate.Trim(),
            product,
            body.SearchLanguage,
            capabilities,
            nowUtc,
            nowUtc);
    }

    public static void ThrowUnlessDone(RetailerWriteOutcome outcome, Guid retailerId)
    {
        switch (outcome)
        {
            case RetailerWriteOutcome.Done:
                return;
            case RetailerWriteOutcome.CodeTaken:
                throw new StateConflictException(RetailerProblemCodes.RetailerCodeTaken, "Another retailer has this code.");
            default:
                throw new EntityNotFoundException("Retailer", retailerId.ToString());
        }
    }

    public static async Task<RetailerRecord> ReadAsync(IRetailerStore store, Guid retailerId, CancellationToken cancellationToken) =>
        await store.GetAsync(retailerId, cancellationToken) ?? throw new EntityNotFoundException("Retailer", retailerId.ToString());

    public static string Json(Dictionary<string, object?> details) => JsonSerializer.Serialize(details);

    /// <summary>The audited fields of a retailer (no timestamps).</summary>
    public static Dictionary<string, object?> Fields(RetailerRecord r) => new(StringComparer.Ordinal)
    {
        ["code"] = r.Code,
        ["name"] = r.Name,
        ["countryCode"] = r.CountryCode,
        ["kind"] = r.Kind.ToString(),
        ["visibility"] = r.Visibility.ToString(),
        ["isEnabled"] = r.IsEnabled,
        ["sortOrder"] = r.SortOrder,
        ["homeUrl"] = r.HomeUrl,
        ["searchUrlTemplate"] = r.SearchUrlTemplate,
        ["productUrlTemplate"] = r.ProductUrlTemplate,
        ["searchLanguage"] = r.SearchLanguage.ToCode(),
        ["capabilities"] = r.Capabilities.ToString(),
    };
}

/// <summary>Use case: every retailer (Admin and above), optionally of one country, with grant counts.</summary>
public sealed class ListAdminRetailersHandler(IRetailerStore store, ICurrentUser caller)
{
    public async Task<AdminRetailerListResponse> HandleAsync(AdminRetailerListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var country = query.Country is null ? null : RetailerCodes.NormalizeCountry(query.Country);
        var items = await store.ListAsync(country, cancellationToken);
        return new AdminRetailerListResponse([.. items.Select(AdminRetailerDto.From)]);
    }
}

/// <summary>Use case: one retailer (Admin and above). 404 when unknown.</summary>
public sealed class GetAdminRetailerHandler(IRetailerStore store, ICurrentUser caller)
{
    public async Task<AdminRetailerDto> HandleAsync(RetailerIdQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        return AdminRetailerDto.From(await RetailerWrites.ReadAsync(store, query.RetailerId, cancellationToken));
    }
}

/// <summary>
/// Use case: add a retailer (Admin and above). The validator has checked the URLs and the host allowlist. 409
/// <c>retailer-code-taken</c>. Audited (<c>retailers.create</c>).
/// </summary>
public sealed class CreateRetailerHandler(IRetailerStore store, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminRetailerDto> HandleAsync(RetailerWriteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();
        var id = Guid.CreateVersion7();
        var record = RetailerWrites.ToRecord(id, request, RetailerCapabilities.None, timeProvider.GetUtcNow().UtcDateTime);
        RetailerWrites.ThrowUnlessDone(await store.CreateAsync(record, record.CreatedAt, cancellationToken), id);

        await audit.WriteAsync(
            new AuditEntry(actor.ActorId, AuditActions.RetailerCreated, "Retailer", id.ToString(), actor.Ip, RetailerWrites.Json(RetailerWrites.Fields(record))),
            cancellationToken);

        return AdminRetailerDto.From(await RetailerWrites.ReadAsync(store, id, cancellationToken));
    }
}

/// <summary>
/// Use case: change a retailer (Admin and above); disabling replaces deleting. Grants and preferences are kept. 404
/// unknown; 409 <c>retailer-code-taken</c>. Audited (<c>retailers.update</c>, each changed field before and after) when
/// something changed.
/// </summary>
public sealed class UpdateRetailerHandler(IRetailerStore store, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminRetailerDto> HandleAsync(UpdateRetailerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var before = await RetailerWrites.ReadAsync(store, command.RetailerId, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var record = RetailerWrites.ToRecord(command.RetailerId, command.Body, before.Capabilities, now);
        RetailerWrites.ThrowUnlessDone(await store.UpdateAsync(record, now, cancellationToken), command.RetailerId);

        var old = RetailerWrites.Fields(before);
        var changes = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (field, value) in RetailerWrites.Fields(record))
        {
            if (!Equals(old[field], value))
            {
                changes[field + "Before"] = old[field];
                changes[field] = value;
            }
        }

        if (changes.Count > 0)
        {
            changes["retailerCode"] = record.Code;
            await audit.WriteAsync(
                new AuditEntry(actor.ActorId, AuditActions.RetailerUpdated, "Retailer", command.RetailerId.ToString(), actor.Ip, RetailerWrites.Json(changes)),
                cancellationToken);
        }

        return AdminRetailerDto.From(await RetailerWrites.ReadAsync(store, command.RetailerId, cancellationToken));
    }
}

/// <summary>Use case: the access grants of a retailer (Admin and above). 404 when the retailer is unknown.</summary>
public sealed class ListRetailerGrantsHandler(IRetailerStore store, IRetailerGrantStore grants, ICurrentUser caller)
{
    public async Task<RetailerGrantListResponse> HandleAsync(RetailerIdQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        await RetailerWrites.ReadAsync(store, query.RetailerId, cancellationToken);
        var items = await grants.ListAsync(query.RetailerId, cancellationToken);
        return new RetailerGrantListResponse([.. items.Select(RetailerGrantDto.From)]);
    }
}

/// <summary>
/// Use case: grant a retailer to a user (by e-mail or id) or an organization (Admin and above). Granting a public
/// retailer is allowed and harmless. 404 unknown retailer, user or organization; 409 <c>retailer-grant-exists</c>.
/// Audited (<c>retailers.grant</c>; the target's id, never the e-mail).
/// </summary>
public sealed class AddRetailerGrantHandler(
    IRetailerStore store,
    IRetailerGrantStore grants,
    IUserAccounts accounts,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<RetailerGrantDto> HandleAsync(AddRetailerGrantCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var retailer = await RetailerWrites.ReadAsync(store, command.RetailerId, cancellationToken);
        var body = command.Body;

        var userId = body.UserId;
        if (!string.IsNullOrWhiteSpace(body.UserEmail))
        {
            var account = await accounts.FindByEmailAsync(body.UserEmail.Trim(), cancellationToken)
                ?? throw new EntityNotFoundException("User", "by-email");
            userId = account.Id;
        }

        var id = Guid.CreateVersion7();
        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        var outcome = await grants.AddAsync(
            new NewRetailerGrant(id, retailer.Id, userId, userId is null ? body.OrganizationId : null, timeProvider.GetUtcNow().UtcDateTime, actor.ActorId, note),
            cancellationToken);
        switch (outcome)
        {
            case RetailerGrantOutcome.Done:
                break;
            case RetailerGrantOutcome.Duplicate:
                throw new StateConflictException(RetailerProblemCodes.RetailerGrantExists, "The user or organization already has a grant on this retailer.");
            case RetailerGrantOutcome.TargetNotFound:
                throw new EntityNotFoundException(userId is null ? "Organization" : "User", (userId ?? body.OrganizationId)?.ToString() ?? string.Empty);
            default:
                throw new EntityNotFoundException("Retailer", retailer.Id.ToString());
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.RetailerAccessGranted,
                "Retailer",
                retailer.Id.ToString(),
                actor.Ip,
                RetailerWrites.Json(new(StringComparer.Ordinal)
                {
                    ["retailerCode"] = retailer.Code,
                    ["grantId"] = id,
                    ["userId"] = userId,
                    ["organizationId"] = userId is null ? body.OrganizationId : null,
                })),
            cancellationToken);

        var stored = (await grants.ListAsync(retailer.Id, cancellationToken)).FirstOrDefault(g => g.Id == id)
            ?? throw new EntityNotFoundException("RetailerGrant", id.ToString());
        return RetailerGrantDto.From(stored);
    }
}

/// <summary>
/// Use case: revoke an access grant (Admin and above); the retailer disappears for that user or organization on the next
/// request. 404 when no such grant exists on that retailer. Audited (<c>retailers.revoke</c>).
/// </summary>
public sealed class RevokeRetailerGrantHandler(IRetailerStore store, IRetailerGrantStore grants, IAuditLogWriter audit, ICurrentUser caller)
{
    public async Task HandleAsync(RevokeRetailerGrantCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var retailer = await RetailerWrites.ReadAsync(store, command.RetailerId, cancellationToken);
        var removed = await grants.RemoveAsync(command.RetailerId, command.GrantId, cancellationToken)
            ?? throw new EntityNotFoundException("RetailerGrant", command.GrantId.ToString());

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.RetailerAccessRevoked,
                "Retailer",
                retailer.Id.ToString(),
                actor.Ip,
                RetailerWrites.Json(new(StringComparer.Ordinal)
                {
                    ["retailerCode"] = retailer.Code,
                    ["grantId"] = removed.Id,
                    ["userId"] = removed.UserId,
                    ["organizationId"] = removed.OrganizationId,
                })),
            cancellationToken);
    }
}
