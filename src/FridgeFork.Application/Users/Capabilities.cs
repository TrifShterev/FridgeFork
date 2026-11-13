using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users;

/// <summary>
/// The <c>Saves</c> configuration section. Registered as a singleton by the API (bound from configuration), with
/// these defaults when the section is missing.
/// </summary>
public sealed record SavesOptions
{
    public const string SectionName = "Saves";

    /// <summary>The default saved-recipe cap of a free (User-level) account.</summary>
    public const int DefaultFreeRecipeLimit = 10;

    /// <summary>
    /// How many recipes a User-level account may keep saved (<c>Saves:FreeRecipeLimit</c>, default 10). Pro and above
    /// have no cap. Negative values count as 0.
    /// </summary>
    public int FreeRecipeLimit { get; init; } = DefaultFreeRecipeLimit;
}

/// <summary>
/// What the signed-in user may do. Computed on the server from the role level (<c>Capabilities.For</c>), so the
/// web app never re-derives the rules; the server checks them again on every request.
/// </summary>
/// <param name="CanSpinMenus">"Spin the fork!" / "Rewind" on menus (<c>menuRound</c> &gt; 0). User and above.</param>
/// <param name="CanSpinRecipes">"Spin the fork!" / "Rewind" on recipes (<c>recipeRound</c> &gt; 0). Pro and above.</param>
/// <param name="CanSaveRecipes">Save and remove recipes. User and above.</param>
/// <param name="SavedRecipeLimit">The saved-recipe cap: a number for User-level accounts, null (no cap) for Pro and above.</param>
/// <param name="CanSaveMenus">Save menus (and the full dashboard). Pro and above.</param>
/// <param name="CanPrint">Print a recipe or the dashboard. User and above.</param>
/// <param name="CanUseShoppingList">The shopping list (<c>/me/shopping-list</c>): add missing products, tick them off, remove them. User and above.</param>
/// <param name="CanSubmitRecipes">Write recipes for the catalogue (<c>/me/recipes</c>); each one waits for an admin's approval. User and above, with a confirmed e-mail.</param>
/// <param name="CanSearchCatalogue">Catalogue search (<c>GET /recipes/search</c>). Pro and above.</param>
/// <param name="CanWebSearch">AI web search (Phase 4). Pro and above.</param>
/// <param name="CanManageRecipes">Recipe management and translation review (<c>/admin</c>). Admin and above.</param>
/// <param name="CanManageUsers">User management (<c>/admin/users</c>). SuperAdmin only.</param>
/// <param name="CanComment">Post comments and replies on recipes, and edit or delete one's own. User and above.</param>
/// <param name="CanModerateComments">Admin → Comments: edit, hide, delete and restore any comment. Admin and above.</param>
/// <param name="CanSnapFridge">SnapMyFridge: scan a fridge photo (<c>/me/fridge/scans</c>). Pro and above while the feature is on (the beta may raise the level).</param>
/// <param name="SnapFridgeInBeta">SnapMyFridge is in a limited beta that does not include the caller yet, although their plan (Pro and above) will: show "coming soon to your plan", not an upsell. False when <c>canSnapFridge</c> is true, when the feature is off, and below Pro.</param>
/// <param name="SnapFridgeDailyLimit">Scans per UTC day: 3 for Pro (configurable), null (no daily limit) for Premium and above, 0 when the caller cannot scan.</param>
public sealed record CapabilitiesDto(
    bool CanSpinMenus,
    bool CanSpinRecipes,
    bool CanSaveRecipes,
    int? SavedRecipeLimit,
    bool CanSaveMenus,
    bool CanPrint,
    bool CanUseShoppingList,
    bool CanSubmitRecipes,
    bool CanSearchCatalogue,
    bool CanWebSearch,
    bool CanManageRecipes,
    bool CanManageUsers,
    bool CanComment,
    bool CanModerateComments,
    bool CanSnapFridge,
    int? SnapFridgeDailyLimit,
    bool SnapFridgeInBeta);

/// <summary>
/// The capability matrix, the single source of truth (docs/implementation-plan.md, "Roles &amp; Pro"). Each level
/// inherits everything below it: every rule is "at least level X".
/// </summary>
public static class Capabilities
{
    /// <summary>
    /// The capabilities of <paramref name="level"/>, with <paramref name="freeRecipeLimit"/> as the User-level cap.
    /// <paramref name="emailConfirmed"/>: the account's e-mail is confirmed (writing recipes needs it). Every signed-in
    /// caller passes the account's real value (<see cref="For(Abstractions.Auth.UserAccount, SavesOptions, SnapFridgeOptions)"/>).
    /// </summary>
    public static CapabilitiesDto For(
        RoleLevel level,
        int freeRecipeLimit = SavesOptions.DefaultFreeRecipeLimit,
        bool emailConfirmed = true,
        SnapFridgeOptions? snapFridge = null) => new(
        CanSpinMenus: level >= RoleLevel.User,
        CanSpinRecipes: level >= RoleLevel.Pro,
        CanSaveRecipes: level >= RoleLevel.User,
        SavedRecipeLimit: SavedRecipeLimitFor(level, freeRecipeLimit),
        CanSaveMenus: level >= RoleLevel.Pro,
        CanPrint: level >= RoleLevel.User,
        CanUseShoppingList: level >= RoleLevel.User,
        CanSubmitRecipes: level >= RoleLevel.User && emailConfirmed,
        CanSearchCatalogue: level >= RoleLevel.Pro,
        CanWebSearch: level >= RoleLevel.Pro,
        CanManageRecipes: level >= RoleLevel.Admin,
        CanManageUsers: level >= RoleLevel.SuperAdmin,
        CanComment: level >= RoleLevel.User,
        CanModerateComments: level >= RoleLevel.Admin,
        CanSnapFridge: SnapFridgeRules.CanSnap(level, snapFridge ?? DefaultSnapFridge),
        SnapFridgeDailyLimit: SnapFridgeRules.DailyLimitFor(level, snapFridge ?? DefaultSnapFridge),
        SnapFridgeInBeta: SnapFridgeRules.InBeta(level, snapFridge ?? DefaultSnapFridge));

    /// <summary>The SnapMyFridge defaults used when no configured options are passed (on, Pro and above, 3 a day for Pro).</summary>
    private static readonly SnapFridgeOptions DefaultSnapFridge = new();

    /// <summary>The capabilities of <paramref name="level"/> with the configured cap.</summary>
    public static CapabilitiesDto For(RoleLevel level, SavesOptions options, SnapFridgeOptions? snapFridge = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return For(level, options.FreeRecipeLimit, snapFridge: snapFridge);
    }

    /// <summary>The capabilities of an account: its effective level, the configured cap and its e-mail confirmation.</summary>
    public static CapabilitiesDto For(Abstractions.Auth.UserAccount account, SavesOptions options, SnapFridgeOptions? snapFridge = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(options);
        return For(account.Level, options.FreeRecipeLimit, account.EmailConfirmed, snapFridge);
    }

    /// <summary>The saved-recipe cap: null (none) from Pro up, the free limit for User, 0 below (guests cannot save).</summary>
    public static int? SavedRecipeLimitFor(RoleLevel level, int freeRecipeLimit) => level switch
    {
        >= RoleLevel.Pro => null,
        RoleLevel.User => Math.Max(0, freeRecipeLimit),
        _ => 0,
    };
}
