using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai.Routing;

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

    /// <summary>
    /// The body of a synchronous <c>chat/completions</c> call, from the options alone (the route the options give the request's
    /// task). Kept for callers without a router; the clients use the route overload.
    /// </summary>
    public static JsonObject BuildChat(AiJsonRequest request, OpenRouterOptions options, string model)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return BuildChat(request, AiConfigSeeder.RouteFor(options, AiFeatureCatalog.ForTask(request.Task)), AiConfigSeeder.ModelFlags(options, model));
    }

    /// <summary>
    /// The body of a synchronous <c>chat/completions</c> call for a resolved route and the model actually used.
    /// Temperature is left out when the model does not send it, reasoning is switched off for an image feature on a model flagged
    /// <c>DisableReasoning</c>, and fridge photos only go to providers that do not collect data (the route's flag).
    /// </summary>
    public static JsonObject BuildChat(AiJsonRequest request, AiRoute route, AiRouteModel model)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(model.Slug);
        var body = BuildBody(request, route, model);
        body["model"] = model.Slug;
        var provider = new JsonObject();
        if (route.StructuredOutputs)
        {
            // Route only to providers that really support the json_schema response format.
            provider["require_parameters"] = true;
        }

        if (route.DataCollectionDeny)
        {
            // Fridge photos are personal data: only providers that do not store or train on prompts may serve them.
            provider["data_collection"] = "deny";
        }

        if (provider.Count > 0)
        {
            body["provider"] = provider;
        }

        if (route.NeedsImage && model.DisableReasoning)
        {
            body["reasoning"] = new JsonObject { ["enabled"] = false };
        }

        return body;
    }

    /// <summary>The body of one request inside a batch, from the options alone: the same as the synchronous body, without <c>model</c> (the batch holds it).</summary>
    public static JsonObject BuildBatchRequestBody(AiJsonRequest request, OpenRouterOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var route = AiConfigSeeder.RouteFor(options, AiFeatureCatalog.Get(AiFeatureCatalog.BatchFeatureForTask(request.Task)));
        return BuildBatchRequestBody(request, route);
    }

    /// <summary>The body of one request inside a batch for the batch route (its primary model's flags, the bulk token cap).</summary>
    public static JsonObject BuildBatchRequestBody(AiJsonRequest request, AiRoute batchRoute)
    {
        ArgumentNullException.ThrowIfNull(batchRoute);
        return BuildBody(request, batchRoute, batchRoute.Primary);
    }

    /// <summary>
    /// The body of <c>POST /batches</c>, from the options alone (the batch feature of the first request's task).
    /// <c>endpoint</c>, <c>model</c> and <c>completion_window</c> come before <c>requests</c>, because OpenRouter reads the body as a stream and rejects it otherwise.
    /// </summary>
    public static JsonObject BuildBatchSubmit(IReadOnlyList<AiBatchRequestItem> requests, OpenRouterOptions options)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(options);
        var feature = requests.Count > 0 ? AiFeatureCatalog.BatchFeatureForTask(requests[0].Request.Task) : AiFeatureKeys.BulkTranslate;
        return BuildBatchSubmit(requests, AiConfigSeeder.RouteFor(options, AiFeatureCatalog.Get(feature)));
    }

    /// <summary>The body of <c>POST /batches</c> for a batch route: its primary model is the batch's model.</summary>
    public static JsonObject BuildBatchSubmit(IReadOnlyList<AiBatchRequestItem> requests, AiRoute batchRoute)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(batchRoute);

        var array = new JsonArray();
        foreach (var item in requests)
        {
            array.Add(new JsonObject
            {
                ["custom_id"] = item.CustomId,
                ["body"] = BuildBatchRequestBody(item.Request, batchRoute),
            });
        }

        return new JsonObject
        {
            ["endpoint"] = ChatEndpoint,
            ["model"] = batchRoute.Primary.Slug,
            ["completion_window"] = "24h",
            ["requests"] = array,
        };
    }

    public static byte[] Serialize(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return JsonSerializer.SerializeToUtf8Bytes(body, SerializerOptions);
    }

    private static JsonObject BuildBody(AiJsonRequest request, AiRoute route, AiRouteModel model)
    {
        ArgumentNullException.ThrowIfNull(request);

        var body = new JsonObject
        {
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemInstruction },
                new JsonObject { ["role"] = "user", ["content"] = UserContent(request, route.ImageFirst) }),
            ["response_format"] = ResponseFormat(request.ResponseSchema, route.StructuredOutputs),
        };

        // OpenRouter lists no "temperature" parameter for the gpt-6 reasoning models (the fallback model). With
        // provider.require_parameters it would route to no endpoint at all, so it is left out for models flagged SendsTemperature = false.
        // Decided per request on the model used: Gemma (the primary) keeps the temperature. Vision runs at temperature 0 (repeatable).
        if (model.SendsTemperature)
        {
            body["temperature"] = route.Temperature;
        }

        body["max_tokens"] = Math.Clamp(request.MaxOutputTokens, 1, route.MaxOutputTokens);
        body["stream"] = false;
        return body;
    }

    /// <summary>
    /// The user message content: the plain payload string, or, when the request has images, a parts array with one text part
    /// and one <c>image_url</c> data-URI part per image (image parts first when <c>VisionImageFirst</c> is set).
    /// </summary>
    private static JsonNode UserContent(AiJsonRequest request, bool imageFirst)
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
        if (imageFirst)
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
