using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.Recipes;

/// <summary>A catalogue recipe on the admin review page: the BG source beside the EN/FI drafts.</summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug">Recipe slug.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Classification">Where course and cuisine came from (confirm with <c>PATCH</c>).</param>
/// <param name="SourceCategory">The source site's category, as a hint.</param>
/// <param name="SourceUrl">Attribution link, or null.</param>
/// <param name="Minutes">Total time.</param>
/// <param name="BaseServings">Servings the amounts are for.</param>
/// <param name="Translations">bg, en and fi as present. Each EN/FI entry has the <c>etag</c> to send as <c>If-Match</c>.</param>
/// <param name="Ingredients">Ingredient lines in order.</param>
/// <param name="Steps">Steps in order, with every language's text.</param>
public sealed record AdminRecipeResponse(
    Guid Id,
    string Slug,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    string? SourceCategory,
    string? SourceUrl,
    int Minutes,
    int BaseServings,
    IReadOnlyList<AdminTranslationDto> Translations,
    IReadOnlyList<AdminIngredientDto> Ingredients,
    IReadOnlyList<AdminStepDto> Steps)
{
    public static AdminRecipeResponse From(AdminRecipeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new AdminRecipeResponse(
            record.Id,
            record.Slug,
            record.Course,
            record.Cuisine,
            record.Classification,
            record.SourceCategory,
            record.SourceUrl,
            record.Minutes,
            record.BaseServings,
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

/// <summary>One language of the recipe.</summary>
/// <param name="Lang">bg, en or fi.</param>
/// <param name="Title">Title.</param>
/// <param name="Description">Description, or null.</param>
/// <param name="Status">source (bg), draft or reviewed.</param>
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
}
