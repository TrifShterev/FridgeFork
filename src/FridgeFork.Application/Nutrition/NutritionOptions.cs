namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The <c>Nutrition</c> configuration section (nutrition plan sections 5.5 and 7.2). Registered as a singleton by the API,
/// bound lazily from configuration, with these defaults when the section is missing. Nothing in it touches the database.
/// </summary>
public sealed record NutritionOptions
{
    public const string SectionName = "Nutrition";

    /// <summary>
    /// <c>Nutrition:Enabled</c>: the <b>fallback</b> of the <c>nutrition</c> feature switch (public nutrition on recipe pages,
    /// cards and JSON-LD), used only until an Admin saves the global switch (<c>/admin/features/nutrition</c>); a company
    /// override wins over both. Default <c>false</c>: the feature ships off until the review gate (plan section 11).
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// <c>Nutrition:RecalcEnabled</c>: recalculate queued recipes in the background (stale rows, version bumps and recipes
    /// without a row). False switches off <b>both</b> ways: <c>NutritionRecalcWorker</c> (the drain after start-up and after
    /// every change) and the daily job <c>POST /ops/jobs/nutrition-recalc</c> (it then answers 200 with
    /// <c>enabled: false</c> and does nothing). Default true; false in the Testing profile (a test turns it on). The
    /// synchronous recalculation on recipe writes does not depend on it.
    /// </summary>
    public bool RecalcEnabled { get; init; } = true;

    /// <summary><c>Nutrition:RecalcBatchSize</c>: recipes per tick (default 500; 1..500).</summary>
    public int RecalcBatchSize { get; init; } = NutritionRecalculationService.BatchSize;

    /// <summary>
    /// <c>Nutrition:RecalcMaxBackoffMinutes</c>: the longest wait before a recipe whose calculation keeps failing is tried
    /// again (default 60; 1..1,440). The wait doubles per failure, from <see cref="FirstBackoff"/>. Nothing wakes up when
    /// it is over: the recipe is tried with the next drain (a later change, or the daily job).
    /// </summary>
    public int RecalcMaxBackoffMinutes { get; init; } = 60;

    /// <summary>The wait after a recipe's first failed calculation.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(30);

    /// <summary>The batch size, clamped to 1..<see cref="NutritionRecalculationService.BatchSize"/>.</summary>
    public int BatchSize => Math.Clamp(RecalcBatchSize, 1, NutritionRecalculationService.BatchSize);

    /// <summary>The longest per-recipe back-off, clamped.</summary>
    public TimeSpan MaxBackoff => TimeSpan.FromMinutes(Math.Clamp(RecalcMaxBackoffMinutes, 1, 1440));
}
