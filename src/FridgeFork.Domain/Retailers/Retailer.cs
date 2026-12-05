using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Retailers;

public enum RetailerKind
{
    Consumer = 0,
    Wholesale = 1,
}

public enum RetailerVisibility
{
    Public = 0,
    Restricted = 1,
}

[Flags]
public enum RetailerCapabilities
{
    None = 0,
    SearchLink = 1,
    ProductLink = 2,
    SharedListImport = 4,
    Catalogue = 8,
    StorePrices = 16,
    StoreAvailability = 32,
    SavedListWrite = 64,
    BasketWrite = 128,
    AccountLink = 256,
}

/// <summary>Status of an offline-generated shop hint (search term, typical pack). Users only see Reviewed values.</summary>
public enum ShopHintStatus
{
    Draft = 0,
    Reviewed = 1,
}

/// <summary>An online grocery retailer the shopping list can link to, per country.</summary>
public class Retailer
{
    public Guid Id { get; set; }

    /// <summary>Unique lower-case kebab code (max 40).</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>ISO 3166-1 alpha-2, upper case.</summary>
    public string CountryCode { get; set; } = string.Empty;

    public RetailerKind Kind { get; set; } = RetailerKind.Consumer;

    public RetailerVisibility Visibility { get; set; } = RetailerVisibility.Public;

    public bool IsEnabled { get; set; } = true;

    public int SortOrder { get; set; }

    public string HomeUrl { get; set; } = string.Empty;

    /// <summary>Contains the {q} placeholder.</summary>
    public string SearchUrlTemplate { get; set; } = string.Empty;

    public string? ProductUrlTemplate { get; set; }

    public Language SearchLanguage { get; set; }

    public RetailerCapabilities Capabilities { get; set; } = RetailerCapabilities.None;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>Grants a user or an organization access to a Restricted retailer. Exactly one of UserId / OrganizationId is set.</summary>
public class RetailerAccessGrant
{
    public Guid Id { get; set; }

    public Guid RetailerId { get; set; }

    public Guid? UserId { get; set; }

    public Guid? OrganizationId { get; set; }

    public DateTime GrantedAt { get; set; }

    /// <summary>The admin who granted it. No foreign key (like AuditLog).</summary>
    public Guid GrantedByUserId { get; set; }

    public string? Note { get; set; }
}

/// <summary>The retailer a user picked for a country.</summary>
public class UserShoppingPreference
{
    public Guid UserId { get; set; }

    public string CountryCode { get; set; } = string.Empty;

    public Guid RetailerId { get; set; }

    public DateTime UpdatedAt { get; set; }
}
