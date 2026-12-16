using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.Features;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.ShoppingBasket;

// ---------------------------------------------------------------- Contracts

/// <summary>The input of <c>GET /api/v1/me/shopping-basket/retailers</c>.</summary>
/// <param name="Country">An ISO 3166-1 alpha-2 country (two letters, any case), or null for the default country.</param>
/// <param name="UiLanguage">The language the request named (<c>?lang=</c> or <c>Accept-Language</c>), or null; set by the endpoint.</param>
public sealed record ListShopRetailersQuery(string? Country, Language? UiLanguage = null);

/// <summary>Rules for <see cref="ListShopRetailersQuery"/>.</summary>
public sealed class ListShopRetailersQueryValidator : AbstractValidator<ListShopRetailersQuery>
{
    public ListShopRetailersQueryValidator()
    {
        RuleFor(q => q.Country).Matches(RetailerCodes.CountryPattern)
            .WithMessage("'country' must be two letters (ISO 3166-1 alpha-2).")
            .When(q => q.Country is not null);
    }
}

/// <summary>The input of <c>GET /api/v1/me/shopping-basket</c>.</summary>
/// <param name="Retailer">The retailer code (1–40 characters: letters, digits and single hyphens; any case).</param>
public sealed record GetShoppingBasketQuery(string Retailer);

/// <summary>Rules for <see cref="GetShoppingBasketQuery"/>.</summary>
public sealed class GetShoppingBasketQueryValidator : AbstractValidator<GetShoppingBasketQuery>
{
    public GetShoppingBasketQueryValidator()
    {
        RuleFor(q => q.Retailer).NotEmpty().MaximumLength(RetailerCodes.MaxCodeLength)
            .Matches(RetailerCodes.CodePattern).WithMessage("'retailer' must be a retailer code (letters, digits and hyphens).");
    }
}

/// <summary>The body of <c>PUT /api/v1/me/shopping-basket/preference</c>.</summary>
/// <param name="RetailerCode">The retailer to remember (must be visible to the caller; its country is the key).</param>
public sealed record SetShoppingPreferenceRequest(string RetailerCode);

/// <summary>Rules for <see cref="SetShoppingPreferenceRequest"/>.</summary>
public sealed class SetShoppingPreferenceRequestValidator : AbstractValidator<SetShoppingPreferenceRequest>
{
    public SetShoppingPreferenceRequestValidator()
    {
        RuleFor(r => r.RetailerCode).NotEmpty().MaximumLength(RetailerCodes.MaxCodeLength)
            .Matches(RetailerCodes.CodePattern).WithMessage("'retailerCode' must be a retailer code (letters, digits and hyphens).");
    }
}

/// <summary>Formats of retailer codes and countries.</summary>
public static class RetailerCodes
{
    /// <summary>The longest retailer code.</summary>
    public const int MaxCodeLength = 40;

    /// <summary>Letters and digits in groups joined by single hyphens (lower-cased before use).</summary>
    public const string CodePattern = @"\A[A-Za-z0-9]+(-[A-Za-z0-9]+)*\z";

    /// <summary>Two letters (ISO 3166-1 alpha-2; upper-cased before use).</summary>
    public const string CountryPattern = @"\A[A-Za-z]{2}\z";

    /// <summary>The code as stored: trimmed, lower-case.</summary>
    public static string Normalize(string code) => code.Trim().ToLowerInvariant();

    /// <summary>The country as stored: trimmed, upper-case.</summary>
    public static string NormalizeCountry(string country) => country.Trim().ToUpperInvariant();

    /// <summary>The single capabilities set in <paramref name="capabilities"/>, in flag order (unknown flags are skipped).</summary>
    public static IReadOnlyList<RetailerCapability> Split(RetailerCapabilities capabilities) =>
        [.. Enum.GetValues<RetailerCapabilities>()
            .Where(flag => flag != RetailerCapabilities.None && capabilities.HasFlag(flag))
            .Select(flag => Enum.TryParse<RetailerCapability>(flag.ToString(), out var single) ? (RetailerCapability?)single : null)
            .OfType<RetailerCapability>()];
}

/// <summary>
/// One retailer capability on the wire (the stored <see cref="RetailerCapabilities"/> flags, split into a list):
/// <c>searchLink</c> (Phase 1), <c>productLink</c>, and the Phase 2/3 ones (<c>sharedListImport</c>, <c>catalogue</c>,
/// <c>storePrices</c>, <c>storeAvailability</c>, <c>savedListWrite</c>, <c>basketWrite</c>, <c>accountLink</c>).
/// </summary>
public enum RetailerCapability
{
    SearchLink,
    ProductLink,
    SharedListImport,
    Catalogue,
    StorePrices,
    StoreAvailability,
    SavedListWrite,
    BasketWrite,
    AccountLink,
}

/// <summary>A retailer as a shopper sees it. Public and restricted retailers look the same.</summary>
/// <param name="Code">The retailer code (use it with <c>GET /me/shopping-basket?retailer=</c>).</param>
/// <param name="Name">The display name (plain text; no logos).</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2.</param>
/// <param name="Kind"><c>consumer</c> or <c>wholesale</c> (a wholesaler usually needs a business sign-in on its site).</param>
/// <param name="HomeUrl">The retailer's https home page.</param>
/// <param name="SearchLanguage">The language its search terms are written in.</param>
/// <param name="Capabilities">What the retailer supports (Phase 1: <c>searchLink</c>, sometimes <c>productLink</c>).</param>
public sealed record ShopRetailerDto(
    string Code,
    string Name,
    string CountryCode,
    RetailerKind Kind,
    string HomeUrl,
    Language SearchLanguage,
    IReadOnlyList<RetailerCapability> Capabilities)
{
    internal static ShopRetailerDto From(RetailerRecord retailer) => new(
        retailer.Code,
        retailer.Name,
        retailer.CountryCode,
        retailer.Kind,
        retailer.HomeUrl,
        retailer.SearchLanguage,
        RetailerCodes.Split(retailer.Capabilities));
}

/// <summary>The shop choice (<c>GET /api/v1/me/shopping-basket/retailers</c>).</summary>
/// <param name="Country">
/// The chosen country: <c>?country=</c> when given (even when it has no retailers: then <c>retailers</c> is empty);
/// otherwise the first of the user's country, the organization's country and the UI language (<c>fi</c> → FI,
/// <c>bg</c> → BG) that is in <c>countries</c>; otherwise null (the user picks one).
/// </param>
/// <param name="Countries">The countries with at least one retailer visible to the caller, alphabetical (ISO codes; localise them on the client).</param>
/// <param name="Retailers">The retailers of <c>country</c> visible to the caller, in the admin's order; empty when none or no country.</param>
/// <param name="PreferredRetailerCode">The retailer the caller remembered for <c>country</c> when it is still visible, else null.</param>
public sealed record ShopRetailersResponse(
    string? Country,
    IReadOnlyList<string> Countries,
    IReadOnlyList<ShopRetailerDto> Retailers,
    string? PreferredRetailerCode);

/// <summary>The handoff links of a basket item.</summary>
/// <param name="Search">The retailer's own search for <c>searchTerm</c> (https, on the retailer's host), or null when the retailer's search URL is unusable.</param>
/// <param name="Product">A retailer product page (Phase 2, from a reviewed mapping); always null in Phase 1.</param>
public sealed record ShopLinksDto(string? Search, string? Product);

/// <summary>An estimate from the reviewed typical pack: "≈ <c>packs</c> × <c>pack</c>, typical pack". Always an estimate, never the shelf.</summary>
/// <param name="Pack">The typical pack (a single amount).</param>
/// <param name="Packs">How many packs cover <c>toBuy</c> (its upper bound).</param>
/// <param name="Buys">Packs × pack.</param>
public sealed record PackEstimateDto(QuantityDto Pack, int Packs, QuantityDto Buys)
{
    internal static PackEstimateDto From(PackEstimate estimate) =>
        new(QuantityDto.From(estimate.Pack), estimate.Packs, QuantityDto.From(estimate.Buys));
}

/// <summary>One unchecked shopping-list item, prepared for a retailer.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Name">The product name in the request language (as on the shopping list).</param>
/// <param name="Category">The product group.</param>
/// <param name="IsPantryStaple">A pantry staple (untick it by default: "check your pantry").</param>
/// <param name="ToBuy">The amount to buy, exactly the list page's <c>total</c>; null when the amounts do not add up or there are none.</param>
/// <param name="SourceCount">How many recipes it is on the list for (0 when added by hand only).</param>
/// <param name="SearchTerm">What to search the retailer for, in the retailer's search language.</param>
/// <param name="SearchTermReviewed">True when an Admin reviewed the term; false when it fell back to the product name.</param>
/// <param name="PackEstimate">The pack estimate, only when a reviewed typical pack exists and its unit is comparable with <c>toBuy</c>; otherwise null ("check pack size").</param>
/// <param name="Links">The handoff links.</param>
public sealed record ShoppingBasketItemDto(
    Guid ProductId,
    string Name,
    ProductCategory Category,
    bool IsPantryStaple,
    QuantityDto? ToBuy,
    int SourceCount,
    string SearchTerm,
    bool SearchTermReviewed,
    PackEstimateDto? PackEstimate,
    ShopLinksDto Links);

/// <summary>The caller's shopping list prepared for one retailer (<c>GET /api/v1/me/shopping-basket</c>). Read-only.</summary>
/// <param name="Retailer">The retailer.</param>
/// <param name="SearchUrlTemplate">
/// The retailer's search URL with exactly one <c>{q}</c> placeholder, already validated by RetailerUrlRules (https,
/// retailer host, allowed host suffix). Replace <c>{q}</c> with encodeURIComponent(term) to search a user-edited term.
/// Null when the retailer has no usable search URL (then no item has a search link).
/// </param>
/// <param name="Items">The unchecked items, in shopping-list order (oldest first).</param>
/// <param name="SkippedChecked">How many checked (bought) items were left out.</param>
public sealed record ShoppingBasketResponse(
    ShopRetailerDto Retailer,
    string? SearchUrlTemplate,
    IReadOnlyList<ShoppingBasketItemDto> Items,
    int SkippedChecked);

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: the countries and retailers the caller may shop at (Pro and above). Applies the visibility rule (one read of
/// every visible retailer), the default-country order and the remembered retailer of the chosen country.
/// </summary>
public sealed class ListShopRetailersHandler(
    IRetailerStore retailers,
    IUserShoppingPreferenceStore preferences,
    ICurrentUser caller,
    IFeatureAvailability features,
    Users.PlanAccessResolver? plans = null)
{
    public async Task<ShopRetailersResponse> HandleAsync(ListShopRetailersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var context = await ShoppingBasketAccess.RequireAsync(caller, features, retailers, plans, cancellationToken);
        var visible = await retailers.ListAllVisibleAsync(context.Viewer, cancellationToken);
        var countries = visible.Select(r => r.CountryCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var requested = query.Country is null ? null : RetailerCodes.NormalizeCountry(query.Country);
        var country = ShoppingBasketAccess.DefaultCountry(requested, context.Shopper, query.UiLanguage, countries);
        if (country is null)
        {
            return new ShopRetailersResponse(null, countries, [], null);
        }

        var inCountry = visible.Where(r => string.Equals(r.CountryCode, country, StringComparison.Ordinal)).ToList();
        string? preferred = null;
        if (inCountry.Count > 0 && await preferences.GetRetailerIdAsync(context.UserId, country, cancellationToken) is { } retailerId)
        {
            preferred = inCountry.FirstOrDefault(r => r.Id == retailerId)?.Code;
        }

        return new ShopRetailersResponse(country, countries, [.. inCountry.Select(ShopRetailerDto.From)], preferred);
    }
}

/// <summary>
/// Use case: the caller's shopping list prepared for one retailer (Pro and above). Read-only: nothing is ticked, removed
/// or added to the fridge. The retailer must be visible to the caller (otherwise 404, exactly like an unknown code). The
/// list is built with the shopping list's own view (same <c>toBuy</c>); only unchecked items are returned. The reviewed
/// hints of every item come from <b>one</b> store call in the retailer's search language. No AI is called.
/// </summary>
public sealed partial class GetShoppingBasketHandler(
    IRetailerStore retailers,
    IShopHintStore hints,
    IShoppingListStore shoppingList,
    CatalogueIndex index,
    IOwnRecipeCardReader ownRecipes,
    ICurrentUser caller,
    ShoppingListOptions listOptions,
    ShoppingBasketOptions options,
    IFeatureAvailability features,
    ILogger<GetShoppingBasketHandler> logger,
    Users.PlanAccessResolver? plans = null)
{
    public async Task<ShoppingBasketResponse> HandleAsync(GetShoppingBasketQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var context = await ShoppingBasketAccess.RequireAsync(caller, features, retailers, plans, cancellationToken);
        var code = RetailerCodes.Normalize(query.Retailer);
        var retailer = await retailers.GetVisibleByCodeAsync(context.Viewer, code, cancellationToken)
            ?? throw new EntityNotFoundException("Retailer", code);

        var list = await ShoppingListView.BuildAsync(shoppingList, index, ownRecipes, listOptions, context.UserId, language, cancellationToken);
        var open = list.Items.Where(item => !item.IsChecked).ToList();
        var reviewed = open.Count == 0
            ? new Dictionary<Guid, ReviewedShopHints>()
            : await hints.GetReviewedAsync([.. open.Select(item => item.ProductId).Distinct()], retailer.SearchLanguage, cancellationToken);

        var products = index.Current.Products;
        var suffixes = options.HostSuffixes();
        var items = new List<ShoppingBasketItemDto>(open.Count);
        var fallbacks = 0;
        foreach (var item in open)
        {
            if (!products.TryGetValue(item.ProductId, out var product))
            {
                continue;
            }

            reviewed.TryGetValue(item.ProductId, out var hint);
            var term = ShopSearchTerms.For(product, hint, retailer.SearchLanguage);
            if (!term.Reviewed)
            {
                fallbacks++;
            }

            var toBuy = item.Total is { } total ? new Quantity(total.Amount, total.AmountMax, total.Unit) : null;
            var estimate = PackEstimator.Estimate(toBuy, hint?.TypicalPack);
            items.Add(new ShoppingBasketItemDto(
                item.ProductId,
                item.Name,
                item.Category,
                item.IsPantryStaple,
                item.Total,
                item.Sources.Count,
                term.Term,
                term.Reviewed,
                estimate is null ? null : PackEstimateDto.From(estimate),
                new ShopLinksDto(RetailerLinkBuilder.Search(retailer, term.Term, suffixes), null)));
        }

        // Evidence of demand (plan §11): the retailer code and counts only, never the user or the list contents.
        LogBasketBuilt(logger, retailer.Code, items.Count, fallbacks);
        return new ShoppingBasketResponse(
            ShopRetailerDto.From(retailer),
            RetailerLinkBuilder.SearchTemplate(retailer, suffixes),
            items,
            list.Items.Count - open.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Shopping basket built for retailer {RetailerCode}: {ItemCount} items, {FallbackCount} search terms fell back to the product name")]
    private static partial void LogBasketBuilt(ILogger logger, string retailerCode, int itemCount, int fallbackCount);
}

/// <summary>
/// Use case: remember the caller's shop for a country (Pro and above). The retailer must be visible to the caller
/// (otherwise 404); its country is the key, so there is one remembered shop per country. The only basket write.
/// </summary>
public sealed class SetShoppingPreferenceHandler(
    IRetailerStore retailers,
    IUserShoppingPreferenceStore preferences,
    ICurrentUser caller,
    IFeatureAvailability features,
    Users.PlanAccessResolver? plans = null)
{
    public async Task HandleAsync(SetShoppingPreferenceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await ShoppingBasketAccess.RequireAsync(caller, features, retailers, plans, cancellationToken);
        var code = RetailerCodes.Normalize(request.RetailerCode);
        var retailer = await retailers.GetVisibleByCodeAsync(context.Viewer, code, cancellationToken)
            ?? throw new EntityNotFoundException("Retailer", code);
        await preferences.SetAsync(context.UserId, retailer.CountryCode, retailer.Id, cancellationToken);
    }
}
