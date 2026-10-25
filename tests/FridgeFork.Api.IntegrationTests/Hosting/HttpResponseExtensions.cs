namespace FridgeFork.Api.IntegrationTests.Hosting;

internal static class HttpResponseExtensions
{
    /// <summary>
    /// A response header's value (response or content headers, values joined with ", "), or null when absent.
    /// </summary>
    public static string? Header(this HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values)
            || response.Content.Headers.TryGetValues(name, out values))
        {
            return string.Join(", ", values);
        }

        return null;
    }
}
