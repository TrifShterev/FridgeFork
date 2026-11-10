using System.Globalization;
using System.Text.RegularExpressions;

namespace FridgeFork.Application.RecipeImages;

/// <summary>A stock photo offered by the photo source.</summary>
/// <param name="Slug">The photo's slug (the last segment of its page URL), e.g. <c>pizza-salami-close-up</c>; the identifier the picker answers with.</param>
/// <param name="Title">The title derived from the slug, e.g. "pizza salami close up".</param>
/// <param name="PageUrl">The https page of the photo (the credit link).</param>
/// <param name="ImageUrl">The https URL of the image file to download.</param>
public sealed record StockPhoto(string Slug, string Title, Uri PageUrl, Uri ImageUrl);

/// <summary>Rules for photo slugs and titles.</summary>
public static partial class StockPhotoSlugs
{
    /// <summary>The longest slug accepted (the picker's own limit).</summary>
    public const int MaxLength = 150;

    /// <summary>The longest page URL stored on a recipe (<c>Recipe.ImageSourceUrl</c>).</summary>
    public const int MaxPageUrlLength = 400;

    /// <summary>True for a slug of letters, digits, hyphens and underscores (starting and ending with a letter or digit).</summary>
    public static bool IsValid(string? slug) =>
        slug is { Length: > 0 and <= MaxLength } && SlugPattern().IsMatch(slug);

    /// <summary>"pizza-salami-close-up" becomes "pizza salami close up".</summary>
    public static string ToTitle(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        var words = slug.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', words).ToLower(CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9_-]*[A-Za-z0-9])?\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex SlugPattern();
}
