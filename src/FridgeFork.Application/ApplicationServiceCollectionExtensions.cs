using FluentValidation;
using FridgeFork.Application.Common;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Site;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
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

        // Validators for every input.
        services.TryAddSingleton<IValidator<SearchProductsQuery>, SearchProductsQueryValidator>();
        services.TryAddSingleton<IValidator<SuggestionsRequest>, SuggestionsRequestValidator>();
        services.TryAddSingleton<IValidator<GetRecipeQuery>, GetRecipeQueryValidator>();
        services.TryAddSingleton<IValidator<QuantityDto>, QuantityDtoValidator>();

        return services;
    }
}
