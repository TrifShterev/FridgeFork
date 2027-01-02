using FluentValidation;
using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Ai;
using FridgeFork.Application.Admin.Allergens;
using FridgeFork.Application.Admin.Audit;
using FridgeFork.Application.Admin.Catalogue;
using FridgeFork.Application.Admin.Comments;
using FridgeFork.Application.Admin.FeatureSwitches;
using FridgeFork.Application.Admin.GoLive;
using FridgeFork.Application.Admin.Nutrition;
using FridgeFork.Application.Admin.Organizations;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Admin.Translations;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Admin.UserSubmissions;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Contact;
using FridgeFork.Application.Features;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Ops;
using FridgeFork.Application.Products.Matching;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Recipes.GetFeaturedRecipes;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Recipes.SearchCatalogue;
using FridgeFork.Application.Recipes.Seo;
using FridgeFork.Application.Saved;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Spins;
using FridgeFork.Application.Site;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Account;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Legal;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Application.Users.Security;
using FridgeFork.Application.UserRecipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Application;

/// <summary>The application-api DI seam for <c>FridgeFork.Application</c> (handlers, validators, engines).</summary>
public static class ApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers handlers, validators, the catalogue index and the local suggestion engine. Persistence ports
    /// (<c>ICatalogueReader</c>, <c>IRecipeDetailReader</c>, ...) are <b>not</b> registered here: <c>AddPersistence()</c>
    /// provides them. Validators are registered explicitly, so ai-integration's validators under
    /// <c>Translation/</c> are not picked up.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);

        // Catalogue index and the local engine (pure, in memory).
        services.TryAddSingleton<CatalogueIndex>();
        services.TryAddSingleton(MatchingOptions.Default);
        services.TryAddSingleton(sp => new MatchingEngine(sp.GetRequiredService<MatchingOptions>()));
        services.TryAddSingleton<MenuBuilder>();
        services.TryAddKeyedSingleton<ISuggestionEngine, LocalSuggestionEngine>(SuggestionEngineKeys.Local);
        services.TryAddScoped<CatalogueIndexRefresher>();

        // Recipe ratings (Fork-o-meter): totals in memory for cards and the recipe page (rule 6). IRecipeRatingStore comes
        // from AddPersistence(); the API's StartupWarmup loads the cache once after start-up, and every change updates it
        // (RecipeTotalsReloader after account deletions, restores and erases and an import; nothing reloads on a timer).
        services.TryAddSingleton<RecipeRatingCache>();
        services.TryAddScoped<RecipeRatingCacheRefresher>();
        services.TryAddScoped<RecipeTotalsReloader>();
        services.TryAddScoped<RateRecipeHandler>();
        services.TryAddScoped<RemoveRecipeRatingHandler>();

        // Public comment counts per recipe in memory for cards and the recipe page (rule 6). IRecipeCommentCountReader comes
        // from AddPersistence(); the API's StartupWarmup loads the cache once after start-up, and the comment and admin
        // recipe handlers update one recipe after each change (both only once the reader is registered).
        services.TryAddSingleton<RecipeCommentCountCache>();

        // Handlers: one per use case.
        services.TryAddScoped<SearchProductsHandler>();
        services.TryAddScoped<GetSuggestionsHandler>();
        services.TryAddScoped<GetRecipeHandler>();
        services.TryAddScoped(sp => new GetFeaturedRecipesHandler(
            sp.GetRequiredService<CatalogueIndex>(),
            ratings: sp.GetRequiredService<RecipeRatingCache>(),
            comments: sp.GetRequiredService<RecipeCommentCountCache>(),
            nutrition: sp.GetService<NutritionAccess>()));
        // SEO feeds (sitemap feed, hubs, facets): indexable recipes only, from the index.
        services.TryAddScoped<GetSitemapFeedHandler>();
        services.TryAddScoped<BrowseRecipesHandler>();
        services.TryAddScoped<GetRecipeFacetsHandler>();
        services.TryAddScoped<GetSiteStatusHandler>();

        // Auth (Phase 2 core). The ports (IUserAccounts, IRefreshTokenStore, ICurrentUser, ...) and AuthSettings come from AddAuth().
        services.TryAddScoped<AuthSessionIssuer>();
        services.TryAddScoped<LoginHandler>();
        services.TryAddScoped<LoginTwoFactorHandler>();
        services.TryAddScoped<StartEnrolmentHandler>();
        services.TryAddScoped<ConfirmEnrolmentHandler>();
        services.TryAddScoped<RefreshSessionHandler>();
        services.TryAddScoped<LogoutHandler>();
        services.TryAddScoped<GetCurrentUserHandler>();

        // Password reset. IPasswordResets comes from AddAuth(), IEmailSender from AddEmail(); AppOptions is bound by the
        // API (App:PublicWebBaseUrl) and registered first, this is the fallback (no link, so no e-mail).
        services.TryAddSingleton(new AppOptions());
        services.TryAddSingleton<PasswordResetThrottle>();
        services.TryAddScoped<ForgotPasswordHandler>();
        services.TryAddScoped<ResetPasswordHandler>();

        // Contact form. ITurnstileVerifier / ICurrentUser come from AddAuth(), IEmailSender from AddEmail(); ContactOptions
        // is bound by the API (Contact:*) and registered first, this is the fallback (the default inboxes).
        services.TryAddSingleton(new ContactOptions());
        services.TryAddScoped<SendContactMessageHandler>();

        // Sign-up, e-mail confirmation, external sign-in. IUserRegistrations, IEmailConfirmations, IExternalSignUpTickets and
        // IExternalLoginProviders come from AddAuth(). PlansOptions: the API registers the configured value first
        // (Plans:*); this is the fallback.
        services.TryAddSingleton(new PlansOptions());
        services.TryAddSingleton<EmailConfirmationThrottle>();
        services.TryAddScoped<EmailConfirmationSender>();
        services.TryAddScoped<RegistrationFlow>();
        services.TryAddScoped<RegisterHandler>();
        services.TryAddScoped<RegisterExternalHandler>();
        services.TryAddScoped<ReadExternalTicketHandler>();
        services.TryAddScoped<GetExternalProvidersHandler>();
        services.TryAddScoped<ExternalSignInHandler>();

        // Connected sign-in methods (/me/logins) and the providers' refresh tokens (Apple). IUserLogins, IExternalLinkTickets,
        // IExternalRefreshTokens and IExternalTokenRevocation come from AddAuth().
        services.TryAddScoped<ExternalGrants>();
        services.TryAddScoped<GetConnectedLoginsHandler>();
        services.TryAddScoped<StartLoginLinkHandler>();
        services.TryAddScoped<CompleteLoginLinkHandler>();
        services.TryAddScoped<UnlinkLoginHandler>();
        services.TryAddScoped<ConfirmEmailHandler>();
        services.TryAddScoped<ResendEmailConfirmationHandler>();
        services.TryAddScoped<GetPlansHandler>();

        // The account: profile, avatar, Pro request, self-service 2FA. IUserProfiles comes from AddAuth(), IImageStore and
        // IImageProcessor from AddStorage().
        services.TryAddScoped<GetProfileHandler>();
        services.TryAddScoped<UpdateProfileHandler>();
        services.TryAddScoped<RequestPlanHandler>();
        services.TryAddScoped<AvatarChanges>();
        services.TryAddScoped<UploadAvatarHandler>();
        services.TryAddScoped<SetAvatarPresetHandler>();
        services.TryAddScoped<RemoveAvatarHandler>();
        services.TryAddScoped<GetMediaHandler>();
        services.TryAddScoped<StartTwoFactorHandler>();
        services.TryAddScoped<ConfirmTwoFactorHandler>();
        services.TryAddScoped<DisableTwoFactorHandler>();
        services.TryAddScoped<RegenerateRecoveryCodesHandler>();
        services.TryAddScoped<DeleteMyAccountHandler>();
        services.TryAddScoped<ExportMyDataHandler>();

        // SMS 2FA (hidden; User / Pro only). TwoFactorSmsOptions: the API registers the configured value first
        // (TwoFactor:Sms:Enabled); this is the fallback (off). ISmsSender comes from AddSms().
        services.TryAddSingleton(new TwoFactorSmsOptions());
        services.TryAddSingleton<SmsSendThrottle>();
        services.TryAddScoped<SmsCodeDispatcher>();
        services.TryAddScoped<StartSmsEnrolmentHandler>();
        services.TryAddScoped<ConfirmSmsEnrolmentHandler>();
        services.TryAddScoped<SendLoginSmsCodeHandler>();

        // Admin review. Every handler checks the role itself (AdminAccess.RequireAdmin).
        services.TryAddScoped<CatalogueIndexUpdater>();
        services.TryAddScoped<GetReviewQueueHandler>();
        services.TryAddScoped<GetAdminRecipeHandler>();
        services.TryAddScoped<SaveTranslationHandler>();
        services.TryAddScoped<ConfirmClassificationHandler>();
        services.TryAddScoped<SearchAdminRecipesHandler>();
        services.TryAddScoped<CreateAdminRecipeHandler>();
        services.TryAddScoped<UpdateAdminRecipeHandler>();
        services.TryAddScoped<DeleteAdminRecipeHandler>();
        services.TryAddScoped<RestoreAdminRecipeHandler>();
        services.TryAddScoped<UploadAdminRecipePhotoHandler>();
        services.TryAddScoped<RemoveAdminRecipePhotoHandler>();
        services.TryAddScoped<PreviewApprovalHandler>();
        services.TryAddScoped<ApproveTranslationsHandler>();
        services.TryAddScoped<UnapproveTranslationsHandler>();
        services.TryAddScoped<UndoApprovalBatchHandler>();
        services.TryAddScoped<ReloadCatalogueHandler>();
        services.TryAddScoped<GetGoLiveStatusHandler>();

        // Subscription billing (Stripe / fake). BillingOptions: the API registers the configured value first (Billing:*);
        // this is the fallback (Fake provider, checkout off). IPaymentGateway comes from AddPayments(), IBillingStore from
        // AddPersistence() (domain-data). Every /me handler reads the user id from the token.
        services.TryAddSingleton(new BillingOptions());
        services.TryAddScoped<BillingAudit>();
        services.TryAddScoped<PrepaidPayLinks>();
        services.TryAddScoped<SubscriptionAccess>();
        services.TryAddScoped<SubscriptionWrites>();
        services.TryAddScoped<GetCheckoutQuoteHandler>();
        services.TryAddScoped<StartCheckoutHandler>();
        services.TryAddScoped<HandlePaymentWebhookHandler>();
        services.TryAddScoped<GetMySubscriptionHandler>();
        services.TryAddScoped<CancelMySubscriptionHandler>();
        services.TryAddScoped<ResumeMySubscriptionHandler>();
        services.TryAddScoped<SubscriptionPlanChanges>();
        // Withdrawal (account / public form / admin-recorded share the processor), admin billing, background job steps.
        services.TryAddScoped<WithdrawalProcessor>();
        services.TryAddScoped<AccountRenewals>();
        services.TryAddScoped<GetWithdrawalPreviewHandler>();
        services.TryAddScoped<WithdrawMySubscriptionHandler>();
        services.TryAddScoped<SubmitPublicWithdrawalHandler>();
        services.TryAddScoped<GetUserBillingHandler>();
        services.TryAddScoped<IssueRefundHandler>();
        services.TryAddScoped<RecordWithdrawalHandler>();
        services.TryAddScoped<ListWithdrawalQueueHandler>();
        services.TryAddScoped<StartDuePrepaidHandler>();
        services.TryAddScoped<EndExpiredPrepaidHandler>();
        services.TryAddScoped<ResendConfirmationsHandler>();
        services.TryAddScoped<SendPrepaidRenewalRemindersHandler>();
        services.TryAddScoped<RenewPrepaidHandler>();
        services.TryAddScoped<SendPrepaidTrialPayLinksHandler>();
        services.TryAddScoped<EndExpiredPrepaidTrialsHandler>();
        services.TryAddScoped<StopDeletedAccountRenewalsHandler>();

        // Scheduled jobs (/ops/jobs/*), called by an external scheduler with the ops key: no in-process timer.
        services.TryAddSingleton<OpsJobLocks>();
        services.TryAddScoped<OpsJobRunner>();
        services.TryAddScoped<RunBillingJobHandler>();
        services.TryAddScoped<RunScanRetentionJobHandler>();
        services.TryAddScoped<RunAiLogRetentionJobHandler>();
        services.TryAddScoped<RunNutritionRecalcJobHandler>();

        // Business billing (per kitchen, sales-led; D3).
        services.TryAddScoped<OrganizationBillingSync>();
        services.TryAddScoped<BusinessHolderSync>();
        services.TryAddScoped<OrganizationVatNumbers>();
        services.TryAddScoped<SendBusinessCheckoutHandler>();
        services.TryAddScoped<StartBusinessCheckoutHandler>();
        services.TryAddScoped<SetBusinessKitchensHandler>();
        services.TryAddScoped<CancelBusinessSubscriptionHandler>();
        services.TryAddScoped<GetOrganizationBusinessHandler>();
        services.TryAddScoped<GetCompanyBusinessHandler>();
        services.TryAddSingleton<IValidator<BusinessCheckoutRequest>, BusinessCheckoutRequestValidator>();
        services.TryAddSingleton<IValidator<BusinessKitchensRequest>, BusinessKitchensRequestValidator>();
        services.TryAddSingleton<IValidator<WithdrawMySubscriptionRequest>, WithdrawMySubscriptionRequestValidator>();
        services.TryAddSingleton<IValidator<SubmitPublicWithdrawalRequest>, SubmitPublicWithdrawalRequestValidator>();
        services.TryAddSingleton<IValidator<IssueRefundCommand>, IssueRefundCommandValidator>();
        services.TryAddSingleton<IValidator<RecordWithdrawalRequest>, RecordWithdrawalRequestValidator>();
        services.TryAddSingleton<IValidator<WithdrawalQueueRequest>, WithdrawalQueueRequestValidator>();
        services.TryAddSingleton<IValidator<AdminUserBillingQuery>, AdminUserBillingQueryValidator>();
        services.TryAddSingleton<IValidator<CheckoutQuoteRequest>, CheckoutQuoteRequestValidator>();
        services.TryAddSingleton<IValidator<StartCheckoutRequest>, StartCheckoutRequestValidator>();
        services.TryAddSingleton<IValidator<PaymentWebhookRequest>, PaymentWebhookRequestValidator>();

        // Roles & plans. Every handler checks the caller's level itself (UserAccess / AdminAccess / UserManagementRules).
        // PlanLimitsOptions: the API registers the configured value first (Limits:*); this is the fallback (the defaults).
        services.TryAddSingleton(new PlanLimitsOptions());
        // The caller's effective plan (ladder level + an active Business organization), once per request. ICompanyDirectory
        // comes from AddPersistence().
        services.TryAddScoped<PlanAccessResolver>();
        services.TryAddScoped<SavedItemsPlanSync>();
        // SpinCharger takes the spin store lazily, so a round-0 search never resolves the DbContext.
        services.TryAddScoped(sp => new Lazy<ISpinUsageStore>(sp.GetRequiredService<ISpinUsageStore>));
        services.TryAddScoped(sp => new Lazy<PlanAccessResolver>(sp.GetRequiredService<PlanAccessResolver>));
        services.TryAddScoped<SpinCharger>();
        services.TryAddScoped<GetSpinQuotaHandler>();
        services.TryAddScoped<ChangeMyPlanHandler>();

        // Legal re-acceptance (POST /me/legal-acceptance) and the write gate the API runs on /me and /admin writes.
        // IUserConsents comes from AddAuth().
        services.TryAddScoped<AcceptLegalDocumentsHandler>();
        services.TryAddScoped<LegalAcceptanceGate>();
        services.TryAddScoped<SaveRecipeHandler>();
        services.TryAddScoped<RemoveSavedRecipeHandler>();
        services.TryAddScoped<SaveMenuHandler>();
        services.TryAddScoped<RemoveSavedMenuHandler>();
        services.TryAddScoped<RenameSavedMenuHandler>();
        services.TryAddScoped<GetDashboardHandler>();

        // My Kitchen: search, custom menus, cookbooks, meal planner. IKitchenMenuStore, ICookbookStore, IMealPlanStore and
        // IKitchenTargetReader come from AddPersistence().
        services.TryAddScoped<KitchenViewLoader>();
        services.TryAddScoped<SearchKitchenHandler>();
        services.TryAddScoped<ListKitchenMenusHandler>();
        services.TryAddScoped<GetKitchenMenuHandler>();
        services.TryAddScoped<CreateKitchenMenuHandler>();
        services.TryAddScoped<UpdateKitchenMenuHandler>();
        services.TryAddScoped<DeleteKitchenMenuHandler>();
        services.TryAddScoped<ListCookbooksHandler>();
        services.TryAddScoped<GetCookbookHandler>();
        services.TryAddScoped<CreateCookbookHandler>();
        services.TryAddScoped<UpdateCookbookHandler>();
        services.TryAddScoped<DeleteCookbookHandler>();
        services.TryAddScoped<AddRecipeToCookbookHandler>();
        services.TryAddScoped<GetMealPlanHandler>();
        services.TryAddScoped<AddMealPlanEntryHandler>();
        services.TryAddScoped<UpdateMealPlanEntryHandler>();
        services.TryAddScoped<DeleteMealPlanEntryHandler>();
        services.TryAddScoped<AddMealPlanToShoppingListHandler>();
        services.TryAddScoped<SearchCatalogueHandler>();
        services.TryAddScoped<ListUsersHandler>();
        services.TryAddScoped<GetUserHandler>();
        services.TryAddScoped<CreateUserHandler>();
        services.TryAddScoped<ChangeUserRoleHandler>();
        services.TryAddScoped<SetUserPriceRegionHandler>();
        services.TryAddScoped<SoftDeleteUserHandler>();
        services.TryAddScoped<RestoreUserHandler>();
        services.TryAddScoped<EraseUserHandler>();
        services.TryAddScoped<ListAuditLogHandler>();

        // Shopping list. ShoppingListOptions: the API registers the configured value first (ShoppingList:MaxItems);
        // this is the fallback. IShoppingListStore and IRecipeIngredientReader come from AddPersistence().
        services.TryAddSingleton(new ShoppingListOptions());
        services.TryAddScoped<GetShoppingListHandler>();
        services.TryAddScoped<AddShoppingListItemsHandler>();
        services.TryAddScoped<PreviewShoppingListMissingHandler>();
        services.TryAddScoped<SetShoppingListItemCheckedHandler>();
        services.TryAddScoped<SetShoppingListRecipeServingsHandler>();
        services.TryAddScoped<RemoveShoppingListItemHandler>();
        services.TryAddScoped<RemoveShoppingListItemsHandler>();
        services.TryAddScoped<DeleteShoppingListHandler>();

        // Server fridge (/me/fridge). FridgeOptions: the API registers the configured value first (Fridge:MaxItems);
        // this is the fallback. IUserFridgeStore comes from AddPersistence().
        services.TryAddSingleton(new FridgeOptions());
        services.TryAddScoped<GetFridgeHandler>();
        services.TryAddScoped<AddFridgeItemsHandler>();
        services.TryAddScoped<UpdateFridgeItemHandler>();
        services.TryAddScoped<RemoveFridgeItemHandler>();
        services.TryAddScoped<ClearFridgeHandler>();

        // Extra fridges (/me/fridges). IFridgeStore comes from AddPersistence().
        services.TryAddScoped<ListFridgesHandler>();
        services.TryAddScoped<CreateFridgeHandler>();
        services.TryAddScoped<RenameFridgeHandler>();
        services.TryAddScoped<DeleteFridgeHandler>();
        services.TryAddScoped<SetActiveFridgeHandler>();

        // SnapMyFridge (/me/fridge/scans, /admin/fridge-scans/stats). SnapFridgeOptions: the API registers the configured value
        // first (SnapFridge:*); this is the fallback. IFridgeScanStore comes from AddPersistence(), IFridgeVisionService from
        // AddAi(), IScanPhotoProcessor from AddStorage(). The resolver is in memory over the catalogue index.
        services.TryAddSingleton(new SnapFridgeOptions());
        services.TryAddSingleton<IProductNameResolver, ProductNameResolver>();
        services.TryAddSingleton<ScanMonthlyCap>();
        services.TryAddScoped<ScanFridgePhotoHandler>();
        services.TryAddScoped<GetScanQuotaHandler>();
        services.TryAddScoped<ListScansHandler>();
        services.TryAddScoped<GetScanHandler>();
        services.TryAddScoped<ConfirmScanHandler>();
        services.TryAddScoped<DeleteScanHandler>();
        services.TryAddScoped<FridgeScanStatsHandler>();
        services.TryAddScoped<PurgeScanHistoryHandler>();

        // User-submitted recipes. UserRecipesOptions: the API registers the configured value first (UserRecipes:DailyLimit);
        // this is the fallback. IUserRecipeStore / IUserSubmissionReader come from AddPersistence(), IUserRecipeTranslator
        // from AddAi().
        services.TryAddSingleton(new UserRecipesOptions());
        services.TryAddScoped<SubmitUserRecipeHandler>();
        services.TryAddScoped<UpdateUserRecipeHandler>();
        services.TryAddScoped<DeleteUserRecipeHandler>();
        services.TryAddScoped<ListMyRecipesHandler>();
        services.TryAddScoped<GetMyRecipeHandler>();
        services.TryAddScoped<RetryMyRecipeTranslationHandler>();
        services.TryAddScoped<RequestMyRecipeVisibilityHandler>();
        services.TryAddScoped<ListPendingSubmissionsHandler>();
        services.TryAddScoped<ApproveUserRecipeHandler>();
        services.TryAddScoped<RejectUserRecipeHandler>();
        services.TryAddScoped<DeclineVisibilityChangeHandler>();
        services.TryAddScoped<RetrySubmissionTranslationHandler>();

        // Recipe comments. CommentsOptions: the API registers the configured value first (Comments:MaxPerWindow,
        // Comments:WindowMinutes); this is the fallback. ICommentStore / ICommentReader / ICommentRecipientsReader come from
        // AddPersistence(), IEmailSender from AddEmail().
        services.TryAddSingleton(new CommentsOptions());
        services.TryAddScoped<CommentNotifier>();
        services.TryAddScoped<ListCommentsHandler>();
        services.TryAddScoped<PostCommentHandler>();
        services.TryAddScoped<EditMyCommentHandler>();
        services.TryAddScoped<DeleteMyCommentHandler>();
        services.TryAddScoped<UpdatePreferencesHandler>();
        services.TryAddScoped<ListAdminCommentsHandler>();
        services.TryAddScoped<EditAdminCommentHandler>();
        services.TryAddScoped<HideCommentHandler>();
        services.TryAddScoped<UnhideCommentHandler>();
        services.TryAddScoped<DeleteAdminCommentHandler>();
        services.TryAddScoped<RestoreCommentHandler>();

        // Organizations (SuperAdmin: /admin/organizations). IOrganizationStore / ICompanyDirectory come from
        // AddPersistence(), ICompanyAdminRoles from AddAuth().
        services.TryAddScoped<ListOrganizationsHandler>();
        services.TryAddScoped<GetOrganizationHandler>();
        services.TryAddScoped<CreateOrganizationHandler>();
        services.TryAddScoped<UpdateOrganizationHandler>();
        services.TryAddScoped<DeactivateOrganizationHandler>();
        services.TryAddScoped<ReactivateOrganizationHandler>();
        services.TryAddScoped<DeleteOrganizationHandler>();
        services.TryAddScoped<CreateCompanyAdminHandler>();
        services.TryAddScoped<AssignCompanyAdminHandler>();
        services.TryAddScoped<RevokeCompanyAdminHandler>();
        services.TryAddScoped<SetCompanyUserLimitHandler>();

        // Company admin tools (/company/*). Every handler re-reads the caller's organization (CompanyAccess);
        // IFridgeItemStore, ICompanySubmissionReader and ICompanyRecipeReader come from AddPersistence().
        services.TryAddScoped<CompanyMemberResolver>();
        services.TryAddScoped<GetMyCompanyHandler>();
        services.TryAddScoped<ListCompanyUsersHandler>();
        services.TryAddScoped<GetCompanyUserHandler>();
        services.TryAddScoped<CreateCompanyUserHandler>();
        services.TryAddScoped<ChangeCompanyUserPlanHandler>();
        services.TryAddScoped<SoftDeleteCompanyUserHandler>();
        services.TryAddScoped<ListCompanyUserFridgesHandler>();
        services.TryAddScoped<GetCompanyUserFridgeHandler>();
        services.TryAddScoped<AddCompanyFridgeItemsHandler>();
        services.TryAddScoped<UpdateCompanyFridgeItemHandler>();
        services.TryAddScoped<RemoveCompanyFridgeItemHandler>();
        services.TryAddScoped<ListCompanyUserMenusHandler>();
        services.TryAddScoped<GetCompanyUserMealPlanHandler>();
        services.TryAddScoped<GetCompanyUserShoppingListHandler>();
        services.TryAddScoped<CompanyShoppingListPlanner>();
        services.TryAddScoped<PreviewCompanyShoppingListHandler>();
        services.TryAddScoped<BuildCompanyShoppingListHandler>();
        services.TryAddScoped<ListCompanySubmissionsHandler>();
        services.TryAddScoped<GetCompanySubmissionHandler>();
        services.TryAddScoped<ApproveCompanySubmissionHandler>();
        services.TryAddScoped<RejectCompanySubmissionHandler>();
        services.TryAddScoped<DeclineCompanyVisibilityChangeHandler>();
        services.TryAddScoped<ListCompanyRecipesHandler>();

        // Validators for every input.
        services.TryAddSingleton<IValidator<OrganizationListRequest>, OrganizationListRequestValidator>();
        services.TryAddSingleton<IValidator<OrganizationWriteRequest>, OrganizationWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateOrganizationCommand>, UpdateOrganizationCommandValidator>();
        services.TryAddSingleton<IValidator<OrganizationIdCommand>, OrganizationIdCommandValidator>();
        services.TryAddSingleton<IValidator<CreateCompanyAdminRequest>, CreateCompanyAdminRequestValidator>();
        services.TryAddSingleton<IValidator<CreateCompanyAdminCommand>, CreateCompanyAdminCommandValidator>();
        services.TryAddSingleton<IValidator<AssignCompanyAdminRequest>, AssignCompanyAdminRequestValidator>();
        services.TryAddSingleton<IValidator<AssignCompanyAdminCommand>, AssignCompanyAdminCommandValidator>();
        services.TryAddSingleton<IValidator<RevokeCompanyAdminCommand>, RevokeCompanyAdminCommandValidator>();
        services.TryAddSingleton<IValidator<SetCompanyUserLimitRequest>, SetCompanyUserLimitRequestValidator>();
        services.TryAddSingleton<IValidator<SetCompanyUserLimitCommand>, SetCompanyUserLimitCommandValidator>();
        services.TryAddSingleton<IValidator<CompanyUserListRequest>, CompanyUserListRequestValidator>();
        services.TryAddSingleton<IValidator<CompanyMemberQuery>, CompanyMemberQueryValidator>();
        services.TryAddSingleton<IValidator<CreateCompanyUserRequest>, CreateCompanyUserRequestValidator>();
        services.TryAddSingleton<IValidator<ChangeCompanyUserPlanCommand>, ChangeCompanyUserPlanCommandValidator>();
        services.TryAddSingleton<IValidator<CompanyFridgeQuery>, CompanyFridgeQueryValidator>();
        services.TryAddSingleton<IValidator<CompanyAddFridgeItemsCommand>, CompanyAddFridgeItemsCommandValidator>();
        services.TryAddSingleton<IValidator<CompanyUpdateFridgeItemCommand>, CompanyUpdateFridgeItemCommandValidator>();
        services.TryAddSingleton<IValidator<CompanyFridgeItemCommand>, CompanyFridgeItemCommandValidator>();
        services.TryAddSingleton<IValidator<CompanyMealPlanQuery>, CompanyMealPlanQueryValidator>();
        services.TryAddSingleton<IValidator<CompanyShoppingListCommand>, CompanyShoppingListCommandValidator>();
        services.TryAddSingleton<IValidator<CompanySubmissionQuery>, CompanySubmissionQueryValidator>();
        services.TryAddSingleton<IValidator<CompanyRecipeListRequest>, CompanyRecipeListRequestValidator>();
        services.TryAddSingleton<IValidator<SearchProductsQuery>, SearchProductsQueryValidator>();
        services.TryAddSingleton<IValidator<SuggestionsRequest>, SuggestionsRequestValidator>();
        services.TryAddSingleton<IValidator<GetRecipeQuery>, GetRecipeQueryValidator>();
        services.TryAddSingleton<IValidator<GetPlansQuery>, GetPlansQueryValidator>();
        services.TryAddSingleton<IValidator<GetFeaturedRecipesQuery>, GetFeaturedRecipesQueryValidator>();
        services.TryAddSingleton<IValidator<SitemapFeedQuery>, SitemapFeedQueryValidator>();
        services.TryAddSingleton<IValidator<BrowseRecipesQuery>, BrowseRecipesQueryValidator>();
        services.TryAddSingleton<IValidator<RecipeFacetsQuery>, RecipeFacetsQueryValidator>();
        services.TryAddSingleton<IValidator<QuantityDto>, QuantityDtoValidator>();
        services.TryAddSingleton<IValidator<LoginRequest>, LoginRequestValidator>();
        services.TryAddSingleton<IValidator<TwoFactorCodeRequest>, TwoFactorCodeRequestValidator>();
        services.TryAddSingleton<IValidator<ChallengeRequest>, ChallengeRequestValidator>();
        services.TryAddSingleton<IValidator<RefreshSessionCommand>, RefreshSessionCommandValidator>();
        services.TryAddSingleton<IValidator<ForgotPasswordRequest>, ForgotPasswordRequestValidator>();
        services.TryAddSingleton<IValidator<ResetPasswordRequest>, ResetPasswordRequestValidator>();
        services.TryAddSingleton<IValidator<SendContactMessageRequest>, SendContactMessageRequestValidator>();
        services.TryAddSingleton<IValidator<ReviewQueueRequest>, ReviewQueueRequestValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeQuery>, AdminRecipeQueryValidator>();
        services.TryAddSingleton<IValidator<SaveTranslationCommand>, SaveTranslationCommandValidator>();
        services.TryAddSingleton<IValidator<ConfirmClassificationCommand>, ConfirmClassificationCommandValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeListRequest>, AdminRecipeListRequestValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeWriteRequest>, AdminRecipeWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateAdminRecipeCommand>, UpdateAdminRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeStateCommand>, AdminRecipeStateCommandValidator>();
        services.TryAddSingleton<IValidator<UploadAdminRecipePhotoCommand>, UploadAdminRecipePhotoCommandValidator>();
        services.TryAddSingleton<IValidator<ApprovalPreviewRequest>, ApprovalPreviewRequestValidator>();
        services.TryAddSingleton<IValidator<ApprovalRequest>, ApproveRequestValidator>();
        services.TryAddSingleton<IValidator<UnapproveCommand>, UnapproveRequestValidator>();
        services.TryAddSingleton<IValidator<UndoBatchRequest>, UndoBatchRequestValidator>();
        services.TryAddSingleton<IValidator<SavedRecipeCommand>, SavedRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<SaveMenuCommand>, SaveMenuCommandValidator>();
        services.TryAddSingleton<IValidator<RemoveSavedMenuCommand>, RemoveSavedMenuCommandValidator>();
        services.TryAddSingleton<IValidator<RenameSavedMenuCommand>, RenameSavedMenuCommandValidator>();
        services.TryAddSingleton<IValidator<RateRecipeCommand>, RateRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<RemoveRecipeRatingCommand>, RemoveRecipeRatingCommandValidator>();
        services.TryAddSingleton<IValidator<KitchenSearchQuery>, KitchenSearchQueryValidator>();
        services.TryAddSingleton<IValidator<KitchenTargetRequest>, KitchenTargetRequestValidator>();
        services.TryAddSingleton<IValidator<KitchenMenuWriteRequest>, KitchenMenuWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateKitchenMenuCommand>, UpdateKitchenMenuCommandValidator>();
        services.TryAddSingleton<IValidator<KitchenMenuIdCommand>, KitchenMenuIdCommandValidator>();
        services.TryAddSingleton<IValidator<CookbookWriteRequest>, CookbookWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateCookbookCommand>, UpdateCookbookCommandValidator>();
        services.TryAddSingleton<IValidator<CookbookIdCommand>, CookbookIdCommandValidator>();
        services.TryAddSingleton<IValidator<AddRecipeToCookbookRequest>, AddRecipeToCookbookRequestValidator>();
        services.TryAddSingleton<IValidator<MealPlanRange>, MealPlanRangeValidator>();
        services.TryAddSingleton<IValidator<AddMealPlanEntryRequest>, AddMealPlanEntryRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateMealPlanEntryCommand>, UpdateMealPlanEntryCommandValidator>();
        services.TryAddSingleton<IValidator<MealPlanEntryIdCommand>, MealPlanEntryIdCommandValidator>();
        services.TryAddSingleton<IValidator<CatalogueSearchRequest>, CatalogueSearchRequestValidator>();
        services.TryAddSingleton<IValidator<AdminUserListRequest>, AdminUserListRequestValidator>();
        services.TryAddSingleton<IValidator<AdminAuditListRequest>, AdminAuditListRequestValidator>();
        services.TryAddSingleton<IValidator<AdminUserQuery>, AdminUserQueryValidator>();
        services.TryAddSingleton<IValidator<CreateUserRequest>, CreateUserRequestValidator>();
        services.TryAddSingleton<IValidator<ChangeUserRoleCommand>, ChangeUserRoleCommandValidator>();
        services.TryAddSingleton<IValidator<SetUserPriceRegionCommand>, SetUserPriceRegionCommandValidator>();
        services.TryAddSingleton<IValidator<UserActionCommand>, UserActionCommandValidator>();
        services.TryAddSingleton<IValidator<ChangeMyPlanRequest>, ChangeMyPlanRequestValidator>();
        services.TryAddSingleton<IValidator<AcceptLegalDocumentsRequest>, AcceptLegalDocumentsRequestValidator>();
        services.TryAddSingleton<IValidator<AddShoppingListItemsRequest>, AddShoppingListItemsRequestValidator>();
        services.TryAddSingleton<IValidator<ShoppingListPreviewQuery>, ShoppingListPreviewQueryValidator>();
        services.TryAddSingleton<IValidator<SetShoppingListItemCheckedCommand>, SetShoppingListItemCheckedCommandValidator>();
        services.TryAddSingleton<IValidator<SetShoppingListRecipeServingsCommand>, SetShoppingListRecipeServingsCommandValidator>();
        services.TryAddSingleton<IValidator<ShoppingListItemCommand>, ShoppingListItemCommandValidator>();
        services.TryAddSingleton<IValidator<RemoveShoppingListItemsRequest>, RemoveShoppingListItemsRequestValidator>();
        services.TryAddSingleton<IValidator<AddFridgeItemsRequest>, AddFridgeItemsRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateFridgeItemCommand>, UpdateFridgeItemCommandValidator>();
        services.TryAddSingleton<IValidator<FridgeItemCommand>, FridgeItemCommandValidator>();
        services.TryAddSingleton<IValidator<CreateFridgeRequest>, CreateFridgeRequestValidator>();
        services.TryAddSingleton<IValidator<RenameFridgeCommand>, RenameFridgeCommandValidator>();
        services.TryAddSingleton<IValidator<FridgeIdCommand>, FridgeIdCommandValidator>();
        services.TryAddSingleton<IValidator<SetActiveFridgeRequest>, SetActiveFridgeRequestValidator>();
        services.TryAddSingleton<IValidator<ScanFridgePhotoCommand>, ScanFridgePhotoCommandValidator>();
        services.TryAddSingleton<IValidator<ListScansQuery>, ListScansQueryValidator>();
        services.TryAddSingleton<IValidator<ScanIdQuery>, ScanIdQueryValidator>();
        services.TryAddSingleton<IValidator<ConfirmScanCommand>, ConfirmScanCommandValidator>();
        services.TryAddSingleton<IValidator<FridgeScanStatsQuery>, FridgeScanStatsQueryValidator>();
        services.TryAddSingleton<IValidator<UserRecipeWriteRequest>, UserRecipeWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateUserRecipeCommand>, UpdateUserRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<DeleteUserRecipeCommand>, DeleteUserRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<UserRecipeIdCommand>, UserRecipeIdCommandValidator>();
        services.TryAddSingleton<IValidator<SubmissionListRequest>, SubmissionListRequestValidator>();
        services.TryAddSingleton<IValidator<ApproveUserRecipeCommand>, ApproveUserRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<RejectUserRecipeCommand>, RejectUserRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<DeclineVisibilityChangeCommand>, DeclineVisibilityChangeCommandValidator>();
        services.TryAddSingleton<IValidator<RequestMyRecipeVisibilityCommand>, RequestMyRecipeVisibilityCommandValidator>();
        services.TryAddSingleton<IValidator<RetrySubmissionTranslationCommand>, RetrySubmissionTranslationCommandValidator>();
        services.TryAddSingleton<IValidator<CommentListQuery>, CommentListQueryValidator>();
        services.TryAddSingleton<IValidator<PostCommentRequest>, PostCommentRequestValidator>();
        services.TryAddSingleton<IValidator<PostCommentCommand>, PostCommentCommandValidator>();
        services.TryAddSingleton<IValidator<EditCommentRequest>, EditCommentRequestValidator>();
        services.TryAddSingleton<IValidator<EditCommentCommand>, EditCommentCommandValidator>();
        services.TryAddSingleton<IValidator<CommentIdCommand>, CommentIdCommandValidator>();
        services.TryAddSingleton<IValidator<UpdatePreferencesRequest>, UpdatePreferencesRequestValidator>();
        services.TryAddSingleton<IValidator<AdminCommentListRequest>, AdminCommentListRequestValidator>();
        services.TryAddSingleton<IValidator<RegisterRequest>, RegisterRequestValidator>();
        services.TryAddSingleton<IValidator<ExternalRegisterRequest>, ExternalRegisterRequestValidator>();
        services.TryAddSingleton<IValidator<ExternalTicketRequest>, ExternalTicketRequestValidator>();
        services.TryAddSingleton<IValidator<ConfirmEmailRequest>, ConfirmEmailRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateProfileRequest>, UpdateProfileRequestValidator>();
        services.TryAddSingleton<IValidator<PlanRequestRequest>, PlanRequestRequestValidator>();
        services.TryAddSingleton<IValidator<SetAvatarPresetRequest>, SetAvatarPresetRequestValidator>();
        services.TryAddSingleton<IValidator<UploadAvatarCommand>, UploadAvatarCommandValidator>();
        services.TryAddSingleton<IValidator<MediaQuery>, MediaQueryValidator>();
        services.TryAddSingleton<IValidator<StartTwoFactorRequest>, StartTwoFactorRequestValidator>();
        services.TryAddSingleton<IValidator<TotpCodeRequest>, TotpCodeRequestValidator>();
        services.TryAddSingleton<IValidator<DisableTwoFactorRequest>, DisableTwoFactorRequestValidator>();
        services.TryAddSingleton<IValidator<DeleteMyAccountRequest>, DeleteMyAccountRequestValidator>();
        services.TryAddSingleton<IValidator<SmsCodeRequest>, SmsCodeRequestValidator>();
        services.TryAddSingleton<IValidator<ExternalStartQuery>, ExternalStartQueryValidator>();
        services.TryAddSingleton<IValidator<LinkLoginCommand>, LinkLoginCommandValidator>();
        services.TryAddSingleton<IValidator<UnlinkLoginCommand>, UnlinkLoginCommandValidator>();

        // Smart Shopping Basket (/me/shopping-basket, Pro and above) and its admin side (/admin/retailers, /admin/shop-hints,
        // Admin and above). ShoppingBasketOptions: the API registers the configured value first (ShoppingBasket:*); this is
        // the fallback. IRetailerStore, IRetailerGrantStore, IUserShoppingPreferenceStore and IShopHintStore come from
        // AddPersistence(). No AI port is involved: shop hints are drafted offline by the importer.
        services.TryAddSingleton(new ShoppingBasketOptions());

        // Feature switches (docs/smart-shopping-basket-plan.md §11): the request-scoped resolver (company override → global
        // switch → configuration fallback; IFeatureSwitchStore comes from AddPersistence(); nothing is read at start-up)
        // and Admin → Feature switches (/admin/features/{key}, Admin and above, audited).
        services.TryAddScoped<IFeatureAvailability, FeatureAvailability>();
        services.TryAddScoped<GetFeatureSwitchHandler>();
        services.TryAddScoped<SetFeatureSwitchHandler>();
        services.TryAddScoped<SetOrganizationFeatureHandler>();
        services.TryAddSingleton<IValidator<FeatureKeyQuery>, FeatureKeyQueryValidator>();
        services.TryAddSingleton<IValidator<SetFeatureSwitchCommand>, SetFeatureSwitchCommandValidator>();
        services.TryAddSingleton<IValidator<SetOrganizationFeatureRequest>, SetOrganizationFeatureRequestValidator>();
        services.TryAddSingleton<IValidator<SetOrganizationFeatureCommand>, SetOrganizationFeatureCommandValidator>();

        services.TryAddScoped<ListShopRetailersHandler>();
        services.TryAddScoped<GetShoppingBasketHandler>();
        services.TryAddScoped<SetShoppingPreferenceHandler>();
        services.TryAddScoped<ListAdminRetailersHandler>();
        services.TryAddScoped<GetAdminRetailerHandler>();
        services.TryAddScoped<CreateRetailerHandler>();
        services.TryAddScoped<UpdateRetailerHandler>();
        services.TryAddScoped<ListRetailerGrantsHandler>();
        services.TryAddScoped<AddRetailerGrantHandler>();
        services.TryAddScoped<RevokeRetailerGrantHandler>();
        services.TryAddScoped<ListRetailerOrganizationOptionsHandler>();
        services.TryAddSingleton<IValidator<RetailerOrganizationOptionsQuery>, RetailerOrganizationOptionsQueryValidator>();
        services.TryAddScoped<ListShopHintsHandler>();
        services.TryAddScoped<ReviewShopHintsHandler>();
        services.TryAddScoped<UpdateCatalogueHintsHandler>();
        services.TryAddSingleton<IValidator<ListShopRetailersQuery>, ListShopRetailersQueryValidator>();
        services.TryAddSingleton<IValidator<GetShoppingBasketQuery>, GetShoppingBasketQueryValidator>();
        services.TryAddSingleton<IValidator<SetShoppingPreferenceRequest>, SetShoppingPreferenceRequestValidator>();
        services.TryAddSingleton<IValidator<AdminRetailerListQuery>, AdminRetailerListQueryValidator>();
        services.TryAddSingleton<IValidator<RetailerIdQuery>, RetailerIdQueryValidator>();
        services.TryAddSingleton<IValidator<RetailerWriteRequest>, RetailerWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateRetailerCommand>, UpdateRetailerCommandValidator>();
        services.TryAddSingleton<IValidator<AddRetailerGrantRequest>, AddRetailerGrantRequestValidator>();
        services.TryAddSingleton<IValidator<AddRetailerGrantCommand>, AddRetailerGrantCommandValidator>();
        services.TryAddSingleton<IValidator<RevokeRetailerGrantCommand>, RevokeRetailerGrantCommandValidator>();
        services.TryAddSingleton<IValidator<ShopHintQueueQuery>, ShopHintQueueQueryValidator>();
        services.TryAddSingleton<IValidator<ReviewShopHintsRequest>, ReviewShopHintsRequestValidator>();
        services.TryAddSingleton<IValidator<ReviewShopHintsCommand>, ReviewShopHintsCommandValidator>();
        services.TryAddSingleton<IValidator<UpdateCatalogueHintsRequest>, UpdateCatalogueHintsRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateCatalogueHintsCommand>, UpdateCatalogueHintsCommandValidator>();

        // Allergen labelling, Phase 1: the admin allergen review (/admin/allergens, /admin/products/{id}/allergens).
        // IProductAllergenStore comes from AddPersistence(). Drafts are made offline by the importer; no AI port here.
        services.TryAddScoped<GetAllergenReviewPageHandler>();
        services.TryAddScoped<GetAllergenCodesHandler>();
        services.TryAddScoped<ConfirmProductAllergensHandler>();
        services.TryAddSingleton<IValidator<AllergenReviewQueueQuery>, AllergenReviewQueueQueryValidator>();
        services.TryAddSingleton<IValidator<ConfirmProductAllergensRequest>, ConfirmProductAllergensRequestValidator>();
        services.TryAddSingleton<IValidator<ConfirmProductAllergensCommand>, ConfirmProductAllergensCommandValidator>();
        services.TryAddScoped<ConfirmProductAllergensBulkHandler>();
        services.TryAddSingleton<IValidator<ConfirmProductAllergensBulkRequest>, ConfirmProductAllergensBulkRequestValidator>();

        // Nutrition, N2: Admin → Nutrition (/admin/nutrition). INutritionReviewStore and IFoodNutritionSearch come from
        // AddPersistence() (optional until domain-data registers them: the handlers answer 503 nutrition-review-unavailable);
        // INutritionInputReader and IRecipeNutritionStore come from AddPersistence() too. No AI on this path.
        services.TryAddScoped<NutritionReviewWriter>();
        services.TryAddScoped<GetNutritionReviewQueueHandler>();
        services.TryAddScoped<GetNutritionProductHandler>();
        services.TryAddScoped<SearchNutritionFoodsHandler>();
        services.TryAddScoped<ListNutritionSourcesHandler>();
        services.TryAddScoped<GetNutritionReviewStatsHandler>();
        services.TryAddScoped<PreviewNutritionChangeHandler>();
        services.TryAddScoped<ConfirmNutritionMatchHandler>();
        services.TryAddScoped<ChangeNutritionFoodHandler>();
        services.TryAddScoped<MarkNutritionNoMatchHandler>();
        services.TryAddScoped<SetNutritionNegligibleHandler>();
        services.TryAddScoped<SetNutritionDensityHandler>();
        services.TryAddScoped<SetNutritionDefaultAmountHandler>();
        services.TryAddScoped<SetNutritionYieldGroupHandler>();
        services.TryAddScoped<SaveNutritionUnitWeightHandler>();
        services.TryAddScoped<DeleteNutritionUnitWeightHandler>();
        services.TryAddScoped<ResetNutritionMatchHandler>();
        services.TryAddScoped<ConfirmNutritionMatchesBulkHandler>();
        services.TryAddScoped<ConfirmNutritionMatchesAllHandler>();
        services.TryAddSingleton<IValidator<NutritionReviewQueueQuery>, NutritionReviewQueueQueryValidator>();
        services.TryAddSingleton<IValidator<NutritionProductQuery>, NutritionProductQueryValidator>();
        services.TryAddSingleton<IValidator<NutritionFoodSearchQuery>, NutritionFoodSearchQueryValidator>();
        services.TryAddSingleton<IValidator<NutritionReviewStatsQuery>, NutritionReviewStatsQueryValidator>();
        services.TryAddSingleton<IValidator<PreviewNutritionCommand>, PreviewNutritionCommandValidator>();
        services.TryAddSingleton<IValidator<NutritionReviewCommand>, NutritionReviewCommandValidator>();
        services.TryAddSingleton<IValidator<ChangeNutritionFoodCommand>, ChangeNutritionFoodCommandValidator>();
        services.TryAddSingleton<IValidator<SetNutritionNegligibleCommand>, SetNutritionNegligibleCommandValidator>();
        services.TryAddSingleton<IValidator<SetNutritionDensityCommand>, SetNutritionDensityCommandValidator>();
        services.TryAddSingleton<IValidator<SetNutritionDefaultAmountCommand>, SetNutritionDefaultAmountCommandValidator>();
        services.TryAddSingleton<IValidator<SetNutritionYieldGroupCommand>, SetNutritionYieldGroupCommandValidator>();
        services.TryAddSingleton<IValidator<SaveNutritionUnitWeightCommand>, SaveNutritionUnitWeightCommandValidator>();
        services.TryAddSingleton<IValidator<DeleteNutritionUnitWeightCommand>, DeleteNutritionUnitWeightCommandValidator>();
        services.TryAddSingleton<IValidator<ConfirmNutritionBulkRequest>, ConfirmNutritionBulkRequestValidator>();
        services.TryAddSingleton<IValidator<ConfirmNutritionAllRequest>, ConfirmNutritionAllRequestValidator>();

        // Nutrition, N3: the shared recalculation (worker, daily job and recipe write handlers; INutritionInputReader and
        // IRecipeNutritionStore come from AddPersistence()), the in-process signal that wakes the worker after a change (it
        // does not poll), the per-request public switch (feature "nutrition", off by
        // default: Nutrition:Enabled) and Admin → Nutrition per recipe (IRecipeNutritionAdminStore from AddPersistence(),
        // optional until then: 503). Nothing here touches the database at start-up.
        services.TryAddSingleton(new NutritionOptions());
        services.TryAddSingleton<NutritionRecalcQueue>();
        services.TryAddSingleton<NutritionRecalcSignal>();
        services.TryAddSingleton<NutritionRecalcDrain>();
        services.TryAddScoped<NutritionStaleMarker>();
        services.TryAddScoped<NutritionRecalculator>();
        services.TryAddScoped<NutritionAccess>();
        services.TryAddScoped<GetAdminRecipeNutritionHandler>();
        services.TryAddScoped<SetRecipeNutritionHiddenHandler>();
        services.TryAddSingleton<IValidator<RecipeNutritionAdminQuery>, RecipeNutritionAdminQueryValidator>();
        services.TryAddSingleton<IValidator<SetRecipeNutritionHiddenRequest>, SetRecipeNutritionHiddenRequestValidator>();
        services.TryAddSingleton<IValidator<SetRecipeNutritionHiddenCommand>, SetRecipeNutritionHiddenCommandValidator>();
        services.TryAddScoped<SetRecipeDishTypeHandler>();
        services.TryAddSingleton<IValidator<SetRecipeDishTypeRequest>, SetRecipeDishTypeRequestValidator>();
        services.TryAddSingleton<IValidator<SetRecipeDishTypeCommand>, SetRecipeDishTypeCommandValidator>();

        // Nutrition, recipe review: flagged recipes and accept/undo (IRecipeNutritionReviewStore from AddPersistence(),
        // optional until then: 503).
        services.TryAddScoped<ListRecipeNutritionReviewHandler>();
        services.TryAddScoped<SetRecipeNutritionReviewHandler>();
        services.TryAddSingleton<IValidator<RecipeNutritionReviewQuery>, RecipeNutritionReviewQueryValidator>();
        services.TryAddSingleton<IValidator<SetRecipeNutritionReviewRequest>, SetRecipeNutritionReviewRequestValidator>();
        services.TryAddSingleton<IValidator<SetRecipeNutritionReviewCommand>, SetRecipeNutritionReviewCommandValidator>();

        // SuperAdmin → AI Management (/admin/ai). The ports come from elsewhere: IAiConfigStore, IAiUsageReader and
        // IAiModelTestStore from AddPersistence(); IAiRouteProvider, IAiModelDiscovery and IAiModelTester from AddAi();
        // IAiProviderStatus from the API. IAiCallLogRetention (domain-data) is optional for the purge handler.
        services.TryAddScoped<GetAiOverviewHandler>();
        services.TryAddScoped<UpdateAiSettingsHandler>();
        services.TryAddScoped<ListAiFeaturesHandler>();
        services.TryAddScoped<GetAiFeatureHandler>();
        services.TryAddScoped<UpdateAiFeatureHandler>();
        services.TryAddScoped<CheckAiFeatureHandler>();
        services.TryAddScoped<ListAiModelsHandler>();
        services.TryAddScoped<AddAiModelHandler>();
        services.TryAddScoped<UpdateAiModelHandler>();
        services.TryAddScoped<RemoveAiModelHandler>();
        services.TryAddScoped<RefreshAiModelHandler>();
        services.TryAddScoped<ListAiCatalogueHandler>();
        services.TryAddScoped<RunAiModelTestHandler>();
        services.TryAddScoped<ListAiModelTestsHandler>();
        services.TryAddScoped<GetAiUsageHandler>();
        services.TryAddScoped<ListAiUsageErrorsHandler>();
        services.TryAddScoped<PurgeAiCallLogsHandler>();
        services.TryAddSingleton<IValidator<UpdateAiSettingsRequest>, UpdateAiSettingsRequestValidator>();
        services.TryAddSingleton<IValidator<AiFeatureKeyQuery>, AiFeatureKeyQueryValidator>();
        services.TryAddSingleton<IValidator<UpdateAiFeatureRequest>, UpdateAiFeatureRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateAiFeatureCommand>, UpdateAiFeatureCommandValidator>();
        services.TryAddSingleton<IValidator<CheckAiFeatureRequest>, CheckAiFeatureRequestValidator>();
        services.TryAddSingleton<IValidator<CheckAiFeatureCommand>, CheckAiFeatureCommandValidator>();
        services.TryAddSingleton<IValidator<AddAiModelRequest>, AddAiModelRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateAiModelRequest>, UpdateAiModelRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateAiModelCommand>, UpdateAiModelCommandValidator>();
        services.TryAddSingleton<IValidator<AiModelIdCommand>, AiModelIdCommandValidator>();
        services.TryAddSingleton<IValidator<RunAiModelTestRequest>, RunAiModelTestRequestValidator>();
        services.TryAddSingleton<IValidator<RunAiModelTestCommand>, RunAiModelTestCommandValidator>();
        services.TryAddSingleton<IValidator<AiModelTestListQuery>, AiModelTestListQueryValidator>();
        services.TryAddSingleton<IValidator<AiCatalogueQuery>, AiCatalogueQueryValidator>();
        services.TryAddSingleton<IValidator<AiUsageQueryRequest>, AiUsageQueryRequestValidator>();
        services.TryAddSingleton<IValidator<AiUsageErrorsQuery>, AiUsageErrorsQueryValidator>();

        return services;
    }
}
