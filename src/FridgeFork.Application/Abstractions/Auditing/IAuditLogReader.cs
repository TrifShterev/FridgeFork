using FridgeFork.Domain.Moderation;

namespace FridgeFork.Application.Abstractions.Auditing;

/// <summary>
/// Reads <see cref="AuditLog"/> rows for the admin audit viewer (<c>GET /api/v1/admin/audit</c>, Admin and above).
/// Read-only, no tracking, no locks. Implemented by domain-data in <c>Infrastructure/Persistence/Stores</c>, registered
/// <b>scoped</b> by <c>AddPersistence()</c>. The role check is the handler's job.
/// <para>
/// Filters are optional and combine with AND. All string comparisons follow the database collation
/// (case-insensitive). The query is parameterised (EF Core LINQ); no SQL is built from the filter text.
/// </para>
/// </summary>
public interface IAuditLogReader
{
    /// <summary>
    /// One page of matching rows, <b>newest first</b> (<c>At</c> descending, then <c>Id</c> descending, so equal times
    /// keep a stable order): skip <c>(Page - 1) * PageSize</c>, take <c>PageSize</c>. <see cref="AuditLogPage.TotalCount"/>
    /// is the number of rows matching the filters (not just this page). A page past the end is empty with the real
    /// total.
    /// </summary>
    /// <param name="query">The filters and the page (validated by the caller: page ≥ 1, page size 1..100, <c>From</c> before <c>To</c>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<AuditLogPage> ListAsync(AuditLogQuery query, CancellationToken cancellationToken);
}

/// <summary>The audit viewer query. Every filter is optional (null = no filter).</summary>
/// <param name="ActorId">Only rows whose <c>ActorId</c> is exactly this user.</param>
/// <param name="ActorEmail">Only rows whose actor's current e-mail contains this text. Rows without an actor, or whose actor account no longer exists, never match.</param>
/// <param name="Action">
/// Only rows whose <c>Action</c> equals this code or belongs to this family: <c>auth</c> matches every
/// <c>auth.*</c> code, <c>auth.login</c> matches <c>auth.login</c> only (not <c>auth.login-failed</c>). In SQL terms:
/// <c>Action = @a OR Action LIKE @a + '.%'</c>, with <c>%</c>, <c>_</c> and <c>[</c> in the value escaped. See <see cref="AuditActions"/>.
/// </param>
/// <param name="TargetType">Only rows with exactly this <c>TargetType</c> (e.g. <c>User</c>, <c>Recipe</c>).</param>
/// <param name="TargetId">Only rows with exactly this <c>TargetId</c>.</param>
/// <param name="From">Only rows with <c>At</c> ≥ this (UTC, inclusive).</param>
/// <param name="To">Only rows with <c>At</c> &lt; this (UTC, exclusive).</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Page size (1..100).</param>
public sealed record AuditLogQuery(
    Guid? ActorId,
    string? ActorEmail,
    string? Action,
    string? TargetType,
    string? TargetId,
    DateTime? From,
    DateTime? To,
    int Page,
    int PageSize);

/// <summary>A page of audit rows.</summary>
/// <param name="Items">The rows of the page, newest first.</param>
/// <param name="TotalCount">Rows matching the filters.</param>
public sealed record AuditLogPage(IReadOnlyList<AuditLogRow> Items, int TotalCount);

/// <summary>One audit row as the viewer shows it (every column of <see cref="AuditLog"/>, plus who the actor is).</summary>
/// <param name="Id">The row id.</param>
/// <param name="At">When it happened (UTC).</param>
/// <param name="ActorId">The acting user, or null for anonymous events.</param>
/// <param name="ActorEmail">The actor's current e-mail, or null (anonymous, or the account was erased).</param>
/// <param name="ActorDisplayName">The actor's current display name, or null.</param>
/// <param name="Action">The action code (<see cref="AuditActions"/>).</param>
/// <param name="TargetType">The target kind, or null.</param>
/// <param name="TargetId">The target id as text, or null.</param>
/// <param name="Ip">The caller's IP address, or null.</param>
/// <param name="DetailsJson">The structured details as stored (JSON text, max 4,000 chars), or null. Shown as plain text.</param>
public sealed record AuditLogRow(
    long Id,
    DateTime At,
    Guid? ActorId,
    string? ActorEmail,
    string? ActorDisplayName,
    string Action,
    string? TargetType,
    string? TargetId,
    string? Ip,
    string? DetailsJson)
{
    /// <summary>Keeps the e-mail and IP out of logs.</summary>
    public override string ToString() => $"AuditLogRow {{ Id = {Id}, Action = {Action} }}";
}
