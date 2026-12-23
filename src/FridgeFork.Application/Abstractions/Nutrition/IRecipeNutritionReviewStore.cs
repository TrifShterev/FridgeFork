using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Abstractions.Nutrition;

/// <summary>
/// The Admin review of recipes whose calculated nutrition a plausibility rule flagged (recipe review plan,
/// <c>docs/nutrition-recipe-review-plan.md</c>): the list, accept/undo, and what the importer's
/// <c>export-nutrition-reviews</c> / <c>import-nutrition-reviews</c> need. Implemented by domain-data
/// (<c>Infrastructure/Persistence/Stores</c>), registered <b>scoped</b> by <c>AddPersistence()</c>. Optional until then: the
/// admin endpoints answer 503 <c>nutrition-review-unavailable</c>. Never EF types; reads are <c>AsNoTracking</c> and
/// parameterized.
/// <para>
/// <b>One rule for the flag.</b> Every write here ends with <c>NeedsReview = RecipeReviewPolicy.NeedsReview(row.ReviewRules,
/// RecipeReviewPolicy.KcalPerServing(row.EnergyKcal, row.BaseServings), acceptance on the row after the write)</c>, and it does so
/// in a transaction that holds an update lock on the row (<c>WITH (UPDLOCK, ROWLOCK)</c>) taken <b>before</b> the row is
/// evaluated, like <see cref="IRecipeNutritionStore.UpsertAsync"/>. So a recalculation and an accept, undo or import of the
/// same recipe run one after the other, and the flag always matches the committed values.
/// </para>
/// <para>
/// No write here touches the values, <c>Status</c>, <c>ReviewRules</c>, <c>CalculatedAt</c>, <c>IsStale</c>, <c>StaleSince</c>
/// or the hide columns, and none adds a history row.
/// </para>
/// </summary>
public interface IRecipeNutritionReviewStore
{
    /// <summary>
    /// One page of recipes with a fired rule. Always: <c>Recipe.DeletedAt</c> null and <c>ReviewRules &lt;&gt; 0</c> (written as
    /// such, so the filtered index <c>IX_RecipeNutrition_Review</c> applies), <c>Visibility = Public</c> only (Admins do not
    /// see the titles of users' private recipes), any origin. Then <paramref name="filter"/>:
    /// <list type="bullet">
    /// <item><b>Statuses</b>: <c>Status</c> is one of them; empty → no filter.</item>
    /// <item><b>Rule</b>: <c>(ReviewRules &amp; Rule) &lt;&gt; 0</c>; <see cref="RecipeReviewRules.None"/> → no filter.</item>
    /// <item><b>State</b>: <c>NeedsReview</c> → <c>NeedsReview = 1</c>; <c>Accepted</c> → <c>NeedsReview = 0</c> (with a fired
    /// rule that means a valid acceptance); <c>All</c> → no filter.</item>
    /// <item><b>Search</b> (trimmed, 1–100 chars, or null): a case-insensitive substring of the title the row shows (see
    /// <see cref="RecipeNutritionReviewItem.Title"/>) or of <c>Recipe.Slug</c> (<c>EF.Functions.Like</c> with <c>%</c>,
    /// <c>_</c>, <c>[</c> escaped, or <c>Contains</c>).</item>
    /// </list>
    /// <b>Order</b>: <c>Status</c> descending (High first), then <c>Slug</c>, then <c>RecipeId</c>. Paged (<c>Page</c> 1-based; a
    /// page past the end is empty). One query for the page (no per-row round trip), one for
    /// <see cref="RecipeNutritionReviewPage.TotalCount"/>.
    /// </summary>
    /// <param name="filter">The filters and the page.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RecipeNutritionReviewPage> ListAsync(RecipeNutritionReviewFilter filter, CancellationToken cancellationToken);

    /// <summary>
    /// Accepts a recipe's flagged values or undoes it, with <see cref="RecipeNutritionReviewChange.Audit"/> as an
    /// <c>AuditLog</c> row (<c>At</c> = the change's <c>At</c>) <b>in the same commit</b> (never <see cref="IAuditLogWriter"/>).
    /// Last writer wins: no row version. Under the row lock, in this order:
    /// <list type="number">
    /// <item>No recipe with that id (soft-deleted ones count as existing) →
    /// <see cref="RecipeNutritionReviewOutcome.RecipeNotFound"/>; no <c>RecipeNutrition</c> row →
    /// <see cref="RecipeNutritionReviewOutcome.NotCalculated"/>. Nothing written, no audit row.</item>
    /// <item><b>Accept</b> (<c>Acceptance</c> not null) while <c>row.CalculatedAt != ExpectedCalculatedAt</c> (compare all 7
    /// decimals: a <c>datetime2(7)</c> parameter or the materialised value, never a rounded string) or
    /// <c>row.IsStale</c> → <see cref="RecipeNutritionReviewOutcome.ValuesChanged"/>. Nothing written, no audit row.</item>
    /// <item><b>Accept</b> while the row's current acceptance is still valid
    /// (<see cref="RecipeReviewPolicy.IsAccepted"/>): the first acceptance stays (rules, energy, who and when) →
    /// <see cref="RecipeNutritionReviewOutcome.Unchanged"/>, audited.</item>
    /// <item><b>Accept</b> otherwise: <c>ReviewAcceptedRules</c> and <c>ReviewAcceptedKcalPerServing</c> verbatim from
    /// <c>Acceptance</c>, <c>ReviewAcceptedAt = At</c>, <c>ReviewAcceptedBy = ActorId</c>, <c>NeedsReview</c> by the policy →
    /// <see cref="RecipeNutritionReviewOutcome.Changed"/>, audited.</item>
    /// <item><b>Undo</b> (<c>Acceptance</c> null; <c>ExpectedCalculatedAt</c> is not looked at and a stale row is fine): the four
    /// <c>ReviewAccepted*</c> columns null, <c>NeedsReview</c> by the policy → Changed; when they were null already nothing
    /// changes → Unchanged. Audited in both cases.</item>
    /// </list>
    /// The caller has checked that the result can be accepted (<see cref="RecipeReviewPolicy.CanAccept"/>).
    /// </summary>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RecipeNutritionReviewOutcome> SetReviewAsync(RecipeNutritionReviewChange change, CancellationToken cancellationToken);

    /// <summary>
    /// The decisions to carry to another database (<c>export-nutrition-reviews</c> →
    /// <c>db/catalogue/nutrition-reviews.json</c>): every recipe that is not soft-deleted, has an <c>ExternalId</c> and whose
    /// acceptance is <b>valid now</b> (<c>ReviewRules &lt;&gt; 0</c>, <c>NeedsReview = 0</c>, acceptance columns not null). Lapsed
    /// acceptances are left out. Ordered by <c>ExternalId</c> (ordinal), so the file is stable in git. No reviewer id: it means
    /// nothing in another database.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<RecipeReviewTransfer>> ReadAcceptedAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Applies exported decisions (<c>import-nutrition-reviews [--dry-run]</c>). Per item, by <c>Recipe.ExternalId</c>:
    /// <list type="bullet">
    /// <item>no such recipe, or soft-deleted → <see cref="RecipeReviewImportResult.NotFound"/>; no <c>RecipeNutrition</c> row →
    /// <see cref="RecipeReviewImportResult.NotCalculated"/> (run <c>calc-nutrition</c> first). Nothing written.</item>
    /// <item><c>Rules</c> None or with <see cref="RecipeReviewRules.OutOfRange"/>, or a negative energy →
    /// <see cref="RecipeReviewImportResult.Invalid"/>. Nothing written.</item>
    /// <item>The row's own acceptance is valid now, or already has the item's rules and energy → counted in
    /// <see cref="RecipeReviewImportResult.Unchanged"/>; the local decision stays.</item>
    /// <item>Otherwise the acceptance is written, whatever the row's rules are now: rules, energy and
    /// <c>ReviewAcceptedAt</c> from the item, <c>ReviewAcceptedBy</c> null, <c>NeedsReview</c> by the policy → counted in
    /// <see cref="RecipeReviewImportResult.Changed"/>.</item>
    /// </list>
    /// An acceptance that does not cover the values here is still stored but does not show them: those ids are also in
    /// <see cref="RecipeReviewImportResult.StillNeedsReview"/>. Recipes that are not in <paramref name="items"/> are never
    /// touched. Two items with the same id: the last one wins. No <c>AuditLog</c> rows (like the other import verbs). With
    /// <paramref name="dryRun"/> the same result is returned and nothing is written. A running API sees the decisions after a
    /// catalogue reload.
    /// </summary>
    /// <param name="items">The file's entries (any number; chunk them).</param>
    /// <param name="dryRun">Report only.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RecipeReviewImportResult> ImportAcceptedAsync(IReadOnlyList<RecipeReviewTransfer> items, bool dryRun, CancellationToken cancellationToken);
}

/// <summary>Which flagged recipes the review list shows, by review state.</summary>
public enum RecipeReviewStateFilter
{
    /// <summary>Waiting for a decision: a rule fired and no valid acceptance covers it (the values are hidden from the public).</summary>
    NeedsReview = 0,

    /// <summary>A rule fired and an Admin's valid acceptance covers it.</summary>
    Accepted = 1,

    /// <summary>Every recipe with a fired rule.</summary>
    All = 2,
}

/// <summary>The filters of <see cref="IRecipeNutritionReviewStore.ListAsync"/>.</summary>
/// <param name="Statuses">The nutrition statuses to include; empty for every status.</param>
/// <param name="Rule">Only recipes on which this rule fired (a single flag), or <see cref="RecipeReviewRules.None"/>.</param>
/// <param name="State">Needs review, accepted or all.</param>
/// <param name="Lang">The language of the titles (shown and searched).</param>
/// <param name="Search">Title or slug search (trimmed), or null.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Rows per page.</param>
public sealed record RecipeNutritionReviewFilter(
    IReadOnlyList<NutritionStatus> Statuses,
    RecipeReviewRules Rule,
    RecipeReviewStateFilter State,
    Language Lang,
    string? Search,
    int Page,
    int PageSize);

/// <summary>A page of flagged recipes.</summary>
/// <param name="Items">The page, in order.</param>
/// <param name="TotalCount">Recipes matching the filters.</param>
public sealed record RecipeNutritionReviewPage(IReadOnlyList<RecipeNutritionReviewItem> Items, int TotalCount);

/// <summary>One flagged recipe of the list: columns of <c>RecipeNutrition</c> as stored, plus the slug and title.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug"><c>Recipe.Slug</c>.</param>
/// <param name="Title">The title in the filter's language (any translation status), else the recipe's source-language title.</param>
/// <param name="CalcVersion"><c>CalcVersion</c>.</param>
/// <param name="Status"><c>Status</c>.</param>
/// <param name="TotalEnergyKcal"><c>EnergyKcal</c> (whole recipe), or null.</param>
/// <param name="BaseServings"><c>RecipeNutrition.BaseServings</c> (the snapshot the energy is for, not the recipe's servings now).</param>
/// <param name="ReviewRules"><c>ReviewRules</c>.</param>
/// <param name="NeedsReview"><c>NeedsReview</c>.</param>
/// <param name="HiddenByAdmin"><c>HiddenByAdmin</c>.</param>
/// <param name="IsStale"><c>IsStale</c>.</param>
/// <param name="CalculatedAt"><c>CalculatedAt</c> (UTC), with all 7 decimals: it comes back as the expected value of an accept.</param>
/// <param name="ReviewAcceptedAt"><c>ReviewAcceptedAt</c> (UTC), or null.</param>
public sealed record RecipeNutritionReviewItem(
    Guid RecipeId,
    string Slug,
    string Title,
    int CalcVersion,
    NutritionStatus Status,
    decimal? TotalEnergyKcal,
    int BaseServings,
    RecipeReviewRules ReviewRules,
    bool NeedsReview,
    bool HiddenByAdmin,
    bool IsStale,
    DateTime CalculatedAt,
    DateTime? ReviewAcceptedAt);

/// <summary>An Admin's accept or undo of one recipe's flagged nutrition.</summary>
/// <param name="RecipeId">The recipe (from the URL).</param>
/// <param name="Acceptance">What is accepted (the rules and energy per serving the Admin saw), or null to undo.</param>
/// <param name="ExpectedCalculatedAt">Accept: the <c>CalculatedAt</c> (UTC) the Admin saw; null on an undo.</param>
/// <param name="ActorId">The Admin (from the access token).</param>
/// <param name="At">UTC time of the change.</param>
/// <param name="Audit">The <c>nutrition.recipe-review</c> row to write in the same commit.</param>
public sealed record RecipeNutritionReviewChange(
    Guid RecipeId,
    RecipeReviewAcceptance? Acceptance,
    DateTime? ExpectedCalculatedAt,
    Guid ActorId,
    DateTime At,
    AuditEntry Audit);

/// <summary>What <see cref="IRecipeNutritionReviewStore.SetReviewAsync"/> did.</summary>
public enum RecipeNutritionReviewOutcome
{
    /// <summary>No recipe has that id. Nothing written.</summary>
    RecipeNotFound = 0,

    /// <summary>The recipe has no <c>RecipeNutrition</c> row yet. Nothing written.</summary>
    NotCalculated = 1,

    /// <summary>Accept only: the row was recalculated since the Admin loaded it, or is stale. Nothing written.</summary>
    ValuesChanged = 2,

    /// <summary>The acceptance was set or cleared. Audited.</summary>
    Changed = 3,

    /// <summary>It was already accepted (and still valid), or there was nothing to undo. Still audited.</summary>
    Unchanged = 4,
}

/// <summary>One exported decision (an entry of <c>db/catalogue/nutrition-reviews.json</c>).</summary>
/// <param name="ExternalId"><c>Recipe.ExternalId</c>.</param>
/// <param name="Rules">The accepted rules (write them by name, not as a number).</param>
/// <param name="KcalPerServing">The accepted energy per serving (3 decimals).</param>
/// <param name="AcceptedAt">When it was accepted (UTC).</param>
public sealed record RecipeReviewTransfer(string ExternalId, RecipeReviewRules Rules, decimal KcalPerServing, DateTime AcceptedAt);

/// <summary>What <see cref="IRecipeNutritionReviewStore.ImportAcceptedAsync"/> did (or would do on a dry run).</summary>
/// <param name="Changed">Acceptances written.</param>
/// <param name="Unchanged">Recipes that already had a valid or the same acceptance.</param>
/// <param name="NotFound">External ids without a live recipe.</param>
/// <param name="NotCalculated">External ids of recipes without stored nutrition.</param>
/// <param name="Invalid">External ids whose entry can never be an acceptance.</param>
/// <param name="StillNeedsReview">External ids whose values stay hidden: the decision does not cover the rules or energy in this database.</param>
public sealed record RecipeReviewImportResult(
    int Changed,
    int Unchanged,
    IReadOnlyList<string> NotFound,
    IReadOnlyList<string> NotCalculated,
    IReadOnlyList<string> Invalid,
    IReadOnlyList<string> StillNeedsReview);
