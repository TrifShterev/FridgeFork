namespace FridgeFork.Domain.Organizations;

/// <summary>
/// A company (a business that runs several restaurants) managed by the SuperAdmin. Members are the accounts whose
/// <c>OrganizationId</c> points here; a member with the CompanyAdmin role manages the others.
/// </summary>
public class Organization
{
    public Guid Id { get; set; }

    /// <summary>Display name (1-120 chars). May repeat across organizations.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The official registry id (EIK, VAT number or Y-tunnus) as typed (1-32 chars).</summary>
    public string RegistryId { get; set; } = string.Empty;

    /// <summary>Upper-cased registry id without spaces, hyphens and dots. Unique.</summary>
    public string NormalizedRegistryId { get; set; } = string.Empty;

    /// <summary>ISO 3166-1 alpha-2 country code (upper case), or null.</summary>
    public string? CountryCode { get; set; }

    /// <summary>EU VAT number, upper case, without spaces, with country prefix; or null.</summary>
    public string? VatNumber { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>When the organization was deactivated (UTC); null while active.</summary>
    public DateTime? DeactivatedAt { get; set; }

    public Guid? DeactivatedBy { get; set; }

    /// <summary>The organization's paid plan.</summary>
    public OrganizationPlan Plan { get; set; } = OrganizationPlan.None;

    /// <summary>Paid kitchens (seats) of the Business plan; null when there is none.</summary>
    public int? BusinessKitchens { get; set; }

    /// <summary>When the Business plan ends (UTC); null for none or no expiry.</summary>
    public DateTime? BusinessExpiresAt { get; set; }
}
