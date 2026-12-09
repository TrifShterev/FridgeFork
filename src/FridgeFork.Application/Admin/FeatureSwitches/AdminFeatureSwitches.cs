using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Features;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Features;

namespace FridgeFork.Application.Admin.FeatureSwitches;

// ---------------------------------------------------------------- Contracts

/// <summary>The input of <c>GET /api/v1/admin/features/{key}</c> (the route fixes the key, e.g. <c>smart-basket</c>).</summary>
/// <param name="Key">A switchable feature key (<see cref="FeatureSwitchKeys"/>).</param>
public sealed record FeatureKeyQuery(string Key);

/// <summary>Rules for <see cref="FeatureKeyQuery"/>.</summary>
public sealed class FeatureKeyQueryValidator : AbstractValidator<FeatureKeyQuery>
{
    public FeatureKeyQueryValidator()
    {
        RuleFor(q => q.Key).Must(FeatureSwitchKeys.IsKnown).WithMessage("'key' is not a switchable feature.");
    }
}

/// <summary>The body of <c>PUT /api/v1/admin/features/{key}</c>: the global switch.</summary>
/// <param name="Enabled">On or off for everyone, except companies set to "Always on" / "Always off".</param>
public sealed record SetFeatureSwitchRequest(bool Enabled);

/// <summary>The input of the global switch use case.</summary>
/// <param name="Key">A switchable feature key.</param>
/// <param name="Body">The body.</param>
public sealed record SetFeatureSwitchCommand(string Key, SetFeatureSwitchRequest Body);

/// <summary>Rules for <see cref="SetFeatureSwitchCommand"/>.</summary>
public sealed class SetFeatureSwitchCommandValidator : AbstractValidator<SetFeatureSwitchCommand>
{
    public SetFeatureSwitchCommandValidator()
    {
        RuleFor(c => c.Key).Must(FeatureSwitchKeys.IsKnown).WithMessage("'key' is not a switchable feature.");
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>The body of <c>PUT /api/v1/admin/features/{key}/organizations/{organizationId}</c>.</summary>
/// <param name="Mode"><c>inherit</c> (follow the global switch; removes the override), <c>on</c> (always on) or <c>off</c> (always off).</param>
public sealed record SetOrganizationFeatureRequest(OrganizationFeatureMode Mode);

/// <summary>Rules for <see cref="SetOrganizationFeatureRequest"/>.</summary>
public sealed class SetOrganizationFeatureRequestValidator : AbstractValidator<SetOrganizationFeatureRequest>
{
    public SetOrganizationFeatureRequestValidator()
    {
        RuleFor(r => r.Mode).IsInEnum().WithMessage("'mode' must be inherit, on or off.");
    }
}

/// <summary>The input of the company override use case.</summary>
/// <param name="Key">A switchable feature key.</param>
/// <param name="OrganizationId">The company (from the URL; checked to exist).</param>
/// <param name="Body">The body.</param>
public sealed record SetOrganizationFeatureCommand(string Key, Guid OrganizationId, SetOrganizationFeatureRequest Body);

/// <summary>Rules for <see cref="SetOrganizationFeatureCommand"/>.</summary>
public sealed class SetOrganizationFeatureCommandValidator : AbstractValidator<SetOrganizationFeatureCommand>
{
    public SetOrganizationFeatureCommandValidator()
    {
        RuleFor(c => c.Key).Must(FeatureSwitchKeys.IsKnown).WithMessage("'key' is not a switchable feature.");
        RuleFor(c => c.OrganizationId).NotEmpty();
        RuleFor(c => c.Body).NotNull().SetValidator(new SetOrganizationFeatureRequestValidator());
    }
}

/// <summary>A company with an override of the feature.</summary>
/// <param name="OrganizationId">The organization id.</param>
/// <param name="OrganizationName">The company name (plain text).</param>
/// <param name="Enabled">True: always on for its members; false: always off. (Companies following the global switch are not listed.)</param>
/// <param name="UpdatedAt">When the override was last saved (UTC).</param>
/// <param name="IsDeactivated">The company is deactivated: the override has no effect until it is active again.</param>
public sealed record OrganizationFeatureOverrideDto(
    Guid OrganizationId,
    string OrganizationName,
    bool Enabled,
    DateTimeOffset UpdatedAt,
    bool IsDeactivated)
{
    internal static OrganizationFeatureOverrideDto From(OrganizationFeatureOverrideRecord record) => new(
        record.OrganizationId,
        record.OrganizationName,
        record.Enabled,
        new DateTimeOffset(DateTime.SpecifyKind(record.UpdatedAt, DateTimeKind.Utc)),
        record.IsDeactivated);
}

/// <summary>A switchable feature: its global switch and the company overrides (Admin → Feature switches).</summary>
/// <param name="Key">The feature key (e.g. <c>smart-basket</c>).</param>
/// <param name="Enabled">The effective global value: what guests, users without a company and companies set to "Follow global" get.</param>
/// <param name="Source"><c>admin</c> when an Admin saved the switch; <c>configuration</c> while it still comes from configuration (e.g. <c>ShoppingBasket:Enabled</c>).</param>
/// <param name="ConfigurationEnabled">The configuration fallback (used only while <c>source</c> is <c>configuration</c>).</param>
/// <param name="UpdatedAt">When an Admin last saved the global switch (UTC), or null (never saved, or not reported).</param>
/// <param name="Organizations">The companies with an override ("Always on" / "Always off"), ordered by name. Every other company follows the global switch.</param>
public sealed record FeatureSwitchDto(
    string Key,
    bool Enabled,
    FeatureSource Source,
    bool ConfigurationEnabled,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<OrganizationFeatureOverrideDto> Organizations);

// ---------------------------------------------------------------- Handlers

/// <summary>Builds a <see cref="FeatureSwitchDto"/> (shared by the read and both writes).</summary>
internal static class FeatureSwitchReads
{
    public static async Task<FeatureSwitchDto> ReadAsync(
        string key,
        IFeatureSwitchStore store,
        IFeatureAvailability features,
        CancellationToken cancellationToken)
    {
        // Read the global value straight from the store (not the request-scoped memo), so a write in this request shows.
        var saved = await store.GetGlobalRecordAsync(key, cancellationToken);
        var overrides = await store.ListOrganizationOverridesAsync(key, cancellationToken);
        var fallback = features.ConfigurationDefault(key);
        return new FeatureSwitchDto(
            key,
            saved?.Enabled ?? fallback,
            saved is null ? FeatureSource.Configuration : FeatureSource.Admin,
            fallback,
            saved?.UpdatedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null,
            [.. overrides.Select(OrganizationFeatureOverrideDto.From)]);
    }

    public static string Json(Dictionary<string, object?> details) => JsonSerializer.Serialize(details);

    public static string ModeCode(OrganizationFeatureMode mode) => mode switch
    {
        OrganizationFeatureMode.On => "on",
        OrganizationFeatureMode.Off => "off",
        _ => "inherit",
    };
}

/// <summary>Use case: a feature's global switch and company overrides (Admin and above, signed in with TOTP). Not audited.</summary>
public sealed class GetFeatureSwitchHandler(IFeatureSwitchStore store, IFeatureAvailability features, ICurrentUser caller)
{
    public async Task<FeatureSwitchDto> HandleAsync(FeatureKeyQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        return await FeatureSwitchReads.ReadAsync(query.Key, store, features, cancellationToken);
    }
}

/// <summary>
/// Use case: save a feature's global switch (Admin and above). From then on <c>ShoppingBasket:Enabled</c> (or the key's
/// configuration fallback) no longer applies. Takes effect on the next request. Audited (<c>features.updated</c>) on every
/// save, with the value before and its source.
/// </summary>
public sealed class SetFeatureSwitchHandler(
    IFeatureSwitchStore store,
    IFeatureAvailability features,
    IAuditLogWriter audit,
    ICurrentUser caller)
{
    public async Task<FeatureSwitchDto> HandleAsync(SetFeatureSwitchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var before = await store.GetGlobalAsync(command.Key, cancellationToken);
        await store.SetGlobalAsync(command.Key, command.Body.Enabled, actor.ActorId, cancellationToken);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.FeatureUpdated,
                "FeatureSwitch",
                command.Key,
                actor.Ip,
                FeatureSwitchReads.Json(new(StringComparer.Ordinal)
                {
                    ["key"] = command.Key,
                    ["enabledBefore"] = before ?? features.ConfigurationDefault(command.Key),
                    ["sourceBefore"] = before is null ? "configuration" : "admin",
                    ["enabled"] = command.Body.Enabled,
                })),
            cancellationToken);

        return await FeatureSwitchReads.ReadAsync(command.Key, store, features, cancellationToken);
    }
}

/// <summary>
/// Use case: set a company's override of a feature (Admin and above; not a CompanyAdmin): <c>inherit</c> removes it,
/// <c>on</c> / <c>off</c> force it for the company's members while the company is active. Plan rules still apply on top
/// (the Smart Shopping Basket stays Pro and above). 404 unknown organization. Audited
/// (<c>features.organization-updated</c>, mode before and after) on every save.
/// </summary>
public sealed class SetOrganizationFeatureHandler(
    IFeatureSwitchStore store,
    IFeatureAvailability features,
    IAuditLogWriter audit,
    ICurrentUser caller)
{
    public async Task<FeatureSwitchDto> HandleAsync(SetOrganizationFeatureCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var before = await store.GetOrganizationOverrideAsync(command.OrganizationId, command.Key, cancellationToken);
        if (!await store.SetOrganizationOverrideAsync(
                command.OrganizationId, command.Key, command.Body.Mode.ToOverride(), actor.ActorId, cancellationToken))
        {
            throw new EntityNotFoundException("Organization", command.OrganizationId.ToString());
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.FeatureOrganizationUpdated,
                "Organization",
                command.OrganizationId.ToString(),
                actor.Ip,
                FeatureSwitchReads.Json(new(StringComparer.Ordinal)
                {
                    ["key"] = command.Key,
                    ["modeBefore"] = FeatureSwitchReads.ModeCode(FeatureAvailabilityExtensions.ToMode(before)),
                    ["mode"] = FeatureSwitchReads.ModeCode(command.Body.Mode),
                })),
            cancellationToken);

        return await FeatureSwitchReads.ReadAsync(command.Key, store, features, cancellationToken);
    }
}
