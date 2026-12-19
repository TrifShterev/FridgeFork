using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.Recipes;

/// <summary>
/// A recipe on the admin recipe page: every field needed to edit it, the source language (<c>sourceLang</c>) beside the other translations,
/// and the two kinds of entity tags (the recipe's <c>etag</c> for full updates, delete and restore; each
/// translation's <c>etag</c> for translation edits).
/// </summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug">Recipe slug (stable: it never changes on update).</param>
/// <param name="Origin">catalogue, web or user.</param>
/// <param name="SourceLang">
/// The language the recipe was written in: the translation with status <c>source</c> (bg for the catalogue; the
/// author's language for a user recipe, e.g. en with bg/fi machine translations). Edit its text with
/// <c>PUT /admin/recipes/{id}</c>; the other languages are translations.
/// </param>
/// <param name="Visibility">private, pending, public or rejected.</param>
/// <param name="RequestedVisibility">
/// User recipes: what the author asked for (<c>private</c> or <c>public</c>), or null. On a pending or rejected recipe it
/// is the visibility the recipe gets when approved (a rejection keeps it); on a public or private one it is an open change
/// request (approve or decline it in the submissions queue). Setting another visibility here closes the request.
/// </param>
/// <param name="AuthorId">The author of a user recipe, or null.</param>
/// <param name="ExternalId">The import source id of an imported catalogue recipe; null for admin-created, web and user recipes.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Classification">Where course and cuisine came from (confirm with <c>PATCH</c>).</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="SourceCategory">The source site's category, as a hint.</param>
/// <param name="SourceUrl">Attribution link, or null.</param>
/// <param name="Minutes">Total time.</param>
/// <param name="PrepMinutes">Preparation time, or null.</param>
/// <param name="CookMinutes">Cooking time, or null.</param>
/// <param name="BaseServings">Servings the amounts are for.</param>
/// <param name="FinalWeightGrams">
/// Measured weight of the finished dish after cooking, in grams, or null. Prefill the editor's "Final weight after
/// cooking (g)" field with it and send it back with <c>PUT</c> (null clears it).
/// </param>
/// <param name="HasImage">True when the recipe has a photo.</param>
/// <param name="ImageUrl">
/// The photo's URL path (<c>/api/v1/media/recipes/{32 hex}.webp</c>), or null when there is no photo. Set, replace or
/// remove it with <c>PUT</c> / <c>DELETE /admin/recipes/{id}/photo</c>.
/// </param>
/// <param name="ImageCredit">
/// The photo credit name as stored (a stock source such as <c>FoodiesFeed</c>, or the name an admin gave with an upload),
/// or null. Raw, for editing; at most 50 characters.
/// </param>
/// <param name="ImageCreditUrl">The credit link (absolute https), or null.</param>
/// <param name="ImageSource">
/// Where the photo came from: <c>uploaded</c> (an admin upload; the stock-photo worker never replaces it), <c>stock</c>
/// (a stock or imported photo), or <c>none</c> (no photo).
/// </param>
/// <param name="ModerationNote">The note to the author of a rejected user recipe, or null.</param>
/// <param name="CreatedAt">Created.</param>
/// <param name="UpdatedAt">Last change.</param>
/// <param name="AdminEditedAt">Last admin content edit, or null (imported text never overwrites an admin-edited recipe).</param>
/// <param name="DeletedAt">When soft-deleted, or null. A deleted recipe is hidden everywhere but here; restore it with <c>POST /admin/recipes/{id}/restore</c>.</param>
/// <param name="Etag">
/// The recipe's version as a quoted entity tag (also the <c>ETag</c> header): send it as <c>If-Match</c> with
/// <c>PUT</c>, <c>DELETE</c> and restore. It changes whenever the recipe or any of its translations changes.
/// </param>
/// <param name="Translations">bg, en and fi as present. Each entry has the <c>etag</c> to send as <c>If-Match</c> when editing that translation.</param>
/// <param name="Ingredients">Ingredient lines in order.</param>
/// <param name="Steps">Steps in order, with every language's text.</param>
public sealed record AdminRecipeResponse(
    Guid Id,
    string Slug,
    Origin Origin,
    Language SourceLang,
    Visibility Visibility,
    Visibility? RequestedVisibility,
    Guid? AuthorId,
    string? ExternalId,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    Difficulty? Difficulty,
    string? SourceCategory,
    string? SourceUrl,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    int BaseServings,
    int? FinalWeightGrams,
    bool HasImage,
    string? ImageUrl,
    string? ImageCredit,
    string? ImageCreditUrl,
    AdminRecipeImageSource ImageSource,
    string? ModerationNote,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? AdminEditedAt,
    DateTimeOffset? DeletedAt,
    string Etag,
    IReadOnlyList<AdminTranslationDto> Translations,
    IReadOnlyList<AdminIngredientDto> Ingredients,
    IReadOnlyList<AdminStepDto> Steps)
{
    /// <summary>The language with status Source (bg for the original catalogue, en for imported English recipes); bg when there is none.</summary>
    public static Language SourceLanguageOf(AdminRecipeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Translations.FirstOrDefault(t => t.Status == TranslationStatus.Source)?.Lang ?? Language.Bg;
    }

    /// <summary>
    /// <see cref="AdminRecipeImageSource.Uploaded"/> when the recipe has a photo and its status is
    /// <see cref="RecipeImageSearchStatus.Uploaded"/>; <see cref="AdminRecipeImageSource.Stock"/> for any other photo;
    /// <see cref="AdminRecipeImageSource.None"/> without a photo.
    /// </summary>
    public static AdminRecipeImageSource ImageSourceOf(AdminRecipeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrEmpty(record.ImageKey))
        {
            return AdminRecipeImageSource.None;
        }

        return record.ImageSearchStatus == RecipeImageSearchStatus.Uploaded
            ? AdminRecipeImageSource.Uploaded
            : AdminRecipeImageSource.Stock;
    }

    public static AdminRecipeResponse From(AdminRecipeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new AdminRecipeResponse(
            record.Id,
            record.Slug,
            record.Origin,
            SourceLanguageOf(record),
            record.Visibility,
            record.RequestedVisibility,
            record.AuthorId,
            record.ExternalId,
            record.Course,
            record.Cuisine,
            record.Classification,
            record.Difficulty,
            record.SourceCategory,
            record.SourceUrl,
            record.Minutes,
            record.PrepMinutes,
            record.CookMinutes,
            record.BaseServings,
            record.FinalWeightGrams,
            !string.IsNullOrEmpty(record.ImageKey),
            MediaKeys.PublicPathOrNull(record.ImageKey),
            record.ImageAttribution,
            record.ImageSourceUrl,
            ImageSourceOf(record),
            record.ModerationNote,
            Utc.From(record.CreatedAt),
            Utc.From(record.UpdatedAt),
            Utc.From(record.AdminEditedAt),
            Utc.From(record.DeletedAt),
            RecipeVersionTag.Format(RecipeVersion.Of(record)),
            [.. record.Translations.OrderBy(t => t.Lang).Select(t => new AdminTranslationDto(
                t.Lang, t.Title, t.Description, t.Status, t.ReviewedBy, Utc.From(t.ReviewedAt), t.ApprovalBatchId, RowVersionTag.Format(t.RowVersion)))],
            [.. record.Ingredients.OrderBy(i => i.Position).Select(i => new AdminIngredientDto(
                i.IngredientId,
                i.Position,
                i.ProductId,
                i.Category,
                i.IsPantryStaple,
                QuantityDto.From(i.Quantity),
                i.IsOptional,
                [.. i.ProductNames.OrderBy(n => n.Lang).Select(n => new AdminProductNameDto(n.Lang, n.Name, n.Status))],
                [.. i.Notes.OrderBy(n => n.Key).Select(n => new LocalizedTextDto(n.Key, n.Value))]))],
            [.. record.Steps.OrderBy(s => s.Order).Select(s => new AdminStepDto(
                s.Order,
                [.. s.Texts.OrderBy(t => t.Key).Select(t => new LocalizedTextDto(t.Key, t.Value))]))]);
    }
}

/// <summary>Where a recipe's photo came from (<c>imageSource</c> on the admin recipe).</summary>
public enum AdminRecipeImageSource
{
    /// <summary>The recipe has no photo.</summary>
    None = 0,

    /// <summary>A stock photo (FoodiesFeed, Wikimedia, ...) or an imported one; the stock-photo worker may replace it.</summary>
    Stock = 1,

    /// <summary>A photo an admin uploaded; the stock-photo worker never replaces it.</summary>
    Uploaded = 2,
}

/// <summary>One language of the recipe.</summary>
/// <param name="Lang">bg, en or fi.</param>
/// <param name="Title">Title.</param>
/// <param name="Description">Description, or null.</param>
/// <param name="Status">source (the <c>sourceLang</c> row), draft, reviewed or machine (web/user recipes).</param>
/// <param name="ReviewedBy">The approving admin, or null.</param>
/// <param name="ReviewedAt">When approved, or null.</param>
/// <param name="ApprovalBatchId">The bulk approval that approved it, or null.</param>
/// <param name="Etag">The translation's version as a quoted entity tag: send it as <c>If-Match</c> when saving.</param>
public sealed record AdminTranslationDto(
    Language Lang,
    string Title,
    string? Description,
    TranslationStatus Status,
    Guid? ReviewedBy,
    DateTimeOffset? ReviewedAt,
    Guid? ApprovalBatchId,
    string Etag);

/// <summary>An ingredient line with its product names and notes in every language.</summary>
/// <param name="IngredientId">Ingredient line id (key for note edits).</param>
/// <param name="Position">Position, from 1.</param>
/// <param name="ProductId">Product id (key for product-name edits).</param>
/// <param name="Category">Product category.</param>
/// <param name="IsPantryStaple">Pantry staple.</param>
/// <param name="Quantity">Amount, unscaled.</param>
/// <param name="IsOptional">Optional ingredient.</param>
/// <param name="ProductNames">The product's name per language, with its review status.</param>
/// <param name="Notes">The line's note per language (only languages that have one).</param>
public sealed record AdminIngredientDto(
    Guid IngredientId,
    int Position,
    Guid ProductId,
    ProductCategory Category,
    bool IsPantryStaple,
    QuantityDto Quantity,
    bool IsOptional,
    IReadOnlyList<AdminProductNameDto> ProductNames,
    IReadOnlyList<LocalizedTextDto> Notes);

/// <summary>A product name in one language.</summary>
/// <param name="Lang">Language.</param>
/// <param name="Name">Name.</param>
/// <param name="Status">Review state (draft names are approved with the recipe).</param>
public sealed record AdminProductNameDto(Language Lang, string Name, TranslationStatus Status);

/// <summary>A text in one language.</summary>
/// <param name="Lang">Language.</param>
/// <param name="Text">Plain text.</param>
public sealed record LocalizedTextDto(Language Lang, string Text);

/// <summary>A step with every language's text.</summary>
/// <param name="Order">Step number, from 1.</param>
/// <param name="Texts">The text per language.</param>
public sealed record AdminStepDto(int Order, IReadOnlyList<LocalizedTextDto> Texts);

/// <summary>
/// The <c>RowVersion</c> of a translation as an HTTP entity tag: <c>"&lt;base64url&gt;"</c> (strong). Admin edits
/// send it back in <c>If-Match</c>.
/// </summary>
public static class RowVersionTag
{
    public static string Format(byte[] rowVersion)
    {
        ArgumentNullException.ThrowIfNull(rowVersion);
        return "\"" + Convert.ToBase64String(rowVersion).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "\"";
    }

    /// <summary>Parses one strong entity tag; weak tags (<c>W/</c>), <c>*</c>, lists and garbage fail.</summary>
    public static bool TryParse(string? tag, out byte[] rowVersion)
    {
        rowVersion = [];
        var value = tag?.Trim();
        if (value is null || value.Length < 3 || value[0] != '"' || value[^1] != '"')
        {
            return false;
        }

        var body = value[1..^1];
        if (body.Length > 64 || body.Contains('"', StringComparison.Ordinal))
        {
            return false;
        }

        var base64 = body.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        var buffer = new byte[48];
        if (!Convert.TryFromBase64String(base64, buffer, out var written) || written == 0)
        {
            return false;
        }

        rowVersion = buffer[..written];
        return true;
    }

    /// <summary>Strong-tag body → bytes (base64url), or false.</summary>
    internal static bool TryDecode(string? tag, int maxBytes, out byte[] bytes)
    {
        bytes = [];
        var value = tag?.Trim();
        if (value is null || value.Length < 3 || value[0] != '"' || value[^1] != '"')
        {
            return false;
        }

        var body = value[1..^1];
        if (body.Length > ((maxBytes + 2) / 3 * 4) || body.Contains('"', StringComparison.Ordinal))
        {
            return false;
        }

        var base64 = body.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        var buffer = new byte[maxBytes + 3];
        if (!Convert.TryFromBase64String(base64, buffer, out var written) || written == 0 || written > maxBytes)
        {
            return false;
        }

        bytes = buffer[..written];
        return true;
    }

    internal static string Encode(ReadOnlySpan<byte> bytes) =>
        "\"" + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "\"";
}

/// <summary>
/// The recipe-level entity tag: <see cref="RecipeVersion"/> (the recipe row's RowVersion plus every translation's)
/// packed into one opaque strong tag. Layout before base64url: marker <c>0x52</c>, the recipe version
/// (length byte + bytes), then per language in enum order: language byte, length byte, bytes. A translation tag is
/// never a valid recipe tag (and vice versa a recipe tag fails translation edits with 412).
/// </summary>
public static class RecipeVersionTag
{
    private const byte Marker = 0x52;
    private const int MaxVersionLength = 16;
    private const int MaxBytes = 1 + (1 + MaxVersionLength) + (3 * (2 + MaxVersionLength));

    public static string Format(RecipeVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var bytes = new List<byte>(MaxBytes) { Marker };
        Append(bytes, version.Recipe);
        foreach (var (lang, rowVersion) in version.Translations.OrderBy(t => t.Key))
        {
            bytes.Add((byte)lang);
            Append(bytes, rowVersion);
        }

        return RowVersionTag.Encode([.. bytes]);
    }

    /// <summary>Parses one strong recipe tag; weak tags, <c>*</c>, lists, translation tags and garbage fail.</summary>
    public static bool TryParse(string? tag, out RecipeVersion version)
    {
        version = new RecipeVersion([], new Dictionary<Language, byte[]>());
        if (!RowVersionTag.TryDecode(tag, MaxBytes, out var bytes) || bytes[0] != Marker)
        {
            return false;
        }

        var position = 1;
        if (!TryRead(bytes, ref position, out var recipe))
        {
            return false;
        }

        var translations = new Dictionary<Language, byte[]>();
        while (position < bytes.Length)
        {
            var lang = (Language)bytes[position++];
            if (!Enum.IsDefined(lang) || translations.ContainsKey(lang) || !TryRead(bytes, ref position, out var rowVersion))
            {
                return false;
            }

            translations[lang] = rowVersion;
        }

        version = new RecipeVersion(recipe, translations);
        return true;
    }

    private static void Append(List<byte> bytes, byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > MaxVersionLength)
        {
            throw new ArgumentException("A row version is at most 16 bytes.", nameof(value));
        }

        bytes.Add((byte)value.Length);
        bytes.AddRange(value);
    }

    private static bool TryRead(byte[] bytes, ref int position, out byte[] value)
    {
        value = [];
        if (position >= bytes.Length)
        {
            return false;
        }

        var length = bytes[position++];
        if (length > MaxVersionLength || position + length > bytes.Length)
        {
            return false;
        }

        value = bytes[position..(position + length)];
        position += length;
        return true;
    }
}
