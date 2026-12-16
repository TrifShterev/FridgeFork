using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users;

/// <summary>
/// The <c>Limits</c> configuration section: the spin and save limits of each paid and free plan, the single source of the
/// numbers that <c>Capabilities</c>, the spin and save handlers and <c>GET /plans</c> use. Registered as a singleton by
/// the API (bound from configuration), with these defaults when the section or a value is missing.
/// <para>
/// In every tier a <b>null</b> value means unlimited and a negative value counts as 0. Admin and above are unlimited
/// everywhere, whatever the configuration; guests have none of these features. The SnapMyFridge photo limit is not here:
/// it stays in <c>SnapFridge:ProDailyLimit</c> (<see cref="MyFridge.Scans.SnapFridgeOptions"/>).
/// </para>
/// </summary>
public sealed record PlanLimitsOptions
{
    public const string SectionName = "Limits";

    /// <summary>
    /// A free (User-level) account (<c>Limits:Free</c>): 1 recipe spin and 1 menu spin per 24 h, 1 saved recipe and 1 saved
    /// menu; no custom menus, cookbooks, meal planner or extra fridges.
    /// </summary>
    public PlanTierLimits Free { get; init; } = new()
    {
        RecipeSpins = 1, MenuSpins = 1, SavedRecipes = 1, SavedMenus = 1, CustomMenus = 0, Cookbooks = 0, PlannerDaysAhead = 0,
        ExtraFridges = 0,
    };

    /// <summary>
    /// A Pro account (<c>Limits:Pro</c>): 9 recipe spins and 9 menu spins per 24 h, 49 saved recipes and 49 saved menus,
    /// 19 custom menus, 19 cookbooks, a meal planner 14 days ahead and 1 extra fridge.
    /// </summary>
    public PlanTierLimits Pro { get; init; } = new()
    {
        RecipeSpins = 9, MenuSpins = 9, SavedRecipes = 49, SavedMenus = 49, CustomMenus = 19, Cookbooks = 19, PlannerDaysAhead = 14,
        ExtraFridges = 1,
    };

    /// <summary>
    /// A Premium account (<c>Limits:Premium</c>): unlimited spins, 99 saved recipes and 99 saved menus, 99 custom menus,
    /// 99 cookbooks, a meal planner 366 days ahead and 3 extra fridges.
    /// </summary>
    public PlanTierLimits Premium { get; init; } = new()
    {
        RecipeSpins = null, MenuSpins = null, SavedRecipes = 99, SavedMenus = 99, CustomMenus = 99, Cookbooks = 99, PlannerDaysAhead = 366,
        ExtraFridges = 3,
    };

    /// <summary>
    /// A Business account (<c>Limits:Business</c>): every account (kitchen) of an organization with an active Business plan,
    /// its company admin included (<see cref="EffectivePlan.IsBusiness"/>). Everything unlimited, with a meal planner 366
    /// days ahead.
    /// </summary>
    public PlanTierLimits Business { get; init; } = new()
    {
        RecipeSpins = null, MenuSpins = null, SavedRecipes = null, SavedMenus = null, CustomMenus = null, Cookbooks = null,
        PlannerDaysAhead = 366, ExtraFridges = null,
    };

    /// <summary>
    /// The effective limits of <paramref name="level"/>, normalised (negative values become 0): Admin and above
    /// <see cref="PlanTierLimits.Unlimited"/>; Premium, Pro and User their tier; a guest (<see cref="RoleLevel.None"/>)
    /// <see cref="PlanTierLimits.Nothing"/>.
    /// </summary>
    public PlanTierLimits For(RoleLevel level) => level switch
    {
        >= RoleLevel.Admin => PlanTierLimits.Unlimited,
        RoleLevel.Premium => (Premium ?? PlanTierLimits.Unlimited).Normalized(),
        RoleLevel.Pro => (Pro ?? PlanTierLimits.Unlimited).Normalized(),
        RoleLevel.User => (Free ?? PlanTierLimits.Unlimited).Normalized(),
        _ => PlanTierLimits.Nothing,
    };

    /// <summary>
    /// The effective limits of an account's plan: <see cref="Business"/> (normalised) for a Business account below Admin,
    /// otherwise <see cref="For(RoleLevel)"/> of its level. Every account-aware limit check uses this overload.
    /// </summary>
    public PlanTierLimits For(EffectivePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.IsBusiness && plan.Level < RoleLevel.Admin
            ? (Business ?? PlanTierLimits.Unlimited).Normalized()
            : For(plan.Level);
    }
}

/// <summary>The limits of one plan tier. Every value is per account; null means unlimited.</summary>
public sealed record PlanTierLimits
{
    /// <summary>No limit on anything (Admin and above).</summary>
    public static PlanTierLimits Unlimited { get; } = new();

    /// <summary>None of the features (a guest).</summary>
    public static PlanTierLimits Nothing { get; } = new()
    {
        RecipeSpins = 0, MenuSpins = 0, SavedRecipes = 0, SavedMenus = 0, CustomMenus = 0, Cookbooks = 0, PlannerDaysAhead = 0,
        ExtraFridges = 0,
    };

    /// <summary>Recipe spins (<c>recipeRound</c> &gt; 0) per rolling 24 hours, or null for unlimited.</summary>
    public int? RecipeSpins { get; init; }

    /// <summary>Menu spins (<c>menuRound</c> &gt; 0) per rolling 24 hours, or null for unlimited.</summary>
    public int? MenuSpins { get; init; }

    /// <summary>Visible saved recipes the account may keep, or null for unlimited.</summary>
    public int? SavedRecipes { get; init; }

    /// <summary>Visible saved menus the account may keep, or null for unlimited.</summary>
    public int? SavedMenus { get; init; }

    /// <summary>Custom (user-built, named) menus the account may keep visible (<c>/me/menus</c>), or null for unlimited. 0 = not included.</summary>
    public int? CustomMenus { get; init; }

    /// <summary>Cookbooks the account may keep visible (<c>/me/cookbooks</c>), or null for unlimited. 0 = not included.</summary>
    public int? Cookbooks { get; init; }

    /// <summary>
    /// How many days after today the meal planner accepts (<c>/me/meal-plan</c>), or null for no horizon. 0 = the planner
    /// is not included. Past dates are never limited.
    /// </summary>
    public int? PlannerDaysAhead { get; init; }

    /// <summary>
    /// Extra (named) fridges the account may keep visible besides the main fridge (<c>/me/fridges</c>), or null for
    /// unlimited. 0 = not included (a single fridge). The main fridge never counts.
    /// </summary>
    public int? ExtraFridges { get; init; }

    /// <summary>A copy with every negative value raised to 0 (null stays null).</summary>
    public PlanTierLimits Normalized() => new()
    {
        RecipeSpins = AtLeastZero(RecipeSpins),
        MenuSpins = AtLeastZero(MenuSpins),
        SavedRecipes = AtLeastZero(SavedRecipes),
        SavedMenus = AtLeastZero(SavedMenus),
        CustomMenus = AtLeastZero(CustomMenus),
        Cookbooks = AtLeastZero(Cookbooks),
        PlannerDaysAhead = AtLeastZero(PlannerDaysAhead),
        ExtraFridges = AtLeastZero(ExtraFridges),
    };

    /// <summary>True when a limit includes its feature: unlimited (null) or above 0.</summary>
    public static bool Includes(int? limit) => limit is null or > 0;

    private static int? AtLeastZero(int? value) => value is { } v ? Math.Max(0, v) : null;
}
