using System.Text.Json;

namespace FridgeFork.Application.Translation.Ai;

/// <summary>
/// Checks a model answer against an <see cref="AiSchema"/>, including the length and item-count bounds that the
/// providers' strict mode cannot enforce. It is pure and never throws. Infrastructure uses it to decide whether an
/// answer from the primary model is good enough or must be retried once on the fallback model. Application still parses
/// and validates every answer strictly on its own: this is an early structural gate, not the trust boundary.
/// </summary>
public static class AiSchemaValidator
{
    private const int MaxDepth = 16;
    private const int MaxErrorLength = 300;

    /// <summary>Returns null when <paramref name="json"/> matches <paramref name="schema"/>, otherwise a short reason.</summary>
    public static string? Validate(string? json, AiSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (string.IsNullOrWhiteSpace(json))
        {
            return "The answer is empty.";
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
            var error = Check(document.RootElement, schema, "$", 0);
            return error is null || error.Length <= MaxErrorLength ? error : string.Concat(error.AsSpan(0, MaxErrorLength), "...");
        }
        catch (JsonException ex)
        {
            return $"The answer is not valid JSON: {ex.Message}";
        }
    }

    private static string? Check(JsonElement element, AiSchema schema, string path, int depth)
    {
        if (depth > MaxDepth)
        {
            return $"{path}: nested too deeply.";
        }

        switch (schema.Type)
        {
            case AiSchemaType.Object:
                return CheckObject(element, schema, path, depth);

            case AiSchemaType.Array:
                return CheckArray(element, schema, path, depth);

            case AiSchemaType.String:
                return CheckString(element, schema, path);

            case AiSchemaType.Integer:
                return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out _) ? null : $"{path}: expected an integer.";

            case AiSchemaType.Number:
                return element.ValueKind == JsonValueKind.Number ? null : $"{path}: expected a number.";

            case AiSchemaType.Boolean:
                return element.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : $"{path}: expected a boolean.";

            default:
                return $"{path}: unsupported schema type.";
        }
    }

    private static string? CheckObject(JsonElement element, AiSchema schema, string path, int depth)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return $"{path}: expected an object.";
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in schema.Properties)
        {
            names.Add(property.Name);
            if (!element.TryGetProperty(property.Name, out var value))
            {
                return $"{path}: property '{property.Name}' is missing.";
            }

            var error = Check(value, property.Schema, $"{path}.{property.Name}", depth + 1);
            if (error is not null)
            {
                return error;
            }
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name))
            {
                return $"{path}: unexpected property '{property.Name}'.";
            }
        }

        return null;
    }

    private static string? CheckArray(JsonElement element, AiSchema schema, string path, int depth)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return $"{path}: expected an array.";
        }

        var count = element.GetArrayLength();
        if (schema.MinItems is { } min && count < min)
        {
            return $"{path}: has {count} items, at least {min} expected.";
        }

        if (schema.MaxItems is { } max && count > max)
        {
            return $"{path}: has {count} items, at most {max} expected.";
        }

        if (schema.Items is null)
        {
            return null;
        }

        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var error = Check(item, schema.Items, $"{path}[{index}]", depth + 1);
            if (error is not null)
            {
                return error;
            }

            index++;
        }

        return null;
    }

    private static string? CheckString(JsonElement element, AiSchema schema, string path)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            return $"{path}: expected a string.";
        }

        var value = element.GetString() ?? string.Empty;
        if (schema.EnumValues.Count > 0 && !schema.EnumValues.Contains(value, StringComparer.Ordinal))
        {
            return $"{path}: value is not one of the allowed codes.";
        }

        if (schema.MinLength is { } min && value.Length < min)
        {
            return $"{path}: shorter than {min} characters.";
        }

        return schema.MaxLength is { } max && value.Length > max ? $"{path}: longer than {max} characters." : null;
    }
}
