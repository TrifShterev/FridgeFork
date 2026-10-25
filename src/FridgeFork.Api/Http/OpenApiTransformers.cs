using System.Text.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace FridgeFork.Api.Http;

/// <summary>Contract clean-ups for the generated OpenAPI document (and so for the Orval client).</summary>
internal static class OpenApiTransformers
{
    /// <summary>
    /// Shared enum schemas: the generator adds <c>null</c> to an enum's values when any property using it is nullable,
    /// although nullable properties already say so with <c>oneOf: [null, $ref]</c>. This removes the <c>null</c> value
    /// and states <c>type: string</c>, so generated TypeScript unions contain only the real values.
    /// </summary>
    public static Task StringEnums(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (schema.Enum is not { Count: > 0 } values)
        {
            return Task.CompletedTask;
        }

        for (var i = values.Count - 1; i >= 0; i--)
        {
            if (values[i] is null || values[i]!.GetValueKind() == JsonValueKind.Null)
            {
                values.RemoveAt(i);
            }
        }

        if (values.All(v => v is not null && v.GetValueKind() == JsonValueKind.String))
        {
            schema.Type = JsonSchemaType.String;
        }

        return Task.CompletedTask;
    }
}
