using System.Text.Json;
using FridgeFork.Api.Localization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Localization;

namespace FridgeFork.Api.Http;

/// <summary>
/// Marks a <c>string</c> route or query parameter that carries an enum value, so the OpenAPI document shows the enum's
/// schema (<see cref="OpenApiTransformers.EnumParameters"/>).
/// <para>
/// Why strings: minimal APIs bind enum parameters with a case-sensitive <c>Enum.TryParse</c>, so the wire values the
/// contract documents (camelCase, e.g. <c>draft</c>, <c>dairyAndEggs</c>) would be rejected. These parameters are
/// parsed with <see cref="EnumParameter.TryParse{TEnum}"/> instead.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
internal sealed class EnumParameterAttribute(Type enumType) : Attribute
{
    public Type EnumType { get; } = enumType;
}

/// <summary>Parses enum route and query values by their wire names.</summary>
internal static class EnumParameter
{
    /// <summary>
    /// Null or empty → true with a null value. Otherwise the enum member whose camelCase JSON name (or C# name) matches,
    /// case-insensitively. Numbers are never accepted.
    /// </summary>
    public static bool TryParse<TEnum>(string? raw, out TEnum? value)
        where TEnum : struct, Enum
    {
        value = null;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        foreach (var member in Enum.GetValues<TEnum>())
        {
            var name = member.ToString();
            if (string.Equals(text, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, JsonNamingPolicy.CamelCase.ConvertName(name), StringComparison.Ordinal))
            {
                value = member;
                return true;
            }
        }

        return false;
    }

    /// <summary>Parses <paramref name="raw"/>, or records an error under <paramref name="name"/> (see <see cref="Problem"/>) and returns null.</summary>
    public static TEnum? Parse<TEnum>(string? raw, string name, IDictionary<string, string[]> errors)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (TryParse<TEnum>(raw, out var value))
        {
            return value;
        }

        errors[name] = [string.Empty];
        return null;
    }

    /// <summary>
    /// The 400 <c>validation</c> result for unparseable enum values (null when there are none). Messages are localized
    /// and list the accepted values.
    /// </summary>
    public static ValidationProblem? Problem(HttpContext context, IDictionary<string, string[]> errors, params (string Name, Type EnumType)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            return null;
        }

        var localizer = context.RequestServices.GetRequiredService<IStringLocalizer<ProblemMessages>>();
        var messages = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var name in errors.Keys)
        {
            var enumType = parameters.FirstOrDefault(p => p.Name == name).EnumType;
            var accepted = enumType is null
                ? string.Empty
                : string.Join(", ", Enum.GetNames(enumType).Select(JsonNamingPolicy.CamelCase.ConvertName));
            messages[name] = [localizer[ProblemMessages.ValidationUnsupportedValue, name, accepted].Value];
        }

        return TypedResults.ValidationProblem(
            messages,
            title: localizer[ProblemMessages.TitleValidation],
            type: ProblemTypes.Validation,
            instance: context.Request.Path);
    }
}
