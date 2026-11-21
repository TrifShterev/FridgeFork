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
}

/// <summary>An optional text field of a multipart body (<see cref="OpenApiTransformers.MultipartFileBody(string, MultipartTextField[])"/>).</summary>
/// <param name="Name">The form field name.</param>
/// <param name="MaxLength">Its documented maximum length.</param>
/// <param name="Description">Its description in the contract.</param>
internal sealed record MultipartTextField(string Name, int MaxLength, string Description);
