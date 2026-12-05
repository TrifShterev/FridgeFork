using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Common;

namespace FridgeFork.Application.Admin.Retailers;

/// <summary>
/// The input of <c>GET /api/v1/admin/retailers/organization-options</c>: the organization picker of the retailer grant
/// form (Admin and above).
/// </summary>
/// <param name="Q">Free text (max 100 chars), or null for the first organizations by name. Matched against the name (and the registry id).</param>
/// <param name="Limit">How many options to return, 1..50 (default 20).</param>
public sealed record RetailerOrganizationOptionsQuery(string? Q, int? Limit)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;
    public const int MaxTextLength = 100;
}

/// <summary>Rules for <see cref="RetailerOrganizationOptionsQuery"/>.</summary>
public sealed class RetailerOrganizationOptionsQueryValidator : AbstractValidator<RetailerOrganizationOptionsQuery>
{
    public RetailerOrganizationOptionsQueryValidator()
    {
        RuleFor(q => q.Q).MaximumLength(RetailerOrganizationOptionsQuery.MaxTextLength).PlainTextLine();
        RuleFor(q => q.Limit).InclusiveBetween(1, RetailerOrganizationOptionsQuery.MaxLimit).When(q => q.Limit is not null);
    }
}

/// <summary>An organization the admin can grant a restricted retailer to. No member data.</summary>
/// <param name="Id">The organization id (the grant's <c>organizationId</c>).</param>
/// <param name="Name">The company name (plain text; names may repeat).</param>
/// <param name="IsActive">False when deactivated: a grant to it has no effect until the organization is active again.</param>
public sealed record RetailerOrganizationOptionDto(Guid Id, string Name, bool IsActive);

/// <summary>The organization options, ordered by name.</summary>
/// <param name="Items">At most <c>limit</c> organizations, active and deactivated, ordered by name, then id.</param>
public sealed record RetailerOrganizationOptionsResponse(IReadOnlyList<RetailerOrganizationOptionDto> Items);

/// <summary>
/// Use case: search organizations by name for the retailer grant form (Admin and above). Read-only, not audited; returns
/// only the id, the name and the active state (the full list stays SuperAdmin-only).
/// </summary>
public sealed class ListRetailerOrganizationOptionsHandler(IOrganizationStore store, ICurrentUser caller)
{
    public async Task<RetailerOrganizationOptionsResponse> HandleAsync(
        RetailerOrganizationOptionsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var limit = query.Limit ?? RetailerOrganizationOptionsQuery.DefaultLimit;
        var text = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var page = await store.ListAsync(new OrganizationQuery(text, OrganizationStatusFilter.All, 1, limit), cancellationToken);
        return new RetailerOrganizationOptionsResponse(
            [.. page.Items.Select(o => new RetailerOrganizationOptionDto(o.Id, o.Name, o.IsActive))]);
    }
}
