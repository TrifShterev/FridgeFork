using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Abstractions.Users;

/// <summary>
/// Reads and appends an account's accepted legal documents (<c>UserConsent</c> rows, append-only). Sign-up writes its
/// rows through <see cref="IUserRegistrations"/>; later acceptances (<c>POST /me/legal-acceptance</c>) go through here.
/// Implemented by application-api in <c>Infrastructure/Auth/Identity</c>, registered <b>scoped</b> by <c>AddAuth()</c>.
/// </summary>
public interface IUserConsents
{
    /// <summary>
    /// Every distinct (document, version) the account accepted, each with its newest acceptance time. Empty for an
    /// account with no consent rows.
    /// </summary>
    Task<IReadOnlyList<AcceptedConsent>> GetAcceptedAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Appends one row per document in <paramref name="documents"/> with <paramref name="version"/> and <paramref name="acceptedAtUtc"/>, in one save.</summary>
    Task RecordAsync(Guid userId, IReadOnlyList<ConsentKind> documents, string version, DateTime acceptedAtUtc, CancellationToken cancellationToken);
}

/// <summary>A document version the account accepted.</summary>
/// <param name="Kind">The document.</param>
/// <param name="Version">The accepted version (as stored).</param>
/// <param name="AcceptedAtUtc">When it was accepted (UTC; the newest time when it was accepted more than once).</param>
public sealed record AcceptedConsent(ConsentKind Kind, string Version, DateTime AcceptedAtUtc);
