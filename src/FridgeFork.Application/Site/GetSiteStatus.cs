using FridgeFork.Application.Suggestions.Local;

namespace FridgeFork.Application.Site;

/// <summary>
/// The launch switch (<c>Launch:Public</c>). While <see cref="IsPublic"/> is false, guest and registration endpoints
/// answer non-admins with 403 <c>prelaunch</c>. Registered as a singleton by the API.
/// </summary>
/// <param name="IsPublic">True once the site is launched.</param>
public sealed record LaunchSettings(bool IsPublic);

/// <summary>Whether the site is open to the public (<c>GET /api/v1/site-status</c>).</summary>
/// <param name="IsPublic">False before launch: the web app shows "Coming soon" to everyone but admins.</param>
/// <param name="CatalogueReady">False while the catalogue is still loading (suggestions answer 503 until then).</param>
public sealed record SiteStatusResponse(bool IsPublic, bool CatalogueReady);

/// <summary>Use case: report the launch state.</summary>
public sealed class GetSiteStatusHandler(LaunchSettings launch, CatalogueIndex index)
{
    public SiteStatusResponse Handle() => new(launch.IsPublic, index.IsReady);
}
