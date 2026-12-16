using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Companies;

/// <summary>
/// A member as the company tools act on it: the account, its effective level and plan tier, with the member's saves,
/// fridges and menus synced to that plan first (a downgrade by the company admin hides extras lazily; this makes it
/// visible at once).
/// </summary>
/// <param name="Actor">The acting company admin.</param>
/// <param name="Account">The member.</param>
/// <param name="Plan">The member's effective plan (level, plus the Business tier of the company's active Business plan).</param>
/// <param name="Tier">The member's plan limits.</param>
internal sealed record CompanyMember(CompanyActor Actor, ManagedUser Account, EffectivePlan Plan, PlanTierLimits Tier)
{
    public Guid UserId => Account.Id;
}

/// <summary>Resolves the acting company admin and a member of their company (see <see cref="CompanyAccess"/>).</summary>
public sealed class CompanyMemberResolver(
    IUserAdministration users,
    ICompanyDirectory directory,
    ISavedItemsStore savedItems,
    PlanLimitsOptions limits,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    /// <summary>
    /// The company admin and the member (404 outside the company), with the member's plan synced. With
    /// <paramref name="forWrite"/>, the write guards apply (<see cref="CompanyAccess.EnsureCanWrite"/>).
    /// </summary>
    internal async Task<CompanyMember> ResolveAsync(Guid userId, bool forWrite, CancellationToken cancellationToken)
    {
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var account = await actor.RequireMemberAccountAsync(directory, users, userId, cancellationToken);
        if (forWrite)
        {
            CompanyAccess.EnsureCanWrite(actor, account);
        }

        var now = timeProvider.GetUtcNow();
        var plan = new EffectivePlan(CompanyAccess.EffectiveLevel(account, now.UtcDateTime), actor.BusinessActiveAt(now));
        if (plan.Level >= RoleLevel.User)
        {
            await savedItems.SyncPlanAsync(account.Id, plan.FeatureLevel, now.UtcDateTime, cancellationToken);
        }

        return new CompanyMember(actor, account, plan, limits.For(plan));
    }
}

/// <summary>Use case: a member's visible fridges, which one is active, and the count and cap of extra fridges (read-only).</summary>
public sealed class ListCompanyUserFridgesHandler(CompanyMemberResolver members, IFridgeStore fridges)
{
    public async Task<FridgesResponse> HandleAsync(CompanyMemberQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var member = await members.ResolveAsync(query.UserId, forWrite: false, cancellationToken);
        return (await fridges.ListAsync(member.UserId, cancellationToken)).ToResponse(member.Tier.ExtraFridges);
    }
}

/// <summary>
/// Use case: one visible fridge of a member with its items (names in the request language). A hidden fridge (plan
/// downgrade), another user's fridge and an unknown id are all 404.
/// </summary>
public sealed class GetCompanyUserFridgeHandler(
    CompanyMemberResolver members,
    IFridgeStore fridges,
    IFridgeItemStore items,
    CatalogueIndex index,
    FridgeOptions options)
{
    public async Task<CompanyFridgeDto> HandleAsync(CompanyFridgeQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var member = await members.ResolveAsync(query.UserId, forWrite: false, cancellationToken);
        var fridge = (await fridges.ListAsync(member.UserId, cancellationToken)).Fridges.FirstOrDefault(f => f.Id == query.FridgeId)
            ?? throw new EntityNotFoundException("Fridge", query.FridgeId.ToString());
        var records = await items.ListAsync(member.UserId, query.FridgeId, cancellationToken)
            ?? throw new EntityNotFoundException("Fridge", query.FridgeId.ToString());
        return new CompanyFridgeDto(fridge.ToDto(), FridgeItemViews.ToDtos(records, index.Current, language), options.Limit);
    }
}

/// <summary>
/// Use case: a company admin adds products to one of a member's fridges (any visible fridge; the active one never
/// changes). The rules of <c>POST /me/fridge/items</c>: active catalogue products only (400 on <c>items[i].productId</c>),
/// a given quantity or expiry replaces the stored one, over the cap 409 <c>fridge-full</c> and nothing added. Write guards
/// (<see cref="CompanyAccess.EnsureCanWrite"/>). Audited (<c>company.fridge.items-add</c>) when something changed.
/// </summary>
public sealed class AddCompanyFridgeItemsHandler(
    CompanyMemberResolver members,
    IFridgeItemStore items,
    CatalogueIndex index,
    IAuditLogWriter audit,
    FridgeOptions options)
{
    public async Task<AddFridgeItemsResponse> HandleAsync(CompanyAddFridgeItemsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var member = await members.ResolveAsync(command.UserId, forWrite: true, cancellationToken);
        var data = index.Current;

        var failures = new List<ValidationFailure>();
        for (var i = 0; i < command.Body.Items.Count; i++)
        {
            var productId = command.Body.Items[i].ProductId;
            if (!data.Products.TryGetValue(productId, out var product) || product.Status != ProductStatus.Active)
            {
                failures.Add(new ValidationFailure($"items[{i}].productId", "This is not an active catalogue product.", productId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        List<FridgeAddition> additions =
        [
            .. command.Body.Items
                .DistinctBy(item => item.ProductId)
                .Select(item => new FridgeAddition(item.ProductId, item.Quantity?.ToQuantity(), item.ExpiresOn, FridgeItemSource.Manual)),
        ];

        var outcome = await items.AddAsync(member.UserId, command.FridgeId, additions, options.Limit, cancellationToken)
            ?? throw new EntityNotFoundException("Fridge", command.FridgeId.ToString());
        if (outcome.LimitReached)
        {
            throw new Abstractions.Persistence.StateConflictException(FridgeProblemCodes.FridgeFull, "The fridge is full.");
        }

        if (outcome.Added + outcome.Updated > 0)
        {
            await audit.WriteAsync(
                new AuditEntry(
                    member.Actor.ActorId,
                    AuditActions.CompanyFridgeItemsAdd,
                    "User",
                    member.UserId.ToString(),
                    member.Actor.Ip,
                    member.Actor.Details(new(StringComparer.Ordinal)
                    {
                        ["fridgeId"] = command.FridgeId,
                        ["productIds"] = additions.Select(a => a.ProductId).ToList(),
                        ["added"] = outcome.Added,
                        ["updated"] = outcome.Updated,
                    })),
                cancellationToken);
        }

        return new AddFridgeItemsResponse(outcome.Added, outcome.Updated, outcome.Unchanged, outcome.TotalCount);
    }
}

/// <summary>
/// Use case: a company admin sets or clears the quantity and/or expiry of an item in one of a member's fridges. 404 when
/// the fridge is not a visible fridge of the member or the product is not in it. Write guards apply. Audited
/// (<c>company.fridge.item-update</c>).
/// </summary>
public sealed class UpdateCompanyFridgeItemHandler(CompanyMemberResolver members, IFridgeItemStore items, IAuditLogWriter audit)
{
    public async Task HandleAsync(CompanyUpdateFridgeItemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var member = await members.ResolveAsync(command.UserId, forWrite: true, cancellationToken);
        var body = command.Body;
        Quantity? quantity = body.Quantity is { } dto
            ? dto.ToQuantity()
            : body.ClearQuantity ? Quantity.Unspecified : null;
        var setExpiresOn = body.ExpiresOn is not null || body.ClearExpiresOn;
        var patch = new FridgeItemPatch(quantity, setExpiresOn, body.ExpiresOn);

        switch (await items.UpdateAsync(member.UserId, command.FridgeId, command.ProductId, patch, cancellationToken))
        {
            case FridgeItemWriteOutcome.FridgeNotFound:
                throw new EntityNotFoundException("Fridge", command.FridgeId.ToString());
            case FridgeItemWriteOutcome.ItemNotFound:
                throw new EntityNotFoundException("FridgeItem", command.ProductId.ToString());
        }

        await audit.WriteAsync(
            new AuditEntry(
                member.Actor.ActorId,
                AuditActions.CompanyFridgeItemUpdate,
                "User",
                member.UserId.ToString(),
                member.Actor.Ip,
                member.Actor.Details(new(StringComparer.Ordinal)
                {
                    ["fridgeId"] = command.FridgeId,
                    ["productId"] = command.ProductId,
                    ["quantity"] = body.Quantity is not null || body.ClearQuantity,
                    ["expiresOn"] = setExpiresOn,
                })),
            cancellationToken);
    }
}

/// <summary>
/// Use case: a company admin removes an item from one of a member's fridges (idempotent: 204 also when it was not
/// there). 404 when the fridge is not a visible fridge of the member. Write guards apply. Audited
/// (<c>company.fridge.item-remove</c>) when an item was removed.
/// </summary>
public sealed class RemoveCompanyFridgeItemHandler(CompanyMemberResolver members, IFridgeItemStore items, IAuditLogWriter audit)
{
    public async Task HandleAsync(CompanyFridgeItemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var member = await members.ResolveAsync(command.UserId, forWrite: true, cancellationToken);
        var outcome = await items.RemoveAsync(member.UserId, command.FridgeId, command.ProductId, cancellationToken);
        if (outcome == FridgeItemWriteOutcome.FridgeNotFound)
        {
            throw new EntityNotFoundException("Fridge", command.FridgeId.ToString());
        }

        if (outcome != FridgeItemWriteOutcome.Done)
        {
            return;
        }

        await audit.WriteAsync(
            new AuditEntry(
                member.Actor.ActorId,
                AuditActions.CompanyFridgeItemRemove,
                "User",
                member.UserId.ToString(),
                member.Actor.Ip,
                member.Actor.Details(new(StringComparer.Ordinal)
                {
                    ["fridgeId"] = command.FridgeId,
                    ["productId"] = command.ProductId,
                })),
            cancellationToken);
    }
}
