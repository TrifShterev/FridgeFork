using System.Text.RegularExpressions;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users;

/// <summary>The legal documents the user accepts at sign-up (Terms, conduct rules, content licence, Privacy Notice).</summary>
public static class LegalDocuments
{
    /// <summary>
    /// The version of the documents in force. Sign-up must send exactly this; when it changes, users are asked to accept
    /// again at their next sign-in (follow-up).
    /// </summary>
    public const string CurrentVersion = "2026-11-13";

    /// <summary>Every agreement, each recorded separately (<c>UserConsent</c>).</summary>
    public static IReadOnlyList<ConsentKind> AllConsents { get; } =
        [ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy];
}

/// <summary>The built-in preset avatars (the web app draws them; the server only checks the id).</summary>
public static class AvatarPresets
{
    /// <summary>The 12 preset ids.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        "tomato", "avocado", "carrot", "egg", "lemon", "mushroom",
        "pepper", "broccoli", "strawberry", "cheese", "croissant", "chef-hat",
    ];

    /// <summary>True when <paramref name="presetId"/> is one of <see cref="All"/> (exact, case-sensitive).</summary>
    public static bool IsKnown(string? presetId) => presetId is not null && All.Contains(presetId, StringComparer.Ordinal);
}

/// <summary>
/// Keys of stored media: <c>{folder}/{32 lower-case hex}.{ext}</c>, e.g. <c>avatars/0f…e1.webp</c>. Random (never derived
/// from user input), so a key reveals nothing and cannot be guessed; <see cref="IsValid"/> is the only gate between a URL
/// and the store (no dots, slashes or anything else that could walk a path).
/// </summary>
public static partial class MediaKeys
{
    public const string AvatarFolder = "avatars";

    public const string RecipeFolder = "recipes";

    /// <summary>The public path of a key under the API: <c>/api/v1/media/{key}</c>.</summary>
    public const string PublicPathPrefix = "/api/v1/media/";

    /// <summary>A new random avatar key.</summary>
    public static string NewAvatarKey(string extension) =>
        $"{AvatarFolder}/{Guid.NewGuid():N}.{extension}";

    /// <summary>A new random recipe photo key.</summary>
    public static string NewRecipeKey(string extension) =>
        $"{RecipeFolder}/{Guid.NewGuid():N}.{extension}";

    /// <summary>True for a well-formed key (see the class summary).</summary>
    public static bool IsValid(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>The MIME type for a valid key's extension.</summary>
    public static string ContentTypeOf(string key) =>
        key.EndsWith(".webp", StringComparison.Ordinal) ? "image/webp" : "application/octet-stream";

    /// <summary>The URL path the web app loads the image from.</summary>
    public static string PublicPath(string key) => PublicPathPrefix + key;

    /// <summary>The URL path for a stored key, or null when there is no key or it is not well-formed.</summary>
    public static string? PublicPathOrNull(string? key) => IsValid(key) ? PublicPath(key!) : null;

    // \z, not $: $ also matches before a final line feed.
    [GeneratedRegex(@"^(avatars|recipes)/[0-9a-f]{32}\.webp\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex KeyPattern();
}
