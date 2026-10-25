using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Recipes;

/// <summary>
/// Who may see a recipe, and in which languages (AGENTS.md rule 7). Used by the catalogue index and by GetRecipe,
/// so search results and the recipe page never disagree.
/// </summary>
public static class RecipeVisibility
{
    /// <summary>
    /// True when a translation in this state may be shown: <see cref="TranslationStatus.Source"/> and
    /// <see cref="TranslationStatus.Reviewed"/> always, <see cref="TranslationStatus.Machine"/> only on Web and User
    /// recipes. Drafts never.
    /// </summary>
    public static bool IsShown(Origin origin, TranslationStatus status) => status switch
    {
        TranslationStatus.Source or TranslationStatus.Reviewed => true,
        TranslationStatus.Machine => origin is Origin.Web or Origin.User,
        _ => false,
    };

    /// <summary>
    /// True when the recipe is listed for guests at all.
    /// <list type="bullet">
    /// <item>Catalogue: Public, BG present (Source or Reviewed), and <b>both</b> EN and FI Reviewed.</item>
    /// <item>Web and User: Public, with at least one shown translation.</item>
    /// </list>
    /// </summary>
    public static bool IsListed(Origin origin, Visibility visibility, IReadOnlyDictionary<Language, TranslationStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        if (visibility != Visibility.Public)
        {
            return false;
        }

        if (origin == Origin.Catalogue)
        {
            return statuses.TryGetValue(Language.Bg, out var bg) && (bg is TranslationStatus.Source or TranslationStatus.Reviewed)
                && statuses.TryGetValue(Language.En, out var en) && en == TranslationStatus.Reviewed
                && statuses.TryGetValue(Language.Fi, out var fi) && fi == TranslationStatus.Reviewed;
        }

        return statuses.Any(pair => IsShown(origin, pair.Value));
    }

    /// <summary>
    /// The language to show a listed recipe in: <paramref name="requested"/> when shown; otherwise the recipe's
    /// source language; otherwise the first shown language in bg, en, fi order. Null when none is shown.
    /// </summary>
    public static Language? ServedLanguage(Origin origin, IReadOnlyDictionary<Language, TranslationStatus> statuses, Language requested)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        if (statuses.TryGetValue(requested, out var status) && IsShown(origin, status))
        {
            return requested;
        }

        foreach (var pair in statuses.OrderBy(p => p.Key))
        {
            if (pair.Value == TranslationStatus.Source)
            {
                return pair.Key;
            }
        }

        foreach (var pair in statuses.OrderBy(p => p.Key))
        {
            if (IsShown(origin, pair.Value))
            {
                return pair.Key;
            }
        }

        return null;
    }
}
