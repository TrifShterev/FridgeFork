using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Features;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Users.Account;

/// <summary>The signed-in user's profile (<c>GET</c>/<c>PUT /api/v1/me/profile</c>).</summary>
/// <param name="Email">E-mail (the sign-in name; not changed here).</param>
/// <param name="DisplayName">Name, or null (older accounts).</param>
/// <param name="Phone">Phone as stored (<c>+</c> and digits), or null (older accounts).</param>
/// <param name="AddressLine">Street address, or null.</param>
/// <param name="City">City, or null.</param>
/// <param name="PostCode">Postcode, or null.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2, or null.</param>
public sealed record ProfileDto(
    string Email,
    string? DisplayName,
    string? Phone,
    string? AddressLine,
    string? City,
    string? PostCode,
    string? CountryCode)
{
    public override string ToString() => "ProfileDto { }";

    public static ProfileDto From(ProfileRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new ProfileDto(record.Email, record.DisplayName, record.Phone, record.AddressLine, record.City, record.PostCode, record.CountryCode);
    }
}

/// <summary>A profile change (<c>PUT /api/v1/me/profile</c>): every field is replaced; name and phone are required.</summary>
/// <param name="DisplayName">Name (max 80, plain text).</param>
/// <param name="Phone">Phone (<c>+</c>, digits, spaces, brackets, dashes; 7+ digits; max 20).</param>
/// <param name="AddressLine">Street address (max 200), or null to clear.</param>
/// <param name="City">City (max 100), or null.</param>
/// <param name="PostCode">Postcode (max 20), or null.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2, or null.</param>
public sealed record UpdateProfileRequest(
    string DisplayName,
    string Phone,
    string? AddressLine,
    string? City,
    string? PostCode,
    string? CountryCode) : IProfileInput
{
    public override string ToString() => "UpdateProfileRequest { }";
}

/// <summary>Rules for <see cref="UpdateProfileRequest"/>: the sign-up profile rules.</summary>
public sealed class UpdateProfileRequestValidator : AbstractValidator<UpdateProfileRequest>
{
    public UpdateProfileRequestValidator()
    {
        Include(new ProfileInputValidator());
    }
}

/// <summary>Use case: read the caller's profile. Signed-in users only; always the caller's own account.</summary>
public sealed class GetProfileHandler(IUserProfiles profiles, ICurrentUser caller)
{
    public async Task<ProfileDto> HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var profile = await profiles.GetAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        return ProfileDto.From(profile);
    }
}

/// <summary>
/// Use case: change the caller's profile (normalised like sign-up). Returns the stored profile. While the account uses SMS
/// 2FA the phone number receives the sign-in codes, so changing it is 409 <c>phone-used-for-two-factor</c> (turn 2FA off
/// first): otherwise a stolen session could redirect the second factor.
/// </summary>
public sealed class UpdateProfileHandler(IUserProfiles profiles, IUserAccounts accounts, ICurrentUser caller)
{
    public async Task<ProfileDto> HandleAsync(UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        var fields = request.ToFields();
        if (await accounts.FindByIdAsync(userId, cancellationToken) is { UsesSmsTwoFactor: true })
        {
            var current = await profiles.GetAsync(userId, cancellationToken);
            if (!string.Equals(current?.Phone, fields.Phone, StringComparison.Ordinal))
            {
                throw new StateConflictException(AccountProblemCodes.PhoneUsedForTwoFactor, "The phone number receives the sign-in codes.");
            }
        }

        if (!await profiles.UpdateAsync(userId, fields, cancellationToken))
        {
            throw new AccessDeniedException(isAuthenticated: false);
        }

        var profile = await profiles.GetAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        return ProfileDto.From(profile);
    }
}

/// <summary>A Pro or Premium request (<c>PUT /api/v1/me/plan-request</c>).</summary>
/// <param name="Plan">
/// <c>proMonthly</c> or <c>proYearly</c> to ask for Pro, <c>premiumMonthly</c> or <c>premiumYearly</c> to ask for Premium
/// (replaces a pending request); <c>free</c> cancels the request.
/// </param>
public sealed record PlanRequestRequest(PlanChoice Plan);

/// <summary>Rules for <see cref="PlanRequestRequest"/>.</summary>
public sealed class PlanRequestRequestValidator : AbstractValidator<PlanRequestRequest>
{
    public PlanRequestRequestValidator()
    {
        RuleFor(r => r.Plan).IsInEnum();
        RuleFor(r => r.Plan).Must(PlanChoices.IsRequestable).WithMessage("'plan' cannot be requested yet.")
            .When(r => Enum.IsDefined(r.Plan));
    }
}

/// <summary>
/// Use case: ask for Pro or Premium, change the plan or period, or cancel (<c>free</c>). No payment yet: a SuperAdmin
/// activates it (granting Pro or Premium clears the request). Admin and SuperAdmin already have every paid feature: asking
/// for a plan is 403 <c>plan-not-applicable</c> (cancelling is allowed). A company member's plan is chosen by its company
/// admin: asking is 403 <c>plan-managed-by-company</c> (cancelling is allowed). Returns the signed-in user.
/// </summary>
public sealed class RequestPlanHandler(
    IUserProfiles profiles,
    IUserAccounts accounts,
    ICurrentUser caller,
    PlanLimitsOptions limits,
    TimeProvider timeProvider,
    MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
    ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
    Features.IFeatureAvailability? features = null)
{
    public async Task<CurrentUserDto> HandleAsync(PlanRequestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        var plan = request.Plan.ToRequestedPlan();
        if (plan != RequestedPlan.None && caller.IsAtLeast(RoleLevel.Admin))
        {
            throw new ActionForbiddenException(ForbiddenCodes.PlanNotApplicable, "Admins already have every Pro feature.");
        }

        // A company member's plan is chosen by the company admin (withdrawing an old request stays possible).
        if (plan != RequestedPlan.None
            && (await accounts.FindByIdAsync(userId, cancellationToken))?.OrganizationId is not null)
        {
            throw new ActionForbiddenException(ForbiddenCodes.PlanManagedByCompany, "The company admin manages this account's plan.");
        }

        await profiles.SetRequestedPlanAsync(
            userId, plan, plan == RequestedPlan.None ? null : timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        var user = await accounts.FindByIdAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        return CurrentUserDto.From(user, limits, snapFridge, shoppingBasket, await features.SmartBasketForAsync(user, cancellationToken), await features.NutritionForAsync(user, cancellationToken));
    }
}

/// <summary>A preset avatar (<c>PUT /api/v1/me/avatar/preset</c>).</summary>
/// <param name="PresetId">One of the 12 preset ids (<c>tomato</c>, <c>avocado</c>, <c>carrot</c>, <c>egg</c>, <c>lemon</c>, <c>mushroom</c>, <c>pepper</c>, <c>broccoli</c>, <c>strawberry</c>, <c>cheese</c>, <c>croissant</c>, <c>chef-hat</c>).</param>
public sealed record SetAvatarPresetRequest(string PresetId);

/// <summary>Rules for <see cref="SetAvatarPresetRequest"/>.</summary>
public sealed class SetAvatarPresetRequestValidator : AbstractValidator<SetAvatarPresetRequest>
{
    public SetAvatarPresetRequestValidator()
    {
        RuleFor(r => r.PresetId).NotEmpty().Must(AvatarPresets.IsKnown).WithMessage("'presetId' is not a known preset.");
    }
}

/// <summary>An uploaded avatar file (<c>POST /api/v1/me/avatar</c>, multipart field <c>file</c>).</summary>
/// <param name="Content">The file's bytes (read once).</param>
/// <param name="Length">The declared length in bytes.</param>
public sealed record UploadAvatarCommand(Stream Content, long Length);

/// <summary>Rules for <see cref="UploadAvatarCommand"/>: a non-empty file (the size limit answers 413, the type 415).</summary>
public sealed class UploadAvatarCommandValidator : AbstractValidator<UploadAvatarCommand>
{
    public UploadAvatarCommandValidator()
    {
        RuleFor(c => c.Content).NotNull().OverridePropertyName("file");
        RuleFor(c => c.Length).GreaterThan(0).WithMessage("'file' is empty.").OverridePropertyName("file");
    }
}

/// <summary>Avatar changes shared by the three avatar use cases.</summary>
public sealed partial class AvatarChanges(
    IUserProfiles profiles,
    IUserAccounts accounts,
    IImageStore store,
    PlanLimitsOptions limits,
    ILogger<AvatarChanges> logger,
    MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
    ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
    Features.IFeatureAvailability? features = null)
{
    /// <summary>Stores the change, deletes the previous upload (best effort) and returns the signed-in user.</summary>
    public async Task<CurrentUserDto> ApplyAsync(Guid userId, AvatarKind kind, string? presetId, string? imageKey, CancellationToken cancellationToken)
    {
        var previous = await profiles.SetAvatarAsync(userId, kind, presetId, imageKey, cancellationToken);
        if (previous is not null && !string.Equals(previous, imageKey, StringComparison.Ordinal) && MediaKeys.IsValid(previous))
        {
            try
            {
                await store.DeleteAsync(previous, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The change is saved; an orphaned file is harmless (its key is random and no longer referenced).
                LogDeleteFailed(logger, ex.GetType().Name);
            }
        }

        var user = await accounts.FindByIdAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        return CurrentUserDto.From(user, limits, snapFridge, shoppingBasket, await features.SmartBasketForAsync(user, cancellationToken), await features.NutritionForAsync(user, cancellationToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The previous avatar image could not be deleted ({ExceptionType})")]
    private static partial void LogDeleteFailed(ILogger logger, string exceptionType);
}

/// <summary>
/// Use case: upload a photo as the avatar. The file is checked by its signature (JPEG, PNG or WebP; 415
/// <c>unsupported-image</c> / <c>invalid-image</c>), at most 5 MB (413 <c>image-too-large</c>), and re-encoded (EXIF/GPS
/// stripped, a 256 px square WebP) under a new random key; the previous upload is deleted. Returns the signed-in user.
/// </summary>
public sealed class UploadAvatarHandler(IImageProcessor processor, IImageStore store, AvatarChanges changes, ICurrentUser caller)
{
    public async Task<CurrentUserDto> HandleAsync(UploadAvatarCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        if (command.Length > ImageLimits.MaxUploadBytes)
        {
            throw new ImageRejectedException(ImageRejection.TooLarge);
        }

        var result = await processor.ProcessAvatarAsync(command.Content, cancellationToken);
        if (result.Rejection is { } rejection || result.Content is null)
        {
            throw new ImageRejectedException(result.Rejection ?? ImageRejection.Invalid);
        }

        var key = MediaKeys.NewAvatarKey(result.Extension ?? "webp");
        await store.PutAsync(key, result.Content, result.ContentType ?? MediaKeys.ContentTypeOf(key), cancellationToken);
        return await changes.ApplyAsync(userId, AvatarKind.Upload, null, key, cancellationToken);
    }
}

/// <summary>Use case: pick a preset avatar (the previous upload is deleted). Returns the signed-in user.</summary>
public sealed class SetAvatarPresetHandler(AvatarChanges changes, ICurrentUser caller)
{
    public Task<CurrentUserDto> HandleAsync(SetAvatarPresetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        return changes.ApplyAsync(userId, AvatarKind.Preset, request.PresetId, null, cancellationToken);
    }
}

/// <summary>Use case: remove the avatar (back to the initial; the previous upload is deleted). Returns the signed-in user.</summary>
public sealed class RemoveAvatarHandler(AvatarChanges changes, ICurrentUser caller)
{
    public Task<CurrentUserDto> HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        return changes.ApplyAsync(userId, AvatarKind.None, null, null, cancellationToken);
    }
}

/// <summary>A media key from the URL (<c>GET /api/v1/media/{key}</c>).</summary>
/// <param name="Key">The key, e.g. <c>avatars/{32 hex}.webp</c>.</param>
public sealed record MediaQuery(string Key);

/// <summary>Rules for <see cref="MediaQuery"/>: the strict key format (anything else is 404, never a file-system lookup).</summary>
public sealed class MediaQueryValidator : AbstractValidator<MediaQuery>
{
    public MediaQueryValidator()
    {
        RuleFor(q => q.Key).Must(MediaKeys.IsValid).WithMessage("Unknown media.");
    }
}

/// <summary>Use case: read a stored image. Public (keys are random and unguessable). Null when the key is malformed or unknown.</summary>
public sealed class GetMediaHandler(IImageStore store)
{
    public async Task<StoredImage?> HandleAsync(MediaQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!MediaKeys.IsValid(query.Key))
        {
            return null;
        }

        var image = await store.OpenAsync(query.Key, cancellationToken);
        return image is null ? null : image with { ContentType = MediaKeys.ContentTypeOf(query.Key) };
    }
}
