using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.MyFridge;

/// <summary>Problem codes of the fridge use cases.</summary>
public static class FridgeProblemCodes
{
    /// <summary>The add would take the fridge over its cap (<see cref="FridgeOptions.MaxItems"/>); nothing was added (409).</summary>
    public const string FridgeFull = "fridge-full";

    /// <summary>Another visible extra fridge of the caller already has this name (case-insensitive); nothing was written (409).</summary>
    public const string FridgeNameTaken = "fridge-name-taken";

    /// <summary>The main fridge can't be renamed or deleted (409).</summary>
    public const string MainFridge = "main-fridge";
}

/// <summary>
/// The <c>Fridge</c> configuration section. Registered as a singleton by the API (bound from configuration), with these
/// defaults when the section is missing.
/// </summary>
public sealed record FridgeOptions
{
    public const string SectionName = "Fridge";

    /// <summary>
    /// The default cap on items per fridge. Equal to <see cref="SuggestionRules.MaxFridgeItems"/>, so a full server
    /// fridge can always be sent to the matching engine as it is.
    /// </summary>
    public const int DefaultMaxItems = SuggestionRules.MaxFridgeItems;

    /// <summary>How many items one user's fridge may hold (<c>Fridge:MaxItems</c>, default 100). Negative values count as 0.</summary>
    public int MaxItems { get; init; } = DefaultMaxItems;

    /// <summary>The cap the handlers apply.</summary>
    internal int Limit => Math.Max(0, MaxItems);
}

/// <summary>Bounds shared by the fridge validators.</summary>
public static class FridgeRules
{
    /// <summary>The most items one add may carry (the default fridge cap).</summary>
    public const int MaxItemsPerRequest = FridgeOptions.DefaultMaxItems;

    /// <summary>The earliest accepted <c>expiresOn</c>.</summary>
    public static readonly DateOnly MinExpiresOn = new(2000, 1, 1);

    /// <summary>How far ahead an <c>expiresOn</c> may lie, in years from today (UTC).</summary>
    public const int MaxExpiresOnYearsAhead = 10;

    /// <summary>The latest accepted <c>expiresOn</c>: today (UTC) + <see cref="MaxExpiresOnYearsAhead"/> years.</summary>
    public static DateOnly MaxExpiresOn(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime).AddYears(MaxExpiresOnYearsAhead);
    }

    internal static IRuleBuilderOptions<T, DateOnly?> ValidExpiresOn<T>(this IRuleBuilder<T, DateOnly?> rule, TimeProvider timeProvider) =>
        rule
            .Must(date => date is null || (date.Value >= MinExpiresOn && date.Value <= MaxExpiresOn(timeProvider)))
            .WithMessage($"'{{PropertyName}}' must be between {MinExpiresOn:yyyy-MM-dd} and {MaxExpiresOnYearsAhead} years from today.");

    internal static Quantity ToQuantity(this QuantityDto dto) => new(dto.Amount, dto.AmountMax, dto.Unit);
}

// ---------------------------------------------------------------- Contracts

/// <summary>The caller's fridge (<c>GET /api/v1/me/fridge</c>).</summary>
/// <param name="Items">The items, oldest first (<c>addedAt</c>, then <c>productId</c>), names in the request language.</param>
/// <param name="MaxItems">The most items the fridge may hold; adding more answers 409 <c>fridge-full</c>.</param>
public sealed record FridgeResponse(IReadOnlyList<UserFridgeItemDto> Items, int MaxItems);

/// <summary>One product in the fridge.</summary>
/// <param name="ProductId">The product (the id to change or remove it with).</param>
/// <param name="Name">The product name in the request language (the Bulgarian name when it has none there).</param>
/// <param name="Category">The product group.</param>
/// <param name="IsPantryStaple">A pantry staple (salt, oil, ...): matching counts it as available anyway.</param>
/// <param name="Quantity">The quantity, or null when none was given.</param>
/// <param name="ExpiresOn">The best-before date (<c>yyyy-MM-dd</c>), or null.</param>
/// <param name="Source">How it first reached the fridge: <c>manual</c>, <c>scan</c>, <c>shoppingList</c> or <c>guestMerge</c>.</param>
/// <param name="AddedAt">When it was first added (UTC).</param>
public sealed record UserFridgeItemDto(
    Guid ProductId,
    string Name,
    ProductCategory Category,
    bool IsPantryStaple,
    QuantityDto? Quantity,
    DateOnly? ExpiresOn,
    FridgeItemSource Source,
    DateTimeOffset AddedAt);

/// <summary>One product to add (<c>POST /api/v1/me/fridge/items</c>).</summary>
/// <param name="ProductId">An active catalogue product.</param>
/// <param name="Quantity">Optional quantity. On a product already in the fridge it replaces the stored one (except in a guest merge).</param>
/// <param name="ExpiresOn">Optional best-before date (2000-01-01 to 10 years ahead). On a product already in the fridge it replaces the stored one (except in a guest merge).</param>
public sealed record AddFridgeItemDto(Guid ProductId, QuantityDto? Quantity = null, DateOnly? ExpiresOn = null);

/// <summary>The body of <c>POST /api/v1/me/fridge/items</c>.</summary>
/// <param name="Items">1–100 products, no duplicate <c>productId</c>.</param>
/// <param name="GuestMerge">
/// True when merging the browser's guest fridge at sign-in: products already in the server fridge are left untouched and
/// new ones are marked <c>guestMerge</c>. False (default): a normal add; given values replace stored ones.
/// </param>
public sealed record AddFridgeItemsRequest(IReadOnlyList<AddFridgeItemDto> Items, bool GuestMerge = false);

/// <summary>What an add did.</summary>
/// <param name="Added">Products that were not in the fridge and now are.</param>
/// <param name="Updated">Products already there whose quantity or expiry changed.</param>
/// <param name="Unchanged">Products already there that the add did not change.</param>
/// <param name="TotalCount">The number of items in the fridge now.</param>
public sealed record AddFridgeItemsResponse(int Added, int Updated, int Unchanged, int TotalCount);

/// <summary>
/// The body of <c>PATCH /api/v1/me/fridge/items/{productId}</c>. Quantity and expiry change independently; a field left
/// out (or null) with its <c>clear*</c> flag false stays as it is. At least one change is required.
/// </summary>
/// <param name="Quantity">A new quantity, or null to keep it.</param>
/// <param name="ClearQuantity">True to remove the quantity (not together with <c>quantity</c>).</param>
/// <param name="ExpiresOn">A new best-before date (2000-01-01 to 10 years ahead), or null to keep it.</param>
/// <param name="ClearExpiresOn">True to remove the best-before date (not together with <c>expiresOn</c>).</param>
public sealed record UpdateFridgeItemRequest(
    QuantityDto? Quantity = null,
    bool ClearQuantity = false,
    DateOnly? ExpiresOn = null,
    bool ClearExpiresOn = false);

/// <summary>Change a fridge item: the route's <c>productId</c> and the body.</summary>
/// <param name="ProductId">The product id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record UpdateFridgeItemCommand(Guid ProductId, UpdateFridgeItemRequest Body);

/// <summary>An item to remove (<c>DELETE /api/v1/me/fridge/items/{productId}</c>).</summary>
/// <param name="ProductId">The product id from the route.</param>
public sealed record FridgeItemCommand(Guid ProductId);

// ---------------------------------------------------------------- Validators

/// <summary>
/// Rules for <see cref="AddFridgeItemsRequest"/>: 1 to <see cref="FridgeRules.MaxItemsPerRequest"/> items, none null, no
/// empty or duplicate product ids, quantities like every client <see cref="QuantityDto"/>, expiry dates in range.
/// </summary>
public sealed class AddFridgeItemsRequestValidator : AbstractValidator<AddFridgeItemsRequest>
{
    public AddFridgeItemsRequestValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        RuleFor(r => r.Items).NotEmpty();
        RuleFor(r => r.Items.Count)
            .LessThanOrEqualTo(FridgeRules.MaxItemsPerRequest)
            .When(r => r.Items is not null)
            .OverridePropertyName(nameof(AddFridgeItemsRequest.Items));
        RuleForEach(r => r.Items).NotNull().ChildRules(item =>
        {
            item.RuleFor(i => i.ProductId).NotEmpty();
            item.RuleFor(i => i.Quantity!).SetValidator(new QuantityDtoValidator()).When(i => i.Quantity is not null);
            item.RuleFor(i => i.ExpiresOn).ValidExpiresOn(timeProvider);
        });
        RuleFor(r => r.Items)
            .Must(items => items.Where(i => i is not null).Select(i => i.ProductId).Distinct().Count() == items.Count(i => i is not null))
            .WithMessage("'{PropertyName}' must not contain the same product twice.")
            .When(r => r.Items is not null);
    }
}

/// <summary>
/// Rules for <see cref="UpdateFridgeItemCommand"/>: a product id; at least one change; <c>quantity</c> not with
/// <c>clearQuantity</c>, <c>expiresOn</c> not with <c>clearExpiresOn</c>; values valid.
/// </summary>
public sealed class UpdateFridgeItemCommandValidator : AbstractValidator<UpdateFridgeItemCommand>
{
    public UpdateFridgeItemCommandValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        When(c => c.Body is not null, () =>
        {
            RuleFor(c => c.Body)
                .Must(b => b.Quantity is not null || b.ClearQuantity || b.ExpiresOn is not null || b.ClearExpiresOn)
                .WithMessage("Send at least one of 'quantity', 'clearQuantity', 'expiresOn' or 'clearExpiresOn'.")
                .OverridePropertyName("body");
            RuleFor(c => c.Body.Quantity!)
                .SetValidator(new QuantityDtoValidator())
                .When(c => c.Body.Quantity is not null)
                .OverridePropertyName("quantity");
            RuleFor(c => c.Body.ClearQuantity)
                .Equal(false)
                .When(c => c.Body.Quantity is not null)
                .WithMessage("'clearQuantity' cannot be combined with 'quantity'.")
                .OverridePropertyName("clearQuantity");
            RuleFor(c => c.Body.ExpiresOn)
                .ValidExpiresOn(timeProvider)
                .OverridePropertyName("expiresOn");
            RuleFor(c => c.Body.ClearExpiresOn)
                .Equal(false)
                .When(c => c.Body.ExpiresOn is not null)
                .WithMessage("'clearExpiresOn' cannot be combined with 'expiresOn'.")
                .OverridePropertyName("clearExpiresOn");
        });
    }
}

/// <summary>Rules for <see cref="FridgeItemCommand"/>.</summary>
public sealed class FridgeItemCommandValidator : AbstractValidator<FridgeItemCommand>
{
    public FridgeItemCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: the caller's <b>active</b> fridge. Any signed-in account, also one without a role (it may still read and
/// empty its fridge, only adding needs User level). For User level and above, plan sync runs first, so after a downgrade
/// the extra fridges are hidden and the main fridge is the active one before it is read; a role-less account skips the
/// sync and reads its active fridge as it is. Only the fridge rows are read from the database; product names and
/// categories come live from the in-memory catalogue index in the request language. A guest gets 401 before any store
/// is touched.
/// </summary>
public sealed class GetFridgeHandler(
    IUserFridgeStore store,
    CatalogueIndex index,
    ICurrentUser caller,
    FridgeOptions options,
    SavedItemsPlanSync planSync)
{
    public async Task<FridgeResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        if (caller.IsAtLeast(RoleLevel.User))
        {
            await planSync.SyncAsync(cancellationToken);
        }

        var records = await store.ListAsync(userId, cancellationToken);
        return new FridgeResponse(FridgeItemViews.ToDtos(records, index.Current, language), options.Limit);
    }
}

/// <summary>Maps fridge item records to the contract, names from the in-memory catalogue index (shared with the company views).</summary>
internal static class FridgeItemViews
{
    /// <summary>The items oldest first (<c>addedAt</c>, then <c>productId</c>), names in <paramref name="language"/>.</summary>
    public static List<UserFridgeItemDto> ToDtos(IReadOnlyList<FridgeItemRecord> records, CatalogueData data, Language language)
    {
        var items = new List<UserFridgeItemDto>(records.Count);
        foreach (var record in records.OrderBy(r => r.AddedAt).ThenBy(r => r.ProductId))
        {
            // Defensive: the index holds every product, so an item whose product it does not know is left out.
            if (!data.Products.TryGetValue(record.ProductId, out var product))
            {
                continue;
            }

            var quantity = record.Quantity is { Unit: Unit.Unspecified, Amount: null } ? null : QuantityDto.From(record.Quantity);
            items.Add(new UserFridgeItemDto(
                record.ProductId,
                product.NameIn(language),
                product.Category,
                product.IsPantryStaple,
                quantity,
                record.ExpiresOn,
                record.Source,
                Utc.From(record.AddedAt)));
        }

        return items;
    }
}

/// <summary>
/// Use case: add products to the caller's fridge (also the guest-fridge merge at sign-in). User level and above.
/// <list type="number">
/// <item>Every product must be an active product of the catalogue index: otherwise 400 on <c>items[i].productId</c>.</item>
/// <item>A normal add merges with <see cref="FridgeMergeMode.Replace"/> and source <c>Manual</c>; a guest merge with
/// <see cref="FridgeMergeMode.KeepExisting"/> and source <c>GuestMerge</c>.</item>
/// <item>The store merges atomically and never removes or lowers anything; going over <see cref="FridgeOptions.MaxItems"/>
/// answers 409 <c>fridge-full</c> and adds nothing.</item>
/// </list>
/// The owner is the caller, never an id from the request.
/// </summary>
public sealed class AddFridgeItemsHandler(IUserFridgeStore store, CatalogueIndex index, ICurrentUser caller, FridgeOptions options)
{
    public async Task<AddFridgeItemsResponse> HandleAsync(AddFridgeItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireLevel(RoleLevel.User);
        var data = index.Current;

        var failures = new List<ValidationFailure>();
        for (var i = 0; i < request.Items.Count; i++)
        {
            var productId = request.Items[i].ProductId;
            if (!data.Products.TryGetValue(productId, out var product) || product.Status != ProductStatus.Active)
            {
                failures.Add(new ValidationFailure($"items[{i}].productId", "This is not an active catalogue product.", productId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var (mode, source) = request.GuestMerge
            ? (FridgeMergeMode.KeepExisting, FridgeItemSource.GuestMerge)
            : (FridgeMergeMode.Replace, FridgeItemSource.Manual);

        List<FridgeAddition> additions =
        [
            .. request.Items
                .DistinctBy(item => item.ProductId)
                .Select(item => new FridgeAddition(item.ProductId, item.Quantity?.ToQuantity(), item.ExpiresOn, source)),
        ];

        var outcome = await store.AddAsync(userId, additions, options.Limit, mode, cancellationToken);
        if (outcome.LimitReached)
        {
            throw new StateConflictException(FridgeProblemCodes.FridgeFull, "The fridge is full.");
        }

        return new AddFridgeItemsResponse(outcome.Added, outcome.Updated, outcome.Unchanged, outcome.TotalCount);
    }
}

/// <summary>
/// Use case: set or clear the quantity and/or the expiry of one item. Any signed-in user. 404 when the product is not in
/// the caller's own fridge (another user's item is never touched).
/// </summary>
public sealed class UpdateFridgeItemHandler(IUserFridgeStore store, ICurrentUser caller)
{
    public async Task HandleAsync(UpdateFridgeItemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        var body = command.Body;

        Quantity? quantity = body.Quantity is { } dto
            ? dto.ToQuantity()
            : body.ClearQuantity ? Quantity.Unspecified : null;
        var setExpiresOn = body.ExpiresOn is not null || body.ClearExpiresOn;
        var patch = new FridgeItemPatch(quantity, setExpiresOn, body.ExpiresOn);

        if (!await store.UpdateAsync(userId, command.ProductId, patch, cancellationToken))
        {
            throw new EntityNotFoundException("FridgeItem", command.ProductId.ToString());
        }
    }
}

/// <summary>Use case: remove one item (idempotent). Any signed-in user, so a downgraded account can always clean up.</summary>
public sealed class RemoveFridgeItemHandler(IUserFridgeStore store, ICurrentUser caller)
{
    public async Task HandleAsync(FridgeItemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        await store.RemoveAsync(userId, command.ProductId, cancellationToken);
    }
}

/// <summary>Use case: empty the caller's fridge (idempotent). Any signed-in user.</summary>
public sealed class ClearFridgeHandler(IUserFridgeStore store, ICurrentUser caller)
{
    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        await store.ClearAsync(userId, cancellationToken);
    }
}
