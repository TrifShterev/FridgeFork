using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace FridgeFork.Api.Http;

/// <summary>Conditional GET helpers: content-hash ETags and <c>If-None-Match</c>.</summary>
internal static class HttpCaching
{
    /// <summary>
    /// A strong ETag over the JSON the response will carry (same serializer options), so any change in the body,
    /// including language and servings, changes the tag.
    /// </summary>
    public static string ETagFor<T>(HttpContext context, T body)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, options);
        var hash = SHA256.HashData(bytes);
        return "\"" + Convert.ToBase64String(hash, 0, 18).Replace('+', '-').Replace('/', '_') + "\"";
    }

    /// <summary>True when the request's <c>If-None-Match</c> lists <paramref name="etag"/> (weak comparison) or <c>*</c>.</summary>
    public static bool IfNoneMatch(HttpRequest request, string etag)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tags = request.GetTypedHeaders().IfNoneMatch;
        if (tags is not { Count: > 0 })
        {
            return false;
        }

        var current = new EntityTagHeaderValue(etag);
        return tags.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(current, useStrongComparison: false));
    }
}
