using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Abstractions.Retailers;

/// <summary>
/// The Admin-managed retailer list (<c>Retailers</c>) and the facts about a shopper the visibility rule needs.
/// Implemented by domain-data in <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by
/// <c>AddPersistence()</c>. Never EF types; every read is <c>AsNoTracking</c>.
/// <para>
/// <b>The visibility rule</b> (docs/smart-shopping-basket-plan.md §6), applied <b>in SQL</b> by every <c>*Visible*</c>
/// method: a retailer is visible to a <see cref="RetailerViewer"/> only if it is enabled (<c>IsEnabled</c>) <b>and</b>
/// its <c>Visibility</c> is <see cref="RetailerVisibility.Public"/>, <b>or</b> a <c>RetailerAccessGrant</c> exists with
/// <c>UserId</c> = <see cref="RetailerViewer.UserId"/>, <b>or</b> (when <see cref="RetailerViewer.OrganizationId"/> is
/// not null) a grant exists with <c>OrganizationId</c> = that id. The caller passes the organization id only when the
/// organization is active, so the store does not look at the organization itself. A retailer that is not visible must
/// be indistinguishable from one that does not exist (null / absent), so restricted retailers cannot be enumerated.
/// </para>
/// <para>
/// Authorization (Pro+ for the <c>*Visible*</c> reads, Admin+ for the admin methods) and auditing are the caller's job.
/// The caller passes trimmed, validated values (code lower-case, country upper-case). Each write is its own unit of
/// work. A unique-key violation on <c>Code</c> is reported as <see cref="RetailerWriteOutcome.CodeTaken"/>, never thrown
/// as an EF Core or SqlClient exception. There is no hard delete: a retailer is disabled instead.
/// </para>
/// </summary>
public interface IRetailerStore
{
    /// <summary>
    /// The shopper's country and organization in one query: <c>ApplicationUser.CountryCode</c>, its
    /// <c>OrganizationId</c>, whether that organization is active (<c>DeactivatedAt</c> null) and the organization's
    /// <c>CountryCode</c>. Null when the account does not exist (or is soft-deleted).
    /// </summary>
    /// <param name="userId">The caller (from the access token).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ShopperRecord?> GetShopperAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Every retailer visible to <paramref name="viewer"/> in any country (the visibility rule above), ordered by
    /// <c>CountryCode</c>, <c>SortOrder</c>, <c>Name</c>, <c>Code</c>. The caller derives both the country list and the
    /// retailers of the chosen country from it (one query; the list is small). Empty when there are none.
    /// </summary>
    /// <param name="viewer">The caller and their active organization.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<RetailerRecord>> ListAllVisibleAsync(RetailerViewer viewer, CancellationToken cancellationToken);

    /// <summary>
    /// The retailer with <paramref name="code"/> (exact, lower-case) when it is visible to <paramref name="viewer"/> (the
    /// visibility rule above, any country); null when it does not exist <b>or</b> is not visible.
    /// </summary>
    /// <param name="viewer">The caller and their active organization.</param>
    /// <param name="code">The retailer code from the request (never trusted).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RetailerRecord?> GetVisibleByCodeAsync(RetailerViewer viewer, string code, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: every retailer (enabled or not, public or restricted), optionally of one country, ordered by
    /// <c>CountryCode</c>, <c>SortOrder</c>, <c>Name</c>, <c>Code</c>, each with its grant count.
    /// </summary>
    /// <param name="countryCode">Upper-case country filter, or null for all.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<RetailerRecord>> ListAsync(string? countryCode, CancellationToken cancellationToken);

    /// <summary>Admin: one retailer by id (any state) with its grant count, or null when it does not exist.</summary>
    /// <param name="retailerId">The retailer (from the URL).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RetailerRecord?> GetAsync(Guid retailerId, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: inserts <paramref name="retailer"/> with its id (chosen by the caller), <c>CreatedAt</c> =
    /// <c>UpdatedAt</c> = <paramref name="nowUtc"/> (the record's own timestamps and grant count are ignored).
    /// <see cref="RetailerWriteOutcome.CodeTaken"/> when another retailer has the code (nothing written), otherwise
    /// <see cref="RetailerWriteOutcome.Done"/>.
    /// </summary>
    Task<RetailerWriteOutcome> CreateAsync(RetailerRecord retailer, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: replaces every editable field (<c>Code</c>, <c>Name</c>, <c>CountryCode</c>, <c>Kind</c>,
    /// <c>Visibility</c>, <c>IsEnabled</c>, <c>SortOrder</c>, <c>HomeUrl</c>, <c>SearchUrlTemplate</c>,
    /// <c>ProductUrlTemplate</c>, <c>SearchLanguage</c>, <c>Capabilities</c>) of the retailer with
    /// <see cref="RetailerRecord.Id"/>; <c>UpdatedAt</c> = <paramref name="nowUtc"/> when a value changed.
    /// <see cref="RetailerWriteOutcome.NotFound"/> when it does not exist, <see cref="RetailerWriteOutcome.CodeTaken"/>
    /// when <b>another</b> retailer has the code; nothing is written then. Grants and preferences are kept.
    /// </summary>
    Task<RetailerWriteOutcome> UpdateAsync(RetailerRecord retailer, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>Who is looking at the retailer list (see <see cref="IRetailerStore"/>).</summary>
/// <param name="UserId">The caller (from the access token).</param>
/// <param name="OrganizationId">The caller's organization when it is <b>active</b>; null otherwise (no organization grants apply).</param>
public sealed record RetailerViewer(Guid UserId, Guid? OrganizationId);

/// <summary>The facts about a shopper the basket needs (see <see cref="IRetailerStore.GetShopperAsync"/>).</summary>
/// <param name="CountryCode">The account's ISO 3166-1 alpha-2 country, or null.</param>
/// <param name="OrganizationId">The account's organization, or null.</param>
/// <param name="OrganizationActive">True when the organization exists and is not deactivated.</param>
/// <param name="OrganizationCountryCode">The organization's country, or null.</param>
public sealed record ShopperRecord(string? CountryCode, Guid? OrganizationId, bool OrganizationActive, string? OrganizationCountryCode);

/// <summary>A retailer row.</summary>
/// <param name="Id">The retailer id.</param>
/// <param name="Code">Unique lower-case kebab code (max 40).</param>
/// <param name="Name">Display name (plain text, max 80).</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2, upper-case.</param>
/// <param name="Kind">Consumer or wholesale.</param>
/// <param name="Visibility">Public, or restricted to granted users and organizations.</param>
/// <param name="IsEnabled">False hides it from every user.</param>
/// <param name="SortOrder">Ascending order within a country.</param>
/// <param name="HomeUrl">The retailer's https home page.</param>
/// <param name="SearchUrlTemplate">https search URL with exactly one <c>{q}</c>.</param>
/// <param name="ProductUrlTemplate">https product URL with exactly one <c>{q}</c> (Phase 2), or null.</param>
/// <param name="SearchLanguage">The language search terms are written in.</param>
/// <param name="Capabilities">What the retailer supports (Phase 1: <see cref="RetailerCapabilities.SearchLink"/>).</param>
/// <param name="CreatedAt">Created (UTC).</param>
/// <param name="UpdatedAt">Last changed (UTC).</param>
public sealed record RetailerRecord(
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
    RetailerCapabilities Capabilities,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    /// <summary>The number of access grants (admin reads only; 0 from the <c>*Visible*</c> reads).</summary>
    public int GrantCount { get; init; }
}

/// <summary>How a retailer write ended.</summary>
public enum RetailerWriteOutcome
{
    /// <summary>Written (or nothing to change).</summary>
    Done = 0,

    /// <summary>No retailer has that id. Maps to 404.</summary>
    NotFound = 1,

    /// <summary>Another retailer has the code. Maps to 409 <c>retailer-code-taken</c>.</summary>
    CodeTaken = 2,
}

/// <summary>
/// Access grants of restricted retailers (<c>RetailerAccessGrants</c>). Implemented by domain-data, registered
/// <b>scoped</b> by <c>AddPersistence()</c>. Admin+ and auditing are the caller's job; each write is its own unit of
/// work. Exactly one of <c>UserId</c> / <c>OrganizationId</c> is set on every grant.
/// </summary>
public interface IRetailerGrantStore
{
    /// <summary>
    /// The grants of a retailer, newest <c>GrantedAt</c> first, then id, each with the user's e-mail (for a user grant)
    /// or the organization's name (for an organization grant) for display. One query. Empty when none (also for an
    /// unknown retailer).
    /// </summary>
    Task<IReadOnlyList<RetailerGrantRecord>> ListAsync(Guid retailerId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts a grant (<see cref="NewRetailerGrant"/>; exactly one of user / organization is set, checked by the caller).
    /// <see cref="RetailerGrantOutcome.RetailerNotFound"/> when the retailer does not exist,
    /// <see cref="RetailerGrantOutcome.Duplicate"/> when that user or organization already has a grant on the retailer
    /// (the unique filtered indexes; a concurrent duplicate is reported the same way, never thrown);
    /// <see cref="RetailerGrantOutcome.TargetNotFound"/> on a foreign-key violation (user or organization deleted
    /// meanwhile). Nothing is written unless the outcome is <see cref="RetailerGrantOutcome.Done"/>.
    /// </summary>
    Task<RetailerGrantOutcome> AddAsync(NewRetailerGrant grant, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the grant <paramref name="grantId"/> of retailer <paramref name="retailerId"/> and returns it as it was
    /// (with e-mail / organization name); null when no such grant exists <b>on that retailer</b> (nothing deleted).
    /// </summary>
    Task<RetailerGrantRecord?> RemoveAsync(Guid retailerId, Guid grantId, CancellationToken cancellationToken);
}

/// <summary>A new access grant.</summary>
/// <param name="Id">The grant id (chosen by the caller).</param>
/// <param name="RetailerId">The retailer.</param>
/// <param name="UserId">The granted user, or null.</param>
/// <param name="OrganizationId">The granted organization, or null.</param>
/// <param name="GrantedAt">Now (UTC).</param>
/// <param name="GrantedByUserId">The acting admin.</param>
/// <param name="Note">Optional note (plain text, max 200).</param>
public sealed record NewRetailerGrant(
    Guid Id,
    Guid RetailerId,
    Guid? UserId,
    Guid? OrganizationId,
    DateTime GrantedAt,
    Guid GrantedByUserId,
    string? Note);

/// <summary>A stored access grant, with display names.</summary>
/// <param name="Id">The grant id.</param>
/// <param name="RetailerId">The retailer.</param>
/// <param name="UserId">The granted user, or null.</param>
/// <param name="UserEmail">That user's e-mail, or null.</param>
/// <param name="OrganizationId">The granted organization, or null.</param>
/// <param name="OrganizationName">That organization's name, or null.</param>
/// <param name="GrantedAt">When (UTC).</param>
/// <param name="GrantedByUserId">The admin who granted it.</param>
/// <param name="Note">The note, or null.</param>
public sealed record RetailerGrantRecord(
    Guid Id,
    Guid RetailerId,
    Guid? UserId,
    string? UserEmail,
    Guid? OrganizationId,
    string? OrganizationName,
    DateTime GrantedAt,
    Guid GrantedByUserId,
    string? Note)
{
    /// <summary>Keeps the e-mail out of logs.</summary>
    public override string ToString() => $"RetailerGrantRecord {{ Id = {Id} }}";
}

/// <summary>How <see cref="IRetailerGrantStore.AddAsync"/> ended.</summary>
public enum RetailerGrantOutcome
{
    /// <summary>The grant was inserted.</summary>
    Done = 0,

    /// <summary>The retailer does not exist. Maps to 404.</summary>
    RetailerNotFound = 1,

    /// <summary>The user or organization does not exist (any more). Maps to 404.</summary>
    TargetNotFound = 2,

    /// <summary>That user or organization already has a grant on the retailer. Maps to 409 <c>retailer-grant-exists</c>.</summary>
    Duplicate = 3,
}

/// <summary>
/// The retailer a user remembered per country (<c>UserShoppingPreferences</c>, key (<c>UserId</c>, <c>CountryCode</c>)).
/// Implemented by domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>. The user id always comes from the
/// access token; every statement is scoped to it.
/// </summary>
public interface IUserShoppingPreferenceStore
{
    /// <summary>The remembered retailer id for <paramref name="countryCode"/>, or null.</summary>
    Task<Guid?> GetRetailerIdAsync(Guid userId, string countryCode, CancellationToken cancellationToken);

    /// <summary>
    /// Creates or overwrites the row (<paramref name="userId"/>, <paramref name="countryCode"/>) with
    /// <paramref name="retailerId"/> and <c>UpdatedAt</c> = now (injected <see cref="TimeProvider"/>). Atomic per key (a
    /// concurrent upsert never fails with a primary-key violation). A foreign-key violation (retailer gone) is thrown as
    /// <see cref="Persistence.EntityNotFoundException"/>.
    /// </summary>
    Task SetAsync(Guid userId, string countryCode, Guid retailerId, CancellationToken cancellationToken);
}
