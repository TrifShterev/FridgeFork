using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// Builds OpenRouter request bodies. All methods are pure, so the request shape can be checked without a network.
/// <list type="bullet">
/// <item><c>messages</c> is exactly one <c>system</c> message (fixed instruction text only) and one <c>user</c> message (the JSON payload).</item>
/// <item><c>response_format</c> is a strict <c>json_schema</c> (or <c>json_object</c> when structured outputs are switched off).</item>
/// <item>There are no <c>tools</c>, <c>plugins</c>, web search or reasoning options: the model gets no tools and no data access.</item>
/// </list>
/// </summary>
public static class OpenRouterRequestBuilder
{
    public const string ChatEndpoint = "/v1/chat/completions";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = false,
    };

    /// <summary>The body of a synchronous <c>chat/completions</c> call.</summary>
    public static JsonObject BuildChat(AiJsonRequest request, OpenRouterOptions options, string model)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var body = BuildBody(request, options, options.MaxOutputTokens, model);
        body["model"] = model;
        var provider = new JsonObject();
        if (options.StructuredOutputs)
        {
            // Route only to providers that really support the json_schema response format.
            provider["require_parameters"] = true;
        }

        if (request.Task == AiTask.DetectFridgeProducts)
        {
            // Fridge photos are personal data: only providers that do not store or train on prompts may serve them.
            provider["data_collection"] = "deny";
        }

        if (provider.Count > 0)
        {
            body["provider"] = provider;
        }

        if (request.Task == AiTask.DetectFridgeProducts
            && options.VisionDisableReasoningForModelPrefixes.Any(prefix => model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            body["reasoning"] = new JsonObject { ["enabled"] = false };
        }

        return body;
    }

    /// <summary>The body of one request inside a batch: the same as the synchronous body, without <c>model</c> (the batch holds it).</summary>
    public static JsonObject BuildBatchRequestBody(AiJsonRequest request, OpenRouterOptions options) =>
        BuildBody(request, options, options.BulkMaxOutputTokens, options.EffectiveBulkModel);

    /// <summary>
    /// The body of <c>POST /batches</c>. <c>endpoint</c>, <c>model</c> and <c>completion_window</c> come before <c>requests</c>,
    /// because OpenRouter reads the body as a stream and rejects it otherwise.
    /// </summary>
    public static JsonObject BuildBatchSubmit(IReadOnlyList<AiBatchRequestItem> requests, OpenRouterOptions options)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(options);

        var array = new JsonArray();
        foreach (var item in requests)
        {
            array.Add(new JsonObject
            {
                ["custom_id"] = item.CustomId,
                ["body"] = BuildBatchRequestBody(item.Request, options),
            });
        }

        return new JsonObject
        {
            ["endpoint"] = ChatEndpoint,
            ["model"] = options.EffectiveBulkModel,
            ["completion_window"] = "24h",
            ["requests"] = array,
        };
    }

    public static byte[] Serialize(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return JsonSerializer.SerializeToUtf8Bytes(body, SerializerOptions);
    }

    private static JsonObject BuildBody(AiJsonRequest request, OpenRouterOptions options, int maxOutputTokens, string model)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        var body = new JsonObject
        {
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemInstruction },
                new JsonObject { ["role"] = "user", ["content"] = UserContent(request, options) }),
            ["response_format"] = ResponseFormat(request.ResponseSchema, options.StructuredOutputs),
        };

        // OpenRouter lists no "temperature" parameter for the gpt-6 reasoning models (the fallback model). With
        // provider.require_parameters it would route to no endpoint at all, so it is left out for the configured prefixes.
        // Decided per request on the model used: Gemma (the primary) keeps the temperature.
        if (!options.OmitTemperatureForModelPrefixes.Any(prefix => model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            // Detection should be repeatable: vision runs at temperature 0.
            body["temperature"] = request.Task == AiTask.DetectFridgeProducts ? 0d : options.Temperature;
        }

        body["max_tokens"] = Math.Clamp(request.MaxOutputTokens, 1, maxOutputTokens);
        body["stream"] = false;
        return body;
    }

    /// <summary>
    /// The user message content: the plain payload string, or, when the request has images, a parts array with one text part
    /// and one <c>image_url</c> data-URI part per image (image parts first when <c>VisionImageFirst</c> is set).
    /// </summary>
    private static JsonNode UserContent(AiJsonRequest request, OpenRouterOptions options)
    {
        if (request.Images is not { Count: > 0 } images)
        {
            return JsonValue.Create(request.UserContent)!;
        }

        var text = new JsonObject { ["type"] = "text", ["text"] = request.UserContent };
        var imageParts = images.Select(image => (JsonNode)new JsonObject
        {
            ["type"] = "image_url",
            ["image_url"] = new JsonObject
            {
                ["url"] = $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Bytes.Span)}",
            },
        });

        var parts = new JsonArray();
        if (options.VisionImageFirst)
        {
            foreach (var part in imageParts)
            {
                parts.Add(part);
            }

            parts.Add(text);
        }
        else
        {
            parts.Add(text);
            foreach (var part in imageParts)
            {
                parts.Add(part);
            }
        }

        return parts;
    }

    private static JsonObject ResponseFormat(AiSchema schema, bool structuredOutputs) =>
        structuredOutputs
            ? new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "response",
                    ["strict"] = true,
                    ["schema"] = OpenRouterSchemaMapper.ToJsonSchema(schema),
                },
            }
            : new JsonObject { ["type"] = "json_object" };
}

/// <summary>
/// Maps <see cref="AiSchema"/> to the JSON Schema subset that OpenAI-style strict structured outputs accept: lowercase
/// types, every property required, <c>additionalProperties: false</c>, and enums. Length and item-count bounds
/// (<c>minLength</c>, <c>maxLength</c>, <c>minItems</c>, <c>maxItems</c>) are deliberately left out, because strict mode on
/// several providers rejects them. Application enforces every bound itself when it validates the answer.
/// </summary>
public static class OpenRouterSchemaMapper
{
    public static JsonObject ToJsonSchema(AiSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var node = new JsonObject { ["type"] = TypeName(schema.Type) };

        switch (schema.Type)
        {
            case AiSchemaType.Object:
                var properties = new JsonObject();
                var required = new JsonArray();
                foreach (var property in schema.Properties)
                {
                    properties[property.Name] = ToJsonSchema(property.Schema);
                    required.Add(property.Name);
                }

                node["properties"] = properties;
                node["required"] = required;
                node["additionalProperties"] = false;
                break;

            case AiSchemaType.Array:
                node["items"] = ToJsonSchema(schema.Items ?? throw new ArgumentException("An array schema needs items.", nameof(schema)));
                break;

            case AiSchemaType.String:
                if (schema.EnumValues.Count > 0)
                {
                    node["enum"] = new JsonArray(schema.EnumValues.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
                }

                break;
        }

        return node;
    }

    private static string TypeName(AiSchemaType type) => type switch
    {
        AiSchemaType.Object => "object",
        AiSchemaType.Array => "array",
        AiSchemaType.String => "string",
        AiSchemaType.Integer => "integer",
        AiSchemaType.Number => "number",
        AiSchemaType.Boolean => "boolean",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported schema type."),
    };
}
