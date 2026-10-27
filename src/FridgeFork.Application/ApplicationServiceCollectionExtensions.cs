using FluentValidation;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Catalogue;
using FridgeFork.Application.Admin.GoLive;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Admin.Translations;
using FridgeFork.Application.Common;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Site;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
using FridgeFork.Application.Users.Auth;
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

        // Handlers: one per use case.
        services.TryAddScoped<SearchProductsHandler>();
        services.TryAddScoped<GetSuggestionsHandler>();
        services.TryAddScoped<GetRecipeHandler>();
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
        services.TryAddScoped<PreviewApprovalHandler>();
        services.TryAddScoped<ApproveTranslationsHandler>();
        services.TryAddScoped<UnapproveTranslationsHandler>();
        services.TryAddScoped<UndoApprovalBatchHandler>();
        services.TryAddScoped<ReloadCatalogueHandler>();
        services.TryAddScoped<GetGoLiveStatusHandler>();

        // Validators for every input.
        services.TryAddSingleton<IValidator<SearchProductsQuery>, SearchProductsQueryValidator>();
        services.TryAddSingleton<IValidator<SuggestionsRequest>, SuggestionsRequestValidator>();
        services.TryAddSingleton<IValidator<GetRecipeQuery>, GetRecipeQueryValidator>();
        services.TryAddSingleton<IValidator<QuantityDto>, QuantityDtoValidator>();
        services.TryAddSingleton<IValidator<LoginRequest>, LoginRequestValidator>();
        services.TryAddSingleton<IValidator<TwoFactorCodeRequest>, TwoFactorCodeRequestValidator>();
        services.TryAddSingleton<IValidator<ChallengeRequest>, ChallengeRequestValidator>();
        services.TryAddSingleton<IValidator<RefreshSessionCommand>, RefreshSessionCommandValidator>();
        services.TryAddSingleton<IValidator<ReviewQueueRequest>, ReviewQueueRequestValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeQuery>, AdminRecipeQueryValidator>();
        services.TryAddSingleton<IValidator<SaveTranslationCommand>, SaveTranslationCommandValidator>();
        services.TryAddSingleton<IValidator<ConfirmClassificationCommand>, ConfirmClassificationCommandValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeListRequest>, AdminRecipeListRequestValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeWriteRequest>, AdminRecipeWriteRequestValidator>();
        services.TryAddSingleton<IValidator<UpdateAdminRecipeCommand>, UpdateAdminRecipeCommandValidator>();
        services.TryAddSingleton<IValidator<AdminRecipeStateCommand>, AdminRecipeStateCommandValidator>();
        services.TryAddSingleton<IValidator<ApprovalPreviewRequest>, ApprovalPreviewRequestValidator>();
        services.TryAddSingleton<IValidator<ApprovalRequest>, ApproveRequestValidator>();
        services.TryAddSingleton<IValidator<UnapproveCommand>, UnapproveRequestValidator>();
        services.TryAddSingleton<IValidator<UndoBatchRequest>, UndoBatchRequestValidator>();

        return services;
    }
}
