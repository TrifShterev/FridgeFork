using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Site;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
using FridgeFork.Domain.Catalogue;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Phase 2 guest endpoints: products, suggestions and recipes (behind the launch switch) and site-status (always
/// open). Each endpoint binds, validates, calls one handler and returns its DTO.
/// </summary>
internal static class GuestEndpoints
{
    public const string ProductsTag = "Products";
    public const string SuggestionsTag = "Suggestions";
    public const string RecipesTag = "Recipes";
    public const string SiteTag = "Site";

    public static RouteGroupBuilder MapSiteStatus(this RouteGroupBuilder v1)
    {
        v1.MapGet("/site-status", (GetSiteStatusHandler handler, HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(handler.Handle());
            })
            .WithName("GetSiteStatus")
            .WithTags(SiteTag)
            .WithSummary("Is the site launched?")
            .WithDescription("Reports the launch switch (`isPublic`) and whether the catalogue has loaded. Never behind the launch switch.");
        return v1;
    }

    /// <summary>Maps the guest endpoints that sit behind the launch switch.</summary>
    public static RouteGroupBuilder MapGuestCatalogue(this RouteGroupBuilder v1)
    {
        var guest = v1.MapGroup(string.Empty)
            .RequireLaunched()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        guest.MapGet("/products", (
                [AsParameters] ProductSearchParameters parameters,
                SearchProductsHandler handler,
                HttpContext context) =>
            TypedResults.Ok(handler.Handle(parameters.ToQuery(), context.GetRequestLanguage())))
            .AddEndpointFilter<ProductSearchValidation>()
            .ProducesValidationProblem()
            .WithName("SearchProducts")
            .WithTags(ProductsTag)
            .WithSummary("Search products")
            .WithDescription(
                "Accent- and case-insensitive prefix search over product names and synonyms in the request language. " +
                "Without `search` it lists the most used products (optionally of one `category`), for the quick-add chips.");

        guest.MapPost("/suggestions", async (
                SuggestionsRequest request,
                GetSuggestionsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken));
            })
            .WithValidation<SuggestionsRequest>()
            .WithName("GetSuggestions")
            .WithTags(SuggestionsTag)
            .WithSummary("Suggest recipes and menus for a fridge")
            .WithDescription(
                "Matches the fridge against the catalogue in memory. Fewer than 3 products: `gate` = `hint` and no results; " +
                "3–5: 3 recipes; 6 or more: 3 recipes and 3 menus. Pantry staples count as available. Sent with `Cache-Control: no-store`.");

        guest.MapGet("/recipes/{slug}", async Task<Results<Ok<RecipeDetailDto>, StatusCodeHttpResult, ProblemHttpResult>> (
                [AsParameters] RecipeParameters parameters,
                GetRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var recipe = await handler.HandleAsync(parameters.ToQuery(), context.GetRequestLanguage(), cancellationToken);
                if (recipe is null)
                {
                    return Problems.NotFound(context, ProblemMessages.TitleRecipeNotFound);
                }

                context.SetServedLanguage(recipe.Language);
                var etag = HttpCaching.ETagFor(context, recipe);
                context.Response.Headers.ETag = etag;
                context.Response.Headers.CacheControl = "private, no-cache";
                return HttpCaching.IfNoneMatch(context.Request, etag)
                    ? TypedResults.StatusCode(StatusCodes.Status304NotModified)
                    : TypedResults.Ok(recipe);
            })
            .AddEndpointFilter<RecipeValidation>()
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetRecipe")
            .WithTags(RecipesTag)
            .WithSummary("Get a recipe")
            .WithDescription(
                "The recipe page in the request language, with amounts scaled to `servings` (whole eggs, 50 g steps; " +
                "\"to taste\" never scales). Hidden recipes answer 404. Supports `If-None-Match` (ETag → 304).");

        return v1;
    }

    /// <summary>Query string of <c>GET /products</c>.</summary>
    internal readonly record struct ProductSearchParameters(
        [FromQuery(Name = "search")] string? Search,
        [FromQuery(Name = "category"), EnumParameter(typeof(ProductCategory))] string? Category,
        [FromQuery(Name = "limit")] int? Limit)
    {
        /// <summary>The query; an unknown <c>category</c> is recorded in <paramref name="errors"/> (the filter answers 400).</summary>
        public SearchProductsQuery ToQuery(IDictionary<string, string[]> errors) =>
            new(Search, EnumParameter.Parse<ProductCategory>(Category, "category", errors), Limit);

        public SearchProductsQuery ToQuery() => ToQuery(new Dictionary<string, string[]>());
    }

    /// <summary>Route and query of <c>GET /recipes/{slug}</c>.</summary>
    internal readonly record struct RecipeParameters(
        [FromRoute(Name = "slug")] string Slug,
        [FromQuery(Name = "servings")] int? Servings)
    {
        public GetRecipeQuery ToQuery() => new(Slug, Servings);
    }

    /// <summary>Validates <see cref="ProductSearchParameters"/> (the category value, then the <see cref="SearchProductsQuery"/>).</summary>
    private sealed class ProductSearchValidation : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var parameters = context.Arguments.OfType<ProductSearchParameters>().ToList();
            if (parameters.Count == 0)
            {
                return await next(context);
            }

            var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var query = parameters[0].ToQuery(errors);
            if (EnumParameter.Problem(context.HttpContext, errors, ("category", typeof(ProductCategory))) is { } invalid)
            {
                return invalid;
            }

            return await ValidationFilter<SearchProductsQuery>.ValidateAsync(context, next, query);
        }
    }

    /// <summary>Validates <see cref="RecipeParameters"/> as a <see cref="GetRecipeQuery"/>.</summary>
    private sealed class RecipeValidation : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            ValidationFilter<GetRecipeQuery>.ValidateAsync(
                context, next, context.Arguments.OfType<RecipeParameters>().Select(p => p.ToQuery()).FirstOrDefault());
    }
}
