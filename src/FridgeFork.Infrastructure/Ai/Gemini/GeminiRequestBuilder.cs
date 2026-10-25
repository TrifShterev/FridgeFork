using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Infrastructure.Ai.Gemini;

/// <summary>
/// Builds the <c>models/{model}:generateContent</c> request body. It is a pure function, so tests can check the request shape.
/// <list type="bullet">
/// <item><c>systemInstruction</c> holds only the fixed instruction text.</item>
/// <item><c>contents</c> is exactly one <c>user</c> turn holding the JSON payload.</item>
/// <item><c>generationConfig</c> sets <c>responseMimeType: application/json</c>, a <c>responseSchema</c>, one candidate and a capped <c>maxOutputTokens</c>.</item>
/// <item>There are no <c>tools</c> or <c>toolConfig</c>: the model gets no tools, no grounding and no function calling.</item>
/// </list>
/// </summary>
public static class GeminiRequestBuilder
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = false,
    };

    public static JsonObject Build(AiJsonRequest request, GeminiOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        var generationConfig = new JsonObject
        {
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = GeminiSchemaMapper.ToGeminiSchema(request.ResponseSchema),
            ["candidateCount"] = 1,
            ["temperature"] = options.Temperature,
            ["maxOutputTokens"] = Math.Clamp(request.MaxOutputTokens, 1, options.MaxOutputTokens),
        };

        if (options.ThinkingBudget is int thinkingBudget)
        {
            generationConfig["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = thinkingBudget };
        }

        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = request.SystemInstruction }),
            },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = request.UserContent }),
            }),
            ["generationConfig"] = generationConfig,
        };
    }

    public static byte[] Serialize(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return JsonSerializer.SerializeToUtf8Bytes(body, SerializerOptions);
    }

    /// <summary>
    /// The absolute endpoint, e.g. <c>https://generativelanguage.googleapis.com/v1beta/models/m:generateContent</c>.
    /// The model id is validated against a strict pattern at start-up, so it cannot change the path.
    /// </summary>
    public static Uri GenerateContentUri(Uri baseUrl, string model)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var root = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
        return new Uri(root, $"models/{Uri.EscapeDataString(model)}:generateContent");
    }
}

/// <summary>
/// Maps <see cref="AiSchema"/> to Gemini's <c>responseSchema</c> (an OpenAPI 3.0 subset). Every object property
/// is required and listed in <c>propertyOrdering</c>.
/// </summary>
public static class GeminiSchemaMapper
{
    public static JsonObject ToGeminiSchema(AiSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var node = new JsonObject { ["type"] = TypeName(schema.Type) };

        switch (schema.Type)
        {
            case AiSchemaType.Object:
                var properties = new JsonObject();
                var required = new JsonArray();
                var ordering = new JsonArray();
                foreach (var property in schema.Properties)
                {
                    properties[property.Name] = ToGeminiSchema(property.Schema);
                    required.Add(property.Name);
                    ordering.Add(property.Name);
                }

                node["properties"] = properties;
                node["required"] = required;
                node["propertyOrdering"] = ordering;
                break;

            case AiSchemaType.Array:
                node["items"] = ToGeminiSchema(schema.Items ?? throw new ArgumentException("An array schema needs items.", nameof(schema)));
                if (schema.MinItems is int minItems)
                {
                    node["minItems"] = minItems;
                }

                if (schema.MaxItems is int maxItems)
                {
                    node["maxItems"] = maxItems;
                }

                break;

            case AiSchemaType.String:
                if (schema.EnumValues.Count > 0)
                {
                    node["format"] = "enum";
                    node["enum"] = new JsonArray(schema.EnumValues.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
                }

                if (schema.MinLength is int minLength)
                {
                    node["minLength"] = minLength;
                }

                if (schema.MaxLength is int maxLength)
                {
                    node["maxLength"] = maxLength;
                }

                break;
        }

        return node;
    }

    private static string TypeName(AiSchemaType type) => type switch
    {
        AiSchemaType.Object => "OBJECT",
        AiSchemaType.Array => "ARRAY",
        AiSchemaType.String => "STRING",
        AiSchemaType.Integer => "INTEGER",
        AiSchemaType.Number => "NUMBER",
        AiSchemaType.Boolean => "BOOLEAN",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported schema type."),
    };
}
