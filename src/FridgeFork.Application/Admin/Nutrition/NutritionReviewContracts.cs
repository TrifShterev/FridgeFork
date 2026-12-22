using FluentValidation;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Admin.Nutrition;

// ---------------------------------------------------------------- Shared DTOs

/// <summary>Nutrient values (per 100 g for a food, per serving in a preview). Null means not analysed / not known, never 0.</summary>
/// <param name="EnergyKcal">Energy (EU factors), kcal.</param>
/// <param name="ProteinG">Protein, g.</param>
/// <param name="CarbohydrateG">Available carbohydrate (EU definition), g.</param>
/// <param name="FatG">Fat, g.</param>
/// <param name="FibreG">Fibre, g.</param>
/// <param name="SugarsG">Total sugars, g.</param>
/// <param name="SaltG">Salt, g.</param>
public sealed record NutritionValuesDto(
    decimal? EnergyKcal,
    decimal? ProteinG,
    decimal? CarbohydrateG,
    decimal? FatG,
    decimal? FibreG,
    decimal? SugarsG,
    decimal? SaltG)
{
    internal static NutritionValuesDto From(NutrientValues values, int decimals) => new(
        Round(values.EnergyKcal, decimals),
        Round(values.ProteinG, decimals),
        Round(values.CarbohydrateG, decimals),
        Round(values.FatG, decimals),
        Round(values.FibreG, decimals),
        Round(values.SugarsG, decimals),
        Round(values.SaltG, decimals));

    private static decimal? Round(decimal? value, int decimals) =>
        value is { } v ? Math.Round(v, decimals, MidpointRounding.AwayFromZero) : null;
}

/// <summary>A reference food's primary name per language (source names; Swedish Fineli names are not imported).</summary>
public sealed record FoodNamesDto(string? Bg, string? En, string? Fi);

/// <summary>A reference food in short: where it comes from, its flags, its names and its values per 100 g.</summary>
/// <param name="FoodId">The food.</param>
/// <param name="Source">The source code: <c>fineli</c>, <c>ncpha</c>, <c>usda-foundation</c>, <c>usda-sr</c>, <c>usda-fndds</c> or <c>admin</c>.</param>
/// <param name="SourceFoodId">The food's id in its source (Fineli FOODID, USDA fdc_id, ...).</param>
/// <param name="State">How the food was prepared (products map to raw foods by default).</param>
/// <param name="IsDish">A prepared dish: the calculator uses it only through a Confirmed mapping.</param>
/// <param name="IsEnergyFlagged">Computed and source energy differ by more than 10 %: the calculator never uses it.</param>
/// <param name="IsRetired">Retired: the calculator never uses it.</param>
/// <param name="IsUsable">Not retired, not energy-flagged and with an energy value: only usable foods can be confirmed.</param>
/// <param name="Names">Primary name per language.</param>
/// <param name="Per100G">Values per 100 g edible portion, as stored (3 decimals).</param>
public sealed record NutritionFoodSummaryDto(
    Guid FoodId,
    string Source,
    string SourceFoodId,
    FoodState State,
    bool IsDish,
    bool IsEnergyFlagged,
    bool IsRetired,
    bool IsUsable,
    FoodNamesDto Names,
    NutritionValuesDto Per100G)
{
    internal static NutritionFoodSummaryDto From(FoodSummaryRecord food) => new(
        food.FoodId,
        food.SourceCode,
        food.SourceFoodId,
        food.State,
        food.IsDish,
        food.IsEnergyFlagged,
        food.IsRetired,
        NutritionReviewSupport.IsUsable(food),
        new FoodNamesDto(food.NameBg, food.NameEn, food.NameFi),
        NutritionValuesDto.From(food.Per100G, 3));
}

/// <summary>How sure the AI was about its pick (shown to the reviewer only).</summary>
public enum NutritionAiConfidence
{
    High = 0,
    Low = 1,
}

/// <summary>A product's nutrition profile. A product without a stored profile shows the empty one (<c>unmatched</c>).</summary>
/// <param name="Status"><c>unmatched</c>, <c>suggested</c>, <c>confirmed</c> or <c>noMatch</c>.</param>
/// <param name="Method">How the food was matched (<c>exact</c>, <c>synonym</c>, <c>fuzzy</c>, <c>ai</c>, <c>admin</c>), or null.</param>
/// <param name="MatchScore">The deterministic score 0–100, or null.</param>
/// <param name="AiConfidence">The AI pick's confidence, or null.</param>
/// <param name="AiReason">The AI's short reason (plain text, ≤ 200), or null.</param>
/// <param name="IsNegligible">Salt, pepper, dried spices...: a line without an amount (and no <c>defaultAmountGrams</c>) costs nothing.</param>
/// <param name="DensityGPerMl">Grams per millilitre for volume units, or null (the food's own volume portions are used then).</param>
/// <param name="DensitySource">Where the density came from (<c>portion</c>, <c>default</c> = water-like 1 g/ml, <c>admin</c>), or null.</param>
/// <param name="DefaultAmountGrams">
/// Grams assumed for one recipe line without an amount ("to taste", unspecified), for the whole recipe at its base
/// servings, or null. Such lines are then calculated with quality <c>assumed</c> (at most status Medium) instead of being
/// left out; a line with an amount never uses it.
/// </param>
/// <param name="IsReviewed">An admin decided the match (confirmed, chose a food or marked no match).</param>
/// <param name="ReviewedAt">When the match was last decided by an admin (UTC), or null.</param>
/// <param name="UpdatedAt">Last change of the profile (UTC), or null when there is no stored profile.</param>
/// <param name="YieldGroup">
/// The product's food group for the estimated final weight (its cooking yield factor), as stored, or null. Editable with
/// <c>PUT /api/v1/admin/nutrition/products/{id}/yield-group</c> (needs a stored profile). A counted line without an
/// effective group keeps its recipe from getting an estimate.
/// </param>
/// <param name="YieldGroupSource">Who set the group: <c>rule</c>, <c>ai</c> or <c>admin</c>; null without a group.</param>
/// <param name="YieldGroupConfidence">
/// The group's confidence: <c>low</c> or <c>high</c>; null without a group. An <c>ai</c> group with <c>low</c> confidence
/// counts as none.
/// </param>
public sealed record NutritionProfileDto(
    NutritionMatchStatus Status,
    NutritionMatchMethod? Method,
    int? MatchScore,
    NutritionAiConfidence? AiConfidence,
    string? AiReason,
    bool IsNegligible,
    decimal? DensityGPerMl,
    DensitySource? DensitySource,
    decimal? DefaultAmountGrams,
    bool IsReviewed,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? UpdatedAt,
    YieldGroup? YieldGroup,
    LabelSource? YieldGroupSource,
    LabelConfidence? YieldGroupConfidence);

/// <summary>How many unit weights a product has, by status.</summary>
public sealed record UnitWeightCountsDto(int Suggested, int Confirmed);

/// <summary>A product in the nutrition review (a queue row; also the head of the detail and of every action's answer).</summary>
/// <param name="ProductId">The product.</param>
/// <param name="ExternalId">The import key, or null.</param>
/// <param name="Names">The product's names (any translation status).</param>
/// <param name="UsageCount">Ingredient lines (non-deleted recipes) that use the product: the queue's order.</param>
/// <param name="HasProfile">A profile is stored. False: the product was never matched (the profile shown is the empty one).</param>
/// <param name="RowVersion">
/// The profile's version (base64), or null when <paramref name="HasProfile"/> is false. Send it back unchanged with every
/// action: a stale one answers 412 (reload and redo).
/// </param>
/// <param name="Profile">The profile.</param>
/// <param name="Food">The mapped food, or null.</param>
/// <param name="UnitWeights">Unit-weight rows by status.</param>
/// <param name="NeedsUnitWeight">A required line uses a countable unit (piece, clove, can, ...) that has no unit weight yet.</param>
/// <param name="IsDone">Counts as reviewed for the gate: confirmed, a reviewed no-match, or negligible.</param>
public sealed record NutritionReviewRowDto(
    Guid ProductId,
    string? ExternalId,
    ProductNamesDto Names,
    int UsageCount,
    bool HasProfile,
    string? RowVersion,
    NutritionProfileDto Profile,
    NutritionFoodSummaryDto? Food,
    UnitWeightCountsDto UnitWeights,
    bool NeedsUnitWeight,
    bool IsDone);

/// <summary>A product's weight for one unit.</summary>
/// <param name="Unit">The unit (countable, volume or pinch).</param>
/// <param name="GramsPerUnit">Grams per one unit.</param>
/// <param name="Source"><c>portion</c> (a source food portion), <c>typicalPack</c> (the reviewed retail pack) or <c>admin</c>.</param>
/// <param name="Status"><c>suggested</c> (machine) or <c>confirmed</c> (reviewed).</param>
/// <param name="PortionDescription">The source portion's code or text (<c>KPL_M</c>, "1 medium"...), or null.</param>
public sealed record NutritionUnitWeightDto(Unit Unit, decimal GramsPerUnit, UnitWeightSource Source, UnitWeightStatus Status, string? PortionDescription)
{
    internal static NutritionUnitWeightDto From(UnitWeightRecord record) =>
        new(record.Unit, record.GramsPerUnit, record.Source, record.Status, record.PortionDescription);
}

/// <summary>The answer of every single-product review action: the product afterwards.</summary>
/// <param name="Product">The product's row afterwards (with its new <c>rowVersion</c>).</param>
/// <param name="UnitWeights">Every unit weight of the product afterwards.</param>
/// <param name="RecipesMarkedStale">
/// How many recipes' stored nutrition was marked for recalculation, or null when marking failed (the review itself was
/// saved; the recalculation worker catches up on the next full run).
/// </param>
public sealed record NutritionProductStateResponse(
    NutritionReviewRowDto Product,
    IReadOnlyList<NutritionUnitWeightDto> UnitWeights,
    int? RecipesMarkedStale);

/// <summary>An action that needs only the profile's version (confirm, no match, reset).</summary>
/// <param name="RowVersion">The <c>rowVersion</c> of the product's row as last read; null when it had no profile.</param>
public sealed record NutritionReviewActionRequest(string? RowVersion);

// ---------------------------------------------------------------- Queue

/// <summary>The input of <c>GET /api/v1/admin/nutrition/products</c> (the nutrition review queue).</summary>
/// <param name="Status">Review state (default <c>all</c>).</param>
/// <param name="Method">Match method (default <c>any</c>).</param>
/// <param name="Confidence">AI confidence (default <c>any</c>).</param>
/// <param name="Source">The mapped food's source code, or null.</param>
/// <param name="HasDensity">Only products with (true) or without (false) a density, or null.</param>
/// <param name="NeedsUnitWeight">Only products that need (true) or don't need (false) a unit weight, or null.</param>
/// <param name="Q">Name (any language) or external-id search, 1–100 characters of plain text, or null.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record NutritionReviewQueueQuery(
    NutritionReviewStatusFilter? Status,
    NutritionMethodFilter? Method,
    NutritionConfidenceFilter? Confidence,
    string? Source,
    bool? HasDensity,
    bool? NeedsUnitWeight,
    string? Q,
    int? Page,
    int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;
}

/// <summary>Rules for <see cref="NutritionReviewQueueQuery"/>.</summary>
public sealed class NutritionReviewQueueQueryValidator : AbstractValidator<NutritionReviewQueueQuery>
{
    public NutritionReviewQueueQueryValidator()
    {
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.Method).IsInEnum().When(q => q.Method is not null);
        RuleFor(q => q.Confidence).IsInEnum().When(q => q.Confidence is not null);
        RuleFor(q => q.Source).SourceCode().When(q => q.Source is not null);
        RuleFor(q => q.Q).Cascade(CascadeMode.Stop)
            .Must(q => q!.Trim().Length <= NutritionReviewQueueQuery.MaxSearchLength)
            .WithMessage($"'q' must be at most {NutritionReviewQueueQuery.MaxSearchLength} characters.")
            .PlainTextLine()
            .When(q => !string.IsNullOrWhiteSpace(q.Q));
        RuleFor(q => q.Page).InclusiveBetween(1, 100_000).When(q => q.Page is not null);
        RuleFor(q => q.PageSize).InclusiveBetween(1, NutritionReviewQueueQuery.MaxPageSize).When(q => q.PageSize is not null);
    }
}

/// <summary>A page of the nutrition review queue (most-used products first).</summary>
/// <param name="Items">The page.</param>
/// <param name="Status">The applied status filter.</param>
/// <param name="Method">The applied method filter.</param>
/// <param name="Confidence">The applied confidence filter.</param>
/// <param name="Source">The applied source filter, or null.</param>
/// <param name="HasDensity">The applied density filter, or null.</param>
/// <param name="NeedsUnitWeight">The applied unit-weight filter, or null.</param>
/// <param name="Q">The applied search (trimmed), or null.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Products matching the filters.</param>
public sealed record NutritionReviewPageResponse(
    IReadOnlyList<NutritionReviewRowDto> Items,
    NutritionReviewStatusFilter Status,
    NutritionMethodFilter Method,
    NutritionConfidenceFilter Confidence,
    string? Source,
    bool? HasDensity,
    bool? NeedsUnitWeight,
    string? Q,
    int Page,
    int PageSize,
    int TotalCount);

// ---------------------------------------------------------------- Product detail

/// <summary>The input of <c>GET /api/v1/admin/nutrition/products/{id}</c>.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Lang">The language of the example recipes' titles.</param>
public sealed record NutritionProductQuery(Guid ProductId, Language Lang);

/// <summary>Rules for <see cref="NutritionProductQuery"/>.</summary>
public sealed class NutritionProductQueryValidator : AbstractValidator<NutritionProductQuery>
{
    public NutritionProductQueryValidator()
    {
        RuleFor(q => q.ProductId).NotEmpty();
        RuleFor(q => q.Lang).IsInEnum();
    }
}

/// <summary>A household measure of a reference food.</summary>
/// <param name="Description">The source's code or text (<c>DL</c>, <c>RKL</c>, <c>TL</c>, <c>KPL_M</c>, "1 cup"...).</param>
/// <param name="Unit">The unit when recognisable, or null.</param>
/// <param name="Amount">How many of the unit the weight is for.</param>
/// <param name="GramWeight">Grams for <paramref name="Amount"/> of the unit.</param>
/// <param name="MillilitreVolume">The measure's volume in ml when it is a volume, or null.</param>
/// <param name="DensityGPerMl">Grams ÷ millilitres when it is a volume, or null.</param>
public sealed record FoodPortionDto(string Description, Unit? Unit, decimal Amount, decimal GramWeight, decimal? MillilitreVolume, decimal? DensityGPerMl)
{
    internal static FoodPortionDto From(FoodPortionRecord p) => new(
        p.Description,
        p.Unit,
        p.Amount,
        p.GramWeight,
        p.MillilitreVolume,
        p.MillilitreVolume is > 0m ? Math.Round(p.GramWeight / p.MillilitreVolume.Value, 3, MidpointRounding.AwayFromZero) : null);
}

/// <summary>A reference food in full.</summary>
/// <param name="Food">The short form.</param>
/// <param name="SourceName">The source's name.</param>
/// <param name="SourceEnergyKcal">The source's own energy (for QA), or null.</param>
/// <param name="AlcoholG">Alcohol per 100 g, or null.</param>
/// <param name="Citation">The citation of an admin-made food, or null.</param>
/// <param name="Portions">Its household measures.</param>
public sealed record NutritionFoodDetailDto(
    NutritionFoodSummaryDto Food,
    string SourceName,
    decimal? SourceEnergyKcal,
    decimal? AlcoholG,
    string? Citation,
    IReadOnlyList<FoodPortionDto> Portions)
{
    internal static NutritionFoodDetailDto From(FoodDetailRecord food) => new(
        NutritionFoodSummaryDto.From(food.Summary),
        food.SourceName,
        food.SourceEnergyKcal,
        food.AlcoholG,
        food.Citation,
        [.. food.Portions.Select(FoodPortionDto.From)]);
}

/// <summary>A deterministic candidate food for the product (the ranking <c>match-nutrition</c> used).</summary>
/// <param name="Food">The food.</param>
/// <param name="Score">The base score 0–100.</param>
/// <param name="Tier">How it matched: <c>exact</c>, <c>synonym</c>, <c>allTokens</c> or <c>head</c>.</param>
/// <param name="IsCurrent">It is the product's current food.</param>
public sealed record NutritionCandidateDto(NutritionFoodSummaryDto Food, int Score, FoodCandidateTier Tier, bool IsCurrent);

/// <summary>How one unit of the product converts to grams with the data stored now.</summary>
/// <param name="Converts">The unit converts (or the line costs nothing because the product is negligible).</param>
/// <param name="GramsPerUnit">
/// Grams for one unit when it converts, or null. For lines without an amount: the grams of one whole line (the product's
/// default amount per line). For <c>portionPerServing</c> (a product bought whole, in pieces or without an amount): the
/// grams of one serving.
/// </param>
/// <param name="Path">The rule used (<c>mass</c>, <c>unitWeight</c>, <c>spoonPortion</c>, <c>profileDensity</c>, ..., <c>defaultAmount</c>, <c>portionPerServing</c>), or null. <c>fryingOilPerServing</c> never appears here (it needs a recipe line's note and servings).</param>
/// <param name="Quality">
/// How trustworthy the conversion is (<c>exact</c>, <c>source</c>, <c>admin</c> allow status High; <c>suggested</c>,
/// <c>default</c> and <c>assumed</c> = "assumed amount" from the default amount per line don't), or null.
/// </param>
/// <param name="Failure">Why it does not convert (<c>noAmount</c>, <c>noDensity</c>, <c>noUnitWeight</c>), or null.</param>
/// <param name="CostsNothing">The product is negligible: a line that does not convert counts as 0 and costs nothing.</param>
public sealed record NutritionConversionDto(
    bool Converts,
    decimal? GramsPerUnit,
    ConversionPath? Path,
    ConversionQuality? Quality,
    ConversionFailure? Failure,
    bool CostsNothing);

/// <summary>The product's recipe lines with one unit, and how that unit converts.</summary>
/// <param name="Unit">The unit.</param>
/// <param name="HasAmount">The lines carry an amount (false: "to taste", "some").</param>
/// <param name="IsOptional">Optional lines (never counted).</param>
/// <param name="LineCount">How many lines.</param>
/// <param name="Conversion">How the unit converts now.</param>
public sealed record NutritionUnitUsageDto(Unit Unit, bool HasAmount, bool IsOptional, int LineCount, NutritionConversionDto Conversion);

/// <summary>A line of the product in an example recipe.</summary>
public sealed record NutritionRecipeLineDto(int Position, QuantityDto Quantity, bool IsOptional);

/// <summary>An example recipe that uses the product (chosen to cover its most frequent units first).</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Title">Its title in the requested language (or its source language).</param>
/// <param name="BaseServings">Its base servings.</param>
/// <param name="Lines">The product's lines in it.</param>
public sealed record NutritionRecipeUseDto(Guid RecipeId, string Slug, string Title, int BaseServings, IReadOnlyList<NutritionRecipeLineDto> Lines);

/// <summary>Everything the reviewer needs for one product.</summary>
/// <param name="Product">The product's row.</param>
/// <param name="ReviewedTypicalPack">The product's reviewed retail pack (used for packet/can/jar/bottle when it is a mass), or null.</param>
/// <param name="Food">The mapped food in full (values and portions), or null.</param>
/// <param name="UnitWeights">Every unit weight of the product.</param>
/// <param name="Candidates">Up to 8 deterministic candidate foods, best first.</param>
/// <param name="Units">Every unit the product is used with, most lines first, with its conversion now.</param>
/// <param name="Recipes">Up to 10 example recipes.</param>
public sealed record NutritionProductDetailResponse(
    NutritionReviewRowDto Product,
    QuantityDto? ReviewedTypicalPack,
    NutritionFoodDetailDto? Food,
    IReadOnlyList<NutritionUnitWeightDto> UnitWeights,
    IReadOnlyList<NutritionCandidateDto> Candidates,
    IReadOnlyList<NutritionUnitUsageDto> Units,
    IReadOnlyList<NutritionRecipeUseDto> Recipes);

// ---------------------------------------------------------------- Food search and sources

/// <summary>The input of <c>GET /api/v1/admin/nutrition/foods</c> (reference food search).</summary>
/// <param name="Q">2–100 characters of plain text (required).</param>
/// <param name="Source">Only this source code, or null.</param>
/// <param name="Lang">Only names in this language, or null.</param>
/// <param name="IncludeUnusable">Also retired, energy-flagged and energy-less foods (default false).</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..50 (default 20).</param>
public sealed record NutritionFoodSearchQuery(string? Q, string? Source, Language? Lang, bool? IncludeUnusable, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MinSearchLength = 2;
    public const int MaxSearchLength = 100;
}

/// <summary>Rules for <see cref="NutritionFoodSearchQuery"/>.</summary>
public sealed class NutritionFoodSearchQueryValidator : AbstractValidator<NutritionFoodSearchQuery>
{
    public NutritionFoodSearchQueryValidator()
    {
        RuleFor(q => q.Q).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(q => q!.Trim().Length is >= NutritionFoodSearchQuery.MinSearchLength and <= NutritionFoodSearchQuery.MaxSearchLength)
            .WithMessage($"'q' must be {NutritionFoodSearchQuery.MinSearchLength}–{NutritionFoodSearchQuery.MaxSearchLength} characters.")
            .PlainTextLine();
        RuleFor(q => q.Source).SourceCode().When(q => q.Source is not null);
        RuleFor(q => q.Lang).IsInEnum().When(q => q.Lang is not null);
        RuleFor(q => q.Page).InclusiveBetween(1, 10_000).When(q => q.Page is not null);
        RuleFor(q => q.PageSize).InclusiveBetween(1, NutritionFoodSearchQuery.MaxPageSize).When(q => q.PageSize is not null);
    }
}

/// <summary>A food that matched the search.</summary>
/// <param name="Food">The food.</param>
/// <param name="MatchedName">The name that matched.</param>
/// <param name="MatchedLang">That name's language.</param>
public sealed record NutritionFoodHitDto(NutritionFoodSummaryDto Food, string MatchedName, Language MatchedLang);

/// <summary>A page of reference food search hits (exact names first, then prefixes, then the rest).</summary>
public sealed record NutritionFoodSearchResponse(
    IReadOnlyList<NutritionFoodHitDto> Items,
    string Q,
    string? Source,
    Language? Lang,
    bool IncludeUnusable,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>A reference data source.</summary>
/// <param name="Code">Stable code (the <c>source</c> filter value).</param>
/// <param name="Name">Display name.</param>
/// <param name="Licence">Licence, or null.</param>
/// <param name="AttributionText">The required credit.</param>
/// <param name="Url">Home page, or null.</param>
/// <param name="ReleaseLabel">The imported release, or null.</param>
/// <param name="FoodCount">Foods imported from it.</param>
public sealed record NutritionSourceDto(string Code, string Name, string? Licence, string AttributionText, string? Url, string? ReleaseLabel, int FoodCount);

/// <summary>Every reference data source.</summary>
public sealed record NutritionSourcesResponse(IReadOnlyList<NutritionSourceDto> Items);

// ---------------------------------------------------------------- Single-product actions

/// <summary>A single-product action that carries only the version (confirm, no match, reset).</summary>
/// <param name="ProductId">The product (route).</param>
/// <param name="RowVersion">The version the reviewer saw (body), or null for "no profile yet".</param>
public sealed record NutritionReviewCommand(Guid ProductId, string? RowVersion);

/// <summary>Rules for <see cref="NutritionReviewCommand"/>.</summary>
public sealed class NutritionReviewCommandValidator : AbstractValidator<NutritionReviewCommand>
{
    public NutritionReviewCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.RowVersion).ProfileRowVersion();
    }
}

/// <summary>Map the product to another reference food (stored as Confirmed, method Admin).</summary>
/// <param name="RowVersion">The <c>rowVersion</c> as last read; null when the product had no profile.</param>
/// <param name="FoodId">The food (see <c>GET /admin/nutrition/foods</c> or the candidates).</param>
public sealed record ChangeNutritionFoodRequest(string? RowVersion, Guid FoodId);

/// <summary>The route's product and the body.</summary>
public sealed record ChangeNutritionFoodCommand(Guid ProductId, ChangeNutritionFoodRequest Body);

/// <summary>Rules for <see cref="ChangeNutritionFoodCommand"/>.</summary>
public sealed class ChangeNutritionFoodCommandValidator : AbstractValidator<ChangeNutritionFoodCommand>
{
    public ChangeNutritionFoodCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.RowVersion).ProfileRowVersion().OverridePropertyName("rowVersion").When(c => c.Body is not null);
        RuleFor(c => c.Body.FoodId).NotEmpty().OverridePropertyName("foodId").When(c => c.Body is not null);
    }
}

/// <summary>Mark or unmark the product as negligible.</summary>
/// <param name="RowVersion">The <c>rowVersion</c> as last read; null when the product had no profile.</param>
/// <param name="IsNegligible">True: a line without an amount costs nothing (salt, pepper, dried spices, water...).</param>
public sealed record SetNutritionNegligibleRequest(
    string? RowVersion,
    [property: System.Text.Json.Serialization.JsonRequired] bool IsNegligible);

/// <summary>The route's product and the body.</summary>
public sealed record SetNutritionNegligibleCommand(Guid ProductId, SetNutritionNegligibleRequest Body);

/// <summary>Rules for <see cref="SetNutritionNegligibleCommand"/>.</summary>
public sealed class SetNutritionNegligibleCommandValidator : AbstractValidator<SetNutritionNegligibleCommand>
{
    public SetNutritionNegligibleCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.RowVersion).ProfileRowVersion().OverridePropertyName("rowVersion").When(c => c.Body is not null);
    }
}

/// <summary>Set, confirm or remove the product's density.</summary>
/// <param name="RowVersion">The <c>rowVersion</c> as last read; null when the product had no profile.</param>
/// <param name="DensityGPerMl">
/// Grams per millilitre (0.05–3), stored with source <c>admin</c>; send the current value to confirm it. Null removes the
/// density (volume lines then use the food's own volume portions, if any).
/// </param>
public sealed record SetNutritionDensityRequest(string? RowVersion, decimal? DensityGPerMl)
{
    public const decimal MinDensity = 0.05m;
    public const decimal MaxDensity = 3m;
}

/// <summary>The route's product and the body.</summary>
public sealed record SetNutritionDensityCommand(Guid ProductId, SetNutritionDensityRequest Body);

/// <summary>Rules for <see cref="SetNutritionDensityCommand"/>.</summary>
public sealed class SetNutritionDensityCommandValidator : AbstractValidator<SetNutritionDensityCommand>
{
    public SetNutritionDensityCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.RowVersion).ProfileRowVersion().OverridePropertyName("rowVersion").When(c => c.Body is not null);
        RuleFor(c => c.Body.DensityGPerMl!.Value)
            .InclusiveBetween(SetNutritionDensityRequest.MinDensity, SetNutritionDensityRequest.MaxDensity)
            .Must(NutritionReviewValidation.FitsFourDecimals).WithMessage("'densityGPerMl' can have at most 4 decimals.")
            .OverridePropertyName("densityGPerMl")
            .When(c => c.Body?.DensityGPerMl is not null);
    }
}

/// <summary>Set, confirm or remove the product's default amount per recipe line without an amount.</summary>
/// <param name="RowVersion">The <c>rowVersion</c> as last read; null when the product had no profile.</param>
/// <param name="DefaultAmountGrams">
/// Grams (0.1–1,000, at most 2 decimals) assumed for one recipe line of the product that has no amount ("to taste",
/// unspecified), for the whole recipe at its base servings (not per serving): for example 25 for sunflower oil, 15 for
/// butter. Send the current value to confirm it. Null removes it (such lines are then left out again, unless the product
/// is negligible).
/// </param>
public sealed record SetNutritionDefaultAmountRequest(string? RowVersion, decimal? DefaultAmountGrams)
{
    public const decimal MinGrams = 0.1m;
    public const decimal MaxGrams = 1000m;
}

/// <summary>The route's product and the body.</summary>
public sealed record SetNutritionDefaultAmountCommand(Guid ProductId, SetNutritionDefaultAmountRequest Body);

/// <summary>Rules for <see cref="SetNutritionDefaultAmountCommand"/>.</summary>
public sealed class SetNutritionDefaultAmountCommandValidator : AbstractValidator<SetNutritionDefaultAmountCommand>
{
    public SetNutritionDefaultAmountCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.RowVersion).ProfileRowVersion().OverridePropertyName("rowVersion").When(c => c.Body is not null);
        RuleFor(c => c.Body.DefaultAmountGrams!.Value)
            .DefaultAmountGrams()
            .OverridePropertyName("defaultAmountGrams")
            .When(c => c.Body?.DefaultAmountGrams is not null);
    }
}

/// <summary>Set or clear the product's yield group (final-weight plan section 2.6).</summary>
/// <param name="YieldGroup">
/// The product's food group for the cooking yield factor (<c>noChange</c>, <c>cookingLiquid</c>, <c>redMeat</c>,
/// <c>poultry</c>, ... <c>fruit</c>), stored as an Admin label with high confidence. Null (or absent) clears the label, so
/// the rules may fill it again later. No <c>rowVersion</c>: a label is last-writer-wins, and the answer carries the
/// product's new <c>rowVersion</c> for the next review action.
/// </param>
public sealed record SetNutritionYieldGroupRequest(YieldGroup? YieldGroup);

/// <summary>The route's product and the body.</summary>
public sealed record SetNutritionYieldGroupCommand(Guid ProductId, SetNutritionYieldGroupRequest Body);

/// <summary>Rules for <see cref="SetNutritionYieldGroupCommand"/>.</summary>
public sealed class SetNutritionYieldGroupCommandValidator : AbstractValidator<SetNutritionYieldGroupCommand>
{
    public SetNutritionYieldGroupCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.YieldGroup)
            .IsInEnum()
            .OverridePropertyName("yieldGroup")
            .When(c => c.Body?.YieldGroup is not null);
    }
}

/// <summary>Add, edit or confirm the product's weight for one unit.</summary>
/// <param name="RowVersion">The <c>rowVersion</c> as last read; null when the product had no profile.</param>
/// <param name="GramsPerUnit">
/// Grams per one unit (0.01–20,000), stored as <c>admin</c> + <c>confirmed</c>. Null confirms the stored weight as it is
/// (source kept); 404 when the unit has none.
/// </param>
public sealed record SaveNutritionUnitWeightRequest(string? RowVersion, decimal? GramsPerUnit)
{
    public const decimal MinGrams = 0.01m;
    public const decimal MaxGrams = 20_000m;
}

/// <summary>The route's product and unit, and the body.</summary>
public sealed record SaveNutritionUnitWeightCommand(Guid ProductId, Unit Unit, SaveNutritionUnitWeightRequest Body);

/// <summary>Rules for <see cref="SaveNutritionUnitWeightCommand"/>.</summary>
public sealed class SaveNutritionUnitWeightCommandValidator : AbstractValidator<SaveNutritionUnitWeightCommand>
{
    public SaveNutritionUnitWeightCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Unit).WeighableUnit();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.RowVersion).ProfileRowVersion().OverridePropertyName("rowVersion").When(c => c.Body is not null);
        RuleFor(c => c.Body.GramsPerUnit!.Value)
            .InclusiveBetween(SaveNutritionUnitWeightRequest.MinGrams, SaveNutritionUnitWeightRequest.MaxGrams)
            .Must(NutritionReviewValidation.FitsThreeDecimals).WithMessage("'gramsPerUnit' can have at most 3 decimals.")
            .OverridePropertyName("gramsPerUnit")
            .When(c => c.Body?.GramsPerUnit is not null);
    }
}

/// <summary>Delete the product's weight for one unit.</summary>
/// <param name="ProductId">The product (route).</param>
/// <param name="Unit">The unit (route).</param>
/// <param name="RowVersion">The <c>rowVersion</c> as last read (query).</param>
public sealed record DeleteNutritionUnitWeightCommand(Guid ProductId, Unit Unit, string? RowVersion);

/// <summary>Rules for <see cref="DeleteNutritionUnitWeightCommand"/>.</summary>
public sealed class DeleteNutritionUnitWeightCommandValidator : AbstractValidator<DeleteNutritionUnitWeightCommand>
{
    public DeleteNutritionUnitWeightCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Unit).WeighableUnit();
        RuleFor(c => c.RowVersion).ProfileRowVersion();
    }
}

// ---------------------------------------------------------------- Bulk confirm

/// <summary>One product of a bulk confirmation.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="RowVersion">Its <c>rowVersion</c> as shown in the queue (null when it had no profile).</param>
public sealed record ConfirmNutritionBulkItem(Guid ProductId, string? RowVersion);

/// <summary>Confirm a selection of machine-suggested matches at once (<c>POST /api/v1/admin/nutrition/products/confirm</c>).</summary>
/// <param name="Items">1..100 products, each at most once.</param>
public sealed record ConfirmNutritionBulkRequest(
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<ConfirmNutritionBulkItem>? Items)
{
    /// <summary>The reviewer cap per request (the queue's largest page).</summary>
    public const int MaxItems = NutritionReviewQueueQuery.MaxPageSize;
}

/// <summary>Rules for <see cref="ConfirmNutritionBulkRequest"/>: 1..100 items, no product twice, valid versions.</summary>
public sealed class ConfirmNutritionBulkRequestValidator : AbstractValidator<ConfirmNutritionBulkRequest>
{
    public ConfirmNutritionBulkRequestValidator()
    {
        RuleFor(r => r.Items).NotNull().WithMessage("'items' is required.");
        RuleFor(r => r.Items!.Count).InclusiveBetween(1, ConfirmNutritionBulkRequest.MaxItems)
            .OverridePropertyName("items")
            .When(r => r.Items is not null);
        RuleFor(r => r.Items)
            .Must(items => DuplicateIds(items!).Count == 0)
            .WithMessage(r => $"Products listed more than once: {string.Join(", ", DuplicateIds(r.Items!))}.")
            .OverridePropertyName("items")
            .When(WithinSize);
        RuleForEach(r => r.Items)
            .NotNull()
            .ChildRules(item =>
            {
                item.RuleFor(i => i.ProductId).NotEmpty();
                item.RuleFor(i => i.RowVersion).ProfileRowVersion();
            })
            .When(WithinSize);
    }

    private static bool WithinSize(ConfirmNutritionBulkRequest r) =>
        r.Items is not null && r.Items.Count is >= 1 and <= ConfirmNutritionBulkRequest.MaxItems;

    internal static List<Guid> DuplicateIds(IReadOnlyList<ConfirmNutritionBulkItem?> items) =>
        [.. items
            .Where(i => i is not null && i.ProductId != Guid.Empty)
            .GroupBy(i => i!.ProductId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)];
}

/// <summary>Why a product of a bulk confirmation was skipped.</summary>
public enum NutritionBulkSkipReason
{
    /// <summary>No machine suggestion to confirm (no profile, or unmatched).</summary>
    NotSuggested = 0,

    /// <summary>Already reviewed (confirmed, or a reviewed no-match).</summary>
    AlreadyReviewed = 1,

    /// <summary>The suggested food is retired, energy-flagged or has no energy: choose another food.</summary>
    FoodUnusable = 2,

    /// <summary>The product changed since it was read (stale <c>rowVersion</c>): reload.</summary>
    Conflict = 3,
}

/// <summary>A skipped product of a bulk confirmation.</summary>
public sealed record NutritionBulkSkippedDto(Guid ProductId, NutritionBulkSkipReason Reason);

/// <summary>A confirmed product of a bulk confirmation, with its new version.</summary>
public sealed record NutritionBulkConfirmedDto(Guid ProductId, string RowVersion, NutritionMatchStatus Status);

/// <summary>The outcome of a bulk confirmation.</summary>
/// <param name="Confirmed">The confirmed products, in request order.</param>
/// <param name="NotFound">Unknown product ids (skipped, not an error), in request order.</param>
/// <param name="Skipped">Products that were not confirmed, with the reason, in request order.</param>
/// <param name="RecipesMarkedStale">Recipes marked for recalculation, or null when marking failed.</param>
public sealed record ConfirmNutritionBulkResponse(
    IReadOnlyList<NutritionBulkConfirmedDto> Confirmed,
    IReadOnlyList<Guid> NotFound,
    IReadOnlyList<NutritionBulkSkippedDto> Skipped,
    int? RecipesMarkedStale);

// ---------------------------------------------------------------- Confirm all (by filter)

/// <summary>Which products a "confirm all" acts on (always intersected with the queue filters).</summary>
public enum NutritionConfirmAllScope
{
    /// <summary>Only machine-suggested foods (<c>MatchStatus = Suggested</c>).</summary>
    Suggested = 0,

    /// <summary>Suggested foods and unreviewed no-matches (an AI "none" pick): the two cases a bulk confirmation handles.</summary>
    All = 1,
}

/// <summary>
/// Confirm every product that matches the queue filters and the scope, across all pages
/// (<c>POST /api/v1/admin/nutrition/products/confirm-all</c>). The filters are those of
/// <c>GET /api/v1/admin/nutrition/products</c>, with the same rules.
/// </summary>
/// <param name="Scope">Required: <c>suggested</c> or <c>all</c> (suggested + unreviewed no-match).</param>
/// <param name="Status">Queue status filter (default <c>all</c>).</param>
/// <param name="Method">Match method filter (default <c>any</c>).</param>
/// <param name="Confidence">AI confidence filter (default <c>any</c>).</param>
/// <param name="Source">The mapped food's source code, or null.</param>
/// <param name="HasDensity">Only products with (true) or without (false) a density, or null.</param>
/// <param name="NeedsUnitWeight">Only products that need (true) or don't need (false) a unit weight, or null.</param>
/// <param name="Q">Name (any language) or external-id search, 1–100 characters of plain text, or null.</param>
/// <param name="DryRun">True: only count (nothing written or audited). Default false.</param>
/// <param name="Limit">How many products this call processes, 1–500 (default 200). Repeat while <c>remaining</c> &gt; 0.</param>
public sealed record ConfirmNutritionAllRequest(
    [property: System.Text.Json.Serialization.JsonRequired] NutritionConfirmAllScope? Scope,
    NutritionReviewStatusFilter? Status = null,
    NutritionMethodFilter? Method = null,
    NutritionConfidenceFilter? Confidence = null,
    string? Source = null,
    bool? HasDensity = null,
    bool? NeedsUnitWeight = null,
    string? Q = null,
    bool? DryRun = null,
    int? Limit = null)
{
    public const int DefaultLimit = 200;
    public const int MaxLimit = 500;
}

/// <summary>Rules for <see cref="ConfirmNutritionAllRequest"/>: a scope, the queue filters' rules, <c>limit</c> 1..500.</summary>
public sealed class ConfirmNutritionAllRequestValidator : AbstractValidator<ConfirmNutritionAllRequest>
{
    public ConfirmNutritionAllRequestValidator()
    {
        RuleFor(r => r.Scope).NotNull().WithMessage("'scope' is required.").IsInEnum();
        RuleFor(r => r.Status).IsInEnum().When(r => r.Status is not null);
        RuleFor(r => r.Method).IsInEnum().When(r => r.Method is not null);
        RuleFor(r => r.Confidence).IsInEnum().When(r => r.Confidence is not null);
        RuleFor(r => (string?)r.Source!.Trim()).SourceCode()
            .OverridePropertyName("source")
            .When(r => !string.IsNullOrWhiteSpace(r.Source));
        RuleFor(r => r.Q).Cascade(CascadeMode.Stop)
            .Must(q => q!.Trim().Length <= NutritionReviewQueueQuery.MaxSearchLength)
            .WithMessage($"'q' must be at most {NutritionReviewQueueQuery.MaxSearchLength} characters.")
            .PlainTextLine()
            .When(r => !string.IsNullOrWhiteSpace(r.Q));
        RuleFor(r => r.Limit).InclusiveBetween(1, ConfirmNutritionAllRequest.MaxLimit).When(r => r.Limit is not null);
    }
}

/// <summary>Products of a "confirm all" call that were not confirmed, counted by reason.</summary>
/// <param name="NotSuggested">The product no longer had a suggestion (changed since it was selected).</param>
/// <param name="AlreadyReviewed">Reviewed in the meantime (confirmed, or a reviewed no-match).</param>
/// <param name="FoodUnusable">The suggested food became retired, energy-flagged or energy-less in the meantime.</param>
/// <param name="Conflict">The product changed between selection and confirmation; a later call retries it.</param>
public sealed record NutritionBulkSkipCountsDto(int NotSuggested, int AlreadyReviewed, int FoodUnusable, int Conflict)
{
    /// <summary>Nothing skipped.</summary>
    public static NutritionBulkSkipCountsDto None { get; } = new(0, 0, 0, 0);
}

/// <summary>The outcome of one "confirm all" call.</summary>
/// <param name="Scope">The applied scope.</param>
/// <param name="DryRun">True when nothing was written.</param>
/// <param name="Matched">
/// Products that matched the filters and the scope and could be confirmed, before this call (a suggestion with a usable
/// food, or an unreviewed no-match with scope <c>all</c>).
/// </param>
/// <param name="LowConfidence">Of <paramref name="Matched"/>: AI picks marked low confidence (review them with care).</param>
/// <param name="UnusableFood">
/// Products that matched the filters and the scope but whose suggested food is retired, energy-flagged or energy-less:
/// never confirmed in bulk (choose another food), not in <paramref name="Matched"/> nor <paramref name="Remaining"/>.
/// </param>
/// <param name="Confirmed">Products confirmed by this call (0 on a dry run).</param>
/// <param name="Skipped">Products this call tried but did not confirm, by reason.</param>
/// <param name="NotFound">Products deleted between selection and confirmation.</param>
/// <param name="RecipesMarkedStale">Recipes marked for recalculation, or null when marking failed.</param>
/// <param name="Remaining">
/// Confirmable products still matching after this call (equals <paramref name="Matched"/> on a dry run). Call again while
/// it is above 0 and the last call confirmed something.
/// </param>
public sealed record ConfirmNutritionAllResponse(
    NutritionConfirmAllScope Scope,
    bool DryRun,
    int Matched,
    int LowConfidence,
    int UnusableFood,
    int Confirmed,
    NutritionBulkSkipCountsDto Skipped,
    int NotFound,
    int? RecipesMarkedStale,
    int Remaining);

// ---------------------------------------------------------------- Preview

/// <summary>A weight to try for one unit in a preview.</summary>
public sealed record PreviewUnitWeightDto(Unit Unit, decimal GramsPerUnit);

/// <summary>
/// A change to try on the product (nothing is stored). Every field is optional; at most one of <c>foodId</c>,
/// <c>noMatch</c> and <c>confirm</c>.
/// </summary>
/// <param name="FoodId">Try this food as a Confirmed match.</param>
/// <param name="NoMatch">Try "no matching food".</param>
/// <param name="Confirm">Try confirming the current suggestion.</param>
/// <param name="IsNegligible">Try negligible on/off; null leaves it.</param>
/// <param name="DensityGPerMl">Try this density (admin); null leaves it.</param>
/// <param name="UnitWeights">Try these unit weights (admin, confirmed), at most 20, each unit once.</param>
/// <param name="DefaultAmountGrams">
/// Try this default amount per recipe line without an amount (0.1–1,000 g, at most 2 decimals); null leaves it.
/// </param>
public sealed record PreviewNutritionRequest(
    Guid? FoodId,
    bool? NoMatch,
    bool? Confirm,
    bool? IsNegligible,
    decimal? DensityGPerMl,
    IReadOnlyList<PreviewUnitWeightDto>? UnitWeights,
    decimal? DefaultAmountGrams = null)
{
    public const int MaxUnitWeights = 20;
}

/// <summary>The route's product, the language of the titles and the change to try.</summary>
public sealed record PreviewNutritionCommand(Guid ProductId, Language Lang, PreviewNutritionRequest Body);

/// <summary>Rules for <see cref="PreviewNutritionCommand"/>.</summary>
public sealed class PreviewNutritionCommandValidator : AbstractValidator<PreviewNutritionCommand>
{
    public PreviewNutritionCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Lang).IsInEnum();
        RuleFor(c => c.Body).NotNull();
        When(c => c.Body is not null, () =>
        {
            // NotEmpty on a Guid? lets Guid.Empty through (only null is "empty"): compare explicitly.
            RuleFor(c => c.Body.FoodId).NotEqual(Guid.Empty).OverridePropertyName("foodId").When(c => c.Body.FoodId is not null);
            RuleFor(c => c.Body)
                .Must(b => (b.FoodId is not null ? 1 : 0) + (b.NoMatch == true ? 1 : 0) + (b.Confirm == true ? 1 : 0) <= 1)
                .WithMessage("Send at most one of 'foodId', 'noMatch' and 'confirm'.")
                .OverridePropertyName("foodId");
            RuleFor(c => c.Body.DensityGPerMl!.Value)
                .InclusiveBetween(SetNutritionDensityRequest.MinDensity, SetNutritionDensityRequest.MaxDensity)
                .OverridePropertyName("densityGPerMl")
                .When(c => c.Body.DensityGPerMl is not null);
            RuleFor(c => c.Body.DefaultAmountGrams!.Value)
                .DefaultAmountGrams()
                .OverridePropertyName("defaultAmountGrams")
                .When(c => c.Body.DefaultAmountGrams is not null);
            RuleFor(c => c.Body.UnitWeights!.Count)
                .LessThanOrEqualTo(PreviewNutritionRequest.MaxUnitWeights)
                .OverridePropertyName("unitWeights")
                .When(c => c.Body.UnitWeights is not null);
            RuleFor(c => c.Body.UnitWeights)
                .Must(w => w!.Where(x => x is not null).Select(x => x.Unit).Distinct().Count() == w!.Count(x => x is not null))
                .WithMessage("Each unit at most once.")
                .OverridePropertyName("unitWeights")
                .When(c => c.Body.UnitWeights is not null);
            RuleForEach(c => c.Body.UnitWeights).NotNull().ChildRules(w =>
            {
                w.RuleFor(x => x.Unit).WeighableUnit();
                w.RuleFor(x => x.GramsPerUnit).InclusiveBetween(SaveNutritionUnitWeightRequest.MinGrams, SaveNutritionUnitWeightRequest.MaxGrams);
            }).OverridePropertyName("unitWeights")
                .When(c => c.Body.UnitWeights is not null && c.Body.UnitWeights.Count <= PreviewNutritionRequest.MaxUnitWeights);
        });
    }
}

/// <summary>One side (before or after) of a recipe's preview.</summary>
/// <param name="Status">High / medium / low / unavailable.</param>
/// <param name="NeedsReview">A plausibility rule fired: the values would go to the admin queue instead of being shown.</param>
/// <param name="Plausibility">The plausibility rules that fired.</param>
/// <param name="PerServing">Per-serving values (1 decimal), or null when unavailable.</param>
/// <param name="LinesTotal">Required lines.</param>
/// <param name="LinesCalculated">Required lines calculated or negligible.</param>
public sealed record NutritionPreviewResultDto(
    NutritionStatus Status,
    bool NeedsReview,
    IReadOnlyList<PlausibilityRule> Plausibility,
    NutritionValuesDto? PerServing,
    int LinesTotal,
    int LinesCalculated);

/// <summary>One side of a product line's preview.</summary>
/// <param name="Outcome">Calculated, negligible, excluded or optional.</param>
/// <param name="Reason">Why it is excluded, or null.</param>
/// <param name="Grams">The line's grams when it converted, or null.</param>
/// <param name="Path">The conversion rule (<c>defaultAmount</c> for a line without an amount that used the default amount per line; <c>fryingOilPerServing</c> for frying fat counted per serving; <c>portionPerServing</c> for a whole product counted per serving), or null.</param>
/// <param name="Quality">The conversion quality (<c>assumed</c>: an assumed amount, from the default amount per line or a per-serving rule), or null.</param>
/// <param name="EnergyKcal">The line's energy when calculated (1 decimal), or null.</param>
public sealed record NutritionPreviewLineResultDto(
    NutritionLineOutcome Outcome,
    NutritionExclusionReason? Reason,
    decimal? Grams,
    ConversionPath? Path,
    ConversionQuality? Quality,
    decimal? EnergyKcal);

/// <summary>A line of the reviewed product in a preview recipe, before and after the change.</summary>
public sealed record NutritionPreviewLineDto(
    int Position,
    QuantityDto Quantity,
    bool IsOptional,
    NutritionPreviewLineResultDto Before,
    NutritionPreviewLineResultDto After);

/// <summary>One recipe of a preview.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Title">Its title.</param>
/// <param name="BaseServings">Its base servings.</param>
/// <param name="Before">With the data stored now.</param>
/// <param name="After">With the change applied.</param>
/// <param name="Lines">The reviewed product's lines in it.</param>
public sealed record NutritionPreviewRecipeDto(
    Guid RecipeId,
    string Slug,
    string Title,
    int BaseServings,
    NutritionPreviewResultDto Before,
    NutritionPreviewResultDto After,
    IReadOnlyList<NutritionPreviewLineDto> Lines);

/// <summary>The effect of a change on up to 5 recipes that use the product. Nothing was stored.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="CalcVersion">The calculator version used.</param>
/// <param name="Recipes">The recipes.</param>
public sealed record NutritionPreviewResponse(Guid ProductId, int CalcVersion, IReadOnlyList<NutritionPreviewRecipeDto> Recipes);

// ---------------------------------------------------------------- Progress stats

/// <summary>The input of <c>GET /api/v1/admin/nutrition/stats</c>.</summary>
/// <param name="Top">How many of the most-used products to assess (1–5,000, default 1,000: the N2 gate).</param>
public sealed record NutritionReviewStatsQuery(int? Top)
{
    public const int DefaultTop = 1000;
    public const int MaxTop = 5000;
}

/// <summary>Rules for <see cref="NutritionReviewStatsQuery"/>.</summary>
public sealed class NutritionReviewStatsQueryValidator : AbstractValidator<NutritionReviewStatsQuery>
{
    public NutritionReviewStatsQueryValidator()
    {
        RuleFor(q => q.Top).InclusiveBetween(1, NutritionReviewStatsQuery.MaxTop).When(q => q.Top is not null);
    }
}

/// <summary>The N2 gate (nutrition plan section 13): enough top products done, and their lines convertible.</summary>
/// <param name="RequiredDone">Products that must be done (1,000).</param>
/// <param name="RequiredConvertibleShare">The share of their required lines that must convert (0.95).</param>
/// <param name="DoneMet">At least <paramref name="RequiredDone"/> of the assessed products are done.</param>
/// <param name="ConvertibleMet">The assessed products' convertible share is at least <paramref name="RequiredConvertibleShare"/>.</param>
/// <param name="Met">Both.</param>
public sealed record NutritionGateDto(int RequiredDone, decimal RequiredConvertibleShare, bool DoneMet, bool ConvertibleMet, bool Met);

/// <summary>Review progress over the most-used products.</summary>
/// <param name="Top">The requested number of products.</param>
/// <param name="Products">Products assessed (at most <paramref name="Top"/>; fewer when fewer products are used).</param>
/// <param name="ProductsWithLines">Products used in any recipe (all of them).</param>
/// <param name="TotalLines">Ingredient lines over all products.</param>
/// <param name="ProductLines">Lines of the assessed products (optional included).</param>
/// <param name="LineShare">Their share of all lines (0..1, 4 decimals).</param>
/// <param name="Confirmed">Assessed products with a confirmed food.</param>
/// <param name="NoMatch">Assessed products reviewed as having no matching food.</param>
/// <param name="Negligible">Assessed products marked negligible.</param>
/// <param name="Done">Assessed products that are done (confirmed, reviewed no-match or negligible; each counted once).</param>
/// <param name="Suggested">Assessed products with a machine-suggested food (not confirmed).</param>
/// <param name="NoMatchSuggested">Assessed products with an unreviewed "no match" (an AI pick).</param>
/// <param name="Unmatched">Assessed products without a match (no profile, or unmatched).</param>
/// <param name="RequiredLines">Non-optional lines of the assessed products.</param>
/// <param name="ConvertibleLines">
/// Of those, lines that convert to grams with the stored data (lines without an amount through the product's default
/// amount per line included), or cost nothing (negligible product).
/// </param>
/// <param name="ConvertibleShare">ConvertibleLines ÷ RequiredLines (0..1, 4 decimals; 0 when there are none).</param>
/// <param name="NoAmountLines">Required lines without an amount on a product that is neither negligible nor has a default amount per line.</param>/// <param name="NoDensityLines">Required volume lines without a density.</param>
/// <param name="NoUnitWeightLines">Required countable lines without a unit weight.</param>
/// <param name="OptionalLines">Optional lines of the assessed products (never counted).</param>
/// <param name="Gate">The N2 gate assessed on these products.</param>
public sealed record NutritionReviewStatsResponse(
    int Top,
    int Products,
    int ProductsWithLines,
    int TotalLines,
    int ProductLines,
    decimal LineShare,
    int Confirmed,
    int NoMatch,
    int Negligible,
    int Done,
    int Suggested,
    int NoMatchSuggested,
    int Unmatched,
    int RequiredLines,
    int ConvertibleLines,
    decimal ConvertibleShare,
    int NoAmountLines,
    int NoDensityLines,
    int NoUnitWeightLines,
    int OptionalLines,
    NutritionGateDto Gate);

// ---------------------------------------------------------------- Validation helpers

/// <summary>Shared rules of the nutrition review inputs.</summary>
internal static class NutritionReviewValidation
{
    private const int MaxSourceCodeLength = 32;

    /// <summary>A <c>rowVersion</c>: null (no profile yet) or a base64 value of 1–16 bytes.</summary>
    public static IRuleBuilderOptions<T, string?> ProfileRowVersion<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(value => value is null || NutritionRowVersion.TryDecode(value, out _))
            .WithMessage("'rowVersion' must be the value read with the product (or null when it had no profile).");

    /// <summary>A source code: 1–32 lower-case letters, digits and hyphens.</summary>
    public static IRuleBuilderOptions<T, string?> SourceCode<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(value => value is { Length: > 0 and <= MaxSourceCodeLength } && value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            .WithMessage("'source' must be a source code such as 'fineli', 'ncpha' or 'usda-sr'.");

    /// <summary>A unit that can carry a product weight (volume, countable or pinch).</summary>
    public static IRuleBuilderOptions<T, Unit> WeighableUnit<T>(this IRuleBuilder<T, Unit> rule) =>
        rule.IsInEnum().Must(NutritionReviewRules.AcceptsUnitWeight)
            .WithMessage("Mass units (g, kg) and units without an amount cannot carry a unit weight.");

    /// <summary>The value fits <c>decimal(9,3)</c>'s scale.</summary>
    public static bool FitsThreeDecimals(decimal value) => decimal.Round(value, 3) == value;

    /// <summary>The value fits <c>decimal(9,4)</c>'s scale (the density column).</summary>
    public static bool FitsFourDecimals(decimal value) => decimal.Round(value, 4) == value;

    /// <summary>The value fits a scale of 2 (the default-amount column).</summary>
    public static bool FitsTwoDecimals(decimal value) => decimal.Round(value, 2) == value;

    /// <summary>A default amount per line: 0.1–1,000 g with at most 2 decimals.</summary>
    public static IRuleBuilderOptions<T, decimal> DefaultAmountGrams<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.InclusiveBetween(SetNutritionDefaultAmountRequest.MinGrams, SetNutritionDefaultAmountRequest.MaxGrams)
            .Must(FitsTwoDecimals).WithMessage("'defaultAmountGrams' can have at most 2 decimals.");
}
