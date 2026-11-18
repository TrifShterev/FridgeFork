using System.Globalization;
using System.Text.RegularExpressions;

namespace FridgeFork.Application.RecipeImages;

/// <summary>A stock photo offered by the photo source.</summary>
/// <param name="Slug">The photo's slug (the last segment of its page URL), e.g. <c>pizza-salami-close-up</c>; the identifier the picker answers with.</param>
/// <param name="Title">The title derived from the slug, e.g. "pizza salami close up".</param>
/// <param name="PageUrl">The https page of the photo (the credit link).</param>
/// <param name="ImageUrl">The https URL of the image file to download.</param>
/// <param name="Attribution">The credit stored on the recipe (<c>Recipe.ImageAttribution</c>, at most
/// <see cref="StockPhotoAttribution.MaxLength"/> characters; the handler truncates safely), e.g. "FoodiesFeed" or
/// "jane / Pixabay".</param>
public sealed record StockPhoto(string Slug, string Title, Uri PageUrl, Uri ImageUrl, string Attribution = StockPhotoAttribution.FoodiesFeed);

/// <summary>Rules for the photo credit stored in <c>Recipe.ImageAttribution</c> (nvarchar(50)).</summary>
public static class StockPhotoAttribution
{
    /// <summary>The column's length.</summary>
    public const int MaxLength = 50;

    /// <summary>The credit of a FoodiesFeed photo (the default).</summary>
    public const string FoodiesFeed = "FoodiesFeed";

    /// <summary>
    /// Single-line text (control characters dropped, white space collapsed) of at most <paramref name="maxLength"/>
    /// characters, cut without splitting a surrogate pair. Empty when nothing is left.
    /// </summary>
    public static string Clean(string? text, int maxLength = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(Math.Min(text.Length, maxLength + 1));
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (builder.Length > maxLength)
            {
                break;
            }
        }

        if (builder.Length <= maxLength)
        {
            return builder.ToString();
        }

        var cut = maxLength;
        if (char.IsHighSurrogate(builder[cut - 1]))
        {
            cut--;
        }

        return builder.ToString(0, cut).TrimEnd();
    }

    /// <summary>The credit to store: <paramref name="attribution"/> cleaned and cut to 50, or "FoodiesFeed" when blank.</summary>
    public static string ForStorage(string? attribution)
    {
        var clean = Clean(attribution);
        return clean.Length == 0 ? FoodiesFeed : clean;
    }
}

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
