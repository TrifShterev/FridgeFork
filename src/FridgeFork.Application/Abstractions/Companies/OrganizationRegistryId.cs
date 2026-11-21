using System.Text;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// The normalization of an organization's official registry id (EIK, VAT number or Y-tunnus). The SuperAdmin types the
/// id as it is written (<c>Organization.RegistryId</c>, stored as typed); uniqueness is checked on the normalized form
/// (<c>Organization.NormalizedRegistryId</c>, unique index). Both the application (validators, duplicate messages) and
/// the persistence store call this one helper, so the two sides can never disagree.
/// </summary>
public static class OrganizationRegistryId
{
    /// <summary>
    /// Upper-cases <paramref name="registryId"/> (invariant culture) and removes every whitespace character, every
    /// <c>-</c> and every <c>.</c>. Examples: <c>"2757634-1"</c> → <c>"27576341"</c>, <c>"bg 123.456.789"</c> →
    /// <c>"BG123456789"</c>. Pure and deterministic. Returns an empty string when nothing else remains (the validator
    /// rejects that); never trims or changes any other character.
    /// </summary>
    /// <param name="registryId">The id as typed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="registryId"/> is null.</exception>
    public static string Normalize(string registryId)
    {
        ArgumentNullException.ThrowIfNull(registryId);

        var builder = new StringBuilder(registryId.Length);
        foreach (var c in registryId)
        {
            if (char.IsWhiteSpace(c) || c is '-' or '.')
            {
                continue;
            }

            builder.Append(char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }
}
