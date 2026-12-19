using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Recipes.GetRecipe;

/// <summary>Recipe page input (<c>GET /api/v1/recipes/{slug}?servings=</c>).</summary>
/// <param name="Slug">The recipe slug.</param>
/// <param name="Servings">Scale the amounts to this many servings (1..50); null keeps the recipe's own.</param>
public sealed record GetRecipeQuery(string Slug, int? Servings);

/// <summary>Rules for <see cref="GetRecipeQuery"/>.</summary>
public sealed class GetRecipeQueryValidator : AbstractValidator<GetRecipeQuery>
{
    public GetRecipeQueryValidator()
    {
        RuleFor(q => q.Slug).NotEmpty().MaximumLength(Slug.MaxLength).Matches(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z");
        RuleFor(q => q.Servings)
            .InclusiveBetween(ServingsScaler.MinServings, ServingsScaler.MaxServings)
            .When(q => q.Servings is not null);
    }
}

/// <summary>A recipe page.</summary>
/// <param name="Id">Recipe id (for saving).</param>
/// <param name="Slug">Recipe slug.</param>
/// <param name="Language">The language the texts are in (the requested one for catalogue recipes).</param>
/// <param name="Title">Title.</param>
/// <param name="Description">Short description, or null.</param>
/// <param name="Origin">Catalogue, web or user recipe.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Lower-case cuisine code, or null.</param>
/// <param name="Minutes">Total time.</param>
/// <param name="PrepMinutes">Preparation time, or null.</param>
/// <param name="CookMinutes">Cooking time, or null.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="BaseServings">The servings the recipe is written for.</param>
/// <param name="Servings">The servings the amounts below are for.</param>
/// <param name="SourceUrl">Attribution link (https), or null.</param>
/// <param name="Diets">Diet codes the recipe fits (DietCode values), in DietCodes.All order; empty when none or unknown.</param>
/// <param name="Languages">Languages the recipe can be read in.</param>
/// <param name="Ingredients">Ingredient lines in display order.</param>
/// <param name="Steps">The numbered method.</param>
/// <param name="Visibility">
/// <c>public</c> for every recipe a guest can open. Only the author of a user recipe (and admins) can open one that is
/// <c>private</c>, <c>pending</c> or <c>rejected</c>: show a tag; comments are closed on it (404); print it when
/// <c>isMine</c> and it is public or private.
/// </param>
/// <param name="AuthorName">
/// The byline of a user recipe: the author's display name, or null (not a user recipe, no name, or the author's account was
/// deleted). Plain text.
/// </param>
/// <param name="IsMine">True when the signed-in caller wrote this recipe (always false for guests).</param>
/// <param name="CommentCount">
/// Public comments (not deleted or hidden) on the recipe, from the in-memory comment-count cache; 0 when none, not loaded
/// yet, or the recipe is not listed (comments are closed then).
/// </param>
/// <param name="UpdatedAt">
/// When the recipe or its text in <paramref name="Language"/> last changed (UTC). Shown as "Updated {date}" and used as
/// the page's <c>dateModified</c> / sitemap <c>lastmod</c>.
/// </param>
/// <param name="IsIndexable">
/// True when search engines may index the page: the recipe is listed (public, shown) and its content is not from
/// gotvach.bg (<c>contentSource</c> ≠ <c>gotvach</c>). When false, render <c>noindex</c>, no canonical or hreflang, and no
/// JSON-LD. The API response itself always carries <c>X-Robots-Tag: noindex</c>.
/// </param>
/// <param name="ContentSource">
/// Where the content comes from: <c>gotvach</c> (gotvach.bg; link the source, never indexable), <c>kaggle</c> (dataset
/// licensed CC BY-SA 3.0: show the attribution and licence link), <c>web</c> (found by the web engine), <c>user</c>,
/// <c>admin</c>.
/// </param>
/// <param name="Related">
/// Up to 6 indexable recipes for the "related recipes" block, shown in <paramref name="Language"/> itself: the same cuisine
/// first (same course before other courses), then the same course from other cuisines; never this recipe and never a
/// gotvach.bg one. Each recipe page gets its own stable mix. Empty when the recipe has neither cuisine nor course. From
/// the in-memory index (no query).
/// </param>
/// <param name="ImageUrl">Path of the recipe's photo (<c>/api/v1/media/recipes/{key}.webp</c>), or null when it has none (the app shows a placeholder).</param>
/// <param name="ImageCredit">Who to credit for the photo, or null when there is no photo or no usable credit.</param>
/// <param name="Rating">
/// The Fork-o-meter: average, vote count and the signed-in caller's own vote (<c>myStars</c>). Present only when the
/// recipe is public and listed (where comments are open); null otherwise. Signed-in users vote with
/// <c>PUT /me/recipe-ratings/{id}</c>, except on their own recipe (<c>isMine</c>).
/// </param>
/// <param name="IsCompanyShared">
/// True when the recipe is a colleague's approved <c>private</c> recipe, shown because the caller and its author belong to
/// the same company. It is not in search or suggestions, has no rating and no comments; show a "Company recipe" tag.
/// </param>
/// <param name="Nutrition">
/// Calories and macronutrients (nutrition plan section 9), or null when there is nothing to show: the <c>nutrition</c>
/// feature is off for the caller, the recipe has no calculated values or its status is Unavailable ("Nutrition not
/// available yet"), or the values wait for an Admin review / were hidden by an Admin. Admin and above also get those last
/// values, flagged with <c>needsReview</c> / <c>hiddenByAdmin</c>. <c>perServing</c> never changes with <c>servings</c>;
/// <c>wholeRecipe</c> is for <c>servings</c>. <c>jsonLd</c> is the Recipe JSON-LD <c>nutrition</c> block (status High and
/// <c>isIndexable</c> only).
/// </param>
public sealed record RecipeDetailDto(
    Guid Id,
    string Slug,
    Language Language,
    string Title,
    string? Description,
    Origin Origin,
    Course? Course,
    string? Cuisine,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    int BaseServings,
    int Servings,
    string? SourceUrl,
    IReadOnlyList<string> Diets,
    IReadOnlyList<Language> Languages,
    IReadOnlyList<RecipeIngredientDto> Ingredients,
    IReadOnlyList<RecipeStepDto> Steps,
    Visibility Visibility,
    string? AuthorName,
    bool IsMine,
    int CommentCount,
    DateTimeOffset UpdatedAt,
    bool IsIndexable,
    ContentSource ContentSource,
    IReadOnlyList<RecipeCardDto> Related,
    string? ImageUrl = null,
    ImageCreditDto? ImageCredit = null,
    RecipeRatingDto? Rating = null,
    bool IsCompanyShared = false,
    RecipeNutritionDto? Nutrition = null);

/// <summary>The credit line of a recipe photo.</summary>
/// <param name="Name">The source's name, e.g. "FoodiesFeed".</param>
/// <param name="Url">The photo's page at the source: an absolute https URL (render it with <c>rel="noopener noreferrer nofollow ugc"</c>).</param>
public sealed record ImageCreditDto(string Name, string Url);

/// <summary>An ingredient line. The client marks "In fridge" from its own fridge by <c>productId</c>, and "Pantry" from <c>isPantryStaple</c>.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Name">Product name.</param>
/// <param name="Category">Product category.</param>
/// <param name="IsPantryStaple">Counted as available without being in the fridge.</param>
/// <param name="Quantity">The amount for <c>servings</c>.</param>
/// <param name="IsScaled">True when the amount differs from the recipe's own (servings changed it).</param>
/// <param name="IsOptional">Shown as "Optional"; never counted as missing.</param>
/// <param name="Note">A note such as "for sprinkling", or null.</param>
public sealed record RecipeIngredientDto(
    Guid ProductId,
    string Name,
    ProductCategory Category,
    bool IsPantryStaple,
    QuantityDto Quantity,
    bool IsScaled,
    bool IsOptional,
    string? Note);

/// <summary>One step of the method.</summary>
/// <param name="Number">Step number, from 1.</param>
/// <param name="Text">Plain text.</param>
public sealed record RecipeStepDto(int Number, string Text);

/// <summary>
/// Use case: the recipe page. Open to guests. Recipes that are not listed (not Public, or a catalogue recipe whose EN or
/// FI translation is not Reviewed) are not found, with one exception: a <b>user</b> recipe that is not listed (private,
/// pending or rejected) is served to its author and to Admin and above (the bearer token, when sent, is read into
/// <see cref="ICurrentUser"/>), and an approved <b>private</b> one also to the author's colleagues (signed-in members of the
/// same organization, <see cref="ICompanyDirectory.ShareOrganizationAsync"/>; <c>isCompanyShared</c>); everyone else gets
/// 404, so a private recipe looks unknown. User recipes fall back
/// to their source language when the requested one is not shown. The byline (<c>authorName</c>) comes from the reader,
/// which leaves it null once the author's account is deleted. Diets come from the in-memory <see cref="CatalogueIndex"/>
/// (no extra query); they are empty when the recipe is not indexed (never for a private one) or the index is not loaded yet.
/// The rating of a listed recipe comes from the in-memory <see cref="RecipeRatingCache"/>; the caller's own vote is one
/// keyed read, only when signed in and not the author. <c>isIndexable</c> is <see cref="RecipeIndexing"/> over the
/// listing rule and the reader's <c>ContentSource</c>; <c>related</c> (<see cref="RelatedRecipes"/>) and
/// <c>commentCount</c> come from memory (no extra query).
/// </summary>
public sealed class GetRecipeHandler(
    IRecipeDetailReader reader,
    CatalogueIndex index,
    ICurrentUser caller,
    RecipeRatingCache? ratings = null,
    IRecipeRatingStore? ratingStore = null,
    ICompanyDirectory? companies = null,
    RecipeCommentCountCache? comments = null,
    NutritionAccess? nutrition = null)
{
    /// <summary>Returns the page, or null when the recipe does not exist or the caller may not see it.</summary>
    public async Task<RecipeDetailDto?> HandleAsync(GetRecipeQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var record = await reader.GetBySlugAsync(query.Slug, language, cancellationToken);
        if (record is null)
        {
            return null;
        }

        var isMine = IsMine(record);
        var isCompanyShared = false;
        if (!RecipeVisibility.IsListed(record.Origin, record.Visibility, record.Statuses)
            && !(record.Origin == Origin.User && (isMine || caller.IsAtLeast(RoleLevel.Admin))))
        {
            // A colleague's approved Private recipe is shared inside the company (never a Pending or Rejected one).
            isCompanyShared = await IsCompanySharedAsync(record, cancellationToken);
            if (!isCompanyShared)
            {
                return null;
            }
        }

        var served = RecipeVisibility.ServedLanguage(record.Origin, record.Statuses, language);
        if (served is null)
        {
            return null;
        }

        if (served != language || record.Text is null)
        {
            record = await reader.GetBySlugAsync(query.Slug, served.Value, cancellationToken);
        }

        if (record?.Text is not { } text)
        {
            return null;
        }

        var baseServings = record.BaseServings > 0 ? record.BaseServings : 1;
        var servings = query.Servings ?? baseServings;
        var languages = LanguageCodes.All
            .Where(l => record.Statuses.TryGetValue(l, out var status) && RecipeVisibility.IsShown(record.Origin, status))
            .ToList();

        var rating = await RatingOfAsync(record, isMine, cancellationToken);
        var imageUrl = MediaKeys.PublicPathOrNull(record.ImageKey);
        var isListed = RecipeVisibility.IsListed(record.Origin, record.Visibility, record.Statuses);
        var isIndexable = RecipeIndexing.IsIndexable(isListed, record.ContentSource);
        var showNutrition = nutrition is not null && await nutrition.IsShownAsync(cancellationToken);
        var nutritionDto = showNutrition
            ? NutritionDisplay.ForRecipePage(record.Nutrition, servings, NameOf(text, text.Lang), isIndexable, nutrition!.SeesHidden)
            : null;
        return new RecipeDetailDto(
            record.Id,
            record.Slug,
            text.Lang,
            text.Title,
            text.Description,
            record.Origin,
            record.Course,
            record.Cuisine,
            record.Minutes,
            record.PrepMinutes,
            record.CookMinutes,
            record.Difficulty,
            baseServings,
            servings,
            record.SourceUrl,
            DietsOf(record.Id),
            languages,
            [.. text.Ingredients.OrderBy(i => i.Position).Select(i => ToDto(i, baseServings, servings))],
            [.. text.Steps.OrderBy(s => s.Order).Select((s, index) => new RecipeStepDto(index + 1, s.Text))],
            record.Visibility,
            record.Origin == Origin.User && !string.IsNullOrWhiteSpace(record.AuthorName) ? record.AuthorName.Trim() : null,
            isMine,
            isListed ? comments?.Get(record.Id) ?? 0 : 0,
            Utc.From(record.UpdatedAt),
            isIndexable,
            record.ContentSource,
            RelatedOf(record, text.Lang, showNutrition),
            imageUrl,
            imageUrl is null ? null : CreditOf(record.ImageAttribution, record.ImageSourceUrl),
            rating,
            isCompanyShared,
            nutritionDto);
    }

    /// <summary>
    /// The name of an excluded line for the nutrition note: the line's product name in the served language (by position,
    /// else by product), else the index's name for the product, else empty.
    /// </summary>
    private Func<int, Guid, string> NameOf(RecipeDetailText text, Language language) => (position, productId) =>
        text.Ingredients.FirstOrDefault(i => i.Position == position && i.ProductId == productId)?.ProductName
        ?? text.Ingredients.FirstOrDefault(i => i.ProductId == productId)?.ProductName
        ?? (index.Snapshot?.Products.TryGetValue(productId, out var product) == true ? product.NameIn(language) : string.Empty);

    /// <summary>
    /// True when the signed-in caller and the author of this approved <b>Private</b> user recipe belong to the same
    /// organization (one query; none for guests, other origins or other visibilities).
    /// </summary>
    private async Task<bool> IsCompanySharedAsync(RecipeDetailRecord record, CancellationToken cancellationToken) =>
        companies is not null
        && record.Origin == Origin.User
        && record.Visibility == Visibility.Private
        && record.AuthorId is { } authorId
        && caller.IsAuthenticated
        && caller.UserId is { } viewerId
        && viewerId != authorId
        && await companies.ShareOrganizationAsync(viewerId, authorId, cancellationToken);

    /// <summary>
    /// The rating of a listed recipe (null for one that is not listed, or without a rating cache), with the caller's vote
    /// when signed in. The author never has a vote on their own recipe, so no read then.
    /// </summary>
    private async Task<RecipeRatingDto?> RatingOfAsync(RecipeDetailRecord record, bool isMine, CancellationToken cancellationToken)
    {
        if (ratings is null || !RecipeVisibility.IsListed(record.Origin, record.Visibility, record.Statuses))
        {
            return null;
        }

        int? myStars = null;
        if (!isMine && ratingStore is not null && caller.IsAuthenticated && caller.UserId is { } userId)
        {
            myStars = await ratingStore.GetMineAsync(userId, record.Id, cancellationToken);
        }

        return RecipeRatingDto.From(ratings.Get(record.Id), myStars);
    }

    /// <summary>True when the signed-in caller is the author of this user recipe.</summary>
    private bool IsMine(RecipeDetailRecord record) =>
        record.Origin == Origin.User
        && record.AuthorId is { } authorId
        && caller.IsAuthenticated
        && caller.UserId == authorId;

    /// <summary>The credit, only when the attribution is present and the page URL is an absolute https URL.</summary>
    private static ImageCreditDto? CreditOf(string? attribution, string? sourceUrl) =>
        !string.IsNullOrWhiteSpace(attribution)
        && Uri.TryCreate(sourceUrl, UriKind.Absolute, out var url)
        && url.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(url.UserInfo)
            ? new ImageCreditDto(attribution.Trim(), url.AbsoluteUri)
            : null;

    /// <summary>
    /// Up to <see cref="RelatedRecipes.Count"/> related indexable recipes shown in <paramref name="language"/>, as cards
    /// (<see cref="RelatedRecipes.For"/>); empty when the index is not loaded (never throws).
    /// </summary>
    private IReadOnlyList<RecipeCardDto> RelatedOf(RecipeDetailRecord record, Language language, bool withNutrition) =>
        index.Snapshot is { } data
            ? [.. RelatedRecipes.For(data, record.Id, record.Cuisine, record.Course, language)
                .Select(r => RecipeCards.Plain(r, language, ratings, comments, withNutrition))]
            : [];

    /// <summary>The recipe's diet codes from the index snapshot; empty when not indexed or not loaded (never throws).</summary>
    private IReadOnlyList<string> DietsOf(Guid recipeId) =>
        index.Snapshot?.RecipesById.TryGetValue(recipeId, out var indexed) == true
            ? DietCodes.ToCodes(indexed.Diets)
            : [];

    private static RecipeIngredientDto ToDto(RecipeDetailIngredient ingredient, int baseServings, int servings)
    {
        var scaled = ServingsScaler.Scale(ingredient.Quantity, baseServings, servings);
        return new RecipeIngredientDto(
            ingredient.ProductId,
            ingredient.ProductName,
            ingredient.Category,
            ingredient.IsPantryStaple,
            QuantityDto.From(scaled),
            ServingsScaler.IsScaled(ingredient.Quantity, scaled),
            ingredient.IsOptional,
            string.IsNullOrWhiteSpace(ingredient.Note) ? null : ingredient.Note);
    }
}
