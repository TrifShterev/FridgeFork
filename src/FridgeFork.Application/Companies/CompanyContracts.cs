using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Companies;

// ---------------------------------------------------------------- The company

/// <summary>The Owner's organization (<c>GET /api/v1/company</c>).</summary>
/// <param name="OrganizationId">The organization id.</param>
/// <param name="Name">The company name (plain text).</param>
/// <param name="RegistryId">The official registry id as typed.</param>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code, or null.</param>
/// <param name="MemberCount">Members that are not soft-deleted (Owners included).</param>
/// <param name="CompanyAdminCount">Owners that are not soft-deleted.</param>
/// <param name="UserLimit">How many live accounts the caller may create (set by the SuperAdmin, 0–10000).</param>
/// <param name="UsersCreated">
/// Live (not soft-deleted) accounts that count as the caller's users: created by the caller or taken over from a former Owner.
/// May be above <c>userLimit</c>; soft-deleting a member frees a seat.
/// </param>
/// <param name="CanCreateUsers">
/// True while <c>usersCreated</c> is below <c>userLimit</c>: <c>POST /company/users</c> may succeed (otherwise it answers
/// 409 <c>company-user-limit-reached</c>).
/// </param>
public sealed record CompanyDto(
    Guid OrganizationId,
    string Name,
    string RegistryId,
    string? CountryCode,
    int MemberCount,
    int CompanyAdminCount,
    int UserLimit,
    int UsersCreated,
    bool CanCreateUsers);

// ---------------------------------------------------------------- Users

/// <summary>A plan an Owner gives a member. On the wire: <c>user</c>, <c>pro</c>, <c>premium</c>. Company plans have no expiry.</summary>
public enum CompanyPlan
{
    User = 1,
    Pro = 2,
    Premium = 3,
}

/// <summary>A member of the company, as the Owner sees it.</summary>
/// <param name="Id">The account id.</param>
/// <param name="Email">The e-mail (also the sign-in name).</param>
/// <param name="DisplayName">The display name, or null.</param>
/// <param name="RoleLevel">The plan: <c>user</c>, <c>pro</c> or <c>premium</c>.</param>
/// <param name="IsCompanyAdmin">True for an Owner (only the SuperAdmin manages those: no write is allowed on them here).</param>
/// <param name="IsSelf">True for the caller's own account (no write is allowed on it here).</param>
/// <param name="TwoFactorEnabled">2FA is on.</param>
/// <param name="LockedOut">Locked out right now (too many failed sign-ins, or soft-deleted).</param>
/// <param name="CreatedAt">When the account was created (UTC).</param>
/// <param name="DeletedAt">When the account was soft-deleted (UTC), or null.</param>
public sealed record CompanyUserDto(
    Guid Id,
    string Email,
    string? DisplayName,
    RoleLevel RoleLevel,
    bool IsCompanyAdmin,
    bool IsSelf,
    bool TwoFactorEnabled,
    bool LockedOut,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletedAt)
{
    internal static CompanyUserDto From(ManagedUser user, Guid actorId, DateTimeOffset now) => new(
        user.Id,
        user.Email,
        user.DisplayName,
        CompanyAccess.EffectiveLevel(user, now.UtcDateTime),
        user.IsCompanyAdmin,
        user.Id == actorId,
        user.TwoFactorEnabled,
        user.LockoutEnd > now,
        Utc.From(user.CreatedAt),
        Utc.From(user.DeletedAt));
}

/// <summary>Member list input (<c>GET /api/v1/company/users</c>).</summary>
/// <param name="Q">Free text (max 100 chars), matched against e-mail and display name.</param>
/// <param name="Status"><c>active</c> (default), <c>deleted</c> or <c>all</c>.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record CompanyUserListRequest(string? Q, UserStatusFilter? Status, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxTextLength = 100;
}

/// <summary>Rules for <see cref="CompanyUserListRequest"/>.</summary>
public sealed class CompanyUserListRequestValidator : AbstractValidator<CompanyUserListRequest>
{
    public CompanyUserListRequestValidator()
    {
        RuleFor(r => r.Q).MaximumLength(CompanyUserListRequest.MaxTextLength).PlainTextLine();
        RuleFor(r => r.Status).IsInEnum().When(r => r.Status is not null);
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, CompanyUserListRequest.MaxPageSize).When(r => r.PageSize is not null);
    }
}

/// <summary>A page of members.</summary>
/// <param name="Items">The page, ordered by e-mail.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Members matching the query.</param>
public sealed record CompanyUserListResponse(IReadOnlyList<CompanyUserDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>A member from the route (<c>/api/v1/company/users/{userId}</c> and the read-only member views).</summary>
/// <param name="UserId">The member (never trusted: it must belong to the caller's organization, else 404).</param>
public sealed record CompanyMemberQuery(Guid UserId);

/// <summary>Rules for <see cref="CompanyMemberQuery"/>.</summary>
public sealed class CompanyMemberQueryValidator : AbstractValidator<CompanyMemberQuery>
{
    public CompanyMemberQueryValidator()
    {
        RuleFor(q => q.UserId).NotEmpty();
    }
}

/// <summary>A new member account (<c>POST /api/v1/company/users</c>).</summary>
/// <param name="Email">E-mail, also the sign-in name (max 256). Counts as confirmed.</param>
/// <param name="DisplayName">Display name (max 80, plain text), or null.</param>
/// <param name="Plan"><c>user</c>, <c>pro</c> or <c>premium</c> (no expiry while the account is in the company).</param>
/// <param name="Password">
/// The first password: 10–128 characters, checked against the password policy. Never echoed, logged or audited; hand it
/// over on a secure channel.
/// </param>
/// <param name="CountryCode">
/// The account's country (ISO 3166-1 alpha-2), or null. Stored as its profile country and sets its price region once
/// (<c>BG</c> → <c>bulgaria</c>, anything else or none → <c>europe</c>).
/// </param>
public sealed record CreateCompanyUserRequest(string Email, string? DisplayName, CompanyPlan Plan, string Password, string? CountryCode = null)
{
    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"CreateCompanyUserRequest {{ Plan = {Plan} }}";
}

/// <summary>Rules for <see cref="CreateCompanyUserRequest"/>.</summary>
public sealed class CreateCompanyUserRequestValidator : AbstractValidator<CreateCompanyUserRequest>
{
    public CreateCompanyUserRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(CreateUserRequestValidator.MaxEmailLength).EmailAddress().PlainTextLine();
        RuleFor(r => r.DisplayName).MaximumLength(CreateUserRequestValidator.MaxDisplayNameLength).PlainTextLine()
            .When(r => r.DisplayName is not null);
        RuleFor(r => r.Plan).IsInEnum();
        RuleFor(r => r.Password).NotEmpty()
            .MinimumLength(CreateUserRequestValidator.MinPasswordLength)
            .MaximumLength(CreateUserRequestValidator.MaxPasswordLength);
        RuleFor(r => r.CountryCode).Matches(@"\A[A-Za-z]{2}\z").When(r => r.CountryCode is not null)
            .WithMessage("'countryCode' must be an ISO 3166-1 alpha-2 code.");
    }
}

/// <summary>The body of <c>PUT /api/v1/company/users/{userId}/plan</c>.</summary>
/// <param name="Plan"><c>user</c>, <c>pro</c> or <c>premium</c> (no expiry).</param>
public sealed record ChangeCompanyUserPlanRequest(CompanyPlan Plan);

/// <summary>A member's plan change: the route's id and the body.</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="Body">The new plan.</param>
public sealed record ChangeCompanyUserPlanCommand(Guid UserId, ChangeCompanyUserPlanRequest Body);

/// <summary>Rules for <see cref="ChangeCompanyUserPlanCommand"/>.</summary>
public sealed class ChangeCompanyUserPlanCommandValidator : AbstractValidator<ChangeCompanyUserPlanCommand>
{
    public ChangeCompanyUserPlanCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Plan).IsInEnum().OverridePropertyName("plan").When(c => c.Body is not null);
    }
}

/// <summary>Company plan helpers.</summary>
public static class CompanyPlans
{
    /// <summary>The ladder level of a company plan.</summary>
    public static RoleLevel ToLevel(this CompanyPlan plan) => plan switch
    {
        CompanyPlan.User => RoleLevel.User,
        CompanyPlan.Pro => RoleLevel.Pro,
        CompanyPlan.Premium => RoleLevel.Premium,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unknown plan."),
    };
}

// ---------------------------------------------------------------- Fridges

/// <summary>One fridge of a member (<c>GET /api/v1/company/users/{userId}/fridges/{fridgeId}</c>).</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="FridgeId">The fridge (route; must be a visible fridge of the member, else 404).</param>
public sealed record CompanyFridgeQuery(Guid UserId, Guid FridgeId);

/// <summary>Rules for <see cref="CompanyFridgeQuery"/>.</summary>
public sealed class CompanyFridgeQueryValidator : AbstractValidator<CompanyFridgeQuery>
{
    public CompanyFridgeQueryValidator()
    {
        RuleFor(q => q.UserId).NotEmpty();
        RuleFor(q => q.FridgeId).NotEmpty();
    }
}

/// <summary>A member's fridge with its items.</summary>
/// <param name="Fridge">The fridge (name, main, active, item count). Owners never change which fridge is active.</param>
/// <param name="Items">The items, oldest first, names in the request language.</param>
/// <param name="MaxItems">The most items a fridge may hold; adding more answers 409 <c>fridge-full</c>.</param>
public sealed record CompanyFridgeDto(FridgeSummaryDto Fridge, IReadOnlyList<UserFridgeItemDto> Items, int MaxItems);

/// <summary>Products to add to a member's fridge: the route and the body (<c>POST .../fridges/{fridgeId}/items</c>).</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="FridgeId">The fridge (route).</param>
/// <param name="Body">The products (the same body as <c>POST /me/fridge/items</c>; <c>guestMerge</c> must be false).</param>
public sealed record CompanyAddFridgeItemsCommand(Guid UserId, Guid FridgeId, AddFridgeItemsRequest Body);

/// <summary>Rules for <see cref="CompanyAddFridgeItemsCommand"/> (the body is validated on its own with the fridge rules).</summary>
public sealed class CompanyAddFridgeItemsCommandValidator : AbstractValidator<CompanyAddFridgeItemsCommand>
{
    public CompanyAddFridgeItemsCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.FridgeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.GuestMerge).Equal(false).WithMessage("'guestMerge' is for the owner's sign-in only.")
            .OverridePropertyName("guestMerge").When(c => c.Body is not null);
    }
}

/// <summary>A change to an item of a member's fridge (<c>PATCH .../fridges/{fridgeId}/items/{productId}</c>).</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="FridgeId">The fridge (route).</param>
/// <param name="ProductId">The product (route).</param>
/// <param name="Body">The change (the same body as <c>PATCH /me/fridge/items/{productId}</c>).</param>
public sealed record CompanyUpdateFridgeItemCommand(Guid UserId, Guid FridgeId, Guid ProductId, UpdateFridgeItemRequest Body);

/// <summary>
/// Rules for <see cref="CompanyUpdateFridgeItemCommand"/>: the member and fridge ids. The product id and the body are checked
/// with the fridge item rules (<see cref="UpdateFridgeItemCommandValidator"/>) by the endpoint.
/// </summary>
public sealed class CompanyUpdateFridgeItemCommandValidator : AbstractValidator<CompanyUpdateFridgeItemCommand>
{
    public CompanyUpdateFridgeItemCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.FridgeId).NotEmpty();
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>An item to remove from a member's fridge (<c>DELETE .../fridges/{fridgeId}/items/{productId}</c>).</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="FridgeId">The fridge (route).</param>
/// <param name="ProductId">The product (route).</param>
public sealed record CompanyFridgeItemCommand(Guid UserId, Guid FridgeId, Guid ProductId);

/// <summary>Rules for <see cref="CompanyFridgeItemCommand"/>.</summary>
public sealed class CompanyFridgeItemCommandValidator : AbstractValidator<CompanyFridgeItemCommand>
{
    public CompanyFridgeItemCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.FridgeId).NotEmpty();
        RuleFor(c => c.ProductId).NotEmpty();
    }
}

// ---------------------------------------------------------------- Menus, meal plan

/// <summary>A member's meal plan for a range (<c>GET /api/v1/company/users/{userId}/meal-plan?from=&amp;to=</c>).</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="From">The first day.</param>
/// <param name="To">The last day (at most 100 days after <paramref name="From"/>).</param>
public sealed record CompanyMealPlanQuery(Guid UserId, DateOnly From, DateOnly To);

/// <summary>Rules for <see cref="CompanyMealPlanQuery"/>: the member, and the range rules of the meal planner.</summary>
public sealed class CompanyMealPlanQueryValidator : AbstractValidator<CompanyMealPlanQuery>
{
    public CompanyMealPlanQueryValidator()
    {
        RuleFor(q => q.UserId).NotEmpty();
        RuleFor(q => q.From).Must(KitchenValidation.IsPlannable).WithMessage(KitchenValidation.DateMessage);
        RuleFor(q => q.To).Must(KitchenValidation.IsPlannable).WithMessage(KitchenValidation.DateMessage);
        RuleFor(q => q.To)
            .Must((q, to) => to >= q.From)
            .WithMessage("'{PropertyName}' must be on or after 'from'.")
            .Must((q, to) => MealPlanRules.Days(q.From, to) <= MealPlanRules.MaxRangeDays)
            .WithMessage($"The range must be at most {MealPlanRules.MaxRangeDays} days.");
    }
}

// ---------------------------------------------------------------- Shopping list

/// <summary>A meal-plan range of a shopping-list build.</summary>
/// <param name="From">The first day.</param>
/// <param name="To">The last day (at most 100 days after <paramref name="From"/>).</param>
public sealed record CompanyMealPlanRange(DateOnly From, DateOnly To);

/// <summary>
/// What to build a member's shopping list from (<c>POST /api/v1/company/users/{userId}/shopping-list</c> and
/// <c>.../shopping-list/preview</c>). At least one source is required.
/// </summary>
/// <param name="FridgeId">One of the member's visible fridges (any, not only the active one): what it holds is not bought.</param>
/// <param name="CustomMenuIds">The member's custom menus (My Kitchen → Menus), at most 50, no duplicates.</param>
/// <param name="SavedMenuIds">The member's saved (generated) menus, by <c>menuId</c>, at most 50, no duplicates.</param>
/// <param name="MealPlan">A range of the member's meal plan (needs the planner in the member's plan), or null.</param>
public sealed record CompanyShoppingListRequest(
    Guid FridgeId,
    IReadOnlyList<Guid>? CustomMenuIds,
    IReadOnlyList<Guid>? SavedMenuIds,
    CompanyMealPlanRange? MealPlan);

/// <summary>A shopping-list build or preview: the route's member and the body.</summary>
/// <param name="UserId">The member (route).</param>
/// <param name="Body">The sources.</param>
public sealed record CompanyShoppingListCommand(Guid UserId, CompanyShoppingListRequest Body);

/// <summary>Rules for <see cref="CompanyShoppingListCommand"/>.</summary>
public sealed class CompanyShoppingListCommandValidator : AbstractValidator<CompanyShoppingListCommand>
{
    public const int MaxMenus = 50;

    public CompanyShoppingListCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        When(c => c.Body is not null, () =>
        {
            RuleFor(c => c.Body.FridgeId).NotEmpty().OverridePropertyName("fridgeId");
            RuleFor(c => c.Body)
                .Must(b => (b.CustomMenuIds?.Count ?? 0) > 0 || (b.SavedMenuIds?.Count ?? 0) > 0 || b.MealPlan is not null)
                .WithMessage("Pick at least one custom menu, saved menu or meal-plan range.")
                .OverridePropertyName("body");
            RuleFor(c => c.Body.CustomMenuIds!).Must(Valid).WithMessage($"'customMenuIds' must hold at most {MaxMenus} distinct, non-empty ids.")
                .OverridePropertyName("customMenuIds").When(c => c.Body.CustomMenuIds is not null);
            RuleFor(c => c.Body.SavedMenuIds!).Must(Valid).WithMessage($"'savedMenuIds' must hold at most {MaxMenus} distinct, non-empty ids.")
                .OverridePropertyName("savedMenuIds").When(c => c.Body.SavedMenuIds is not null);
            When(c => c.Body.MealPlan is not null, () =>
            {
                RuleFor(c => c.Body.MealPlan!.From).Must(KitchenValidation.IsPlannable)
                    .WithMessage("'mealPlan.from' must be a date between 2000-01-01 and 2100-12-31.").OverridePropertyName("mealPlan.from");
                RuleFor(c => c.Body.MealPlan!.To).Must(KitchenValidation.IsPlannable)
                    .WithMessage("'mealPlan.to' must be a date between 2000-01-01 and 2100-12-31.").OverridePropertyName("mealPlan.to");
                RuleFor(c => c.Body.MealPlan!)
                    .Must(r => r.To >= r.From).WithMessage("'mealPlan.to' must be on or after 'mealPlan.from'.")
                    .Must(r => MealPlanRules.Days(r.From, r.To) <= MealPlanRules.MaxRangeDays)
                    .WithMessage($"The meal-plan range must be at most {MealPlanRules.MaxRangeDays} days.")
                    .OverridePropertyName("mealPlan");
            });
        });
    }

    private static bool Valid(IReadOnlyList<Guid> ids) =>
        ids.Count <= MaxMenus && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count;
}

/// <summary>One product of a shopping-list preview.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Name">Its name in the request language.</param>
/// <param name="Category">Its product group.</param>
/// <param name="IsPantryStaple">A pantry staple (salt, oil, ...).</param>
/// <param name="Coverage">How much of the need the chosen fridge covers (<c>missing</c>, <c>partial</c>, <c>covered</c>, <c>notCompared</c>).</param>
/// <param name="Need">What the picked recipes need, at their servings, summed per unit (empty: "to taste" only).</param>
/// <param name="Fridge">What the chosen fridge holds of it, or null.</param>
/// <param name="ToBuy">What is left to buy (empty when covered or already on the list).</param>
/// <param name="AlreadyOnList">True when the product is on the member's list already (the build only adds the new recipes' lines).</param>
public sealed record CompanyShoppingListPreviewItemDto(
    Guid ProductId,
    string Name,
    ProductCategory Category,
    bool IsPantryStaple,
    FridgeCoverage Coverage,
    IReadOnlyList<QuantityDto> Need,
    QuantityDto? Fridge,
    IReadOnlyList<QuantityDto> ToBuy,
    bool AlreadyOnList);

/// <summary>What a build would do to a member's shopping list (nothing is written).</summary>
/// <param name="Items">Every product of the picked recipes, by category then name.</param>
/// <param name="RecipeCount">Distinct recipes picked (menus expanded).</param>
/// <param name="SkippedCount">Picked menus and planned entries that are not available any more (left out).</param>
/// <param name="ToBuyCount">Products the build would put on the list or extend.</param>
/// <param name="InFridgeCount">Products the chosen fridge covers fully (left out).</param>
/// <param name="PartlyInFridgeCount">Products the chosen fridge covers partly (added with the fridge amount subtracted).</param>
/// <param name="CurrentTotal">Items on the member's list now.</param>
/// <param name="ProjectedTotal">Items on the list after the build. Above <paramref name="Limit"/> the build answers 409 <c>shopping-list-full</c>.</param>
/// <param name="Limit">The most items a list may hold.</param>
public sealed record CompanyShoppingListPreviewResponse(
    IReadOnlyList<CompanyShoppingListPreviewItemDto> Items,
    int RecipeCount,
    int SkippedCount,
    int ToBuyCount,
    int InFridgeCount,
    int PartlyInFridgeCount,
    int CurrentTotal,
    int ProjectedTotal,
    int Limit);

/// <summary>What a build did to a member's shopping list.</summary>
/// <param name="RecipeCount">Distinct recipes whose ingredients were added.</param>
/// <param name="SkippedCount">Picked menus and planned entries left out because they are not available any more.</param>
/// <param name="Added">Products that were not on the list and now are.</param>
/// <param name="Updated">Products already on the list that gained a recipe.</param>
/// <param name="AlreadyOnList">Products already on the list that did not change.</param>
/// <param name="TotalCount">Items on the list now.</param>
/// <param name="Limit">The most items a list may hold.</param>
/// <param name="InFridgeCount">Products left out because the chosen fridge covers them fully.</param>
/// <param name="PartlyInFridgeCount">Products added with the chosen fridge's amount subtracted.</param>
public sealed record CompanyShoppingListBuildResponse(
    int RecipeCount,
    int SkippedCount,
    int Added,
    int Updated,
    int AlreadyOnList,
    int TotalCount,
    int Limit,
    int InFridgeCount,
    int PartlyInFridgeCount);

// ---------------------------------------------------------------- Submissions

/// <summary>A submission from the route (<c>GET /api/v1/company/submissions/{recipeId}</c>).</summary>
/// <param name="RecipeId">The recipe (must be a user recipe of a member of the caller's organization, else 404).</param>
public sealed record CompanySubmissionQuery(Guid RecipeId);

/// <summary>Rules for <see cref="CompanySubmissionQuery"/>.</summary>
public sealed class CompanySubmissionQueryValidator : AbstractValidator<CompanySubmissionQuery>
{
    public CompanySubmissionQueryValidator()
    {
        RuleFor(q => q.RecipeId).NotEmpty();
    }
}

// ---------------------------------------------------------------- Member: company recipes

/// <summary>The recipes shared in the caller's company (<c>GET /api/v1/me/company-recipes</c>).</summary>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 24).</param>
public sealed record CompanyRecipeListRequest(int? Page, int? PageSize)
{
    public const int DefaultPageSize = 24;
    public const int MaxPageSize = 100;
}

/// <summary>Rules for <see cref="CompanyRecipeListRequest"/>.</summary>
public sealed class CompanyRecipeListRequestValidator : AbstractValidator<CompanyRecipeListRequest>
{
    public CompanyRecipeListRequestValidator()
    {
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, CompanyRecipeListRequest.MaxPageSize).When(r => r.PageSize is not null);
    }
}

/// <summary>A colleague's approved private recipe.</summary>
/// <param name="Recipe">The recipe card in the request language (open it with <c>GET /recipes/{slug}</c>: <c>isCompanyShared</c> is true there).</param>
/// <param name="AuthorId">The colleague who wrote it.</param>
/// <param name="AuthorName">The colleague's display name, or null (plain text).</param>
/// <param name="UpdatedAt">When the recipe last changed (UTC); the list is ordered by it, newest first.</param>
public sealed record CompanyRecipeDto(Suggestions.RecipeCardDto Recipe, Guid AuthorId, string? AuthorName, DateTimeOffset UpdatedAt);

/// <summary>A page of company-shared recipes.</summary>
/// <param name="Items">The page.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Recipes shared with the caller (0 without a company).</param>
public sealed record CompanyRecipeListResponse(IReadOnlyList<CompanyRecipeDto> Items, int Page, int PageSize, int TotalCount);
