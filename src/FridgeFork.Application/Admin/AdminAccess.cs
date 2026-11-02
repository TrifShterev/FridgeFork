using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Admin;

/// <summary>
/// The role check every admin handler runs itself, behind the endpoint's <c>Admin</c> policy (defence in depth):
/// an authenticated caller in the Admin role who signed in with TOTP (<c>amr=mfa</c>). The actor comes from the
/// access token only, never from the body or URL.
/// </summary>
public static class AdminAccess
{
    /// <summary>Returns the acting admin, or throws <see cref="AccessDeniedException"/> (401 guest, 403 non-admin).</summary>
    public static ActorContext RequireAdmin(this ICurrentUser caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!caller.IsAuthenticated || caller.UserId is not { } userId)
        {
            throw new AccessDeniedException(isAuthenticated: false);
        }

        if (!caller.IsInRole(Roles.Admin) || !caller.HasMultiFactor)
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        return new ActorContext(userId, caller.IpAddress);
    }

    /// <summary>
    /// The check every user-management handler runs itself, behind the <c>superadmin</c> policy: the SuperAdmin level
    /// (<see cref="Roles.AtLeast"/>), signed in with TOTP. Returns the actor, or throws
    /// <see cref="AccessDeniedException"/> (401 guest, 403 anyone else).
    /// </summary>
    public static ActorContext RequireSuperAdmin(this ICurrentUser caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var userId = caller.RequireSignedIn();
        if (!caller.IsAtLeast(RoleLevel.SuperAdmin) || !caller.HasMultiFactor)
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        return new ActorContext(userId, caller.IpAddress);
    }
}

/// <summary>
/// Updates the in-memory <see cref="CatalogueIndex"/> after an admin command committed. Best effort: the command
/// already succeeded, so a failed re-read is logged and reported (<c>catalogueUpdated = false</c>) instead of turning
/// the response into a 500; <c>POST /admin/catalogue/reload</c> repairs the index.
/// </summary>
public sealed partial class CatalogueIndexUpdater(CatalogueIndexRefresher refresher, ILogger<CatalogueIndexUpdater> logger)
{
    /// <summary>Above this many recipes a full reload is cheaper (and avoids a huge id list in one query).</summary>
    public const int MaxPartialRefresh = 500;

    /// <summary>Re-reads the recipes (or everything, for large batches); returns false when that failed.</summary>
    public async Task<bool> RefreshAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        try
        {
            if (recipeIds.Count > MaxPartialRefresh)
            {
                await refresher.ReloadAsync(cancellationToken);
            }
            else
            {
                await refresher.RefreshRecipesAsync(recipeIds, cancellationToken);
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The command already committed; a failed index update must not fail the response.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRefreshFailed(logger, ex, recipeIds.Count);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "In-process catalogue index update failed for {RecipeCount} recipes; POST /admin/catalogue/reload repairs it")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception, int recipeCount);
}
