using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Recipes.GetFeaturedRecipes;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Recipes.SearchCatalogue;
using FridgeFork.Application.Recipes.Seo;
using FridgeFork.Application.Site;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Auth;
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

    /// <summary>The SEO feeds hold no per-user data and change slowly: any cache may keep them for an hour.</summary>
    private const string SeoCacheControl = "public, max-age=3600";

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
        // The product picker of the recipe form (/me/recipes) needs product search before launch, so every signed-in
        // account passes the launch switch here (guests still get 403 prelaunch until launch).
        var products = v1.MapGroup(string.Empty)
            .RequireLaunched(allowSignedIn: true)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var guest = v1.MapGroup(string.Empty)
            .RequireLaunched()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        products.MapGet("/products", (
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
                "Without `search` it lists the most used products (optionally of one `category`), for the quick-add chips. " +
                "Before launch every signed-in account may call it (send the bearer token; the recipe form's product " +
                "picker needs it); guests get 403 `prelaunch` until launch.");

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
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("GetSuggestions")
            .WithTags(SuggestionsTag)
            .WithSummary("Suggest recipes and menus for a fridge")
            .WithDescription(
                "Matches the fridge against the catalogue in memory. Fewer than 3 products: `gate` = `hint` and no results; " +
                "3–5: 3 recipes; 6 or more: 3 recipes and 3 menus. Pantry staples count as available. Open to guests; " +
                "send the bearer token when signed in. The first set (both rounds 0) is always free. \"Spin the fork!\": " +
                "`recipeRound` 1–20 or `menuRound` 1–20 needs a signed-in user (401 otherwise) and counts toward the plan's " +
                "recipe or menu spins per rolling 24 hours (the numbers per plan are in `GET /plans`, the caller's usage in " +
                "`GET /me/spins/quota`). The same fridge search (products with quantities, time filter, diets; not the " +
                "language) and round is counted once: asking again for a round already counted (rewind, reload, a language " +
                "switch, or starting over from round 1) replays the same answer for free, so a client that wants new " +
                "dishes after a reload must continue above the highest round it reached. Every round not counted before is " +
                "a new spin and counts, even one that comes back empty (ask only while the previous round's `hasMore…` is " +
                "true). Over the limit: 429 " +
                "`code` = `spin-quota-exceeded` with `Retry-After` and `section` (`recipe` | `menu`), `limit`, `used`, " +
                "`resetsAt`, `retryAfterSeconds`. Round k excludes every " +
                "recipe shown in rounds 0..k−1 of that section; \"Rewind\" is round − 1 (same answer). `hasMoreRecipes` / " +
                "`hasMoreMenus` say whether the next round has anything new. Sent with `Cache-Control: no-store`.");

        guest.MapGet("/recipes/search", async Task<Results<Ok<CatalogueSearchResponse>, ValidationProblem>> (
                [AsParameters] CatalogueSearchParameters parameters,
                SearchCatalogueHandler handler,
                CancellationToken cancellationToken,
                HttpContext context) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = parameters.ToRequest(errors);
                if (EnumParameter.Problem(context, errors, ("course", typeof(Course))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<CatalogueSearchRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                context.Response.Headers.CacheControl = "private, no-store";
                return TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken));
            })
            .RequireAuthorization(AuthPolicies.User)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("SearchCatalogue")
            .WithTags(RecipesTag)
            .WithSummary("Search the catalogue (signed-in users)")
            .WithDescription(
                "Every signed-in user (401 guests). In memory over the listed catalogue: only recipes " +
                "guests may see, in shown languages. `q` (max 100 chars): every word must appear in the title or in a " +
                "product name of the recipe, in the served language; accent- and case-insensitive. Filters: `course`, " +
                "`cuisine` (lower-case code), `maxMinutes` (1–1440, inclusive total time; unknown times left out), `diets` " +
                "(repeat the parameter; every diet must fit). Title matches come first, then ingredient matches, each by " +
                "title. Paged: `page`, `pageSize` 1–50 (default 20). Cards carry no fridge match (`coverage` 0).");

        // A literal segment outranks the {slug} parameter in routing, so /recipes/featured never reaches GetRecipe.
        guest.MapGet("/recipes/featured", async (
                [AsParameters] FeaturedRecipesParameters parameters,
                GetFeaturedRecipesHandler handler,
                CancellationToken cancellationToken,
                HttpContext context) =>
            {
                var language = context.GetRequestLanguage();
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.HandleAsync(parameters.ToQuery(), language, cancellationToken));
            })
            .AddEndpointFilter<FeaturedRecipesValidation>()
            .ProducesValidationProblem()
            .WithName("GetFeaturedRecipes")
            .WithTags(RecipesTag)
            .WithSummary("Random featured recipes with a photo")
            .WithDescription(
                "A random sample of `count` (1–12, default 3) distinct recipes for the landing page, different on every call. " +
                "Only listed recipes (the ones guests may see, as in suggestions and search) that have a photo and are " +
                "shown in the request language itself (`?lang=`, then `Accept-Language`; no fallback to another language). " +
                "Fewer items, or none, when the catalogue has fewer such recipes. Cards carry no fridge match (`coverage` 0) " +
                "and always have an `imageUrl`. In memory, no database query. Sent with `Cache-Control: no-store`.");

        // SEO feeds (literal segments, so they never reach GetRecipe). Indexable recipes only, served from the index.
        guest.MapGet("/recipes/sitemap-feed", (
                [AsParameters] SitemapFeedParameters parameters,
                GetSitemapFeedHandler handler,
                HttpContext context) =>
            {
                context.Response.Headers.CacheControl = SeoCacheControl;
                return TypedResults.Ok(handler.Handle(parameters.ToQuery()));
            })
            .AddEndpointFilter<SitemapFeedValidation>()
            .ProducesValidationProblem()
            .WithName("GetRecipeSitemapFeed")
            .WithTags(RecipesTag)
            .WithSummary("Indexable recipes for the sitemaps")
            .WithDescription(
                "Every indexable recipe (listed for guests and not from gotvach.bg; unlisted, hidden and deleted recipes are " +
                "never in it), ordered by slug, paged: `page` (default 1), `pageSize` 1–5,000 (default 1,000). Each item has " +
                "the `slug`, the `languages` it is shown in (one URL each, with `hreflang` alternates) and `updatedAt` " +
                "(`lastmod`, null when unknown). Language-independent. In memory, no database query. Sent with " +
                "`Cache-Control: public, max-age=3600`.");

        guest.MapGet("/recipes/browse", async (
                [AsParameters] BrowseRecipesParameters parameters,
                BrowseRecipesHandler handler,
                CancellationToken cancellationToken,
                HttpContext context) =>
            {
                context.Response.Headers.CacheControl = SeoCacheControl;
                return TypedResults.Ok(await handler.HandleAsync(parameters.ToQuery(), context.GetRequestLanguage(), cancellationToken));
            })
            .AddEndpointFilter<BrowseRecipesValidation>()
            .ProducesValidationProblem()
            .WithName("BrowseRecipes")
            .WithTags(RecipesTag)
            .WithSummary("A cuisine or course hub page")
            .WithDescription(
                "Indexable recipes (listed, not from gotvach.bg) shown in the request language itself, filtered by `cuisine` " +
                "(lower-case code) and/or `course`, with a photo first, then by title. Paged: `page` (default 1), `pageSize` " +
                "1–100 (default 24); `totalCount` 0 means the hub does not exist. Cards carry no fridge match (`coverage` 0). " +
                "In memory, no database query. Sent with `Cache-Control: public, max-age=3600`.");

        guest.MapGet("/recipes/facets", (
                [AsParameters] RecipeFacetsParameters parameters,
                GetRecipeFacetsHandler handler,
                HttpContext context) =>
            {
                context.Response.Headers.CacheControl = SeoCacheControl;
                return TypedResults.Ok(handler.Handle(parameters.ToQuery(), context.GetRequestLanguage()));
            })
            .AddEndpointFilter<RecipeFacetsValidation>()
            .ProducesValidationProblem()
            .WithName("GetRecipeFacets")
            .WithTags(RecipesTag)
            .WithSummary("The cuisine and course hubs with their counts")
            .WithDescription(
                "The cuisines and courses that have indexable recipes (listed, not from gotvach.bg) shown in the request " +
                "language, with their counts; `minCount` (1–1,000, default 1) leaves out smaller hubs. Cuisines most " +
                "recipes first; courses in course order. In memory, no database query. Sent with " +
                "`Cache-Control: public, max-age=3600`.");

        guest.MapGet("/recipes/{slug}", async Task<Results<Ok<RecipeDetailDto>, StatusCodeHttpResult, ProblemHttpResult>> (
                [AsParameters] RecipeParameters parameters,
                GetRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                // The answer depends on who asks (isMine, private recipes for their author), not only on the URL; this
                // holds for the 404 too, so no shared cache may serve a guest's 404 to the author.
                context.Response.Headers.CacheControl = "private, no-cache";
                context.Response.Headers.Vary = "Authorization";
                var recipe = await handler.HandleAsync(parameters.ToQuery(), context.GetRequestLanguage(), cancellationToken);
                if (recipe is null)
                {
                    return Problems.NotFound(context, ProblemMessages.TitleRecipeNotFound);
                }

                context.SetServedLanguage(recipe.Language);
                var etag = HttpCaching.ETagFor(context, recipe);
                context.Response.Headers.ETag = etag;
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
                "\"to taste\" never scales). Hidden recipes answer 404, with one exception: a user recipe that is not public " +
                "(`private`, `pending` or `rejected`) is served to its author and to admins when the request carries their " +
                "access token (send it when signed in); everyone else gets 404. `visibility` tells which (show a tag when " +
                "not `public`; comments are closed then), `isMine` is true for the author (the author may always print an " +
                "approved recipe of theirs, whatever `capabilities.recipePrint` says), and `authorName` is the byline of a " +
                "user recipe (null once the author's account is deleted). `rating` is the Fork-o-meter of a public recipe " +
                "(`average`, `count`, and `myStars` when the request carries an access token; null when the recipe is not " +
                "public). `isIndexable` says whether search engines may index the page (listed and not from gotvach.bg; " +
                "`contentSource` tells the source for the attribution), `updatedAt` is the last change, `commentCount` the " +
                "public comments and `related` up to 6 indexable recipes (same cuisine, then same course). Like every API " +
                "response it carries `X-Robots-Tag: noindex`. Supports `If-None-Match` (ETag → 304; the ETag differs per viewer).");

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

    /// <summary>Query string of <c>GET /recipes/search</c>.</summary>
    internal readonly record struct CatalogueSearchParameters(
        [FromQuery(Name = "q")] string? Q,
        [FromQuery(Name = "course"), EnumParameter(typeof(Course))] string? Course,
        [FromQuery(Name = "cuisine")] string? Cuisine,
        [FromQuery(Name = "maxMinutes")] int? MaxMinutes,
        [FromQuery(Name = "diets")] string[]? Diets,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize)
    {
        /// <summary>The request; an unknown <c>course</c> is recorded in <paramref name="errors"/>.</summary>
        public CatalogueSearchRequest ToRequest(IDictionary<string, string[]> errors) => new(
            Q,
            EnumParameter.Parse<Course>(Course, "course", errors),
            Cuisine,
            MaxMinutes,
            Diets is { Length: > 0 } ? Diets : null,
            Page,
            PageSize);
    }

    /// <summary>Query string of <c>GET /recipes/featured</c>.</summary>
    internal readonly record struct FeaturedRecipesParameters(
        [FromQuery(Name = "count")] int? Count)
    {
        public GetFeaturedRecipesQuery ToQuery() => new(Count);
    }

    /// <summary>Query string of <c>GET /recipes/sitemap-feed</c>.</summary>
    internal readonly record struct SitemapFeedParameters(
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize)
    {
        public SitemapFeedQuery ToQuery() => new(Page, PageSize);
    }

    /// <summary>Query string of <c>GET /recipes/browse</c>.</summary>
    internal readonly record struct BrowseRecipesParameters(
        [FromQuery(Name = "cuisine")] string? Cuisine,
        [FromQuery(Name = "course"), EnumParameter(typeof(Course))] string? Course,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize)
    {
        /// <summary>The query; an unknown <c>course</c> is recorded in <paramref name="errors"/> (the filter answers 400).</summary>
        public BrowseRecipesQuery ToQuery(IDictionary<string, string[]> errors) =>
            new(Cuisine, EnumParameter.Parse<Course>(Course, "course", errors), Page, PageSize);

        public BrowseRecipesQuery ToQuery() => ToQuery(new Dictionary<string, string[]>());
    }

    /// <summary>Query string of <c>GET /recipes/facets</c>.</summary>
    internal readonly record struct RecipeFacetsParameters(
        [FromQuery(Name = "minCount")] int? MinCount)
    {
        public RecipeFacetsQuery ToQuery() => new(MinCount);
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

    /// <summary>Validates <see cref="FeaturedRecipesParameters"/> as a <see cref="GetFeaturedRecipesQuery"/>.</summary>
    private sealed class FeaturedRecipesValidation : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            ValidationFilter<GetFeaturedRecipesQuery>.ValidateAsync(
                context, next, context.Arguments.OfType<FeaturedRecipesParameters>().Select(p => p.ToQuery()).FirstOrDefault());
    }

    /// <summary>Validates <see cref="SitemapFeedParameters"/> as a <see cref="SitemapFeedQuery"/>.</summary>
    private sealed class SitemapFeedValidation : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            ValidationFilter<SitemapFeedQuery>.ValidateAsync(
                context, next, context.Arguments.OfType<SitemapFeedParameters>().Select(p => p.ToQuery()).FirstOrDefault());
    }

    /// <summary>Validates <see cref="BrowseRecipesParameters"/> (the course value, then the <see cref="BrowseRecipesQuery"/>).</summary>
    private sealed class BrowseRecipesValidation : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var parameters = context.Arguments.OfType<BrowseRecipesParameters>().ToList();
            if (parameters.Count == 0)
            {
                return await next(context);
            }

            var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var query = parameters[0].ToQuery(errors);
            if (EnumParameter.Problem(context.HttpContext, errors, ("course", typeof(Course))) is { } invalid)
            {
                return invalid;
            }

            return await ValidationFilter<BrowseRecipesQuery>.ValidateAsync(context, next, query);
        }
    }

    /// <summary>Validates <see cref="RecipeFacetsParameters"/> as a <see cref="RecipeFacetsQuery"/>.</summary>
    private sealed class RecipeFacetsValidation : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            ValidationFilter<RecipeFacetsQuery>.ValidateAsync(
                context, next, context.Arguments.OfType<RecipeFacetsParameters>().Select(p => p.ToQuery()).FirstOrDefault());
    }

    /// <summary>Validates <see cref="RecipeParameters"/> as a <see cref="GetRecipeQuery"/>.</summary>
    private sealed class RecipeValidation : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            ValidationFilter<GetRecipeQuery>.ValidateAsync(
                context, next, context.Arguments.OfType<RecipeParameters>().Select(p => p.ToQuery()).FirstOrDefault());
    }
}
