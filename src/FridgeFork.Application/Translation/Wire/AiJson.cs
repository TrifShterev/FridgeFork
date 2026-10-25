using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace FridgeFork.Application.Translation.Wire;

/// <summary>
/// Strict JSON for model payloads. When reading:
/// <list type="bullet">
/// <item>unknown properties, duplicate properties, missing required properties and nulls in non-nullable members are all rejected;</item>
/// <item>property names are case-sensitive;</item>
/// <item>there is no number-from-string coercion, and no comments or trailing commas.</item>
/// </list>
/// When writing, Cyrillic and Finnish letters stay readable (they are not <c>\u</c>-escaped).
/// </summary>
public static class AiJson
{
    /// <summary>Answers larger than this are rejected before parsing.</summary>
    public const int MaxResponseCharacters = 1_000_000;

    private const int MaxErrorDetailLength = 300;

    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Parses trusted JSON (our own payloads). Throws <see cref="JsonException"/> on a mismatch.</summary>
    public static T Deserialize<T>(string json)
        where T : class =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The JSON document is null.");

    /// <summary>Parses an untrusted model answer. Never throws: a failure comes back as <paramref name="error"/>.</summary>
    public static bool TryDeserialize<T>(
        string? json,
        [NotNullWhen(true)] out T? value,
        [NotNullWhen(false)] out string? error)
        where T : class
    {
        value = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The answer is empty.";
            return false;
        }

        if (json.Length > MaxResponseCharacters)
        {
            error = $"The answer is longer than {MaxResponseCharacters} characters.";
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException ex)
        {
            error = Truncate($"The answer does not match the schema: {ex.Message}");
            return false;
        }

        if (value is null)
        {
            error = "The answer is the JSON literal null.";
            return false;
        }

        error = null;
        return true;
    }

    private static string Truncate(string text) =>
        text.Length <= MaxErrorDetailLength ? text : string.Concat(text.AsSpan(0, MaxErrorDetailLength), "...");

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,
            NumberHandling = JsonNumberHandling.Strict,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = 16,
            WriteIndented = false,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
