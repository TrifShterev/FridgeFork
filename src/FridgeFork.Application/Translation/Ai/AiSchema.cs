namespace FridgeFork.Application.Translation.Ai;

/// <summary>JSON value types a response schema can use.</summary>
public enum AiSchemaType
{
    Object = 0,
    Array = 1,
    String = 2,
    Integer = 3,
    Number = 4,
    Boolean = 5,
}

/// <summary>A named property of an object schema. Every property is required, and properties keep their order.</summary>
public sealed record AiSchemaProperty(string Name, AiSchema Schema);

/// <summary>
/// A provider-neutral response schema: a strict subset of JSON Schema that maps 1:1 onto Gemini's
/// <c>responseSchema</c>. Infrastructure maps it to Gemini's format. The provider's own schema enforcement is only a
/// first line of defence: Application parses every answer strictly and re-checks every limit itself.
/// </summary>
public sealed record AiSchema
{
    public required AiSchemaType Type { get; init; }

    /// <summary>For <see cref="AiSchemaType.Object"/>: the properties, all required, in output order.</summary>
    public IReadOnlyList<AiSchemaProperty> Properties { get; init; } = [];

    /// <summary>For <see cref="AiSchemaType.Array"/>: the item schema.</summary>
    public AiSchema? Items { get; init; }

    /// <summary>For <see cref="AiSchemaType.String"/>: the allowed values (empty means any string).</summary>
    public IReadOnlyList<string> EnumValues { get; init; } = [];

    public int? MinLength { get; init; }

    public int? MaxLength { get; init; }

    public int? MinItems { get; init; }

    public int? MaxItems { get; init; }

    /// <summary>An object whose listed properties are all required.</summary>
    public static AiSchema ObjectOf(params AiSchemaProperty[] properties) =>
        new() { Type = AiSchemaType.Object, Properties = properties };

    /// <summary>A free-text string with length bounds.</summary>
    public static AiSchema Text(int maxLength, int minLength = 0) =>
        new() { Type = AiSchemaType.String, MaxLength = maxLength, MinLength = minLength > 0 ? minLength : null };

    /// <summary>A string limited to fixed values.</summary>
    public static AiSchema OneOf(IReadOnlyList<string> values) =>
        new() { Type = AiSchemaType.String, EnumValues = values };

    public static AiSchema Flag() => new() { Type = AiSchemaType.Boolean };

    /// <summary>A whole number. The value range is not part of the schema subset: the caller's validator checks it.</summary>
    public static AiSchema Whole() => new() { Type = AiSchemaType.Integer };

    /// <summary>A decimal number. The value range is not part of the schema subset: the caller's validator checks it.</summary>
    public static AiSchema Decimal() => new() { Type = AiSchemaType.Number };

    public static AiSchema ListOf(AiSchema items, int maxItems, int minItems = 0) =>
        new() { Type = AiSchemaType.Array, Items = items, MaxItems = maxItems, MinItems = minItems > 0 ? minItems : null };
}
