using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Features;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users;

/// <summary>The signed-in user's preferences (<c>PUT /api/v1/me/preferences</c>). A partial update: null leaves a preference as it is.</summary>
/// <param name="CommentEmails">E-mail me when someone replies to my comment or comments on my recipe; null = unchanged.</param>
public sealed record UpdatePreferencesRequest(bool? CommentEmails);

/// <summary>Rules for <see cref="UpdatePreferencesRequest"/>: at least one preference must be given.</summary>
public sealed class UpdatePreferencesRequestValidator : AbstractValidator<UpdatePreferencesRequest>
{
    public UpdatePreferencesRequestValidator()
    {
        RuleFor(r => r.CommentEmails).NotNull();
    }
}

/// <summary>
/// Use case: change the caller's preferences. User level and above (401 guests); always the caller's own account (from the
/// access token). Returns the updated <see cref="CurrentUserDto"/>.
/// </summary>
public sealed class UpdatePreferencesHandler(
    ICommentStore comments,
    IUserAccounts accounts,
    ICurrentUser caller,
    PlanLimitsOptions limits,
    MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
    ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
    Features.IFeatureAvailability? features = null)
{
    public async Task<CurrentUserDto> HandleAsync(UpdatePreferencesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireLevel(RoleLevel.User);
        if (request.CommentEmails is { } commentEmails)
        {
            await comments.SetCommentEmailsAsync(userId, commentEmails, cancellationToken);
        }

        var user = await accounts.FindByIdAsync(userId, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: false);

        // The store writes on its own unit of work; echo the value just written in case the account read was cached.
        var current = CurrentUserDto.From(user, limits, snapFridge, shoppingBasket, await features.SmartBasketForAsync(user, cancellationToken), await features.NutritionForAsync(user, cancellationToken));
        return request.CommentEmails is { } written ? current with { CommentEmails = written } : current;
    }
}
