namespace FridgeFork.Application.Common;

/// <summary>
/// The <c>App</c> configuration section: where the web app lives, for links in e-mails. Bound and validated at start-up
/// by the API (an absolute http(s) URL without query or fragment; required when e-mail is actually sent).
/// </summary>
public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>
    /// The public web app's base URL, e.g. <c>https://fridgefork.app</c> (Development: <c>http://localhost:5173</c>).
    /// Null when not configured: the e-mails that need a link are then not sent (a warning is logged).
    /// </summary>
    public string? PublicWebBaseUrl { get; set; }

    /// <summary>True when <paramref name="value"/> is empty (not configured) or an absolute http(s) URL without query or fragment.</summary>
    public static bool IsValidBaseUrl(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && string.IsNullOrEmpty(uri.UserInfo));

    /// <summary>The base URL without a trailing slash, or null when not configured or invalid.</summary>
    public string? NormalizedBaseUrl() =>
        string.IsNullOrWhiteSpace(PublicWebBaseUrl) || !IsValidBaseUrl(PublicWebBaseUrl)
            ? null
            : PublicWebBaseUrl.TrimEnd('/');
}
