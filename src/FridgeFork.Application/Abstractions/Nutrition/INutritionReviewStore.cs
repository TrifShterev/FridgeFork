using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Abstractions.Nutrition;

/// <summary>
/// The admin nutrition review of catalogue products (nutrition plan sections 6, 7.2 and 9: <c>/admin/nutrition</c>):
/// <c>ProductNutritionProfiles</c> and <c>ProductUnitWeights</c>, read with the mapped <c>FoodNutrition</c> and the
/// product's recipe usage. Implemented by domain-data (<c>Infrastructure/Persistence/Stores</c>), registered <b>scoped</b>
/// by <c>AddPersistence()</c>. Never EF types; reads are <c>AsNoTracking</c> and parameterized.
/// <para>
/// <b>Usage</b> everywhere in this port = the number of <c>RecipeIngredients</c> rows of the product whose recipe is not
/// soft-deleted (<c>Recipe.DeletedAt</c> null), any visibility and origin, optional lines included.
/// </para>
/// <para>
/// <b>Done</b> (the N2 gate, <see cref="NutritionReviewRules.IsDone"/>): <c>MatchStatus = Confirmed</c>, or
/// <c>MatchStatus = NoMatch</c> with <c>ReviewedAt</c> not null, or <c>IsNegligible</c>. An AI "none" pick is stored as an
/// unreviewed NoMatch (<c>ReviewedAt</c> null) and is <b>not</b> done. A product without a profile row is Unmatched and
/// not done.
/// </para>
/// </summary>
public interface INutritionReviewStore
{
    /// <summary>
    /// The review queue: one page of products (any <c>ProductStatus</c>), each with its profile (or none), its mapped food
    /// and its unit-weight counts, filtered by <paramref name="query"/>:
    /// <list type="bullet">
    /// <item><b>Status</b>: <c>Unmatched</c> → no profile row or <c>MatchStatus = Unmatched</c>; <c>Suggested</c>,
    /// <c>Confirmed</c>, <c>NoMatch</c> → that <c>MatchStatus</c>; <c>Done</c> → the done predicate above;
    /// <c>Pending</c> → not done; <c>All</c> → no filter.</item>
    /// <item><b>Method</b>: <c>None</c> → no profile or <c>MatchMethod</c> null; <c>Exact</c>..<c>Admin</c> → that
    /// <c>MatchMethod</c>; <c>Any</c> → no filter.</item>
    /// <item><b>Confidence</b>: <c>High</c>/<c>Low</c> → <c>AiConfidence</c> equals <c>"high"</c>/<c>"low"</c>
    /// (case-insensitive); <c>Any</c> → no filter.</item>
    /// <item><b>SourceCode</b> (or null): the mapped food's <c>NutritionSource.Code</c> equals it (products without a
    /// food are excluded).</item>
    /// <item><b>HasDensity</b> (or null): true → <c>DensityGPerMl</c> not null; false → no profile or null.</item>
    /// <item><b>NeedsUnitWeight</b> (or null): see <see cref="NutritionReviewListItem.NeedsUnitWeight"/>; true → only
    /// products that need one, false → only products that don't.</item>
    /// <item><b>Search</b> (trimmed, 1–100 chars, or null): a case-insensitive substring of any
    /// <c>ProductTranslations.Name</c> (any language, any translation status) or of <c>Products.ExternalId</c>
    /// (<c>EF.Functions.Like</c> with <c>%</c>, <c>_</c>, <c>[</c> escaped, or <c>Contains</c>).</item>
    /// </list>
    /// <b>Order</b>: usage descending, then <c>ProductId</c>. Paged (<c>Page</c> 1-based). One query for the page (names,
    /// food and weight counts projected in it, no per-row round trip), one for <see cref="NutritionReviewPage.TotalCount"/>.
    /// </summary>
    Task<NutritionReviewPage> ListAsync(NutritionReviewQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// One product (any <c>ProductStatus</c>) with its profile (null when there is no row), its mapped food in full
    /// (values, names, every portion; null when the profile has no food) and every unit-weight row (any status, ordered by
    /// <c>Unit</c>), or null when the product does not exist. <c>ReviewedTypicalPack</c> = <c>Product.TypicalPack</c>
    /// only when <c>TypicalPackStatus == Reviewed</c>. Every <see cref="NutritionProfileRecord"/> this port returns (here
    /// and in <see cref="ListAsync"/>) carries <see cref="NutritionProfileRecord.DefaultAmountGrams"/>.
    /// </summary>
    Task<NutritionReviewProduct?> GetAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>
    /// How the product is used in recipes (non-deleted recipes only):
    /// <list type="bullet">
    /// <item><see cref="NutritionProductUsage.Units"/>: every line of the product grouped by
    /// (<c>Quantity.Unit</c>, amount present (<c>Quantity.Amount</c> not null), <c>IsOptional</c>) with the line count,
    /// ordered by count descending, then unit.</item>
    /// <item><see cref="NutritionProductUsage.Recipes"/>: up to <paramref name="maxRecipes"/> example recipes chosen so that
    /// the most frequent units are covered first: for each distinct unit in descending line count, the first recipe
    /// (by <c>RecipeId</c>) not chosen yet with a line of that unit; then the remaining slots by <c>RecipeId</c>. Each
    /// recipe carries its slug, its title in <paramref name="lang"/> (any translation status; falling back to the
    /// recipe's source-language title), <c>BaseServings</c> and every line of <b>this</b> product (position, quantity,
    /// optional), ordered by position. Ordered as chosen.</item>
    /// </list>
    /// A fixed small number of round trips; an unknown product returns two empty lists.
    /// </summary>
    Task<NutritionProductUsage> GetUsageAsync(Guid productId, Language lang, int maxRecipes, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: writes one product's reviewed nutrition state <b>and its audit row in the same unit of work</b> (one
    /// <c>SaveChangesAsync</c>; never <see cref="IAuditLogWriter"/>). In order:
    /// <list type="number">
    /// <item>The product must exist (any status); otherwise return <see cref="NutritionReviewSaveOutcome.NotFound"/>, nothing
    /// written.</item>
    /// <item>Load the profile row <b>tracked</b>. <b>Optimistic concurrency</b> on its <c>RowVersion</c>: no row and
    /// <see cref="NutritionReviewWrite.ExpectedRowVersion"/> null → insert; a row and an expected version → set the
    /// tracked entry's <c>RowVersion</c> <b>original value</b> to the expected bytes and update. Any other combination
    /// (a row but no expected version, an expected version but no row), a <c>DbUpdateConcurrencyException</c> or a
    /// primary-key violation on the insert (a concurrent insert) throws <see cref="ConcurrencyConflictException"/>;
    /// nothing is written.</item>
    /// <item>Copy every column of <see cref="NutritionReviewWrite.Profile"/> onto the row verbatim (the Application
    /// computed them; <see cref="NutritionProfileState.DefaultAmountGrams"/> included), and set <c>UpdatedAt</c> =
    /// <see cref="NutritionReviewWrite.NowUtc"/>. The row is <b>always</b>
    /// written, also when nothing changed, so its <c>RowVersion</c> changes with every review action: it is the
    /// product's concurrency token for the unit weights too.</item>
    /// <item>When <see cref="NutritionReviewWrite.UnitWeights"/> is not null it is the product's <b>complete</b> new set of
    /// <c>ProductUnitWeights</c> (at most one per unit): delete the rows whose unit is not in it, update the others and
    /// insert the new ones (every column verbatim). Null leaves the unit weights untouched.</item>
    /// <item>Add <see cref="NutritionReviewWrite.Audit"/> to the same context, verbatim:
    /// <c>db.AuditLogs.Add(new AuditLog { ActorId, Action, TargetType, TargetId, Ip, DetailsJson, At = NowUtc })</c>.</item>
    /// <item>One <c>SaveChangesAsync</c>; return <see cref="NutritionReviewSaveOutcome.Saved"/> with the row's new
    /// <c>RowVersion</c> (as read back by EF after the save).</item>
    /// </list>
    /// The caller has already checked that <c>FoodNutritionId</c> (when set) exists.
    /// </summary>
    Task<NutritionReviewSaveResult> SaveAsync(NutritionReviewWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: sets or clears the product's yield group label (final-weight plan section 2.6), in <b>one commit</b> (one
    /// <c>SaveChangesAsync</c>; never <see cref="IAuditLogWriter"/>):
    /// <list type="number">
    /// <item>The product must exist (any status); otherwise <see cref="NutritionYieldGroupOutcome.NotFound"/>, nothing
    /// written.</item>
    /// <item>The product must have a <c>ProductNutritionProfiles</c> row; otherwise
    /// <see cref="NutritionYieldGroupOutcome.NoProfile"/>, nothing written (a product without a profile is unmatched, so
    /// its lines never count and its group could not matter).</item>
    /// <item>Write <c>YieldGroup</c>, <c>YieldGroupSource</c> and <c>YieldGroupConfidence</c> verbatim from the change (all
    /// three null when clearing). <b>No other column is touched, not even <c>UpdatedAt</c></b>: the profile's
    /// <c>UpdatedAt</c> is part of every using recipe's input hash, and a yield group only matters to recipes with a dish
    /// type (see <see cref="IRecipeNutritionStore.MarkStaleByProductsWithDishTypeAsync"/>). No <c>RowVersion</c> check
    /// (a label is last-writer-wins); SQL Server still gives the row a new <c>RowVersion</c>, which the caller reads back.</item>
    /// <item>Add <see cref="NutritionYieldGroupChange.Audit"/> as an <c>AuditLog</c> row verbatim (<c>At</c> =
    /// <see cref="NutritionYieldGroupChange.At"/>), also when nothing changed.</item>
    /// </list>
    /// Returns <see cref="NutritionYieldGroupOutcome.Changed"/> or <see cref="NutritionYieldGroupOutcome.Unchanged"/> (the
    /// three columns already had those values).
    /// </summary>
    Task<NutritionYieldGroupOutcome> SetYieldGroupAsync(NutritionYieldGroupChange change, CancellationToken cancellationToken);

    /// <summary>
    /// The N2 gate snapshot: the <paramref name="top"/> products by usage (usage &gt; 0 only; ties by <c>ProductId</c>),
    /// each with its calculator input (built exactly like <see cref="INutritionInputReader"/> builds a
    /// <see cref="NutritionProductInput"/>: profile (default amount per line included), food with source code and every
    /// portion, every unit weight, the reviewed pack; <see cref="NutritionProductInput.Unprofiled"/> plus the pack
    /// without a profile row), its usage, its
    /// done flag inputs (<see cref="NutritionCoverageProduct.IsReviewed"/>) and its lines grouped like
    /// <see cref="NutritionProductUsage.Units"/>. Also the totals over <b>all</b> products: how many have usage &gt; 0 and
    /// the total usage. Read-only; a fixed small number of set-based queries (no per-product round trip; id lists
    /// chunked under SQL Server's parameter limit).
    /// </summary>
    Task<NutritionCoverageSnapshot> ReadCoverageAsync(int top, CancellationToken cancellationToken);
}

/// <summary>The shared definitions of the nutrition review (the store's SQL predicates must match them).</summary>
public static class NutritionReviewRules
{
    /// <summary>
    /// Reviewed for the N2 gate: Confirmed, an admin-reviewed NoMatch (<paramref name="reviewedAt"/> set) or negligible.
    /// </summary>
    public static bool IsDone(NutritionMatchStatus status, DateTime? reviewedAt, bool isNegligible) =>
        status == NutritionMatchStatus.Confirmed
        || (status == NutritionMatchStatus.NoMatch && reviewedAt is not null)
        || isNegligible;

    /// <summary>
    /// The units for which a product may carry a <c>ProductUnitWeight</c>: every unit that <see cref="UnitToGrams"/> can
    /// convert through a per-product weight (volume, countable and pinch; never mass or "no amount").
    /// </summary>
    public static bool AcceptsUnitWeight(Unit unit) =>
        UnitToGrams.FamilyOf(unit) is UnitFamily.Volume or UnitFamily.Countable or UnitFamily.Pinch;

    /// <summary>The countable units (piece, clove, can, ...): the ones "needs unit weight" looks at.</summary>
    public static IReadOnlyList<Unit> CountableUnits { get; } =
        [.. Enum.GetValues<Unit>().Where(u => UnitToGrams.FamilyOf(u) == UnitFamily.Countable)];
}

/// <summary>Which review state to list.</summary>
public enum NutritionReviewStatusFilter
{
    /// <summary>Every product.</summary>
    All = 0,

    /// <summary>No profile row, or <c>MatchStatus = Unmatched</c>.</summary>
    Unmatched = 1,

    /// <summary>A machine-suggested food (<c>MatchStatus = Suggested</c>).</summary>
    Suggested = 2,

    /// <summary>A reviewed food (<c>MatchStatus = Confirmed</c>).</summary>
    Confirmed = 3,

    /// <summary><c>MatchStatus = NoMatch</c>, reviewed or not (an AI "none" pick is an unreviewed NoMatch).</summary>
    NoMatch = 4,

    /// <summary>Not done yet (see <see cref="NutritionReviewRules.IsDone"/>).</summary>
    Pending = 5,

    /// <summary>Done: Confirmed, reviewed NoMatch or negligible.</summary>
    Done = 6,
}

/// <summary>Which match method to list.</summary>
public enum NutritionMethodFilter
{
    /// <summary>No filter.</summary>
    Any = 0,

    /// <summary>No method (no profile row, or a profile that was never matched).</summary>
    None = 1,

    Exact = 2,
    Synonym = 3,
    Fuzzy = 4,
    Ai = 5,
    Admin = 6,
}

/// <summary>Which AI confidence to list.</summary>
public enum NutritionConfidenceFilter
{
    /// <summary>No filter.</summary>
    Any = 0,

    /// <summary>The AI pick was marked <c>high</c>.</summary>
    High = 1,

    /// <summary>The AI pick was marked <c>low</c>: review with care.</summary>
    Low = 2,
}

/// <summary>The review queue filter and page (see <see cref="INutritionReviewStore.ListAsync"/>).</summary>
/// <param name="Status">Review state.</param>
/// <param name="Method">Match method.</param>
/// <param name="Confidence">AI confidence.</param>
/// <param name="SourceCode">The mapped food's source code (<c>fineli</c>, <c>ncpha</c>, <c>usda-sr</c>, ...), or null.</param>
/// <param name="HasDensity">Density filter, or null.</param>
/// <param name="NeedsUnitWeight">Unit-weight filter, or null.</param>
/// <param name="CountableUnits">The countable units (<see cref="NutritionReviewRules.CountableUnits"/>) for <paramref name="NeedsUnitWeight"/>.</param>
/// <param name="Search">Trimmed name / external-id search (1–100 chars), or null.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">1..100.</param>
public sealed record NutritionReviewQuery(
    NutritionReviewStatusFilter Status,
    NutritionMethodFilter Method,
    NutritionConfidenceFilter Confidence,
    string? SourceCode,
    bool? HasDensity,
    bool? NeedsUnitWeight,
    IReadOnlyList<Unit> CountableUnits,
    string? Search,
    int Page,
    int PageSize);

/// <summary>A page of the review queue.</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Products matching the filters.</param>
public sealed record NutritionReviewPage(IReadOnlyList<NutritionReviewListItem> Items, int TotalCount);

/// <summary>One product of the review queue, as stored.</summary>
/// <param name="ProductId"><c>Products.Id</c>.</param>
/// <param name="ExternalId"><c>Products.ExternalId</c>, or null.</param>
/// <param name="NameBg">Bulgarian name (any translation status), or null.</param>
/// <param name="NameEn">English name, or null.</param>
/// <param name="NameFi">Finnish name, or null.</param>
/// <param name="UsageCount">Usage (see the interface).</param>
/// <param name="Profile">The profile row, or null.</param>
/// <param name="Food">The mapped food (summary), or null when the profile has no food.</param>
/// <param name="UnitWeightsSuggested">Unit-weight rows with <c>Status = Suggested</c>.</param>
/// <param name="UnitWeightsConfirmed">Unit-weight rows with <c>Status = Confirmed</c>.</param>
/// <param name="NeedsUnitWeight">
/// The product has at least one non-optional line, in a non-deleted recipe, whose unit is one of the countable units and
/// for which no <c>ProductUnitWeights</c> row with that unit exists (any status).
/// </param>
public sealed record NutritionReviewListItem(
    Guid ProductId,
    string? ExternalId,
    string? NameBg,
    string? NameEn,
    string? NameFi,
    int UsageCount,
    NutritionProfileRecord? Profile,
    FoodSummaryRecord? Food,
    int UnitWeightsSuggested,
    int UnitWeightsConfirmed,
    bool NeedsUnitWeight);

/// <summary>
/// A <c>ProductNutritionProfiles</c> row as stored. <c>DefaultAmountGrams</c> = <c>ProductNutritionProfile.DefaultAmountGrams</c>:
/// grams assumed for one recipe line of the product that has no amount (see
/// <see cref="NutritionProductInput.DefaultAmountGrams"/>), or null. <c>PortionGramsPerServing</c> =
/// <c>ProductNutritionProfile.PortionGramsPerServing</c>: edible grams per serving of a product bought whole (see
/// <see cref="NutritionProductInput.PortionGramsPerServing"/>), or null. <c>YieldGroup</c>, <c>YieldGroupSource</c> and
/// <c>YieldGroupConfidence</c> = the profile's columns of the same names, as stored (the low-confidence filter is applied
/// by <see cref="NutritionReviewProduct.ToInput"/>, not by the store). All five are last and defaulted only for source
/// compatibility; the store must fill them.
/// </summary>
public sealed record NutritionProfileRecord(
    Guid? FoodNutritionId,
    NutritionMatchStatus MatchStatus,
    NutritionMatchMethod? MatchMethod,
    int? MatchScore,
    string? AiConfidence,
    string? AiReason,
    bool IsNegligible,
    decimal? DensityGPerMl,
    DensitySource? DensitySource,
    Guid? ReviewedBy,
    DateTime? ReviewedAt,
    DateTime UpdatedAt,
    byte[] RowVersion,
    decimal? DefaultAmountGrams = null,
    decimal? PortionGramsPerServing = null,
    YieldGroup? YieldGroup = null,
    LabelSource? YieldGroupSource = null,
    LabelConfidence? YieldGroupConfidence = null);

/// <summary>
/// A reference food in short: identity, flags, the primary (non-alias) name per language and the values per 100 g.
/// </summary>
/// <param name="FoodId"><c>FoodNutrition.Id</c>.</param>
/// <param name="SourceCode"><c>NutritionSource.Code</c>.</param>
/// <param name="SourceFoodId">The id in the source.</param>
/// <param name="State">Raw / cooked / prepared / unknown.</param>
/// <param name="IsDish">A prepared dish: usable only through a Confirmed mapping.</param>
/// <param name="IsEnergyFlagged">Computed and source energy differ by more than 10 %: never used by the calculator.</param>
/// <param name="IsRetired">Retired: never used by the calculator.</param>
/// <param name="NameBg">The first non-alias Bulgarian name (else the first alias), or null.</param>
/// <param name="NameEn">Same in English, or null.</param>
/// <param name="NameFi">Same in Finnish, or null.</param>
/// <param name="Per100G">Values per 100 g edible portion (null = not analysed).</param>
public sealed record FoodSummaryRecord(
    Guid FoodId,
    string SourceCode,
    string SourceFoodId,
    FoodState State,
    bool IsDish,
    bool IsEnergyFlagged,
    bool IsRetired,
    string? NameBg,
    string? NameEn,
    string? NameFi,
    NutrientValues Per100G);

/// <summary>A reference food in full.</summary>
/// <param name="Summary">The short form.</param>
/// <param name="SourceName"><c>NutritionSource.Name</c>.</param>
/// <param name="SourceEnergyKcal">The source's own energy (QA), or null.</param>
/// <param name="AlcoholG">Alcohol per 100 g, or null.</param>
/// <param name="Citation">The citation of an admin-made food, or null.</param>
/// <param name="Portions">Every <c>FoodPortion</c> of the food, ordered by description.</param>
/// <param name="UpdatedAt"><c>FoodNutrition.UpdatedAt</c>.</param>
public sealed record FoodDetailRecord(
    FoodSummaryRecord Summary,
    string SourceName,
    decimal? SourceEnergyKcal,
    decimal? AlcoholG,
    string? Citation,
    IReadOnlyList<FoodPortionRecord> Portions,
    DateTime UpdatedAt)
{
    /// <summary>The calculator's view of this food.</summary>
    public NutritionFoodInput ToInput() => new(
        Summary.FoodId,
        Summary.SourceCode,
        Summary.IsDish,
        Summary.IsEnergyFlagged,
        Summary.IsRetired,
        Summary.Per100G,
        [.. Portions.Select(p => new NutritionPortionInput(p.Description, p.Unit, p.Amount, p.GramWeight, p.MillilitreVolume))],
        UpdatedAt);
}

/// <summary>A <c>FoodPortion</c> row.</summary>
public sealed record FoodPortionRecord(Guid PortionId, string Description, Unit? Unit, decimal Amount, decimal GramWeight, decimal? MillilitreVolume);

/// <summary>A <c>ProductUnitWeights</c> row, with the description of its source portion when it has one.</summary>
public sealed record UnitWeightRecord(
    Unit Unit,
    decimal GramsPerUnit,
    UnitWeightSource Source,
    UnitWeightStatus Status,
    Guid? FoodPortionId,
    string? PortionDescription);

/// <summary>One product with everything the review needs (see <see cref="INutritionReviewStore.GetAsync"/>).</summary>
public sealed record NutritionReviewProduct(
    Guid ProductId,
    string? ExternalId,
    string? NameBg,
    string? NameEn,
    string? NameFi,
    int UsageCount,
    Quantity? ReviewedTypicalPack,
    NutritionProfileRecord? Profile,
    FoodDetailRecord? Food,
    IReadOnlyList<UnitWeightRecord> UnitWeights)
{
    /// <summary>
    /// The calculator's view of this product as stored now, the same as <c>INutritionInputReader</c> gives: the yield
    /// group through <see cref="NutritionLabel.Effective{T}"/> (a low-confidence AI group is null).
    /// </summary>
    public NutritionProductInput ToInput() => Profile is null
        ? NutritionProductInput.Unprofiled(ProductId) with
        {
            UnitWeights = [.. UnitWeights.Select(w => new NutritionUnitWeightInput(w.Unit, w.GramsPerUnit, w.Source, w.Status))],
            ReviewedTypicalPack = ReviewedTypicalPack,
        }
        : new NutritionProductInput(
            ProductId,
            Profile.MatchStatus,
            Profile.IsNegligible,
            Profile.DensityGPerMl,
            Profile.DensitySource,
            Food?.ToInput(),
            [.. UnitWeights.Select(w => new NutritionUnitWeightInput(w.Unit, w.GramsPerUnit, w.Source, w.Status))],
            ReviewedTypicalPack,
            Profile.UpdatedAt,
            Profile.DefaultAmountGrams,
            Profile.PortionGramsPerServing,
            NutritionLabel.Effective(Profile.YieldGroup, Profile.YieldGroupSource, Profile.YieldGroupConfidence));
}

/// <summary>How a product is used in recipes (see <see cref="INutritionReviewStore.GetUsageAsync"/>).</summary>
public sealed record NutritionProductUsage(IReadOnlyList<NutritionUnitUsageRecord> Units, IReadOnlyList<NutritionRecipeUseRecord> Recipes)
{
    /// <summary>No lines, no recipes.</summary>
    public static NutritionProductUsage Empty { get; } = new([], []);
}

/// <summary>Lines of a product with one unit, amount presence and optionality.</summary>
public sealed record NutritionUnitUsageRecord(Unit Unit, bool HasAmount, bool IsOptional, int LineCount);

/// <summary>An example recipe that uses the product.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Title">Its title in the requested language (or the source language).</param>
/// <param name="BaseServings">Its base servings.</param>
/// <param name="Lines">Every line of the product in the recipe, by position.</param>
public sealed record NutritionRecipeUseRecord(Guid RecipeId, string Slug, string Title, int BaseServings, IReadOnlyList<NutritionRecipeLineRecord> Lines);

/// <summary>One line of the product in an example recipe.</summary>
public sealed record NutritionRecipeLineRecord(int Position, Quantity Quantity, bool IsOptional);

/// <summary>One review write (see <see cref="INutritionReviewStore.SaveAsync"/>).</summary>
/// <param name="ProductId">The product.</param>
/// <param name="ExpectedRowVersion">The profile's <c>RowVersion</c> the reviewer saw, or null when they saw no profile row.</param>
/// <param name="Profile">The complete new profile columns.</param>
/// <param name="UnitWeights">The complete new set of unit weights, or null to leave them untouched.</param>
/// <param name="NowUtc">Now (UTC): <c>UpdatedAt</c> and the audit row's <c>At</c>.</param>
/// <param name="Audit">The audit row, composed by the Application; stored verbatim in the same commit.</param>
public sealed record NutritionReviewWrite(
    Guid ProductId,
    byte[]? ExpectedRowVersion,
    NutritionProfileState Profile,
    IReadOnlyList<UnitWeightState>? UnitWeights,
    DateTime NowUtc,
    AuditEntry Audit);

/// <summary>
/// The columns of a <c>ProductNutritionProfiles</c> row (except <c>ProductId</c>, <c>UpdatedAt</c> and <c>RowVersion</c>).
/// <c>DefaultAmountGrams</c> (grams per recipe line without an amount, or null) is a column like the others:
/// <see cref="INutritionReviewStore.SaveAsync"/> copies it verbatim; it is last and defaulted only for source compatibility.
/// <c>PortionGramsPerServing</c> (edible grams per serving of a product bought whole, or null) likewise: SaveAsync copies it
/// verbatim, so every review action keeps the stored value (<see cref="From"/> carries it).
/// </summary>
public sealed record NutritionProfileState(
    Guid? FoodNutritionId,
    NutritionMatchStatus MatchStatus,
    NutritionMatchMethod? MatchMethod,
    int? MatchScore,
    string? AiConfidence,
    string? AiReason,
    bool IsNegligible,
    decimal? DensityGPerMl,
    DensitySource? DensitySource,
    Guid? ReviewedBy,
    DateTime? ReviewedAt,
    decimal? DefaultAmountGrams = null,
    decimal? PortionGramsPerServing = null)
{
    /// <summary>A fresh profile: Unmatched, nothing set.</summary>
    public static NutritionProfileState Empty { get; } =
        new(null, NutritionMatchStatus.Unmatched, null, null, null, null, false, null, null, null, null, null);

    /// <summary>The state of a stored row, or <see cref="Empty"/> when there is none.</summary>
    public static NutritionProfileState From(NutritionProfileRecord? record) => record is null
        ? Empty
        : new(
            record.FoodNutritionId,
            record.MatchStatus,
            record.MatchMethod,
            record.MatchScore,
            record.AiConfidence,
            record.AiReason,
            record.IsNegligible,
            record.DensityGPerMl,
            record.DensitySource,
            record.ReviewedBy,
            record.ReviewedAt,
            record.DefaultAmountGrams,
            record.PortionGramsPerServing);
}

/// <summary>The columns of a <c>ProductUnitWeights</c> row (except <c>ProductId</c>).</summary>
public sealed record UnitWeightState(Unit Unit, decimal GramsPerUnit, UnitWeightSource Source, UnitWeightStatus Status, Guid? FoodPortionId)
{
    /// <summary>The state of a stored row.</summary>
    public static UnitWeightState From(UnitWeightRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new(record.Unit, record.GramsPerUnit, record.Source, record.Status, record.FoodPortionId);
    }
}

/// <summary>How <see cref="INutritionReviewStore.SaveAsync"/> ended (a stale version throws <see cref="ConcurrencyConflictException"/>).</summary>
public enum NutritionReviewSaveOutcome
{
    /// <summary>Written with its audit row.</summary>
    Saved = 0,

    /// <summary>No such product. Nothing written.</summary>
    NotFound = 1,
}

/// <summary>An Admin's yield group for one product (see <see cref="INutritionReviewStore.SetYieldGroupAsync"/>).</summary>
/// <param name="ProductId">The product (from the URL).</param>
/// <param name="YieldGroup">The new group, or null to clear the label (the rules may fill it again later).</param>
/// <param name="Source"><see cref="LabelSource.Admin"/> with a value; null when clearing.</param>
/// <param name="Confidence"><see cref="LabelConfidence.High"/> with a value; null when clearing.</param>
/// <param name="At">UTC time of the change (the audit row's <c>At</c>).</param>
/// <param name="Audit">The <c>nutrition.yield-group-updated</c> row to write in the same commit.</param>
public sealed record NutritionYieldGroupChange(
    Guid ProductId,
    YieldGroup? YieldGroup,
    LabelSource? Source,
    LabelConfidence? Confidence,
    DateTime At,
    AuditEntry Audit);

/// <summary>What <see cref="INutritionReviewStore.SetYieldGroupAsync"/> did.</summary>
public enum NutritionYieldGroupOutcome
{
    /// <summary>No such product. Nothing written.</summary>
    NotFound = 0,

    /// <summary>The product has no nutrition profile row. Nothing written.</summary>
    NoProfile = 1,

    /// <summary>The label changed. Audited.</summary>
    Changed = 2,

    /// <summary>The label already had these values. Still audited.</summary>
    Unchanged = 3,
}

/// <summary>The result of <see cref="INutritionReviewStore.SaveAsync"/>.</summary>
/// <param name="Outcome">Saved, or why not.</param>
/// <param name="RowVersion">The profile's new <c>RowVersion</c> when saved; otherwise null.</param>
public sealed record NutritionReviewSaveResult(NutritionReviewSaveOutcome Outcome, byte[]? RowVersion);

/// <summary>The N2 gate snapshot (see <see cref="INutritionReviewStore.ReadCoverageAsync"/>).</summary>
/// <param name="ProductsWithLines">Products with usage &gt; 0 (all of them, not just the top).</param>
/// <param name="TotalLines">Total usage over all products.</param>
/// <param name="Products">The top products, by usage descending.</param>
public sealed record NutritionCoverageSnapshot(int ProductsWithLines, int TotalLines, IReadOnlyList<NutritionCoverageProduct> Products);

/// <summary>One top product of the gate snapshot.</summary>
/// <param name="Input">The calculator input as stored.</param>
/// <param name="UsageCount">Its usage.</param>
/// <param name="IsReviewed"><c>ProductNutritionProfiles.ReviewedAt</c> is not null.</param>
/// <param name="Lines">Its lines grouped by unit, amount presence and optionality.</param>
public sealed record NutritionCoverageProduct(
    NutritionProductInput Input,
    int UsageCount,
    bool IsReviewed,
    IReadOnlyList<NutritionUnitUsageRecord> Lines);
