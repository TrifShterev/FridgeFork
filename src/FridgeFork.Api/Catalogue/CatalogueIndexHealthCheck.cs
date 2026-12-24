using FridgeFork.Application.Suggestions.Local;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FridgeFork.Api.Catalogue;

/// <summary>Degraded until the catalogue index has loaded (tagged <c>ready</c>; <see cref="StartupWarmup"/> loads it).</summary>
internal sealed class CatalogueIndexHealthCheck(CatalogueIndex index) : IHealthCheck
{
    public const string Name = "catalogue-index";
    public const string ReadyTag = "ready";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var snapshot = index.Snapshot;
        return Task.FromResult(snapshot is null
            ? HealthCheckResult.Degraded("The catalogue index is not loaded yet.")
            : HealthCheckResult.Healthy($"{snapshot.Recipes.Count} listed recipes."));
    }
}
