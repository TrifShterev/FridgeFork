using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Audit;

/// <summary>Audit-log viewer input (<c>GET /api/v1/admin/audit</c>). Every filter is optional and they combine with AND.</summary>
/// <param name="ActorId">Only rows of exactly this acting user.</param>
/// <param name="ActorEmail">Only rows whose actor's current e-mail contains this text (case-insensitive; max 256 chars). Anonymous rows and rows of erased accounts never match.</param>
/// <param name="Action">
/// An action code or family (max 64 chars: lower-case letters, digits, <c>.</c>, <c>-</c>): <c>auth</c> matches every
/// <c>auth.*</c> code, <c>auth.login</c> only <c>auth.login</c>.
/// </param>
/// <param name="TargetType">Only rows with exactly this target type (e.g. <c>User</c>, <c>Recipe</c>, <c>Comment</c>; max 64 chars).</param>
/// <param name="TargetId">Only rows with exactly this target id (max 64 chars).</param>
/// <param name="From">Only rows at or after this instant (inclusive).</param>
/// <param name="To">Only rows before this instant (exclusive). Must be after <paramref name="From"/> when both are given.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record AdminAuditListRequest(
    Guid? ActorId,
    string? ActorEmail,
    string? Action,
    string? TargetType,
    string? TargetId,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int? Page,
    int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxPage = 100_000;
    public const int MaxEmailLength = 256;
    public const int MaxCodeLength = 64;
}

/// <summary>
/// Rules for <see cref="AdminAuditListRequest"/>: page ≥ 1, page size 1–100, <c>from</c> before <c>to</c>, one-line plain
/// text filters within the column sizes, an action made of lower-case letters, digits, dots and dashes.
/// </summary>
public sealed class AdminAuditListRequestValidator : AbstractValidator<AdminAuditListRequest>
{
    public AdminAuditListRequestValidator()
    {
        RuleFor(r => r.ActorId).NotEqual(Guid.Empty).When(r => r.ActorId is not null);
        RuleFor(r => r.ActorEmail).MaximumLength(AdminAuditListRequest.MaxEmailLength).PlainTextLine();
        RuleFor(r => r.Action)
            .MaximumLength(AdminAuditListRequest.MaxCodeLength)
            .Matches(@"\A\s*[a-z0-9][a-z0-9.\-]*\s*\z")
            .WithMessage("'{PropertyName}' must be an action code or family (lower-case letters, digits, '.' and '-').")
            .When(r => !string.IsNullOrWhiteSpace(r.Action));
        RuleFor(r => r.TargetType).MaximumLength(AdminAuditListRequest.MaxCodeLength).PlainTextLine();
        RuleFor(r => r.TargetId).MaximumLength(AdminAuditListRequest.MaxCodeLength).PlainTextLine();
        RuleFor(r => r.Page).InclusiveBetween(1, AdminAuditListRequest.MaxPage).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, AdminAuditListRequest.MaxPageSize).When(r => r.PageSize is not null);
        RuleFor(r => r.To)
            .Must((r, to) => r.From!.Value < to!.Value)
            .WithMessage("'to' must be after 'from'.")
            .When(r => r.From is not null && r.To is not null);
    }
}

/// <summary>One audit row. Every text is plain text: render it as such, never as HTML.</summary>
/// <param name="Id">The row id (newer rows have higher ids).</param>
/// <param name="At">When it happened (UTC).</param>
/// <param name="ActorId">The acting user, or null for anonymous events (e.g. a failed sign-in for an unknown e-mail).</param>
/// <param name="ActorEmail">The actor's current e-mail, or null (anonymous, or the account was erased).</param>
/// <param name="ActorDisplayName">The actor's current display name, or null.</param>
/// <param name="Action">The action code, e.g. <c>auth.login</c>, <c>users.soft-delete</c>, <c>translations.approve</c>.</param>
/// <param name="TargetType">What the action was on (e.g. <c>User</c>, <c>Recipe</c>), or null.</param>
/// <param name="TargetId">The target's id as text, or null.</param>
/// <param name="Ip">The caller's IP address, or null.</param>
/// <param name="Details">The structured details as stored (JSON text, at most 4,000 characters), or null.</param>
public sealed record AdminAuditEntryDto(
    long Id,
    DateTimeOffset At,
    Guid? ActorId,
    string? ActorEmail,
    string? ActorDisplayName,
    string Action,
    string? TargetType,
    string? TargetId,
    string? Ip,
    string? Details)
{
    /// <summary>Keeps the e-mail and IP out of logs.</summary>
    public override string ToString() => $"AdminAuditEntryDto {{ Id = {Id}, Action = {Action} }}";
}

/// <summary>A page of audit rows.</summary>
/// <param name="Items">The page, newest first.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Rows matching the filters.</param>
public sealed record AdminAuditListResponse(IReadOnlyList<AdminAuditEntryDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// Use case: browse the audit log, newest first, with filters. Admin and above (<see cref="Roles.AtLeast"/>), signed in
/// with TOTP; checked again here behind the endpoint's <c>admin</c> policy. Read-only and, like the other admin list
/// views, not audited itself (reads never write audit rows; that also keeps the viewer from filling the log it shows).
/// </summary>
public sealed class ListAuditLogHandler(IAuditLogReader reader, ICurrentUser caller)
{
    public async Task<AdminAuditListResponse> HandleAsync(AdminAuditListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireSignedIn();
        if (!caller.IsAtLeast(RoleLevel.Admin) || !caller.HasMultiFactor)
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? AdminAuditListRequest.DefaultPageSize;
        var query = new AuditLogQuery(
            request.ActorId,
            Trimmed(request.ActorEmail),
            Trimmed(request.Action),
            Trimmed(request.TargetType),
            Trimmed(request.TargetId),
            request.From?.UtcDateTime,
            request.To?.UtcDateTime,
            page,
            pageSize);
        var result = await reader.ListAsync(query, cancellationToken);
        return new AdminAuditListResponse(
            [.. result.Items.Select(row => new AdminAuditEntryDto(
                row.Id,
                Utc.From(row.At),
                row.ActorId,
                row.ActorEmail,
                row.ActorDisplayName,
                row.Action,
                row.TargetType,
                row.TargetId,
                row.Ip,
                row.DetailsJson))],
            page,
            pageSize,
            result.TotalCount);
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
