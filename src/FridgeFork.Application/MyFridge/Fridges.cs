using FluentValidation;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Users;

namespace FridgeFork.Application.MyFridge;

/// <summary>Bounds of the fridge-management validators.</summary>
public static class FridgeNameRules
{
    /// <summary>The longest fridge name, after trimming.</summary>
    public const int MaxNameLength = 40;

    /// <summary>A required fridge name: 1–40 characters of one-line plain text after trimming.</summary>
    internal static IRuleBuilderOptions<T, string?> Name<T>(IRuleBuilder<T, string?> rule) =>
        rule.Must(name => !string.IsNullOrWhiteSpace(name))
            .WithMessage("'{PropertyName}' must not be empty.")
            .Must(name => name is null || name.Trim().Length <= MaxNameLength)
            .WithMessage($"'{{PropertyName}}' must be {MaxNameLength} characters or fewer.")
            .PlainTextLine();
}

// ---------------------------------------------------------------- Contracts

/// <summary>One of the caller's visible fridges.</summary>
/// <param name="Id">The fridge id (to rename, delete or activate it with).</param>
/// <param name="Name">The name of an extra fridge; null for the main fridge (show it as "My fridge").</param>
/// <param name="IsMain">True for the main fridge: it can't be renamed or deleted and never counts toward the limit.</param>
/// <param name="IsActive">True for the active fridge (exactly one per list): every <c>/me/fridge</c> call, SnapMyFridge, the shopping list's missing mode and the guest merge use it.</param>
/// <param name="ItemCount">The number of items in the fridge.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
public sealed record FridgeSummaryDto(Guid Id, string? Name, bool IsMain, bool IsActive, int ItemCount, DateTimeOffset CreatedAt);

/// <summary>The caller's fridges (<c>GET /api/v1/me/fridges</c>).</summary>
/// <param name="Fridges">The visible fridges: the main fridge first, then the extra fridges oldest first. Never empty.</param>
/// <param name="ActiveFridgeId">The id of the active fridge (the one with <c>isActive</c>).</param>
/// <param name="ExtraFridgeCount">Visible extra fridges (the main fridge not counted).</param>
/// <param name="ExtraFridgeLimit">The plan's cap on visible extra fridges: 0 Free, 1 Pro, 3 Premium, null (no cap) Admin and above.</param>
/// <param name="HiddenCount">Extra fridges hidden by a plan downgrade: kept, not listed, restored on an upgrade.</param>
public sealed record FridgesResponse(
    IReadOnlyList<FridgeSummaryDto> Fridges,
    Guid ActiveFridgeId,
    int ExtraFridgeCount,
    int? ExtraFridgeLimit,
    int HiddenCount);

/// <summary>The body of <c>POST /api/v1/me/fridges</c>: save a copy of the active fridge under a new name.</summary>
/// <param name="Name">The new fridge's name: 1–40 characters of one-line plain text (trimmed), unique among the caller's visible extra fridges (case-insensitive).</param>
public sealed record CreateFridgeRequest(string Name);

/// <summary>The body of <c>PATCH /api/v1/me/fridges/{fridgeId}</c>.</summary>
/// <param name="Name">The new name: 1–40 characters of one-line plain text (trimmed), unique among the caller's other visible extra fridges (case-insensitive).</param>
public sealed record RenameFridgeRequest(string Name);

/// <summary>Rename a fridge: the route's <c>fridgeId</c> and the body.</summary>
/// <param name="FridgeId">The fridge id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record RenameFridgeCommand(Guid FridgeId, RenameFridgeRequest Body);

/// <summary>A fridge to delete (<c>DELETE /api/v1/me/fridges/{fridgeId}</c>).</summary>
/// <param name="FridgeId">The fridge id from the route.</param>
public sealed record FridgeIdCommand(Guid FridgeId);

/// <summary>The body of <c>PUT /api/v1/me/fridges/active</c>.</summary>
/// <param name="FridgeId">One of the caller's visible fridges (the main one included).</param>
public sealed record SetActiveFridgeRequest(Guid FridgeId);

// ---------------------------------------------------------------- Validators

/// <summary>Rules for <see cref="CreateFridgeRequest"/>: a name of 1–40 characters of one-line plain text after trimming.</summary>
public sealed class CreateFridgeRequestValidator : AbstractValidator<CreateFridgeRequest>
{
    public CreateFridgeRequestValidator()
    {
        FridgeNameRules.Name(RuleFor(r => r.Name));
    }
}

/// <summary>Rules for <see cref="RenameFridgeCommand"/>: a fridge id; a name of 1–40 characters of one-line plain text after trimming.</summary>
public sealed class RenameFridgeCommandValidator : AbstractValidator<RenameFridgeCommand>
{
    public RenameFridgeCommandValidator()
    {
        RuleFor(c => c.FridgeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        When(c => c.Body is not null, () => FridgeNameRules.Name(RuleFor(c => c.Body.Name)).OverridePropertyName("name"));
    }
}

/// <summary>Rules for <see cref="FridgeIdCommand"/>.</summary>
public sealed class FridgeIdCommandValidator : AbstractValidator<FridgeIdCommand>
{
    public FridgeIdCommandValidator()
    {
        RuleFor(c => c.FridgeId).NotEmpty();
    }
}

/// <summary>Rules for <see cref="SetActiveFridgeRequest"/>.</summary>
public sealed class SetActiveFridgeRequestValidator : AbstractValidator<SetActiveFridgeRequest>
{
    public SetActiveFridgeRequestValidator()
    {
        RuleFor(r => r.FridgeId).NotEmpty();
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>Maps <see cref="IFridgeStore"/> records and outcomes to the contract.</summary>
internal static class FridgeViews
{
    public static FridgeSummaryDto ToDto(this FridgeRecord record) =>
        new(record.Id, record.Name, record.IsMain, record.IsActive, record.ItemCount, Utc.From(record.CreatedAt));

    public static FridgesResponse ToResponse(this FridgeOverview overview, int? limit)
    {
        var fridges = overview.Fridges.Select(ToDto).ToList();
        var active = fridges.FirstOrDefault(f => f.IsActive) ?? fridges.First(f => f.IsMain);
        return new FridgesResponse(fridges, active.Id, fridges.Count(f => !f.IsMain), limit, overview.HiddenCount);
    }

    /// <summary>Throws the problem of a failed write; returns for <see cref="FridgeWriteOutcome.Done"/>.</summary>
    public static void ThrowUnlessDone(this FridgeWriteOutcome outcome, Guid fridgeId, int? limit)
    {
        switch (outcome)
        {
            case FridgeWriteOutcome.Done:
                return;
            case FridgeWriteOutcome.LimitReached:
                throw new SavedLimitReachedException(SavedItemKind.Fridge, limit ?? 0);
            case FridgeWriteOutcome.NameTaken:
                throw new StateConflictException(FridgeProblemCodes.FridgeNameTaken, "Another fridge already has this name.");
            case FridgeWriteOutcome.MainFridge:
                throw new StateConflictException(FridgeProblemCodes.MainFridge, "The main fridge can't be renamed or deleted.");
            default:
                throw new EntityNotFoundException("Fridge", fridgeId.ToString());
        }
    }

    /// <summary>The visible fridge with this id after a write, or 404 (e.g. deleted from another device meanwhile).</summary>
    public static async Task<FridgeSummaryDto> ReadOneAsync(this IFridgeStore store, Guid userId, Guid fridgeId, CancellationToken cancellationToken)
    {
        var overview = await store.ListAsync(userId, cancellationToken);
        return overview.Fridges.FirstOrDefault(f => f.Id == fridgeId)?.ToDto()
            ?? throw new EntityNotFoundException("Fridge", fridgeId.ToString());
    }
}

/// <summary>
/// Use case: the caller's visible fridges, which one is active, and the count and cap of extra fridges. Any signed-in
/// user (a free account just has its main fridge). Plan sync runs first, so fridges over a lower plan are hidden (and the
/// main fridge made active) before they are listed; the main fridge is created on first use.
/// </summary>
public sealed class ListFridgesHandler(IFridgeStore store, SavedItemsPlanSync planSync, PlanLimitsOptions limits)
{
    public async Task<FridgesResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        return (await store.ListAsync(userId, cancellationToken)).ToResponse(tier.ExtraFridges);
    }
}

/// <summary>
/// Use case: save a copy of the active fridge as a new, named extra fridge (items, quantities, expiry dates and sources
/// copied). The active fridge does not change. Needs extra fridges in the plan (Pro and above): 403
/// <c>feature-requires-pro</c> otherwise. At the plan's cap of visible extra fridges: 409 <c>saved-limit-reached</c>
/// with <c>kind</c> = <c>fridge</c>; a name another visible extra fridge has: 409 <c>fridge-name-taken</c>. Both checks
/// run in the store under the per-user lock.
/// </summary>
public sealed class CreateFridgeHandler(IFridgeStore store, SavedItemsPlanSync planSync, PlanLimitsOptions limits)
{
    public async Task<FridgeSummaryDto> HandleAsync(CreateFridgeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        if (!PlanTierLimits.Includes(tier.ExtraFridges))
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureRequiresPro, "Extra fridges need a Pro or Premium plan.");
        }

        var id = Guid.CreateVersion7();
        var outcome = await store.CreateCopyAsync(userId, id, request.Name.Trim(), tier.ExtraFridges, cancellationToken);
        outcome.ThrowUnlessDone(id, tier.ExtraFridges);
        return await store.ReadOneAsync(userId, id, cancellationToken);
    }
}

/// <summary>
/// Use case: rename one of the caller's visible extra fridges. Any signed-in user (a fridge that is visible may always be
/// renamed). 404 for another user's, a hidden or an unknown fridge; 409 <c>main-fridge</c> for the main fridge; 409
/// <c>fridge-name-taken</c> when another visible extra fridge has the name.
/// </summary>
public sealed class RenameFridgeHandler(IFridgeStore store, SavedItemsPlanSync planSync, PlanLimitsOptions limits)
{
    public async Task<FridgeSummaryDto> HandleAsync(RenameFridgeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        var outcome = await store.RenameAsync(userId, command.FridgeId, command.Body.Name.Trim(), cancellationToken);
        outcome.ThrowUnlessDone(command.FridgeId, tier.ExtraFridges);
        return await store.ReadOneAsync(userId, command.FridgeId, cancellationToken);
    }
}

/// <summary>
/// Use case: delete one of the caller's visible extra fridges with all its items. Any signed-in user, so a downgraded
/// account can still clean up. When it was the active fridge, the main fridge becomes active. 404 for another user's, a
/// hidden or an unknown fridge; 409 <c>main-fridge</c> for the main fridge.
/// </summary>
public sealed class DeleteFridgeHandler(IFridgeStore store, SavedItemsPlanSync planSync, PlanLimitsOptions limits)
{
    public async Task HandleAsync(FridgeIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        var outcome = await store.DeleteAsync(userId, command.FridgeId, cancellationToken);
        outcome.ThrowUnlessDone(command.FridgeId, tier.ExtraFridges);
    }
}

/// <summary>
/// Use case: make one of the caller's visible fridges (the main one included) the active fridge. Idempotent. Any
/// signed-in user. 404 for another user's, a hidden or an unknown fridge. Returns the fridges as
/// <see cref="ListFridgesHandler"/> does.
/// </summary>
public sealed class SetActiveFridgeHandler(IFridgeStore store, SavedItemsPlanSync planSync, PlanLimitsOptions limits)
{
    public async Task<FridgesResponse> HandleAsync(SetActiveFridgeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var tier = limits.For(level);
        var outcome = await store.ActivateAsync(userId, request.FridgeId, cancellationToken);
        outcome.ThrowUnlessDone(request.FridgeId, tier.ExtraFridges);
        return (await store.ListAsync(userId, cancellationToken)).ToResponse(tier.ExtraFridges);
    }
}
