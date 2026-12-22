using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Domain.Recipes;

/// <summary>
/// A recipe from the catalogue, the web engine or a user. Language-neutral fields live here;
/// titles, descriptions, steps and ingredient notes live in per-language translation rows.
/// </summary>
public class Recipe : Entity
{
    /// <summary>Unique, URL-safe, Latin-only. Built from the Bulgarian title (see <see cref="Slug"/>).</summary>
    public required string Slug { get; set; }

    /// <summary>Total time in minutes (preparation + cooking).</summary>
    public int Minutes { get; set; }

    public int? PrepMinutes { get; set; }

    public int? CookMinutes { get; set; }

    public Difficulty? Difficulty { get; set; }

    /// <summary>The servings the ingredient amounts are written for.</summary>
    public int BaseServings { get; set; }

    /// <summary>Where <see cref="BaseServings"/> came from. The importers keep the value when this is SourceText, AiVerified, AiCorrected or Admin.</summary>
    public ServingsSource ServingsSource { get; set; } = ServingsSource.Source;

    /// <summary>Measured weight of the finished dish in grams. Optional; enables the per-100 g nutrition values.</summary>
    public int? FinalWeightGrams { get; set; }

    /// <summary>How the estimated final weight is computed (final-weight plan section 2.4). Null = unresolved.</summary>
    public DishType? DishType { get; set; }

    public LabelSource? DishTypeSource { get; set; }

    public LabelConfidence? DishTypeConfidence { get; set; }

    /// <summary>Null until classified. Menus need it.</summary>
    public Course? Course { get; set; }

    /// <summary>Lower-case cuisine code (e.g. "bulgarian", "italian"). Null until classified.</summary>
    public string? Cuisine { get; set; }

    /// <summary>Where <see cref="Course"/> and <see cref="Cuisine"/> came from.</summary>
    public ClassificationStatus ClassificationStatus { get; set; } = ClassificationStatus.Unclassified;

    /// <summary>Whether the recipe is Mediterranean (AI judgement). Null = not classified.</summary>
    public bool? IsMediterranean { get; set; }

    /// <summary>Where <see cref="IsMediterranean"/> came from; independent of <see cref="ClassificationStatus"/> (course/cuisine).</summary>
    public ClassificationStatus DietStatus { get; set; } = ClassificationStatus.Unclassified;

    /// <summary>Records the AI's Mediterranean judgement unless an admin already confirmed it.</summary>
    public bool SuggestMediterranean(bool value)
    {
        if (DietStatus == ClassificationStatus.Confirmed)
        {
            return false;
        }

        IsMediterranean = value;
        DietStatus = ClassificationStatus.Suggested;
        return true;
    }

    /// <summary>An admin confirms the Mediterranean flag; the AI never overwrites it afterwards.</summary>
    public void ConfirmMediterranean(bool value)
    {
        IsMediterranean = value;
        DietStatus = ClassificationStatus.Confirmed;
    }

    /// <summary>Storage key of the photo, or null for the no-photo card.</summary>
    public string? ImageKey { get; set; }

    /// <summary>Name of the photo's source (for example "FoodiesFeed"), shown as the photo credit. Null when there is no found photo.</summary>
    public string? ImageAttribution { get; set; }

    /// <summary>The https page of the photo at its source, linked from the credit. Null when there is no found photo.</summary>
    public string? ImageSourceUrl { get; set; }

    /// <summary>Outcome of the background photo search; <see cref="RecipeImageSearchStatus.NotSearched"/> until it has run.</summary>
    public RecipeImageSearchStatus ImageSearchStatus { get; set; }

    /// <summary>When the background photo search last ran for this recipe, or null if never.</summary>
    public DateTimeOffset? ImageSearchedAt { get; set; }

    public Origin Origin { get; set; }

    /// <summary>
    /// Where the content comes from (gotvach.bg, Kaggle, web engine, user, admin). Drives search-engine indexing:
    /// <see cref="ContentSource.Gotvach"/> recipes are never indexable. Defaults to Gotvach so an unset value fails closed.
    /// </summary>
    public ContentSource ContentSource { get; set; }

    /// <summary>The author of a User recipe. Null for catalogue and web recipes.</summary>
    public Guid? AuthorId { get; set; }

    public Visibility Visibility { get; set; }

    /// <summary>The visibility the author asked for, awaiting an admin decision. Only Private or Public; null when nothing is pending.</summary>
    public Visibility? RequestedVisibility { get; set; }

    /// <summary>The admin's note to the author when a user recipe is rejected.</summary>
    public string? ModerationNote { get; set; }

    /// <summary>Original page: the source site for catalogue recipes, the found page for web recipes.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>Id of the row in the import source (catalogue) or null. Unique per <see cref="Origin"/>.</summary>
    public string? ExternalId { get; set; }

    /// <summary>The source's category name, kept for classification and review filters.</summary>
    public string? SourceCategory { get; set; }

    /// <summary>Hash of the mapped source content; lets the importer skip unchanged recipes.</summary>
    public string? SourceHash { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>When an admin last changed the content (any admin write, translation edits included). The importer skips such recipes.</summary>
    public DateTime? AdminEditedAt { get; set; }

    /// <summary>Soft delete: set when an admin removed the recipe. Deleted recipes are hidden everywhere and never re-imported.</summary>
    public DateTime? DeletedAt { get; set; }

    /// <summary>The admin who soft-deleted the recipe.</summary>
    public Guid? DeletedBy { get; set; }

    /// <summary>SQL Server rowversion, the concurrency token behind the admin ETag.</summary>
    public byte[] RowVersion { get; set; } = [];

    public List<RecipeTranslation> Translations { get; set; } = [];

    public List<RecipeIngredient> Ingredients { get; set; } = [];

    public List<RecipeStep> Steps { get; set; } = [];
}
