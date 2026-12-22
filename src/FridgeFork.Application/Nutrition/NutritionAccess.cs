using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Features;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Nutrition;

/// <summary>The <c>nutrition</c> feature switch (nutrition plan sections 7.1 and 11).</summary>
public static class NutritionFeature
{
    /// <summary>
    /// The feature key (Admin → Feature switches, <c>/admin/features/nutrition</c>, with per-company overrides). Off by
    /// default (<see cref="NutritionOptions.Enabled"/>). While off, public DTOs carry no nutrition and nothing is built at
    /// request time; the Admin review (<c>/admin/nutrition</c>) and the recalculation are not affected.
    /// </summary>
    public const string Key = "nutrition";
}

/// <summary>
/// Whether the caller sees public nutrition (recipe page, card badges, JSON-LD): the <c>nutrition</c> switch through
/// <see cref="IFeatureAvailability"/>, for everyone including guests (plan D3). Resolved at most once per request (scoped):
/// a guest reads the global switch; a signed-in caller's organization is read once (<see cref="ICompanyDirectory.OrganizationOfAsync"/>,
/// there is no organization claim in the token) so a company override applies. Without <see cref="IFeatureAvailability"/>
/// (unit hosts) the configuration value. Nothing is read until a handler asks.
/// </summary>
public sealed class NutritionAccess(
    ICurrentUser caller,
    IFeatureAvailability? features = null,
    ICompanyDirectory? directory = null,
    NutritionOptions? options = null)
{
    private bool? _shown;
    private bool? _shownToEveryone;

    /// <summary>
    /// The global value only (Admin switch, else configuration), whoever asks: for responses a shared cache may store
    /// (<c>Cache-Control: public</c>, e.g. the SEO hubs), which must not depend on the caller's company.
    /// </summary>
    public async Task<bool> IsShownToEveryoneAsync(CancellationToken cancellationToken)
    {
        if (_shownToEveryone is { } known)
        {
            return known;
        }

        var shown = features is null
            ? options?.Enabled ?? false
            : (await features.GetGlobalAsync(NutritionFeature.Key, cancellationToken)).Enabled;
        _shownToEveryone = shown;
        return shown;
    }

    /// <summary>True when the caller is Admin or above: the recipe page then also carries values the public does not see (flagged).</summary>
    public bool SeesHidden => caller.IsAtLeast(RoleLevel.Admin);

    /// <summary>True when public nutrition is switched on for the caller.</summary>
    public async Task<bool> IsShownAsync(CancellationToken cancellationToken)
    {
        if (_shown is { } known)
        {
            return known;
        }

        bool shown;
        if (features is null)
        {
            shown = options?.Enabled ?? false;
        }
        else if (caller.IsAuthenticated && caller.UserId is { } userId && directory is not null)
        {
            var membership = await directory.OrganizationOfAsync(userId, cancellationToken);
            shown = await features.IsEnabledForAsync(NutritionFeature.Key, membership?.OrganizationId, membership?.IsActive ?? false, cancellationToken);
        }
        else
        {
            shown = (await features.GetGlobalAsync(NutritionFeature.Key, cancellationToken)).Enabled;
        }

        _shown = shown;
        return shown;
    }
}
