using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Abstractions.Users;

/// <summary>
/// Reads everything a user owns for the GDPR "Download my data" export (Art. 15 access, Art. 20 portability;
/// <c>GET /api/v1/me/export</c>, a JSON download). Read-only, no tracking, no locks. Implemented by domain-data in
/// <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para><b>Rules for the implementation:</b></para>
/// <list type="bullet">
/// <item><b>User-scoped.</b> The <c>userId</c> always comes from the access token. Every query is filtered by that
/// user; nothing of another user is ever included (not even another user's name on a recipe or a reply).</item>
/// <item><b>No secrets.</b> Never include the password hash, security stamp, concurrency stamp, authenticator key,
/// recovery codes, refresh tokens, e-mail confirmation or reset tokens, or any other credential. The export lists
/// facts about them only (2FA on/off and its method, the external sign-in providers by name).</item>
/// <item><b>Everything, hidden included.</b> Items hidden by a plan downgrade (fridges, saved recipes and menus,
/// custom menus, cookbooks) are included with <c>Hidden</c> = true; the user's soft-deleted or moderator-hidden
/// comments are included with their flags. Rows that no longer exist (hard-deleted) are not.</item>
/// <item><b>Names for people.</b> Products and recipes are referenced by id plus a readable name: the product name or
/// recipe title in <c>language</c> when that translation may be shown (status <c>Source</c>, <c>Reviewed</c>, or
/// <c>Machine</c> on a User recipe), else the Bulgarian source; null when the product or recipe no longer exists
/// or is soft-deleted (the id is still exported). The user's <b>own</b> recipes are exported in full, in every
/// language, with each translation's status.</item>
/// <item><b>Order.</b> Every list has a stable order (documented on each record), so two exports of unchanged data are
/// identical. Times are UTC.</item>
/// <item>Split queries are fine; the whole read is one call and needs no transaction.</item>
/// </list>
/// </summary>
public interface IUserDataExportStore
{
    /// <summary>
    /// Everything the user owns, or null when the account does not exist (also when it is soft-deleted: a deleted
    /// account cannot sign in, so it never reaches here).
    /// </summary>
    /// <param name="userId">The account (from the access token).</param>
    /// <param name="language">The language of the readable product names and recipe titles.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<UserDataExport?> GetAsync(Guid userId, Language language, CancellationToken cancellationToken);
}

/// <summary>Everything a user owns (see <see cref="IUserDataExportStore"/>).</summary>
/// <param name="Profile">The account and profile.</param>
/// <param name="Fridges">Every fridge (main first, then extra fridges by <c>CreatedAt</c>, then id), hidden ones included, each with its items.</param>
/// <param name="SavedRecipes">Saved recipes, newest <c>SavedAt</c> first, then recipe id.</param>
/// <param name="SavedMenus">Saved menus, newest <c>SavedAt</c> first, then menu id.</param>
/// <param name="CustomMenus">Custom (user-built, named) menus, by <c>CreatedAt</c>, then id.</param>
/// <param name="Cookbooks">Cookbooks, by <c>CreatedAt</c>, then id.</param>
/// <param name="MealPlan">Meal-plan entries, past and future, by date, slot, position.</param>
/// <param name="ShoppingList">The shopping list.</param>
/// <param name="Recipes">The user's own recipes (<c>AuthorId</c> = the user, not soft-deleted), by <c>CreatedAt</c>, then id.</param>
/// <param name="Comments">The user's comments and replies, by <c>CreatedAt</c>, then id.</param>
/// <param name="Scans">SnapMyFridge scan history (metadata only; no photo is ever stored), newest first.</param>
/// <param name="LegalAcceptances">Every legal-document acceptance row (append-only history), by <c>AcceptedAt</c>, then document.</param>
public sealed record UserDataExport(
    ExportProfile Profile,
    IReadOnlyList<ExportFridge> Fridges,
    IReadOnlyList<ExportSavedRecipe> SavedRecipes,
    IReadOnlyList<ExportSavedMenu> SavedMenus,
    IReadOnlyList<ExportCustomMenu> CustomMenus,
    IReadOnlyList<ExportCookbook> Cookbooks,
    IReadOnlyList<ExportMealPlanEntry> MealPlan,
    ExportShoppingList ShoppingList,
    IReadOnlyList<ExportUserRecipe> Recipes,
    IReadOnlyList<ExportComment> Comments,
    IReadOnlyList<ExportScan> Scans,
    IReadOnlyList<ExportLegalAcceptance> LegalAcceptances)
{
    /// <summary>
    /// The user's recipe ratings (Fork-o-meter votes, <c>RecipeRating</c> rows), newest <c>UpdatedAt</c> first, then recipe
    /// id. Every vote of the user, on any recipe, whatever its visibility now. Never null (empty when none).
    /// </summary>
    public IReadOnlyList<ExportRating> Ratings { get; init; } = [];

    /// <summary>
    /// The account's billing records (subscriptions, payments, refunds, "start now" consents with the stored IP and user
    /// agent, withdrawal notices). Never null (<see cref="ExportBilling.Empty"/> when none). domain-data fills it.
    /// </summary>
    public ExportBilling Billing { get; init; } = ExportBilling.Empty;

    /// <summary>
    /// The Smart Shopping Basket data of the account: its remembered shop per country and the retailer access grants made
    /// <b>directly</b> to the user. Never null (<see cref="ExportShoppingBasket.Empty"/> when none). domain-data fills it.
    /// </summary>
    public ExportShoppingBasket ShoppingBasket { get; init; } = ExportShoppingBasket.Empty;
}

/// <summary>
/// The account's Smart Shopping Basket data. <b>Rules for the store:</b> every <c>UserShoppingPreferences</c> row of the
/// user, and every <c>RetailerAccessGrants</c> row whose <c>UserId</c> is the user. Grants made to the user's organization
/// are the organization's data and are <b>not</b> included; the granting admin is never named.
/// </summary>
/// <param name="Preferences">The remembered shop per country, by <c>CountryCode</c>.</param>
/// <param name="Grants">Direct access grants, by <c>GrantedAt</c>, then grant id.</param>
public sealed record ExportShoppingBasket(
    IReadOnlyList<ExportShoppingPreference> Preferences,
    IReadOnlyList<ExportRetailerGrant> Grants)
{
    /// <summary>No basket data.</summary>
    public static ExportShoppingBasket Empty { get; } = new([], []);
}

/// <summary>The shop the user remembered for a country.</summary>
/// <param name="CountryCode">ISO 3166-1 alpha-2.</param>
/// <param name="RetailerCode">The retailer's code.</param>
/// <param name="RetailerName">The retailer's name.</param>
/// <param name="UpdatedAt">When it was chosen (UTC).</param>
public sealed record ExportShoppingPreference(string CountryCode, string RetailerCode, string RetailerName, DateTime UpdatedAt);

/// <summary>A retailer access grant made directly to the user.</summary>
/// <param name="RetailerCode">The retailer's code.</param>
/// <param name="RetailerName">The retailer's name.</param>
/// <param name="GrantedAt">When it was granted (UTC).</param>
/// <param name="Note">The admin's note on the grant (e.g. "customer number given by the user"), or null.</param>
public sealed record ExportRetailerGrant(string RetailerCode, string RetailerName, DateTime GrantedAt, string? Note);

/// <summary>
/// The account's billing records (Art. 15 / 20). <b>Rules for the store:</b> every row whose <c>UserId</c> is the user
/// (subscriptions, consents, withdrawal requests matched to the user), the payments of those subscriptions and the refunds
/// of those payments. Provider ids are included (they identify the user's own payments at the provider); no card or bank
/// data is stored, so none is exported. Unmatched public-form notices are not linked to an account and are not included.
/// </summary>
/// <param name="Subscriptions">By <c>ContractConcludedAt</c>, then id.</param>
/// <param name="Payments">By <c>PaidAt</c>, then id.</param>
/// <param name="Refunds">By <c>CreatedAt</c>, then id.</param>
/// <param name="Consents">By <c>ConsentedAt</c>, then id.</param>
/// <param name="Withdrawals">By <c>ReceivedAt</c>, then id.</param>
public sealed record ExportBilling(
    IReadOnlyList<ExportSubscription> Subscriptions,
    IReadOnlyList<ExportSubscriptionPayment> Payments,
    IReadOnlyList<ExportRefund> Refunds,
    IReadOnlyList<ExportImmediateStartConsent> Consents,
    IReadOnlyList<ExportWithdrawal> Withdrawals)
{
    /// <summary>No billing records.</summary>
    public static ExportBilling Empty { get; } = new([], [], [], [], []);
}

/// <summary>A subscription contract (every column of <c>Subscription</c> except <c>UserId</c>).</summary>
public sealed record ExportSubscription(
    Guid Id,
    Domain.Billing.PaymentProvider Provider,
    string? ProviderCustomerId,
    string? ProviderSubscriptionId,
    string? ProviderCheckoutId,
    Domain.Billing.RenewalMode RenewalMode,
    Domain.Billing.PaymentMethodType PaymentMethodType,
    Domain.Billing.BillingTier Tier,
    Domain.Billing.BillingPeriod Period,
    Domain.Billing.SubscriptionStatus Status,
    DateTime ContractConcludedAt,
    DateTime? ServiceStartsAt,
    DateTime? ServiceStartedAt,
    DateTime? CurrentPeriodStart,
    DateTime? CurrentPeriodEnd,
    DateTime? CanceledAt,
    DateTime? WithdrawalDeadline)
{
    /// <summary>The price list the subscription was bought at (<c>Subscription.Region</c>). domain-data fills it.</summary>
    public Domain.Billing.PriceRegion Region { get; init; } = Domain.Billing.PriceRegion.Europe;

    /// <summary>Seats (kitchens) of a Business subscription; 1 for personal plans (<c>Subscription.Quantity</c>).</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>When the free trial ends (UTC), or null when there was none (<c>Subscription.TrialEndsAt</c>).</summary>
    public DateTime? TrialEndsAt { get; init; }

    /// <summary>The organization a Business subscription belongs to, or null (<c>Subscription.OrganizationId</c>).</summary>
    public Guid? OrganizationId { get; init; }
}

/// <summary>A payment (every column of <c>SubscriptionPayment</c>).</summary>
public sealed record ExportSubscriptionPayment(
    Guid Id,
    Guid SubscriptionId,
    string? ProviderInvoiceId,
    string? ProviderPaymentRef,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    DateTime PaidAt,
    decimal AmountNet,
    decimal Vat,
    decimal AmountGross,
    string Currency,
    decimal RefundedAmount,
    bool IsInitial);

/// <summary>A refund (every column of <c>Refund</c>; <c>InitiatedBy</c> only says whether an admin issued it, never who).</summary>
public sealed record ExportRefund(
    Guid Id,
    Guid PaymentId,
    Domain.Billing.RefundKind Kind,
    decimal Amount,
    string? Reason,
    bool IssuedByAdmin,
    string? ProviderRefundId,
    Domain.Billing.RefundStatus Status,
    DateTime CreatedAt,
    DateTime? CompletedAt);

/// <summary>A "start now" consent (every column of <c>ImmediateStartConsent</c> except <c>UserId</c>, including the stored IP and user agent).</summary>
public sealed record ExportImmediateStartConsent(
    Guid Id,
    Guid? SubscriptionId,
    string? CheckoutId,
    bool Ticked,
    bool InitiallyTicked,
    DateTime ConsentedAt,
    string WordingVersion,
    string WordingTextHash,
    Language Language,
    Domain.Billing.BillingTier Tier,
    Domain.Billing.BillingPeriod Period,
    decimal QuotedGross,
    string Currency,
    string? Ip,
    string? UserAgent,
    DateTime? ConfirmationSentAt);

/// <summary>A withdrawal notice matched to the account (every column of <c>WithdrawalRequest</c> except <c>UserId</c>).</summary>
public sealed record ExportWithdrawal(
    Guid Id,
    Guid? SubscriptionId,
    Domain.Billing.WithdrawalChannel Channel,
    DateTime ReceivedAt,
    string? Name,
    string? Email,
    string? ContractRef,
    Domain.Billing.WithdrawalStatus Status,
    decimal? CompensationAmount,
    decimal? RefundAmount,
    string? CalculationJson,
    DateTime? AckSentAt,
    DateTime? RefundDueBy);

/// <summary>The account and profile. No credential of any kind.</summary>
/// <param name="UserId">The account id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="EmailConfirmed">Whether the e-mail is confirmed.</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Phone">Phone, or null.</param>
/// <param name="AddressLine">Street address, or null.</param>
/// <param name="City">City, or null.</param>
/// <param name="PostCode">Postcode, or null.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2, or null.</param>
/// <param name="PreferredLanguage">The preferred language, or null.</param>
/// <param name="Level">The stored role level (the plan).</param>
/// <param name="PlanExpiresAt">When a Pro or Premium plan ends (UTC), or null.</param>
/// <param name="RequestedPlan">A pending plan request.</param>
/// <param name="PlanRequestedAt">When it was requested (UTC), or null.</param>
/// <param name="CommentEmails">Whether the user gets e-mails about replies to their comments.</param>
/// <param name="TwoFactorEnabled">Whether 2FA is on.</param>
/// <param name="TwoFactorMethod">The 2FA method, or null.</param>
/// <param name="AvatarKind">The avatar kind.</param>
/// <param name="AvatarPresetId">The preset avatar id, or null.</param>
/// <param name="HasUploadedAvatar">True when an uploaded avatar photo is stored (the storage key is not exported).</param>
/// <param name="ExternalLoginProviders">External sign-in providers linked to the account (provider names only, e.g. <c>Google</c>), sorted.</param>
/// <param name="CreatedAt">When the account was created (UTC).</param>
public sealed record ExportProfile(
    Guid UserId,
    string Email,
    bool EmailConfirmed,
    string? DisplayName,
    string? Phone,
    string? AddressLine,
    string? City,
    string? PostCode,
    string? CountryCode,
    Language? PreferredLanguage,
    RoleLevel Level,
    DateTime? PlanExpiresAt,
    RequestedPlan RequestedPlan,
    DateTime? PlanRequestedAt,
    bool CommentEmails,
    bool TwoFactorEnabled,
    TwoFactorMethod? TwoFactorMethod,
    AvatarKind AvatarKind,
    string? AvatarPresetId,
    bool HasUploadedAvatar,
    IReadOnlyList<string> ExternalLoginProviders,
    DateTime CreatedAt)
{
    /// <summary>
    /// The name of the organization (company) the account belongs to, or null for an ordinary account. Filled by the store
    /// from <c>ApplicationUser.OrganizationId</c>; defaults to null.
    /// </summary>
    public string? OrganizationName { get; init; }

    /// <summary>True when the account holds the <c>CompanyAdmin</c> role of its organization. Defaults to false.</summary>
    public bool IsCompanyAdmin { get; init; }

    /// <summary>The account's price list (<c>ApplicationUser.PriceRegion</c>). domain-data fills it; defaults to Europe.</summary>
    public Domain.Billing.PriceRegion PriceRegion { get; init; } = Domain.Billing.PriceRegion.Europe;

    /// <summary>When the account first started a free trial (UTC), or null (<c>ApplicationUser.TrialUsedAt</c>).</summary>
    public DateTime? TrialUsedAt { get; init; }

    /// <summary>Keeps personal data out of logs.</summary>
    public override string ToString() => "ExportProfile { }";
}

/// <summary>A quantity, flattened (see <see cref="Domain.Common.Quantity"/>).</summary>
/// <param name="Amount">The amount, or null (to taste, unspecified).</param>
/// <param name="AmountMax">The upper bound of a range, or null.</param>
/// <param name="Unit">The unit.</param>
public sealed record ExportQuantity(decimal? Amount, decimal? AmountMax, Unit Unit);

/// <summary>One fridge with its items.</summary>
/// <param name="Id">The fridge id.</param>
/// <param name="Name">The name of an extra fridge; null for the main fridge.</param>
/// <param name="IsMain">True for the main fridge.</param>
/// <param name="IsActive">True for the active fridge (as resolved: exactly one per export).</param>
/// <param name="Hidden">True when hidden by a plan downgrade.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="Items">Its items, by <c>AddedAt</c>, then product id.</param>
public sealed record ExportFridge(
    Guid Id,
    string? Name,
    bool IsMain,
    bool IsActive,
    bool Hidden,
    DateTime CreatedAt,
    IReadOnlyList<ExportFridgeItem> Items);

/// <summary>One fridge item.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="ProductName">Its readable name (see the naming rule), or null.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="ExpiresOn">The best-before date, or null.</param>
/// <param name="Source">How it reached the fridge.</param>
/// <param name="AddedAt">When it was added (UTC).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
public sealed record ExportFridgeItem(
    Guid ProductId,
    string? ProductName,
    ExportQuantity Quantity,
    DateOnly? ExpiresOn,
    FridgeItemSource Source,
    DateTime AddedAt,
    DateTime UpdatedAt);

/// <summary>A saved recipe.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Title">Its readable title, or null.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="Hidden">True when hidden by a plan downgrade.</param>
public sealed record ExportSavedRecipe(Guid RecipeId, string? Title, DateTime SavedAt, bool Hidden);

/// <summary>A recipe rating (one Fork-o-meter vote).</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Title">Its readable title (the same naming rule as <see cref="ExportSavedRecipe.Title"/>), or null.</param>
/// <param name="Stars">The vote, 1..5.</param>
/// <param name="CreatedAt">When the user first voted (UTC).</param>
/// <param name="UpdatedAt">When the user last changed the vote (UTC).</param>
public sealed record ExportRating(Guid RecipeId, string? Title, byte Stars, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>A saved menu (starter, main, dessert).</summary>
/// <param name="MenuId">The menu id.</param>
/// <param name="Name">The user's name for it, or null.</param>
/// <param name="Theme">The theme, or null.</param>
/// <param name="Starter">The starter.</param>
/// <param name="Main">The main course.</param>
/// <param name="Dessert">The dessert.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="Hidden">True when hidden by a plan downgrade.</param>
public sealed record ExportSavedMenu(
    Guid MenuId,
    string? Name,
    string? Theme,
    ExportRecipeRef Starter,
    ExportRecipeRef Main,
    ExportRecipeRef Dessert,
    DateTime SavedAt,
    bool Hidden);

/// <summary>A reference to a recipe.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Title">Its readable title, or null.</param>
public sealed record ExportRecipeRef(Guid RecipeId, string? Title);

/// <summary>A custom (user-built, named) menu.</summary>
/// <param name="Id">The menu id.</param>
/// <param name="Name">Its name.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
/// <param name="Hidden">True when hidden by a plan downgrade.</param>
/// <param name="Items">Its dishes, by position.</param>
public sealed record ExportCustomMenu(
    Guid Id,
    string Name,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    bool Hidden,
    IReadOnlyList<ExportCustomMenuItem> Items);

/// <summary>A dish in a custom menu.</summary>
/// <param name="Position">Its position.</param>
/// <param name="Course">The course it fills.</param>
/// <param name="Recipe">The recipe.</param>
public sealed record ExportCustomMenuItem(int Position, Course Course, ExportRecipeRef Recipe);

/// <summary>A cookbook.</summary>
/// <param name="Id">The cookbook id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">Its description, or null.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
/// <param name="Hidden">True when hidden by a plan downgrade.</param>
/// <param name="Entries">Its entries, by position.</param>
public sealed record ExportCookbook(
    Guid Id,
    string Name,
    string? Description,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    bool Hidden,
    IReadOnlyList<ExportKitchenItem> Entries);

/// <summary>An item a cookbook or the meal plan points to: a recipe, a saved menu or a custom menu.</summary>
/// <param name="Position">Its position in the cookbook or meal-plan slot.</param>
/// <param name="Kind">What it points to.</param>
/// <param name="ItemId">The recipe, saved-menu or custom-menu id.</param>
/// <param name="Title">The recipe's readable title, or the saved or custom menu's name (a saved menu without a name: its theme); null when gone or unnamed.</param>
public sealed record ExportKitchenItem(int Position, KitchenItemKind Kind, Guid ItemId, string? Title);

/// <summary>A meal-plan entry.</summary>
/// <param name="Date">The day.</param>
/// <param name="Slot">The meal.</param>
/// <param name="Item">What is planned.</param>
/// <param name="Servings">The planned servings, or null for the recipe's default.</param>
/// <param name="CreatedAt">When it was planned (UTC).</param>
/// <param name="Time">The planned time of day, or null for none.</param>
public sealed record ExportMealPlanEntry(DateOnly Date, MealSlot Slot, ExportKitchenItem Item, int? Servings, DateTime CreatedAt, TimeOnly? Time = null);

/// <summary>The shopping list.</summary>
/// <param name="Items">Its products, by <c>AddedAt</c>, then product id.</param>
/// <param name="Recipes">The recipes the list was built from, with their servings, by recipe id.</param>
public sealed record ExportShoppingList(IReadOnlyList<ExportShoppingListItem> Items, IReadOnlyList<ExportShoppingListRecipe> Recipes);

/// <summary>A product on the shopping list.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="ProductName">Its readable name, or null.</param>
/// <param name="IsManual">Added by hand (not only from recipes).</param>
/// <param name="IsChecked">Ticked off.</param>
/// <param name="FridgeQuantity">What the fridge held when it was added, or null.</param>
/// <param name="AddedAt">When it was added (UTC).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
/// <param name="Sources">The recipes that need it, by recipe id, then position.</param>
public sealed record ExportShoppingListItem(
    Guid ProductId,
    string? ProductName,
    bool IsManual,
    bool IsChecked,
    ExportQuantity? FridgeQuantity,
    DateTime AddedAt,
    DateTime UpdatedAt,
    IReadOnlyList<ExportShoppingListSource> Sources);

/// <summary>A recipe's need for a shopping-list product.</summary>
/// <param name="Recipe">The recipe.</param>
/// <param name="Quantity">The quantity it needs.</param>
public sealed record ExportShoppingListSource(ExportRecipeRef Recipe, ExportQuantity Quantity);

/// <summary>A recipe the shopping list was built from.</summary>
/// <param name="Recipe">The recipe.</param>
/// <param name="Servings">The servings it was added for.</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
public sealed record ExportShoppingListRecipe(ExportRecipeRef Recipe, int Servings, DateTime UpdatedAt);

/// <summary>One of the user's own recipes, in full.</summary>
/// <param name="Id">The recipe id.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Visibility">Its moderation state and visibility.</param>
/// <param name="RequestedVisibility">A pending private/public switch, or null.</param>
/// <param name="ModerationNote">The moderator's note to the author, or null.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="PrepMinutes">Preparation minutes, or null.</param>
/// <param name="CookMinutes">Cooking minutes, or null.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="BaseServings">Servings the amounts are for.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine, or null.</param>
/// <param name="HasPhoto">True when a photo is stored (the storage key is not exported).</param>
/// <param name="CreatedAt">When it was written (UTC).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
/// <param name="Translations">Title and description in every stored language, by language.</param>
/// <param name="Ingredients">Ingredients, by position.</param>
/// <param name="Steps">Steps, by order.</param>
public sealed record ExportUserRecipe(
    Guid Id,
    string Slug,
    Visibility Visibility,
    Visibility? RequestedVisibility,
    string? ModerationNote,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    int BaseServings,
    Course? Course,
    string? Cuisine,
    bool HasPhoto,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<ExportRecipeText> Translations,
    IReadOnlyList<ExportRecipeIngredient> Ingredients,
    IReadOnlyList<ExportRecipeStep> Steps);

/// <summary>A recipe's title and description in one language.</summary>
/// <param name="Lang">The language.</param>
/// <param name="Title">Title.</param>
/// <param name="Description">Description, or null.</param>
/// <param name="Status">The translation's status (<c>Source</c> for the author's own text).</param>
public sealed record ExportRecipeText(Language Lang, string Title, string? Description, TranslationStatus Status);

/// <summary>An ingredient of the user's recipe.</summary>
/// <param name="Position">Its position.</param>
/// <param name="ProductId">The product.</param>
/// <param name="ProductName">Its readable name, or null.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="IsOptional">Optional ingredient.</param>
/// <param name="Notes">Its note in every stored language, by language.</param>
public sealed record ExportRecipeIngredient(
    int Position,
    Guid ProductId,
    string? ProductName,
    ExportQuantity Quantity,
    bool IsOptional,
    IReadOnlyList<ExportLocalizedText> Notes);

/// <summary>A step of the user's recipe.</summary>
/// <param name="Order">Its order.</param>
/// <param name="Texts">Its text in every stored language, by language.</param>
public sealed record ExportRecipeStep(int Order, IReadOnlyList<ExportLocalizedText> Texts);

/// <summary>A text in one language.</summary>
/// <param name="Lang">The language.</param>
/// <param name="Text">The text.</param>
public sealed record ExportLocalizedText(Language Lang, string Text);

/// <summary>A comment or reply the user wrote.</summary>
/// <param name="Id">The comment id.</param>
/// <param name="Recipe">The recipe it is on.</param>
/// <param name="ThreadId">The top-level comment of its thread, or null when it is one.</param>
/// <param name="ReplyToId">The comment it replies to, or null.</param>
/// <param name="Body">Its text (plain text, as stored).</param>
/// <param name="CreatedAt">When it was posted (UTC).</param>
/// <param name="EditedAt">When it was last edited (UTC), or null.</param>
/// <param name="EditedByAdmin">True when a moderator edited it.</param>
/// <param name="HiddenAt">When a moderator hid it (UTC), or null.</param>
/// <param name="DeletedAt">When it was deleted (UTC), or null.</param>
public sealed record ExportComment(
    Guid Id,
    ExportRecipeRef Recipe,
    Guid? ThreadId,
    Guid? ReplyToId,
    string Body,
    DateTime CreatedAt,
    DateTime? EditedAt,
    bool EditedByAdmin,
    DateTime? HiddenAt,
    DateTime? DeletedAt);

/// <summary>A SnapMyFridge scan (metadata only: no photo is stored, and the model and cost fields are not the user's data).</summary>
/// <param name="Id">The scan id.</param>
/// <param name="CreatedAt">When it was taken (UTC).</param>
/// <param name="Status">Its status.</param>
/// <param name="ImageQuality">The photo problem reported, if any.</param>
/// <param name="ConfirmedAt">When the user confirmed it (UTC), or null.</param>
/// <param name="DetectionCount">How many products were detected.</param>
/// <param name="AddedToFridgeCount">How many detections the user added to the fridge (outcome Accepted or Edited).</param>
public sealed record ExportScan(
    Guid Id,
    DateTime CreatedAt,
    FridgeScanStatus Status,
    ScanImageQuality ImageQuality,
    DateTime? ConfirmedAt,
    int DetectionCount,
    int AddedToFridgeCount);

/// <summary>One accepted legal document.</summary>
/// <param name="Document">The document.</param>
/// <param name="Version">The accepted version.</param>
/// <param name="AcceptedAt">When it was accepted (UTC).</param>
public sealed record ExportLegalAcceptance(ConsentKind Document, string Version, DateTime AcceptedAt);
