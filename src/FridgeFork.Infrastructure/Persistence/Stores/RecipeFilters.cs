using System.Text;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Query building blocks shared by the review queue, the approval store and the go-live statistics.</summary>
internal static class RecipeFilters
{
    private const string LikeEscape = "\\";
    private const int MaxSearchLength = 100;

    /// <summary>The languages that are reviewed: everything but the Bulgarian source.</summary>
    public static readonly Language[] ReviewedLanguages = [Language.En, Language.Fi];

    public static IQueryable<Recipe> CatalogueRecipes(this FridgeForkDbContext db) =>
        db.Recipes.Where(r => r.Origin == Origin.Catalogue && r.DeletedAt == null);

    /// <summary>
    /// Applies every filter field except <see cref="ReviewQueueFilter.Lang"/> and <see cref="ReviewQueueFilter.Status"/>.
    /// The search is a parameterized, escaped LIKE under the accent- and case-insensitive collation.
    /// </summary>
    public static IQueryable<Recipe> ApplyFilter(this IQueryable<Recipe> recipes, ReviewQueueFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (filter.Course is { } course)
        {
            recipes = recipes.Where(r => r.Course == course);
        }

        if (!string.IsNullOrWhiteSpace(filter.Cuisine))
        {
            var cuisine = filter.Cuisine.Trim().ToLowerInvariant();
            recipes = recipes.Where(r => r.Cuisine == cuisine);
        }

        if (filter.Classification is { } classification)
        {
            recipes = recipes.Where(r => r.ClassificationStatus == classification);
        }

        recipes = recipes.WithinCookingTime(filter.MinMinutes, filter.MaxMinutes);

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = LikePattern(filter.Search);
            recipes = recipes.Where(r =>
                EF.Functions.Like(EF.Functions.Collate(r.Slug, FridgeForkDbContext.DatabaseCollation), pattern, LikeEscape)
                || r.Translations.Any(t =>
                    EF.Functions.Like(EF.Functions.Collate(t.Title, FridgeForkDbContext.DatabaseCollation), pattern, LikeEscape)));
        }

        return recipes;
    }

    /// <summary>
    /// The cooking-time filter on <c>Recipe.Minutes</c>: both bounds optional and inclusive; when either is set,
    /// Minutes = 0 (unknown) is excluded; with neither set the query is returned unchanged.
    /// </summary>
    public static IQueryable<Recipe> WithinCookingTime(this IQueryable<Recipe> recipes, int? minMinutes, int? maxMinutes)
    {
        if (minMinutes is null && maxMinutes is null)
        {
            return recipes;
        }

        recipes = recipes.Where(r => r.Minutes > 0);
        if (minMinutes is { } min)
        {
            recipes = recipes.Where(r => r.Minutes >= min);
        }

        if (maxMinutes is { } max)
        {
            recipes = recipes.Where(r => r.Minutes <= max);
        }

        return recipes;
    }

    /// <summary>Keeps recipes whose translation (in <paramref name="lang"/>, or EN/FI when null) has <paramref name="status"/>.</summary>
    public static IQueryable<Recipe> WithTranslationStatus(
        this IQueryable<Recipe> recipes,
        Language? lang,
        TranslationStatus status)
    {
        if (lang is { } single)
        {
            return recipes.Where(r => r.Translations.Any(t => t.Lang == single && t.Status == status));
        }

        return recipes.Where(r => r.Translations.Any(t => t.Lang != Language.Bg && t.Status == status));
    }

    internal static string LikePattern(string search)
    {
        var text = search.Trim();
        if (text.Length > MaxSearchLength)
        {
            text = text[..MaxSearchLength];
        }

        var builder = new StringBuilder(text.Length + 2).Append('%');
        foreach (var ch in text)
        {
            if (ch is '%' or '_' or '[' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        return builder.Append('%').ToString();
    }
}
