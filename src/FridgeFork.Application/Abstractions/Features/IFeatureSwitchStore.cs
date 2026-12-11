namespace FridgeFork.Application.Abstractions.Features;

/// <summary>One company's override of a feature, with its name for the admin list.</summary>
public sealed record OrganizationFeatureOverrideRecord(
    Guid OrganizationId,
    string OrganizationName,
    bool Enabled,
    DateTime UpdatedAt,
    bool IsDeactivated);

/// <summary>The saved global switch of a feature.</summary>
/// <param name="Key">The feature key (<c>FeatureKeys</c>).</param>
/// <param name="Enabled">On or off for everyone (companies with an override aside).</param>
/// <param name="UpdatedAt">When an Admin last saved it (UTC), or null when the store does not report it.</param>
public sealed record FeatureSwitchRecord(string Key, bool Enabled, DateTime? UpdatedAt);

/// <summary>Persistence of feature switches (global) and per-company overrides.</summary>
public interface IFeatureSwitchStore
{
    /// <summary>The global switch, or null when no row exists (fall back to configuration).</summary>
    Task<bool?> GetGlobalAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// The global switch with its last change, or null when no row exists. The default implementation reports no
    /// <see cref="FeatureSwitchRecord.UpdatedAt"/>; the persistence store overrides it with the stored value.
    /// </summary>
    async Task<FeatureSwitchRecord?> GetGlobalRecordAsync(string key, CancellationToken cancellationToken) =>
        await GetGlobalAsync(key, cancellationToken) is { } enabled ? new FeatureSwitchRecord(key, enabled, null) : null;

    Task SetGlobalAsync(string key, bool enabled, Guid actorId, CancellationToken cancellationToken);

    /// <summary>The company override (true = always on, false = always off), or null = follow global.</summary>
    Task<bool?> GetOrganizationOverrideAsync(Guid organizationId, string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationFeatureOverrideRecord>> ListOrganizationOverridesAsync(string key, CancellationToken cancellationToken);

    /// <summary>Sets the override; null deletes the row (follow global). Returns false when the organization does not exist.</summary>
    Task<bool> SetOrganizationOverrideAsync(Guid organizationId, string key, bool? enabled, Guid actorId, CancellationToken cancellationToken);
}
