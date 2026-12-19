using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users;

/// <summary>
/// Which recipes the caller may print. On the wire: <c>none</c>, <c>saved</c>, <c>any</c>. Under every rule the author's
/// own approved recipes (public or private) are always printable (the recipe page's <c>isMine</c>).
/// </summary>
public enum RecipePrintRule
{
    /// <summary>No recipe printing (guests and free accounts: the Print button opens the upsell).</summary>
    None = 0,

    /// <summary>Only recipes the caller has saved (Pro; on an unsaved recipe the Print button opens the upsell).</summary>
    Saved = 1,

    /// <summary>Any recipe (Premium and above).</summary>
    Any = 2,
}

/// <summary>
/// What the signed-in user may do. Computed on the server from the role level (<c>Capabilities.For</c>), so the
/// web app never re-derives the rules; the server checks them again on every request. Every limit is per account;
/// <b>null</b> means unlimited.
/// </summary>
/// <param name="CanSpinMenus">"Spin the fork!" / "Rewind" on menus (<c>menuRound</c> &gt; 0). User and above, within <paramref name="MenuSpinLimit"/>.</param>
/// <param name="CanSpinRecipes">"Spin the fork!" / "Rewind" on recipes (<c>recipeRound</c> &gt; 0). User and above, within <paramref name="RecipeSpinLimit"/>.</param>
/// <param name="RecipeSpinLimit">Recipe spins per rolling 24 hours: 1 Free, 9 Pro, null (unlimited) Premium, Business and above, 0 for guests. Usage: <c>GET /me/spins/quota</c>.</param>
/// <param name="MenuSpinLimit">Menu spins per rolling 24 hours: 1 Free, 9 Pro, null (unlimited) Premium, Business and above, 0 for guests.</param>
/// <param name="CanSaveRecipes">Save and remove recipes. User and above.</param>
/// <param name="SavedRecipeLimit">The cap on visible saved recipes: 1 Free, 49 Pro, 99 Premium, null (no cap) Business, Admin and above. The user's own recipes are never counted.</param>
/// <param name="CanSaveMenus">Save and remove menus. User and above.</param>
/// <param name="SavedMenuLimit">The cap on visible saved menus: 1 Free, 49 Pro, 99 Premium, null (no cap) Business, Admin and above.</param>
/// <param name="RecipePrint">
/// Which recipes may be printed: <c>none</c> (Free), <c>saved</c> (Pro: saved recipes only), <c>any</c> (Premium, Business and above).
/// Whatever the rule, the author's own approved recipes (the recipe page's <c>isMine</c> with <c>visibility</c> public or
/// private) are always printable, on every plan.
/// </param>
/// <param name="CanPrintShoppingList">Print the shopping list. User and above.</param>
/// <param name="CanUseShoppingList">The shopping list (<c>/me/shopping-list</c>): add missing products, tick them off, remove them. User and above.</param>
/// <param name="CanSubmitRecipes">Write recipes for the catalogue (<c>/me/recipes</c>); each one waits for an admin's approval. User and above, with a confirmed e-mail.</param>
/// <param name="CanSearchCatalogue">Catalogue search (<c>GET /recipes/search</c>). User and above.</param>
/// <param name="CanManageRecipes">Recipe management and translation review (<c>/admin</c>). Admin and above.</param>
/// <param name="CanManageUsers">User management (<c>/admin/users</c>): create accounts, change plans and soft-delete accounts below Admin. Admin and above.</param>
/// <param name="CanManageAdmins">Admin accounts, restore of a soft-deleted account and permanent erase. SuperAdmin only.</param>
/// <param name="CanComment">Post comments and replies on recipes, and edit or delete one's own. User and above.</param>
/// <param name="CanModerateComments">Admin → Comments: edit, hide, delete and restore any comment. Admin and above.</param>
/// <param name="CanSnapFridge">SnapMyFridge: scan a fridge photo (<c>/me/fridge/scans</c>). Pro and above while the feature is on (the beta may raise the level).</param>
/// <param name="SnapFridgeDailyLimit">Scans per rolling 24 hours: 9 for Pro (configurable), null (no limit) for Premium, Business and above, 0 when the caller cannot scan.</param>
/// <param name="SnapFridgeInBeta">SnapMyFridge is in a limited beta that does not include the caller yet, although their plan (Pro and above) will: show "coming soon to your plan", not an upsell. False when <c>canSnapFridge</c> is true, when the feature is off, and below Pro.</param>
/// <param name="CanBuildMenus">My Kitchen → Menus: create and edit named custom menus (<c>/me/menus</c>). Pro and above (<paramref name="CustomMenuLimit"/> null or above 0); otherwise show the locked card.</param>
/// <param name="CustomMenuLimit">The cap on visible custom menus: 0 Free, 19 Pro, 99 Premium, null (no cap) Business, Admin and above.</param>
/// <param name="CanUseCookbooks">My Kitchen → Cookbooks (<c>/me/cookbooks</c>). Pro and above (<paramref name="CookbookLimit"/> null or above 0).</param>
/// <param name="CookbookLimit">The cap on visible cookbooks: 0 Free, 19 Pro, 99 Premium, null (no cap) Business, Admin and above.</param>
/// <param name="CanUsePlanner">My Kitchen → Planner (<c>/me/meal-plan</c>). Pro and above (<paramref name="PlannerDaysAhead"/> null or above 0).</param>
/// <param name="PlannerDaysAhead">How many days after today can be planned: 0 Free, 14 Pro, 366 Premium and Business, null (no horizon) Admin and above. Past days are never limited.</param>
/// <param name="CanSaveFridges">Save the fridge as an extra, named fridge and switch between fridges (<c>/me/fridges</c>). Pro and above (<paramref name="ExtraFridgeLimit"/> null or above 0); a free account sees the upsell, a guest the plans gate.</param>
/// <param name="ExtraFridgeLimit">The cap on visible extra fridges besides the main fridge: 0 guests and Free, 1 Pro, 3 Premium, null (no cap) Business, Admin and above.</param>
/// <param name="CanRateRecipes">Rate public recipes 1..5 on the Fork-o-meter (<c>PUT /me/recipe-ratings/{id}</c>), except one's own. User and above; guests see the average and get the sign-in gate when they click a fork.</param>
/// <param name="CanManageCompanyUsers">
/// The Company area (<c>/company/*</c>): create the company's accounts, change their plans, soft-delete them, view and edit
/// their fridges, view their menus and meal plans and build their shopping lists. Only a company admin (the
/// <c>CompanyAdmin</c> role, outside the ladder) of an <b>active</b> organization; never derived from the level.
/// </param>
/// <param name="CanModerateCompanyRecipes">
/// Company → Submissions: approve or reject the company members' <b>private</b> recipes (the company admin's own
/// included). The same rule as <paramref name="CanManageCompanyUsers"/>.
/// </param>
/// <param name="CanManageOrganizations">Admin → Organizations: create, edit, deactivate and delete companies and their company admins. SuperAdmin only.</param>
/// <param name="CanUseSmartBasket">
/// Smart Shopping Basket ("Shop missing products", <c>/me/shopping-basket</c>): hand the shopping list off to a retailer's own
/// site. True when <paramref name="SmartBasketEnabled"/> is true and the plan is Pro or above; below Pro (while it is on)
/// show the locked card with the Pro upsell.
/// </param>
/// <param name="SmartBasketEnabled">
/// The Smart Shopping Basket is switched on <b>for this caller</b>, whatever their plan: their active company's override
/// ("always on" / "always off") when it has one, else the global switch an Admin saved, else <c>ShoppingBasket:Enabled</c>
/// (off in production until an Admin switches it on). When false, hide the basket entry points (button, upsell card, page)
/// instead of showing the Pro upsell; when true and <paramref name="CanUseSmartBasket"/> is false, the caller is below Pro
/// (show the upsell).
/// </param>
/// <param name="CanManageAi">
/// SuperAdmin → AI Management (<c>/admin/ai</c>): AI models, feature routes, global AI settings, model tests and usage. SuperAdmin
/// only (signed in with TOTP); show the nav link only when true.
/// </param>
/// <param name="CanReviewNutrition">
/// Admin → Nutrition (<c>/admin/nutrition</c>): the product-to-food review queue, densities, unit weights, previews and the
/// review progress. Admin and above, the same visibility as the allergen review; shown <b>whatever</b> the public
/// nutrition switch says, because the review happens before launch.
/// </param>
/// <param name="HasBusinessPlan">
/// The account belongs to an organization with an active Business plan (Business, organization active, not expired): it
/// has the Business limits (everything unlimited, planner 366 days) and Premium's features, whatever its own plan. Company
/// members and the company admin alike. Its own plan cannot be bought or changed while it is in an organization.
/// </param>
/// <param name="CanSeeNutrition">
/// Public nutrition (calories and macros on the recipe page, the card badge, the JSON-LD block) is switched on <b>for this
/// caller</b>: the <c>nutrition</c> feature switch (their active company's override, else the global switch an Admin saved,
/// else <c>Nutrition:Enabled</c>, off until launch). Every plan alike (guests too, through the null/present
/// <c>nutrition</c> fields). Independent of <paramref name="CanReviewNutrition"/>. The responses already leave nutrition
/// out while it is false; use this flag only to hide nutrition-related UI (e.g. "How we calculate").
/// </param>
public sealed record CapabilitiesDto(
    bool CanSpinMenus,
    bool CanSpinRecipes,
    int? RecipeSpinLimit,
    int? MenuSpinLimit,
    bool CanSaveRecipes,
    int? SavedRecipeLimit,
    bool CanSaveMenus,
    int? SavedMenuLimit,
    RecipePrintRule RecipePrint,
    bool CanPrintShoppingList,
    bool CanUseShoppingList,
    bool CanSubmitRecipes,
    bool CanSearchCatalogue,
    bool CanManageRecipes,
    bool CanManageUsers,
    bool CanManageAdmins,
    bool CanComment,
    bool CanModerateComments,
    bool CanSnapFridge,
    int? SnapFridgeDailyLimit,
    bool SnapFridgeInBeta,
    bool CanBuildMenus,
    int? CustomMenuLimit,
    bool CanUseCookbooks,
    int? CookbookLimit,
    bool CanUsePlanner,
    int? PlannerDaysAhead,
    bool CanSaveFridges,
    int? ExtraFridgeLimit,
    bool CanRateRecipes,
    bool CanManageCompanyUsers,
    bool CanModerateCompanyRecipes,
    bool CanManageOrganizations,
    bool CanUseSmartBasket,
    bool SmartBasketEnabled,
    bool CanManageAi,
    bool CanReviewNutrition,
    bool HasBusinessPlan = false,
    bool CanSeeNutrition = false);

/// <summary>
/// The capability matrix, the single source of truth (docs/implementation-plan.md, "Roles &amp; Pro"). Each level
/// inherits everything below it: every rule is "at least level X". The numbers come from <see cref="PlanLimitsOptions"/>.
/// </summary>
public static class Capabilities
{
    /// <summary>The plan limits used when no configured options are passed (the defaults of <see cref="PlanLimitsOptions"/>).</summary>
    private static readonly PlanLimitsOptions DefaultLimits = new();

    /// <summary>The SnapMyFridge defaults used when no configured options are passed (on, Pro and above, 9 per 24 h for Pro).</summary>
    private static readonly SnapFridgeOptions DefaultSnapFridge = new();

    /// <summary>The Smart Shopping Basket defaults used when no configured options are passed (on).</summary>
    private static readonly ShoppingBasketOptions DefaultShoppingBasket = new();

    /// <summary>
    /// The capabilities of <paramref name="level"/>. <paramref name="emailConfirmed"/>: the account's e-mail is confirmed
    /// (writing recipes needs it). Every signed-in caller passes the account's real value
    /// (<see cref="For(Abstractions.Auth.UserAccount, PlanLimitsOptions, SnapFridgeOptions, ShoppingBasketOptions, bool?, bool)"/>).
    /// <paramref name="smartBasketEnabled"/>: the caller's effective Smart Shopping Basket switch
    /// (<see cref="Features.IFeatureAvailability"/>); when null, <paramref name="shoppingBasket"/>'s <c>Enabled</c> is used.
    /// </summary>
    public static CapabilitiesDto For(
        RoleLevel level,
        PlanLimitsOptions? limits = null,
        bool emailConfirmed = true,
        SnapFridgeOptions? snapFridge = null,
        ShoppingBasketOptions? shoppingBasket = null,
        bool? smartBasketEnabled = null,
        bool nutritionEnabled = false) =>
        For(EffectivePlan.Of(level), limits, emailConfirmed, snapFridge, shoppingBasket, smartBasketEnabled, nutritionEnabled);

    /// <summary>
    /// The capabilities of an effective plan (<see cref="EffectivePlan"/>): the limits are <see cref="PlanLimitsOptions.For(EffectivePlan)"/>
    /// (the Business tier for a Business account); the features (printing, SnapMyFridge, the Smart Shopping Basket) follow
    /// <see cref="EffectivePlan.FeatureLevel"/> (Premium for a Business account); staff rights follow the ladder level only.
    /// </summary>
    public static CapabilitiesDto For(
        EffectivePlan plan,
        PlanLimitsOptions? limits = null,
        bool emailConfirmed = true,
        SnapFridgeOptions? snapFridge = null,
        ShoppingBasketOptions? shoppingBasket = null,
        bool? smartBasketEnabled = null,
        bool nutritionEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var level = plan.Level;
        var featureLevel = plan.FeatureLevel;
        var tier = (limits ?? DefaultLimits).For(plan);
        var snap = snapFridge ?? DefaultSnapFridge;
        var basketOn = smartBasketEnabled ?? (shoppingBasket ?? DefaultShoppingBasket).Enabled;
        var signedIn = level >= RoleLevel.User;
        return new CapabilitiesDto(
            CanSpinMenus: signedIn,
            CanSpinRecipes: signedIn,
            RecipeSpinLimit: tier.RecipeSpins,
            MenuSpinLimit: tier.MenuSpins,
            CanSaveRecipes: signedIn,
            SavedRecipeLimit: tier.SavedRecipes,
            CanSaveMenus: signedIn,
            SavedMenuLimit: tier.SavedMenus,
            RecipePrint: RecipePrintFor(featureLevel),
            CanPrintShoppingList: signedIn,
            CanUseShoppingList: signedIn,
            CanSubmitRecipes: signedIn && emailConfirmed,
            CanSearchCatalogue: signedIn,
            CanManageRecipes: level >= RoleLevel.Admin,
            CanManageUsers: level >= RoleLevel.Admin,
            CanManageAdmins: level >= RoleLevel.SuperAdmin,
            CanComment: signedIn,
            CanModerateComments: level >= RoleLevel.Admin,
            CanSnapFridge: SnapFridgeRules.CanSnap(featureLevel, snap),
            SnapFridgeDailyLimit: SnapFridgeRules.DailyLimitFor(plan, snap),
            SnapFridgeInBeta: SnapFridgeRules.InBeta(featureLevel, snap),
            CanBuildMenus: signedIn && PlanTierLimits.Includes(tier.CustomMenus),
            CustomMenuLimit: tier.CustomMenus,
            CanUseCookbooks: signedIn && PlanTierLimits.Includes(tier.Cookbooks),
            CookbookLimit: tier.Cookbooks,
            CanUsePlanner: signedIn && PlanTierLimits.Includes(tier.PlannerDaysAhead),
            PlannerDaysAhead: tier.PlannerDaysAhead,
            CanSaveFridges: signedIn && PlanTierLimits.Includes(tier.ExtraFridges),
            ExtraFridgeLimit: tier.ExtraFridges,
            CanRateRecipes: signedIn,
            CanManageCompanyUsers: false,
            CanModerateCompanyRecipes: false,
            CanManageOrganizations: level >= RoleLevel.SuperAdmin,
            CanUseSmartBasket: ShoppingBasketAccess.CanUse(featureLevel, basketOn),
            SmartBasketEnabled: basketOn,
            CanManageAi: level >= RoleLevel.SuperAdmin,
            CanReviewNutrition: level >= RoleLevel.Admin,
            HasBusinessPlan: plan.IsBusiness,
            CanSeeNutrition: nutritionEnabled);
    }

    /// <summary>
    /// The capabilities of an account: its effective plan (level, plus the Business tier of an active Business organization),
    /// the configured limits, its e-mail confirmation and, for a company
    /// admin of an active organization, the company tools. <paramref name="smartBasketEnabled"/>: the account's effective
    /// Smart Shopping Basket switch (<see cref="Features.FeatureAvailabilityExtensions.SmartBasketForAsync"/>); null falls
    /// back to <paramref name="shoppingBasket"/>.
    /// </summary>
    public static CapabilitiesDto For(
        Abstractions.Auth.UserAccount account,
        PlanLimitsOptions limits,
        SnapFridgeOptions? snapFridge = null,
        ShoppingBasketOptions? shoppingBasket = null,
        bool? smartBasketEnabled = null,
        bool nutritionEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(limits);
        var companyAdmin = account.IsCompanyAdmin && account.OrganizationActive;
        return For(EffectivePlan.For(account), limits, account.EmailConfirmed, snapFridge, shoppingBasket, smartBasketEnabled, nutritionEnabled) with
        {
            CanManageCompanyUsers = companyAdmin,
            CanModerateCompanyRecipes = companyAdmin,
        };
    }

    /// <summary>Which recipes <paramref name="level"/> may print: none below Pro, saved ones for Pro, any from Premium up.</summary>
    public static RecipePrintRule RecipePrintFor(RoleLevel level) => level switch
    {
        >= RoleLevel.Premium => RecipePrintRule.Any,
        RoleLevel.Pro => RecipePrintRule.Saved,
        _ => RecipePrintRule.None,
    };
}
