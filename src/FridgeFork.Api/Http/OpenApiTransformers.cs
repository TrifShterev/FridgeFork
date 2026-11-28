using System.Text.Json;
using System.Text.Json.Nodes;
using FridgeFork.Application.Common;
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

    /// <summary>
    /// String parameters marked <see cref="EnumParameterAttribute"/> get the enum's shared schema (<c>$ref</c>), so the
    /// generated client types them as the enum's values. An enum used only in query strings (no body or response uses
    /// it) gets its component schema created here, so the reference never dangles.
    /// </summary>
    public static async Task EnumParameters(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var description in context.Description.ParameterDescriptions)
        {
            var parameterInfo = (description.ParameterDescriptor as Microsoft.AspNetCore.Mvc.Infrastructure.IParameterInfoParameterDescriptor)?.ParameterInfo;
            var marker = parameterInfo?.GetCustomAttributes(typeof(EnumParameterAttribute), inherit: false).OfType<EnumParameterAttribute>().FirstOrDefault();
            if (marker is null)
            {
                continue;
            }

            if (operation.Parameters?.FirstOrDefault(p => string.Equals(p.Name, description.Name, StringComparison.Ordinal)) is OpenApiParameter parameter)
            {
                await EnsureEnumSchemaAsync(marker.EnumType, context, cancellationToken);
                parameter.Schema = new OpenApiSchemaReference(marker.EnumType.Name, context.Document);
            }
        }
    }

    /// <summary>
    /// Describes a required <c>multipart/form-data</c> body with one file field, for an endpoint that reads its form
    /// itself instead of binding <see cref="IFormFile"/>. Binding would add accepts metadata, and routing would then answer
    /// 415 before authentication or the level check run. The schema is the one the binder produced
    /// (<c>{ file: $ref IFormFile }</c>), so the generated client does not change.
    /// </summary>
    public static Func<OpenApiOperation, OpenApiOperationTransformerContext, CancellationToken, Task> MultipartFileBody(string fieldName) =>
        async (operation, context, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(context);
            operation.RequestBody = MultipartBody(new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                {
                    [fieldName] = await FileSchemaReferenceAsync(context, cancellationToken),
                },
            });
        };

    /// <summary>
    /// Like <see cref="MultipartFileBody(string)"/>, plus optional text fields: <c>{ file: $ref IFormFile (required),
    /// field: string (maxLength) ... }</c>. The generated client then builds a <c>FormData</c> with the file and every
    /// text field that was given.
    /// </summary>
    public static Func<OpenApiOperation, OpenApiOperationTransformerContext, CancellationToken, Task> MultipartFileBody(
        string fileField,
        params MultipartTextField[] textFields) =>
        async (operation, context, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(context);
            var properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                [fileField] = await FileSchemaReferenceAsync(context, cancellationToken),
            };
            foreach (var field in textFields)
            {
                properties[field.Name] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    MaxLength = field.MaxLength,
                    Description = field.Description,
                };
            }

            operation.RequestBody = MultipartBody(new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Required = new HashSet<string>(StringComparer.Ordinal) { fileField },
                Properties = properties,
            });
        };

    private static async Task<IOpenApiSchema> FileSchemaReferenceAsync(OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        const string schemaName = nameof(IFormFile);
        if (context.Document is { } document && document.Components?.Schemas?.ContainsKey(schemaName) != true)
        {
            var fileSchema = await context.GetOrCreateSchemaAsync(typeof(IFormFile), null, cancellationToken);
            document.Components ??= new OpenApiComponents();
            document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
            document.Components.Schemas.TryAdd(schemaName, fileSchema);
        }

        return new OpenApiSchemaReference(schemaName, context.Document);
    }

    private static OpenApiRequestBody MultipartBody(OpenApiSchema schema) => new()
    {
        Required = true,
        Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
        {
            ["multipart/form-data"] = new OpenApiMediaType { Schema = schema },
        },
    };

    private static async Task EnsureEnumSchemaAsync(Type enumType, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.Document is not { } document || document.Components?.Schemas?.ContainsKey(enumType.Name) == true)
        {
            return;
        }

        var schema = await context.GetOrCreateSchemaAsync(enumType, null, cancellationToken);
        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        document.Components.Schemas.TryAdd(enumType.Name, schema);
    }

    /// <summary>Component name of the diet-code string enum.</summary>
    public const string DietCodeSchemaName = "DietCode";

    /// <summary>Name of query parameters that are lists of diet codes.</summary>
    public const string DietCodeQueryParameter = "diets";

    /// <summary>
    /// (component schema, property) pairs whose value is a list of <see cref="DietCodes"/> carried as strings. They are
    /// strings in C# so the validator, not the JSON binder, reports unknown codes as a 400 validation problem.
    /// </summary>
    private static readonly (string Schema, string Property)[] DietCodeLists =
    [
        ("SuggestionsRequest", "diets"),
        ("RecipeDetailDto", "diets"),
        ("RecipeCardDto", "diets"),
    ];

    /// <summary>
    /// Declares the <c>DietCode</c> string enum (<see cref="DietCodes.All"/>) and points the items of every diet-code
    /// list at it, so the generated client types those lists as a union of the seven codes.
    /// </summary>
    public static Task DietCodeEnum(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        document.Components.Schemas[DietCodeSchemaName] = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Description = "A diet code (case-sensitive).",
            Enum = [.. DietCodes.All.Select(code => (JsonNode)JsonValue.Create(code))],
        };

        foreach (var (schemaName, propertyName) in DietCodeLists)
        {
            if (document.Components.Schemas.TryGetValue(schemaName, out var schema)
                && schema.Properties?.TryGetValue(propertyName, out var property) == true
                && property is OpenApiSchema list)
            {
                list.Items = new OpenApiSchemaReference(DietCodeSchemaName, document);
            }
        }

        // Query parameters that carry diet codes (repeated `diets=`), e.g. GET /recipes/search.
        var operations = document.Paths is null
            ? []
            : document.Paths.Values.SelectMany(path => path.Operations?.Values ?? Enumerable.Empty<OpenApiOperation>()).ToList();
        foreach (var operation in operations)
        {
            foreach (var parameter in operation.Parameters ?? Enumerable.Empty<IOpenApiParameter>())
            {
                if (parameter is OpenApiParameter { In: ParameterLocation.Query, Name: DietCodeQueryParameter, Schema: OpenApiSchema list }
                    && list.Type?.HasFlag(JsonSchemaType.Array) == true)
                {
                    list.Items = new OpenApiSchemaReference(DietCodeSchemaName, document);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>The scheme name of the access token in the document.</summary>
    public const string BearerSchemeName = "Bearer";

    /// <summary>Declares the bearer (JWT access token) security scheme.</summary>
    public static Task BearerSecurityScheme(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal);
        document.Components.SecuritySchemes[BearerSchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "The 15-minute access token from the sign-in or refresh response.",
        };
        return Task.CompletedTask;
    }

    /// <summary>Marks endpoints that require authorization with the bearer scheme.</summary>
    public static Task BearerRequirement(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (!metadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Any())
        {
            return Task.CompletedTask;
        }

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(BearerSchemeName, context.Document)] = [],
        });
        return Task.CompletedTask;
    }

    /// <summary>
    /// Makes the contract independent of the OS that builds it. Descriptions from XML doc comments keep the line endings
    /// of the source checkout (<c>\r\n</c> on Windows, <c>\n</c> on Linux), so this rewrites <c>\r\n</c> and a lone
    /// <c>\r</c> to <c>\n</c> in every title, summary and description of the document: info, servers, tags, paths,
    /// operations, parameters, request bodies, responses, headers, examples, links, security schemes and every schema
    /// (properties, items, compositions, enums), including the overriding description on a <c>$ref</c>. Register it
    /// last, so it also sees text added by the other transformers.
    /// </summary>
    public static Task NormalizeNewlines(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        new OpenApiWalker(new NewlineNormalizer()).Walk(document);
        return Task.CompletedTask;
    }

    /// <summary>The visitor behind <see cref="NormalizeNewlines"/>.</summary>
    private sealed class NewlineNormalizer : OpenApiVisitorBase
    {
        public override void Visit(OpenApiInfo info)
        {
            ArgumentNullException.ThrowIfNull(info);
            info.Description = Normalize(info.Description);
            info.Summary = Normalize(info.Summary);
            info.Title = Normalize(info.Title)!;
        }

        public override void Visit(OpenApiServer server) => Text(server);

        public override void Visit(OpenApiServerVariable serverVariable) => Text(serverVariable);

        public override void Visit(OpenApiTag tag) => Text(tag);

        public override void Visit(OpenApiTagReference tag) => Text(tag);

        public override void Visit(OpenApiExternalDocs externalDocs) => Text(externalDocs);

        public override void Visit(IOpenApiPathItem pathItem) => Text(pathItem);

        public override void Visit(OpenApiOperation operation) => Text(operation);

        public override void Visit(IOpenApiParameter parameter) => Text(parameter);

        public override void Visit(IOpenApiRequestBody requestBody) => Text(requestBody);

        public override void Visit(IOpenApiResponse response) => Text(response);

        public override void Visit(IOpenApiHeader header) => Text(header);

        public override void Visit(IOpenApiExample example) => Text(example);

        public override void Visit(IOpenApiLink link) => Text(link);

        public override void Visit(IOpenApiSecurityScheme securityScheme) => Text(securityScheme);

        public override void Visit(IOpenApiSchema schema)
        {
            Text(schema);
            if (schema is OpenApiSchema concrete)
            {
                concrete.Title = Normalize(concrete.Title);
            }
            else if (schema is OpenApiSchemaReference reference)
            {
                reference.Reference.Title = Normalize(reference.Reference.Title);
            }
        }

        public override void Visit(IOpenApiReferenceHolder referenceHolder) => Text(referenceHolder);

        /// <summary>
        /// Normalizes an element's own summary and description. A reference's getters fall back to its target, and its
        /// setters write an override onto the <c>$ref</c>, so a reference is changed only through its own
        /// <see cref="BaseOpenApiReference"/> (the target is normalized where it is defined).
        /// </summary>
        private static void Text(object element)
        {
            var target = ReferenceOf(element) ?? element;
            if (target is OpenApiReferenceWithDescription withDescription)
            {
                withDescription.Description = Normalize(withDescription.Description);
            }

            if (target is OpenApiReferenceWithDescriptionAndSummary withSummary)
            {
                withSummary.Summary = Normalize(withSummary.Summary);
            }

            if (target is IOpenApiReferenceHolder)
            {
                return; // an unknown reference kind: never write through it
            }

            if (target is IOpenApiDescribedElement described)
            {
                described.Description = Normalize(described.Description);
            }

            if (target is IOpenApiSummarizedElement summarized)
            {
                summarized.Summary = Normalize(summarized.Summary);
            }
        }

        private static BaseOpenApiReference? ReferenceOf(object element) => element switch
        {
            OpenApiSchemaReference r => r.Reference,
            OpenApiParameterReference r => r.Reference,
            OpenApiRequestBodyReference r => r.Reference,
            OpenApiResponseReference r => r.Reference,
            OpenApiHeaderReference r => r.Reference,
            OpenApiExampleReference r => r.Reference,
            OpenApiLinkReference r => r.Reference,
            OpenApiSecuritySchemeReference r => r.Reference,
            OpenApiTagReference r => r.Reference,
            OpenApiPathItemReference r => r.Reference,
            OpenApiCallbackReference r => r.Reference,
            _ => null,
        };

        private static string? Normalize(string? text) =>
            text is null || !text.Contains('\r', StringComparison.Ordinal)
                ? text
                : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }
}

/// <summary>An optional text field of a multipart body (<see cref="OpenApiTransformers.MultipartFileBody(string, MultipartTextField[])"/>).</summary>
/// <param name="Name">The form field name.</param>
/// <param name="MaxLength">Its documented maximum length.</param>
/// <param name="Description">Its description in the contract.</param>
internal sealed record MultipartTextField(string Name, int MaxLength, string Description);
