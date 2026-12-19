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
    /// <c>Nutrition:RecalcEnabled</c>: run <c>NutritionRecalcWorker</c> (stale rows, version bumps and recipes without a
    /// row). Default true; false in the Testing profile (a test turns it on). The synchronous recalculation on recipe writes
    /// does not depend on it.
    /// </summary>
    public bool RecalcEnabled { get; init; } = true;

    /// <summary><c>Nutrition:RecalcIntervalSeconds</c>: pause between worker ticks (default 30; 5..3,600).</summary>
    public int RecalcIntervalSeconds { get; init; } = 30;

    /// <summary><c>Nutrition:RecalcBatchSize</c>: recipes per tick (default 500; 1..500).</summary>
    public int RecalcBatchSize { get; init; } = NutritionRecalculationService.BatchSize;

    /// <summary>
    /// <c>Nutrition:RecalcInitialDelaySeconds</c>: wait after start-up before the first tick (default 30; 0..3,600), so
    /// start-up and the build-time OpenAPI run make no database call.
    /// </summary>
    public int RecalcInitialDelaySeconds { get; init; } = 30;

    /// <summary>
    /// <c>Nutrition:RecalcMaxBackoffMinutes</c>: the longest wait before a recipe whose calculation keeps failing is tried
    /// again (default 60; 1..1,440). The wait doubles from one interval per failure.
    /// </summary>
    public int RecalcMaxBackoffMinutes { get; init; } = 60;

    /// <summary>The tick interval, clamped.</summary>
    public TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(RecalcIntervalSeconds, 5, 3600));

    /// <summary>The first tick's delay, clamped.</summary>
    public TimeSpan InitialDelay => TimeSpan.FromSeconds(Math.Clamp(RecalcInitialDelaySeconds, 0, 3600));

    /// <summary>The batch size, clamped to 1..<see cref="NutritionRecalculationService.BatchSize"/>.</summary>
    public int BatchSize => Math.Clamp(RecalcBatchSize, 1, NutritionRecalculationService.BatchSize);

    /// <summary>The longest per-recipe back-off, clamped.</summary>
    public TimeSpan MaxBackoff => TimeSpan.FromMinutes(Math.Clamp(RecalcMaxBackoffMinutes, 1, 1440));
}
