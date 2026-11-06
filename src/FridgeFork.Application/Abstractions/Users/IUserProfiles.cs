using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Abstractions.Users;

/// <summary>
/// The signed-in user's own profile, avatar and Pro request (columns of the Identity user). Implemented by
/// application-api in <c>Infrastructure/Auth/Identity</c> over <c>UserManager</c>, registered <b>scoped</b>.
/// Authorization is the caller's job: the id always comes from the access token.
/// </summary>
public interface IUserProfiles
{
    /// <summary>The profile, or null when the account does not exist.</summary>
    Task<ProfileRecord?> GetAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Replaces the profile fields. False when the account does not exist.</summary>
    Task<bool> UpdateAsync(Guid userId, ProfileFields profile, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the avatar (<paramref name="kind"/> with its preset id or image key; the other one is cleared). Returns the
    /// image key the account had before (so the caller can delete the old file), or null; throws
    /// <c>EntityNotFoundException</c> when the account does not exist.
    /// </summary>
    Task<string?> SetAvatarAsync(Guid userId, AvatarKind kind, string? presetId, string? imageKey, CancellationToken cancellationToken);

    /// <summary>Sets or clears (<see cref="RequestedPlan.None"/>, <paramref name="requestedAtUtc"/> null) the pending Pro request.</summary>
    Task SetRequestedPlanAsync(Guid userId, RequestedPlan plan, DateTime? requestedAtUtc, CancellationToken cancellationToken);
}

/// <summary>A profile as stored.</summary>
/// <param name="Email">E-mail (read-only here).</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Phone">Phone, or null (accounts created before sign-up existed).</param>
/// <param name="AddressLine">Street address, or null.</param>
/// <param name="City">City, or null.</param>
/// <param name="PostCode">Postcode, or null.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2, or null.</param>
public sealed record ProfileRecord(
    string Email,
    string? DisplayName,
    string? Phone,
    string? AddressLine,
    string? City,
    string? PostCode,
    string? CountryCode)
{
    public override string ToString() => "ProfileRecord { }";
}
