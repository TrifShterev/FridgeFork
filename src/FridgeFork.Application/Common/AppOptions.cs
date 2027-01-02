namespace FridgeFork.Application.Common;

/// <summary>
/// The <c>App</c> configuration section: where the web app and the API live, for links in e-mails. Bound and validated at
/// start-up by the API (absolute http(s) URLs without query or fragment; the web one is required when e-mail is actually sent).
/// </summary>
public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>
    /// The public web app's base URL, e.g. <c>https://fridgefork.app</c> (Development: <c>http://localhost:5173</c>).
    /// Null when not configured: the e-mails that need a link are then not sent (a warning is logged).
    /// </summary>
    public string? PublicWebBaseUrl { get; set; }

    /// <summary>
    /// The API's own public base URL without <c>/api/v1</c>, e.g. <c>https://api.fridgefork.com</c>, for the few e-mail links
    /// that open an API address (the Business checkout link, the prepaid pay and renewal links). Null when not configured: then
    /// the web address is used, which is right only where the web host also answers <c>/api</c> (Development: the Vite proxy).
    /// Links to pages of the web app always use <see cref="PublicWebBaseUrl"/>.
    /// </summary>
    public string? PublicApiBaseUrl { get; set; }

    /// <summary>True when <paramref name="value"/> is empty (not configured) or an absolute http(s) URL without query or fragment.</summary>
    public static bool IsValidBaseUrl(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && string.IsNullOrEmpty(uri.UserInfo));

    /// <summary>The web app's base URL without a trailing slash, or null when not configured or invalid.</summary>
    public string? NormalizedBaseUrl() => Normalize(PublicWebBaseUrl);

    /// <summary>
    /// The API's base URL without a trailing slash: <see cref="PublicApiBaseUrl"/>, else the web app's
    /// (<see cref="NormalizedBaseUrl"/>); null when neither is configured and valid.
    /// </summary>
    public string? NormalizedApiBaseUrl() => Normalize(PublicApiBaseUrl) ?? NormalizedBaseUrl();

    private static string? Normalize(string? url) =>
        string.IsNullOrWhiteSpace(url) || !IsValidBaseUrl(url) ? null : url.TrimEnd('/');
}
