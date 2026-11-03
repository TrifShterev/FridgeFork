using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Suggestions.Local;

namespace FridgeFork.Application.Admin.Catalogue;

/// <summary>The reloaded catalogue index.</summary>
/// <param name="Recipes">Listed (visible) recipes.</param>
/// <param name="Products">Products.</param>
/// <param name="LoadedAt">When the new version was built.</param>
public sealed record CatalogueReloadResponse(int Recipes, int Products, DateTimeOffset LoadedAt);

/// <summary>
/// Use case: fully reload the in-memory catalogue index from the database (after an importer run). Audited
/// <c>catalogue.reload</c>.
/// </summary>
public sealed class ReloadCatalogueHandler(CatalogueIndexRefresher refresher, CatalogueIndex index, IAuditLogWriter audit, ICurrentUser caller)
{
    public async Task<CatalogueReloadResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var actor = caller.RequireAdmin();
        var recipes = await refresher.ReloadAsync(cancellationToken);
        var current = index.Current;

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.CatalogueReload,
                "Catalogue",
                null,
                actor.Ip,
                JsonSerializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["recipes"] = recipes, ["products"] = current.Products.Count })),
            cancellationToken);

        return new CatalogueReloadResponse(recipes, current.Products.Count, current.LoadedAt);
    }
}
