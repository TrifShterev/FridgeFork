using FridgeFork.Domain.Moderation;

namespace FridgeFork.Application.Abstractions.Auditing;

/// <summary>
/// Appends <see cref="AuditLog"/> rows. Implemented by domain-data, registered <b>scoped</b> by
/// <c>AddPersistence()</c>.
/// <para>
/// <see cref="WriteAsync"/> commits the row immediately in its own unit of work: it must save <b>only</b> the new
/// audit row, never other pending changes of a shared DbContext (use a separate context instance or a direct
/// insert). <see cref="AuditLog.At"/> is set from the injected <see cref="TimeProvider"/> (UTC).
/// Commands that change data <i>and</i> audit (approvals, undo) write their audit row inside their own
/// transaction instead; see <see cref="Admin.ITranslationApprovalStore"/>.
/// </para>
/// </summary>
public interface IAuditLogWriter
{
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken);
}

/// <summary>One audit event. Never put passwords, tokens or e-mail addresses in any field.</summary>
/// <param name="ActorId">The acting user, or null for anonymous events (e.g. a failed login for an unknown name).</param>
/// <param name="Action">A stable action code from <see cref="AuditActions"/> (max 64 chars).</param>
/// <param name="TargetType">The target kind, e.g. "Recipe", "ApprovalBatch", "User" (max 64 chars).</param>
/// <param name="TargetId">The target id as text (max 64 chars).</param>
/// <param name="Ip">The caller's IP address (IPv4/IPv6 text, max 45 chars).</param>
/// <param name="DetailsJson">Optional structured details as JSON (max 4,000 chars).</param>
public sealed record AuditEntry(
    Guid? ActorId,
    string Action,
    string? TargetType = null,
    string? TargetId = null,
    string? Ip = null,
    string? DetailsJson = null);

/// <summary>The acting admin or user of a command, for auditing.</summary>
/// <param name="ActorId">The user id from the access token (never from the request body or URL).</param>
/// <param name="Ip">The caller's IP address, or null.</param>
public sealed record ActorContext(Guid ActorId, string? Ip);

/// <summary>Stable <see cref="AuditLog.Action"/> codes.</summary>
public static class AuditActions
{
    public const string Login = "auth.login";
    public const string LoginFailed = "auth.login-failed";
    public const string Lockout = "auth.lockout";
    public const string Logout = "auth.logout";

    /// <summary>
    /// A replaced refresh token was presented again and the session ended (details: reason <c>window-expired</c>,
    /// <c>successor-used</c>, <c>superseded</c> (a sibling that lost), <c>admin</c>, <c>grace-off</c>, <c>revoked</c> or
    /// <c>account-disabled</c>).
    /// </summary>
    public const string RefreshReuse = "auth.refresh-reuse";

    /// <summary>
    /// A just replaced refresh token was accepted once more within <c>AuthSettings.RefreshReuseGrace</c> (details: seconds
    /// since the replacement).
    /// </summary>
    public const string RefreshGrace = "auth.refresh-grace";

    public const string SessionIdleExpired = "auth.session-idle-expired";
    public const string TwoFactorEnrolled = "auth.2fa-enrolled";
    public const string PasswordChanged = "auth.password-changed";
    public const string RoleChanged = "auth.role-changed";
    public const string UserCreated = "users.create";

    /// <summary>An admin changed an account's price region (details: the region before and after).</summary>
    public const string PriceRegionChanged = "users.price-region";

    /// <summary>An admin soft-deleted an account (it can no longer sign in; details: its level).</summary>
    public const string UserSoftDeleted = "users.soft-delete";

    /// <summary>A SuperAdmin restored a soft-deleted account.</summary>
    public const string UserRestored = "users.restore";

    /// <summary>
    /// A user deleted their own account (<c>DELETE /me</c>: a soft delete with <c>DeletedBy</c> = the user; details: its
    /// level and the number of sessions ended, never personal data).
    /// </summary>
    public const string UserSelfDeleted = "users.self-delete";

    /// <summary>
    /// A SuperAdmin permanently erased a soft-deleted account (details: its level and content counts only; never the
    /// e-mail, name or any other personal data). The target id stays as the entity id.
    /// </summary>
    public const string UserErased = "users.erase";

    /// <summary>A Pro or Premium user moved their own plan down (details: levels before and after).</summary>
    public const string PlanDowngraded = "account.plan-downgraded";

    /// <summary>
    /// A verified, paid webhook gave the account its plan (actor null: the payment provider; details: subscription, tier,
    /// period end, payment kind). A role change, so it is audited.
    /// </summary>
    public const string BillingAccessGranted = "billing.access-granted";

    /// <summary>A subscription ended at the provider and the paid role was removed (actor null; details: subscription, reason).</summary>
    public const string BillingAccessEnded = "billing.access-ended";

    /// <summary>
    /// The end of a running paid plan moved because the renewal was stopped or turned back on (actor null; details:
    /// subscription, expiry before and after, reason <c>canceled</c> / <c>resumed</c>): a cancelled subscription ends exactly
    /// at the period end, a renewing one keeps the late-payment grace.
    /// </summary>
    public const string BillingAccessEndChanged = "billing.access-end-changed";

    /// <summary>
    /// The renewal of a subscription was stopped: by its user, or because the account is deleted (details: access until; for a
    /// deleted account also the reason, and no actor when the billing job did it).
    /// </summary>
    public const string BillingSubscriptionCanceled = "billing.subscription-canceled";

    /// <summary>A user turned the renewal of their subscription back on (details: subscription).</summary>
    public const string BillingSubscriptionResumed = "billing.subscription-resumed";

    /// <summary>
    /// A statutory withdrawal notice was received and processed (actor: the user, the recording admin, or null for the
    /// public form; details: withdrawal id, channel, status, refund and compensation amounts; never the name or e-mail).
    /// </summary>
    public const string BillingWithdrawalReceived = "billing.withdrawal-received";

    /// <summary>An admin issued a service-defect or goodwill refund (details: payment, kind, amount, end access; the reason).</summary>
    public const string BillingRefundIssued = "billing.refund-issued";

    /// <summary>An admin looked at a user's billing records (details: none). Admin reads of payment data are audited.</summary>
    public const string BillingViewed = "billing.viewed";

    /// <summary>An admin opened the withdrawal queue (details: page, overdue filter).</summary>
    public const string BillingWithdrawalQueueViewed = "billing.withdrawal-queue-viewed";

    /// <summary>A paid prepaid year whose start was deferred began (actor null; details: subscription, access until).</summary>
    public const string BillingPrepaidStarted = "billing.prepaid-started";

    /// <summary>A user moved a subscription down (free = renewal stopped; Premium → Pro at renewal) through <c>PUT /me/plan</c>.</summary>
    public const string BillingPlanChangeScheduled = "billing.plan-change-scheduled";

    /// <summary>A free trial started (actor null for a webhook; details: subscription, trial end, renewal mode).</summary>
    public const string BillingTrialStarted = "billing.trial-started";

    /// <summary>A prepaid trial ended unpaid (actor null; details: subscription, trial end).</summary>
    public const string BillingTrialLapsed = "billing.trial-lapsed";

    /// <summary>
    /// A prepaid payment that buys nothing: an admin should give it back (actor null; target: the subscription; details: payment,
    /// reason, user, amount, currency, time). <c>reason</c>: <c>year-already-paid</c> (the pay link of a trial was used twice) or
    /// <c>contract-over</c> (the money came after the contract was withdrawn or had ended). Once per payment. The plan and its end
    /// do not change.
    /// </summary>
    public const string BillingDuplicatePayment = "billing.duplicate-payment";

    /// <summary>
    /// A renewal or first invoice (also the first charge after a free trial, or a Business kitchen proration) could not be
    /// charged; the provider retries (actor null; details: invoice id, amount, currency, organization). Once per failed
    /// invoice: the provider's retries of the same invoice are not audited again.
    /// </summary>
    public const string BillingPaymentFailed = "billing.payment-failed";

    /// <summary>A SuperAdmin sent an organization's Owner a Business checkout link (details: kitchens, period, region).</summary>
    public const string BusinessCheckoutSent = "organizations.business-checkout-sent";

    /// <summary>A SuperAdmin changed the paid kitchens of a Business subscription (details: <c>from</c>, <c>to</c>).</summary>
    public const string BusinessKitchensChanged = "organizations.business-kitchens-changed";

    /// <summary>A SuperAdmin cancelled a Business subscription at the period end (details: subscription, ends at).</summary>
    public const string BusinessCanceled = "organizations.business-canceled";

    /// <summary>
    /// The organization's Business plan changed from a provider event (actor null; details: subscription, status, and the
    /// kitchens and expiry before and after).
    /// </summary>
    public const string BusinessPlanSynced = "organizations.business-plan-synced";

    /// <summary>A user accepted changed legal documents (details: the version and the documents; no personal data).</summary>
    public const string LegalAccepted = "account.legal-accepted";

    /// <summary>A user downloaded all their data (<c>GET /me/export</c>; details: the language and the file's schema version).</summary>
    public const string DataExported = "account.data-exported";

    /// <summary>A person signed up (details: plan, provider; never the e-mail or phone).</summary>
    public const string UserRegistered = "user.registered";

    /// <summary>The owner confirmed the account's e-mail with the link.</summary>
    public const string EmailConfirmed = "auth.email-confirmed";

    /// <summary>A user turned on 2FA (self-service).</summary>
    public const string TwoFactorEnabled = "auth.2fa-enabled";

    /// <summary>A user turned off 2FA (self-service; never Admin+).</summary>
    public const string TwoFactorDisabled = "auth.2fa-disabled";

    /// <summary>A user replaced their recovery codes.</summary>
    public const string RecoveryCodesGenerated = "auth.recovery-codes-generated";

    /// <summary>An SMS code was sent (details: purpose <c>enrolment</c> or <c>sign-in</c>; never the number or the code).</summary>
    public const string TwoFactorSmsSent = "auth.2fa-sms-sent";

    /// <summary>A sign-in used a recovery code instead of a TOTP code.</summary>
    public const string RecoveryCodeUsed = "auth.recovery-code-used";

    /// <summary>
    /// An external sign-in was refused (reasons <c>admin</c>, <c>disabled</c>, <c>email-exists</c>), or connecting a provider to
    /// an account was (<c>link-admin</c>, <c>link-disabled</c>, <c>link-email-unconfirmed</c>, <c>link-login-taken</c>, <c>link-provider-linked</c>,
    /// <c>link-session-ended</c>). The details also hold the provider (<c>method</c>), never whose login it is.
    /// </summary>
    public const string ExternalLoginRefused = "auth.external-refused";

    /// <summary>A user connected an external sign-in provider to their account (details: the provider as <c>method</c>).</summary>
    public const string ExternalLoginLinked = "auth.external-linked";

    /// <summary>A user disconnected an external sign-in provider (details: the provider as <c>method</c>, how many other sessions ended).</summary>
    public const string ExternalLoginUnlinked = "auth.external-unlinked";

    public const string TranslationEdit = "translations.edit";
    public const string TranslationsApprove = "translations.approve";
    public const string TranslationsUnapprove = "translations.unapprove";
    public const string ApprovalBatchUndo = "translations.undo-batch";
    public const string RecipeClassify = "recipes.classify";
    public const string RecipeCreate = "recipes.create";
    public const string RecipeUpdate = "recipes.update";
    public const string RecipeDelete = "recipes.delete";
    public const string RecipeRestore = "recipes.restore";

    /// <summary>An admin uploaded or replaced a recipe's photo (details: slug, new and previous key, whether a credit was given).</summary>
    public const string RecipePhotoSet = "recipes.photo.set";

    /// <summary>An admin removed a recipe's photo (details: slug and the removed key); the stock-photo worker may refill it.</summary>
    public const string RecipePhotoRemove = "recipes.photo.remove";
    public const string CatalogueReload = "catalogue.reload";

    /// <summary>
    /// An admin approved a user-submitted recipe (it becomes public or private, as the author asked), or an author's
    /// request to switch an approved one between private and public (details: slug, author, the visibility it got and
    /// <c>kind</c> = <c>newRecipe</c> | <c>visibilityChange</c>).
    /// </summary>
    public const string UserRecipeApprove = "user-recipes.approve";

    /// <summary>An admin rejected a user-submitted recipe with a note.</summary>
    public const string UserRecipeReject = "user-recipes.reject";

    /// <summary>An admin re-ran the machine translation of a user-submitted recipe.</summary>
    public const string UserRecipeRetryTranslation = "user-recipes.retry-translation";

    /// <summary>
    /// An admin declined an author's request to switch an approved user recipe between private and public (the recipe
    /// keeps its visibility; details: slug, author, the requested visibility and the note).
    /// </summary>
    public const string UserRecipeDeclineVisibility = "user-recipes.decline-visibility";

    // ---------------------------------------------------------------- Organizations and their Owners (role CompanyAdmin)

    /// <summary>A SuperAdmin created an organization (details: name, registry id, country).</summary>
    public const string OrganizationCreate = "organizations.create";

    /// <summary>A SuperAdmin changed an organization (details: the values before and after).</summary>
    public const string OrganizationUpdate = "organizations.update";

    /// <summary>A SuperAdmin deactivated an organization (its company tools close at once).</summary>
    public const string OrganizationDeactivate = "organizations.deactivate";

    /// <summary>A SuperAdmin reactivated an organization.</summary>
    public const string OrganizationReactivate = "organizations.reactivate";

    /// <summary>A SuperAdmin deleted an empty organization.</summary>
    public const string OrganizationDelete = "organizations.delete";

    /// <summary>A SuperAdmin created an Owner account (details: the organization, its user limit; never the e-mail or password).</summary>
    public const string CompanyAdminCreate = "company-admins.create";

    /// <summary>
    /// A SuperAdmin made an existing member an Owner (details: the organization, <c>planBefore</c>, <c>userLimitBefore</c>,
    /// <c>userLimit</c>, <c>replacedUserId</c>, <c>accountsMoved</c>, <c>subscriptionsMoved</c>, <c>sessionsEnded</c>).
    /// </summary>
    public const string CompanyAdminAssign = "company-admins.assign";

    /// <summary>
    /// A SuperAdmin took the CompanyAdmin role away (the account stays a member; its sessions end). Details: the organization,
    /// <c>successorId</c> (the Owner who took over, or null), <c>accountsMoved</c>, <c>subscriptionsMoved</c>, <c>sessionsEnded</c>.
    /// </summary>
    public const string CompanyAdminRevoke = "company-admins.revoke";

    /// <summary>A SuperAdmin changed an Owner's user limit (details: organization, <c>from</c>, <c>to</c>).</summary>
    public const string CompanyAdminUserLimitChanged = "company-admins.user-limit-changed";

    /// <summary>An Owner created an account in their company (details: organization, plan).</summary>
    public const string CompanyUserCreate = "company.users.create";

    /// <summary>An Owner changed a member's plan (details: organization, levels before and after).</summary>
    public const string CompanyUserPlanChanged = "company.users.plan-changed";

    /// <summary>An Owner soft-deleted a member (details: organization, level).</summary>
    public const string CompanyUserSoftDelete = "company.users.soft-delete";

    /// <summary>An Owner added products to a member's fridge (details: organization, fridge, counts).</summary>
    public const string CompanyFridgeItemsAdd = "company.fridge.items-add";

    /// <summary>An Owner changed an item of a member's fridge (details: organization, fridge, product).</summary>
    public const string CompanyFridgeItemUpdate = "company.fridge.item-update";

    /// <summary>An Owner removed an item from a member's fridge (details: organization, fridge, product).</summary>
    public const string CompanyFridgeItemRemove = "company.fridge.item-remove";

    /// <summary>An Owner put missing products on a member's shopping list (details: organization, fridge, sources, counts).</summary>
    public const string CompanyShoppingListBuild = "company.shopping-list.build";

    /// <summary>An admin edited a comment's text.</summary>
    public const string CommentEdit = "comments.edit";

    /// <summary>An admin hid a comment from the public page.</summary>
    public const string CommentHide = "comments.hide";

    /// <summary>An admin showed a hidden comment again.</summary>
    public const string CommentUnhide = "comments.unhide";

    /// <summary>An admin soft-deleted a comment.</summary>
    public const string CommentDelete = "comments.delete";

    /// <summary>An admin restored a deleted comment.</summary>
    public const string CommentRestore = "comments.restore";

    /// <summary>An admin added a retailer (Smart Shopping Basket; details: code, name, country, kind, visibility, hosts).</summary>
    public const string RetailerCreated = "retailers.create";

    /// <summary>An admin changed a retailer (details: each changed field before and after).</summary>
    public const string RetailerUpdated = "retailers.update";

    /// <summary>An admin granted a restricted retailer to a user or an organization (details: retailer code and the target id; never an e-mail).</summary>
    public const string RetailerAccessGranted = "retailers.grant";

    /// <summary>An admin revoked a retailer access grant (details: retailer code and the target id).</summary>
    public const string RetailerAccessRevoked = "retailers.revoke";

    /// <summary>An admin reviewed or edited a product's shop hints (search term per language, typical pack).</summary>
    public const string ProductShopHintsReviewed = "products.shop-hints-reviewed";

    /// <summary>An admin corrected a product's names (details: per language the old and new name and translation status).</summary>
    public const string ProductNamesUpdated = "products.names-updated";

    /// <summary>
    /// An admin confirmed a product's EU allergens (details: old and new allergen codes, the status before, the AI draft
    /// confidence). An empty new list means "contains none of the 14".
    /// </summary>
    public const string ProductAllergensReviewed = "products.allergens-reviewed";

    // ---------------------------------------------------------------- Nutrition review (Admin). The family filters as "nutrition".

    /// <summary>
    /// An admin changed a product's nutrition data in Admin → Nutrition (target: Product / id; details: <c>change</c> =
    /// confirm, change-food, no-match, negligible, density, unit-weight, unit-weight-delete or reset; the profile
    /// <c>before</c> and <c>after</c> (status, method, food id, negligible, density); unit-weight changes add the unit and
    /// its grams, source and status before and after; <c>bulk: true</c> for a bulk confirmation).
    /// </summary>
    public const string NutritionProductReviewed = "nutrition.product-reviewed";

    /// <summary>
    /// An admin hid or showed a recipe's nutrition for the public (target: Recipe / id; details: <c>hidden</c>,
    /// <c>hiddenBefore</c>, the stored <c>status</c>, <c>needsReview</c>, <c>energyKcal</c> and <c>calcVersion</c>). Written
    /// also when the flag already had that value.
    /// </summary>
    public const string NutritionRecipeHidden = "nutrition.recipe-hidden";

    /// <summary>
    /// An admin accepted a recipe's flagged nutrition values, or undid it (target: Recipe / id; details: <c>accepted</c>, the
    /// <c>rules</c> that fired, <c>kcalPerServing</c>, <c>status</c>, <c>calcVersion</c>, <c>needsReview</c> after and
    /// <c>needsReviewBefore</c>, and the previous acceptance: <c>acceptedRulesBefore</c>, <c>acceptedKcalPerServingBefore</c>,
    /// <c>acceptedAtBefore</c>). Written also when nothing changed.
    /// </summary>
    public const string NutritionRecipeReview = "nutrition.recipe-review";

    /// <summary>
    /// An admin set or cleared a product's yield group for the estimated final weight in Admin → Nutrition (target:
    /// Product / id; details: <c>yieldGroup</c>, <c>source</c> and <c>confidence</c> after (null when cleared), and the
    /// same three before). Written also when nothing changed.
    /// </summary>
    public const string NutritionYieldGroupUpdated = "nutrition.yield-group-updated";

    /// <summary>
    /// An admin set or cleared a recipe's dish type for the estimated final weight (target: Recipe / id; details:
    /// <c>dishType</c>, <c>source</c> and <c>confidence</c> after (null when cleared), <c>dishTypeBefore</c>,
    /// <c>sourceBefore</c>, <c>confidenceBefore</c> and <c>effectiveBefore</c>). Written also when nothing changed. Family
    /// "recipes".
    /// </summary>
    public const string RecipeDishTypeUpdated = "recipes.dish-type-updated";

    // ---------------------------------------------------------------- Feature switches (Admin). The family filters as "features".

    /// <summary>An admin saved a feature's global switch (target: FeatureSwitch / key; details: key, enabled and enabledBefore, sourceBefore).</summary>
    public const string FeatureUpdated = "features.updated";

    /// <summary>
    /// An admin changed a company's override of a feature (target: Organization / id; details: key, mode and modeBefore,
    /// each <c>inherit</c>, <c>on</c> or <c>off</c>).
    /// </summary>
    public const string FeatureOrganizationUpdated = "features.organization-updated";

    // ---------------------------------------------------------------- AI Management (SuperAdmin). The whole family filters as "ai".

    /// <summary>The API seeded the AI configuration from its effective options (actor null: the system; written by the store).</summary>
    public const string AiConfigSeeded = "ai.config.seeded";

    /// <summary>A SuperAdmin changed the global AI settings or the kill switch (details: changed fields before and after).</summary>
    public const string AiSettingsUpdated = "ai.settings.update";

    /// <summary>A SuperAdmin changed a feature's route: models, enabled, parameters (details: changed fields before and after).</summary>
    public const string AiFeatureUpdated = "ai.feature.update";

    /// <summary>A SuperAdmin registered a model from the provider's catalogue (details: slug, name, capabilities, prices, flags).</summary>
    public const string AiModelAdded = "ai.model.add";

    /// <summary>A SuperAdmin changed a model (enabled, name, flags) or refreshed its catalogue snapshot (details: changed fields).</summary>
    public const string AiModelUpdated = "ai.model.update";

    /// <summary>A SuperAdmin removed an unassigned model (details: its fields; usage history keeps the slug).</summary>
    public const string AiModelRemoved = "ai.model.remove";

    /// <summary>A SuperAdmin ran a model test for a feature (details: feature, slug, passed, error code, latency, cost).</summary>
    public const string AiModelTested = "ai.model.test";
}
