using FluentValidation;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Products.SearchProducts;

/// <summary>Product search input (<c>GET /api/v1/products?search=&amp;category=&amp;limit=</c>).</summary>
/// <param name="Search">Prefix to look for (accent- and case-insensitive, names and synonyms); empty lists the most used products.</param>
/// <param name="Category">Only products of this category (the quick-add chips).</param>
/// <param name="Limit">Maximum results, 1..50; default 20.</param>
public sealed record SearchProductsQuery(string? Search, ProductCategory? Category, int? Limit);

/// <summary>Rules for <see cref="SearchProductsQuery"/>.</summary>
public sealed class SearchProductsQueryValidator : AbstractValidator<SearchProductsQuery>
{
    public const int MaxSearchLength = 50;
    public const int MaxLimit = 50;
    public const int DefaultLimit = 20;

    public SearchProductsQueryValidator()
    {
        RuleFor(q => q.Search).MaximumLength(MaxSearchLength);
        RuleFor(q => q.Category).IsInEnum().When(q => q.Category is not null);
        RuleFor(q => q.Limit).InclusiveBetween(1, MaxLimit).When(q => q.Limit is not null);
    }
}

/// <summary>A product as product search and the fridge show it.</summary>
/// <param name="Id">Product id (what the fridge stores and suggestions take).</param>
/// <param name="Name">Name in the response language.</param>
/// <param name="Category">Product category.</param>
/// <param name="IsPantryStaple">Salt, oil and the like: always counted as available.</param>
/// <param name="MatchedSynonym">The synonym the search matched, when it was not the name itself.</param>
public sealed record ProductDto(Guid Id, string Name, ProductCategory Category, bool IsPantryStaple, string? MatchedSynonym);

/// <summary>Product search results, best first.</summary>
/// <param name="Items">The products.</param>
public sealed record ProductListResponse(IReadOnlyList<ProductDto> Items);

/// <summary>Use case: search products in the in-memory index (no database call).</summary>
public sealed class SearchProductsHandler(CatalogueIndex index)
{
    public ProductListResponse Handle(SearchProductsQuery query, Language language)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hits = index.Current
            .SearchIn(language)
            .Search(query.Search, query.Category, query.Limit ?? SearchProductsQueryValidator.DefaultLimit);

        return new ProductListResponse(
            [.. hits.Select(h => new ProductDto(h.Product.Id, h.Name, h.Product.Category, h.Product.IsPantryStaple, h.MatchedSynonym))]);
    }
}
