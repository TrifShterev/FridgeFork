using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Suggestions;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Kitchen;

/// <summary>Problem codes of the My Kitchen use cases.</summary>
public static class KitchenProblemCodes
{
    /// <summary>
    /// The date is after the last day the caller's plan may plan (today + <c>capabilities.plannerDaysAhead</c>): 409 with
    /// the extensions <c>code</c>, <c>plannerDaysAhead</c> and <c>lastPlannableDate</c>.
    /// </summary>
    public const string PlannerHorizonExceeded = "planner-horizon-exceeded";

    /// <summary>The day already holds the most meal-plan entries one day may hold (<see cref="MealPlanRules.MaxEntriesPerDay"/>): 409.</summary>
    public const string MealPlanDayFull = "meal-plan-day-full";
}

/// <summary>
/// The date is beyond the caller's planner horizon. Maps to <b>409</b> <c>planner-horizon-exceeded</c> with the
/// extensions <c>code</c>, <c>plannerDaysAhead</c> and <c>lastPlannableDate</c> (ISO date).
/// </summary>
public sealed class PlannerHorizonExceededException : Exception
{
    public PlannerHorizonExceededException(int daysAhead, DateOnly lastPlannableDate)
        : base($"Dates after {lastPlannableDate:yyyy-MM-dd} cannot be planned on this plan ({daysAhead} days ahead).")
    {
        DaysAhead = daysAhead;
        LastPlannableDate = lastPlannableDate;
    }

    public PlannerHorizonExceededException()
        : base("The date is beyond the planner horizon.")
    {
    }

    public PlannerHorizonExceededException(string message)
        : base(message)
    {
    }

    public PlannerHorizonExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The plan's horizon in days.</summary>
    public int DaysAhead { get; }

    /// <summary>The last day that may be planned.</summary>
    public DateOnly LastPlannableDate { get; }
}

// ---------------------------------------------------------------- Shared views

/// <summary>Where a kitchen menu comes from. On the wire: <c>generated</c>, <c>custom</c>.</summary>
public enum KitchenMenuKind
{
    /// <summary>A three-course menu saved from the results ("Save menu"; <c>/me/saved-menus</c>).</summary>
    Generated = 0,

    /// <summary>A menu the user built and named (<c>/me/menus</c>).</summary>
    Custom = 1,
}

/// <summary>What a cookbook or meal-plan entry points at. On the wire: <c>recipe</c>, <c>savedMenu</c>, <c>customMenu</c>.</summary>
public enum KitchenTargetKind
{
    /// <summary>A recipe the user saved or wrote.</summary>
    Recipe = 0,

    /// <summary>A saved (generated) menu: the id is its <c>menuId</c>.</summary>
    SavedMenu = 1,

    /// <summary>A custom menu: the id is its <c>id</c>.</summary>
    CustomMenu = 2,
}

/// <summary>One course of a kitchen menu.</summary>
/// <param name="Course">The course (generated menus: starter, main, dessert; custom menus: what the user chose).</param>
/// <param name="RecipeId">The recipe id (also when the recipe is no longer listed).</param>
/// <param name="Recipe">The recipe card in the request language, or null when the recipe is no longer listed ("No longer available").</param>
public sealed record KitchenMenuItemDto(Course Course, Guid RecipeId, RecipeCardDto? Recipe);

/// <summary>A menu in My Kitchen: a saved (generated) menu or a custom one, in one shape.</summary>
/// <param name="Id">Saved menus: the <c>menuId</c> (rename with <c>PATCH /me/saved-menus/{menuId}</c>, remove with <c>DELETE /me/saved-menus/{menuId}</c>). Custom menus: the id for <c>/me/menus/{id}</c>.</param>
/// <param name="Kind"><c>generated</c> or <c>custom</c>.</param>
/// <param name="Name">The user's name. Always set for custom menus; for saved menus null until renamed (then show the theme).</param>
/// <param name="Theme">Saved menus: the theme (usually a cuisine code), or null. Custom menus: always null.</param>
/// <param name="Items">The courses in order (saved menus: starter, main, dessert).</param>
/// <param name="TotalMinutes">Sum of the listed recipes' minutes.</param>
/// <param name="IsComplete">True when every recipe of the menu is still listed.</param>
/// <param name="CreatedAt">When it was saved or created (UTC).</param>
/// <param name="UpdatedAt">When it was last changed (UTC; equal to <paramref name="CreatedAt"/> for saved menus).</param>
/// <param name="Missing">
/// What the menu's listed recipes need that the caller's <b>active</b> fridge lacks: required products that are neither
/// in it nor pantry staples (optional ingredients never count), without duplicates, in course order. Empty means
/// "Nothing missing". Computed per request against the fridge as it is now; recipes no longer listed, and the caller's
/// own private recipes, add nothing. Always empty in the Company area's read-only view of a member.
/// </param>
public sealed record KitchenMenuDto(
    Guid Id,
    KitchenMenuKind Kind,
    string? Name,
    string? Theme,
    IReadOnlyList<KitchenMenuItemDto> Items,
    int TotalMinutes,
    bool IsComplete,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MissingProductDto> Missing);

/// <summary>
/// A resolved cookbook or meal-plan entry. Exactly one of <paramref name="Recipe"/> and <paramref name="Menu"/> is set
/// when <paramref name="IsAvailable"/> is true; both are null when it is not.
/// </summary>
/// <param name="Kind">What it points at.</param>
/// <param name="Id">The recipe id, saved-menu id or custom-menu id.</param>
/// <param name="IsAvailable">
/// False when the target can no longer be shown: a recipe no longer listed, or a menu removed or hidden by a downgrade.
/// Show "No longer available" and offer to remove the entry.
/// </param>
/// <param name="Recipe">The recipe card (kind <c>recipe</c>), in the request language.</param>
/// <param name="Menu">The menu (kinds <c>savedMenu</c> and <c>customMenu</c>).</param>
public sealed record KitchenTargetDto(
    KitchenTargetKind Kind,
    Guid Id,
    bool IsAvailable,
    RecipeCardDto? Recipe,
    KitchenMenuDto? Menu);

/// <summary>What an entry points at, in a request.</summary>
/// <param name="Kind"><c>recipe</c>, <c>savedMenu</c> or <c>customMenu</c>.</param>
/// <param name="Id">
/// The recipe id (listed or the caller's own approved recipe; in a cookbook it must also be saved or written by the
/// caller, in the meal plan no save is needed), the saved menu's <c>menuId</c> (saved by the caller) or the custom
/// menu's id (the caller's). Anything else answers 404.
/// </param>
public sealed record KitchenTargetRequest(KitchenTargetKind Kind, Guid Id);

// ---------------------------------------------------------------- Search

/// <summary>Which group a kitchen search returns. On the wire: <c>recipes</c>, <c>menus</c>, <c>cookbooks</c>.</summary>
public enum KitchenSearchKind
{
    Recipes = 0,
    Menus = 1,
    Cookbooks = 2,
}

/// <summary>The query of <c>GET /api/v1/me/kitchen/search</c>.</summary>
/// <param name="Q">2–80 characters; every word must appear (accent- and case-insensitive).</param>
/// <param name="Kind">One group only, or null for all three.</param>
public sealed record KitchenSearchQuery(string? Q, KitchenSearchKind? Kind);

/// <summary>Kitchen search hits, grouped (each group at most 50; a group not asked for is empty).</summary>
/// <param name="Recipes">Saved and own recipes whose title matches, in the request language.</param>
/// <param name="Menus">Saved and custom menus whose name, theme or recipe titles match; name matches first, then newest.</param>
/// <param name="Cookbooks">Cookbooks whose name or description matches; name matches first, then most recently updated.</param>
public sealed record KitchenSearchResponse(
    IReadOnlyList<RecipeCardDto> Recipes,
    IReadOnlyList<KitchenMenuDto> Menus,
    IReadOnlyList<CookbookSummaryDto> Cookbooks);

// ---------------------------------------------------------------- Menus

/// <summary>The caller's menus (<c>GET /api/v1/me/menus</c>).</summary>
/// <param name="Menus">Visible saved and custom menus together, newest first.</param>
/// <param name="SavedMenuCount">Visible saved menus (what the saved-menu cap counts).</param>
/// <param name="SavedMenuLimit">The saved-menu cap, or null (no cap).</param>
/// <param name="CustomMenuCount">Visible custom menus (what the custom-menu cap counts).</param>
/// <param name="CustomMenuLimit">The custom-menu cap (0 = not in this plan), or null (no cap).</param>
/// <param name="HiddenCustomMenuCount">Custom menus hidden by a downgrade (kept; restored on a matching upgrade).</param>
public sealed record KitchenMenuListResponse(
    IReadOnlyList<KitchenMenuDto> Menus,
    int SavedMenuCount,
    int? SavedMenuLimit,
    int CustomMenuCount,
    int? CustomMenuLimit,
    int HiddenCustomMenuCount);

/// <summary>One course of a custom menu, in a request.</summary>
/// <param name="RecipeId">A listed recipe the caller saved or wrote.</param>
/// <param name="Course">The course to show it under.</param>
public sealed record KitchenMenuItemRequest(Guid RecipeId, Course Course);

/// <summary>The body of <c>POST /api/v1/me/menus</c> and <c>PUT /api/v1/me/menus/{id}</c>.</summary>
/// <param name="Name">1–80 characters of one-line plain text (trimmed).</param>
/// <param name="Items">1–12 courses in order, no recipe twice.</param>
public sealed record KitchenMenuWriteRequest(string Name, IReadOnlyList<KitchenMenuItemRequest> Items);

/// <summary>Replace a custom menu: the route id and the body.</summary>
/// <param name="MenuId">The custom menu id.</param>
/// <param name="Body">The body.</param>
public sealed record UpdateKitchenMenuCommand(Guid MenuId, KitchenMenuWriteRequest Body);

/// <summary>A menu named by the route (<c>GET</c> / <c>DELETE /api/v1/me/menus/{id}</c>).</summary>
/// <param name="MenuId">The id.</param>
public sealed record KitchenMenuIdCommand(Guid MenuId);

// ---------------------------------------------------------------- Cookbooks

/// <summary>A cookbook in a list.</summary>
/// <param name="Id">The cookbook id.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description, or null.</param>
/// <param name="EntryCount">How many entries it holds (unavailable ones included).</param>
/// <param name="CoverImageUrl">The photo of its first available recipe (directly, or the first recipe of its first menu), or null. Equal to the first of <paramref name="CoverImageUrls"/>.</param>
/// <param name="CoverImageUrls">
/// The photos of its first available recipes with a photo, in entry order (a menu contributes its courses in order),
/// distinct, at most 3; empty when none has a photo (show a placeholder).
/// </param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it was last changed (UTC).</param>
public sealed record CookbookSummaryDto(
    Guid Id,
    string Name,
    string? Description,
    int EntryCount,
    string? CoverImageUrl,
    IReadOnlyList<string> CoverImageUrls,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>The most photos <see cref="CoverImageUrls"/> holds.</summary>
    public const int MaxCoverImages = 3;
}

/// <summary>The caller's cookbooks (<c>GET /api/v1/me/cookbooks</c>).</summary>
/// <param name="Cookbooks">Visible cookbooks, most recently updated first.</param>
/// <param name="Count">Visible cookbooks (what the cap counts).</param>
/// <param name="Limit">The cookbook cap, or null (no cap).</param>
/// <param name="HiddenCount">Cookbooks hidden by a downgrade.</param>
public sealed record CookbookListResponse(IReadOnlyList<CookbookSummaryDto> Cookbooks, int Count, int? Limit, int HiddenCount);

/// <summary>A cookbook with its entries resolved (<c>GET /api/v1/me/cookbooks/{id}</c>).</summary>
/// <param name="Id">The cookbook id.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description, or null.</param>
/// <param name="Entries">The entries in order; unavailable ones are kept (<c>isAvailable</c> false), never dropped.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it was last changed (UTC).</param>
public sealed record CookbookDto(
    Guid Id,
    string Name,
    string? Description,
    IReadOnlyList<KitchenTargetDto> Entries,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The body of <c>POST /api/v1/me/cookbooks</c> and <c>PUT /api/v1/me/cookbooks/{id}</c>.</summary>
/// <param name="Name">1–80 characters of one-line plain text (trimmed).</param>
/// <param name="Description">At most 300 characters of plain text (line feeds allowed), or null.</param>
/// <param name="Entries">0–200 entries in order, none twice. On <c>PUT</c> an entry the cookbook already holds is kept as it is (also when it is unavailable now); a new one must point at something the caller owns.</param>
public sealed record CookbookWriteRequest(string Name, string? Description, IReadOnlyList<KitchenTargetRequest> Entries);

/// <summary>Replace a cookbook: the route id and the body.</summary>
/// <param name="CookbookId">The cookbook id.</param>
/// <param name="Body">The body.</param>
public sealed record UpdateCookbookCommand(Guid CookbookId, CookbookWriteRequest Body);

/// <summary>A cookbook named by the route.</summary>
/// <param name="CookbookId">The id.</param>
public sealed record CookbookIdCommand(Guid CookbookId);

/// <summary>A cookbook to create inline while adding a recipe (<c>POST /api/v1/me/cookbooks/recipe-entries</c>).</summary>
/// <param name="Name">1–80 characters of one-line plain text (trimmed).</param>
/// <param name="Description">At most 300 characters of plain text (line feeds allowed), or null.</param>
public sealed record NewCookbookRequest(string Name, string? Description = null);

/// <summary>
/// The body of <c>POST /api/v1/me/cookbooks/recipe-entries</c> ("Add to cookbook" on the recipe page): exactly one of
/// <c>cookbookId</c> and <c>newCookbook</c>.
/// </summary>
/// <param name="RecipeId">A listed catalogue recipe, or the caller's own approved recipe. Saved first when it is not saved yet.</param>
/// <param name="CookbookId">An existing visible cookbook of the caller to append the recipe to, or null.</param>
/// <param name="NewCookbook">A cookbook to create with the recipe as its only entry, or null.</param>
public sealed record AddRecipeToCookbookRequest(Guid RecipeId, Guid? CookbookId = null, NewCookbookRequest? NewCookbook = null);

/// <summary>What "Add to cookbook" did.</summary>
/// <param name="CookbookId">The cookbook the recipe is in now.</param>
/// <param name="CookbookName">Its name.</param>
/// <param name="AlreadyInCookbook">True when the cookbook already held the recipe: nothing was written (and nothing saved).</param>
/// <param name="SavedNow">True when this call saved the recipe to My Kitchen (it was not saved, or its save was hidden by a downgrade).</param>
public sealed record AddRecipeToCookbookResponse(Guid CookbookId, string CookbookName, bool AlreadyInCookbook, bool SavedNow);

// ---------------------------------------------------------------- Meal planner

/// <summary>A date range (both days included, at most 100 days).</summary>
/// <param name="From">The first day.</param>
/// <param name="To">The last day (on or after <paramref name="From"/>).</param>
public sealed record MealPlanRange(DateOnly From, DateOnly To);

/// <summary>One planned recipe or menu.</summary>
/// <param name="Id">The entry id (for <c>PUT</c> / <c>DELETE /me/meal-plan/entries/{id}</c>).</param>
/// <param name="Date">The day.</param>
/// <param name="Slot">The meal slot.</param>
/// <param name="Position">The sort key within the day and slot (ascending).</param>
/// <param name="Servings">The servings to cook, or null for the recipe's own servings.</param>
/// <param name="Target">What is planned, resolved like a cookbook entry.</param>
/// <param name="CreatedAt">When it was added (UTC).</param>
/// <param name="Time">
/// The optional time of day next to the slot (<c>HH:mm:ss</c>, seconds always 0; a wall-clock time with no time zone),
/// or null for none. Within a day and slot, timed entries come first, by time.
/// </param>
public sealed record MealPlanEntryDto(
    Guid Id,
    DateOnly Date,
    MealSlot Slot,
    int Position,
    int? Servings,
    KitchenTargetDto Target,
    DateTimeOffset CreatedAt,
    TimeOnly? Time = null);

/// <summary>The caller's plan for a range (<c>GET /api/v1/me/meal-plan</c>).</summary>
/// <param name="From">The first day asked for.</param>
/// <param name="To">The last day asked for.</param>
/// <param name="Entries">The entries, by date, slot (breakfast, lunch, dinner, snack), timed before untimed, time, position, then creation.</param>
/// <param name="PlannerDaysAhead">How many days after today may be planned, or null (no horizon).</param>
/// <param name="LastPlannableDate">The last day that may be planned (today + <paramref name="PlannerDaysAhead"/>), or null (no horizon). Show later days locked.</param>
public sealed record MealPlanResponse(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<MealPlanEntryDto> Entries,
    int? PlannerDaysAhead,
    DateOnly? LastPlannableDate);

/// <summary>The body of <c>POST /api/v1/me/meal-plan/entries</c>.</summary>
/// <param name="Date">The day (past days allowed; future days up to <c>lastPlannableDate</c>).</param>
/// <param name="Slot">The meal slot.</param>
/// <param name="Target">
/// What to plan. A recipe needs no save: any listed catalogue recipe, or the caller's own approved recipe. A saved or
/// custom menu must be the caller's.
/// </param>
/// <param name="Servings">1–24, or null for the recipe's own servings.</param>
/// <param name="Position">0–10,000, or null to append to the day and slot.</param>
/// <param name="Time">An optional time of day next to the slot (<c>HH:mm:ss</c>, whole minutes: seconds 0), or null for none.</param>
public sealed record AddMealPlanEntryRequest(
    DateOnly Date,
    MealSlot Slot,
    KitchenTargetRequest Target,
    int? Servings = null,
    int? Position = null,
    TimeOnly? Time = null);

/// <summary>The body of <c>PUT /api/v1/me/meal-plan/entries/{id}</c>: every field is written (an omitted <c>time</c> clears it).</summary>
/// <param name="Date">The new day.</param>
/// <param name="Slot">The new slot.</param>
/// <param name="Position">The new sort key, 0–10,000.</param>
/// <param name="Servings">1–24, or null for the recipe's own servings.</param>
/// <param name="Time">The time of day (<c>HH:mm:ss</c>, whole minutes: seconds 0), or null (or omitted) for none.</param>
public sealed record UpdateMealPlanEntryRequest(DateOnly Date, MealSlot Slot, int Position, int? Servings, TimeOnly? Time = null);

/// <summary>Move or edit an entry: the route id and the body.</summary>
/// <param name="EntryId">The entry id.</param>
/// <param name="Body">The body.</param>
public sealed record UpdateMealPlanEntryCommand(Guid EntryId, UpdateMealPlanEntryRequest Body);

/// <summary>An entry named by the route.</summary>
/// <param name="EntryId">The id.</param>
public sealed record MealPlanEntryIdCommand(Guid EntryId);

/// <summary>What "Add to shopping list" did for a planned range (<c>POST /api/v1/me/meal-plan/shopping-list</c>).</summary>
/// <param name="RecipeCount">Distinct recipes whose ingredients were added (menus are expanded into their recipes).</param>
/// <param name="SkippedCount">Planned recipes and menus that were left out because they are no longer available.</param>
/// <param name="Added">Products that were not on the list and now are.</param>
/// <param name="Updated">Products already on the list that gained a recipe (un-checked again).</param>
/// <param name="AlreadyOnList">Products already on the list that did not change.</param>
/// <param name="TotalCount">Items on the list now.</param>
/// <param name="Limit">The most items the list may hold.</param>
/// <param name="InFridgeCount">Distinct ingredients of the planned recipes left out because the caller's fridge covers them fully.</param>
/// <param name="PartlyInFridgeCount">
/// Distinct ingredients added with the fridge amount subtracted (some in the fridge, not enough); also counted in
/// <c>added</c>/<c>updated</c>.
/// </param>
/// <param name="PantryStaplesAdded">
/// Optional: the pantry staples (salt, oil, ...) this call put on the list, new or with a new recipe source, names in
/// the request language, ordered by name; exactly like <c>pantryStaplesAdded</c> of
/// <c>POST /me/shopping-list/items</c> in missing mode. Null (or absent) when none.
/// </param>
public sealed record MealPlanShoppingListResponse(
    int RecipeCount,
    int SkippedCount,
    int Added,
    int Updated,
    int AlreadyOnList,
    int TotalCount,
    int Limit,
    int InFridgeCount,
    int PartlyInFridgeCount,
    IReadOnlyList<PantryStapleAddedDto>? PantryStaplesAdded = null)
{
    /// <summary>Value equality, <see cref="PantryStaplesAdded"/> compared element by element (not by list reference).</summary>
    public bool Equals(MealPlanShoppingListResponse? other) =>
        other is not null
        && RecipeCount == other.RecipeCount
        && SkippedCount == other.SkippedCount
        && Added == other.Added
        && Updated == other.Updated
        && AlreadyOnList == other.AlreadyOnList
        && TotalCount == other.TotalCount
        && Limit == other.Limit
        && InFridgeCount == other.InFridgeCount
        && PartlyInFridgeCount == other.PartlyInFridgeCount
        && PantryStapleAddedDto.SameList(PantryStaplesAdded, other.PantryStaplesAdded);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RecipeCount);
        hash.Add(SkippedCount);
        hash.Add(Added);
        hash.Add(Updated);
        hash.Add(AlreadyOnList);
        hash.Add(TotalCount);
        hash.Add(Limit);
        hash.Add(InFridgeCount);
        hash.Add(PartlyInFridgeCount);
        hash.Add(PantryStaplesAdded?.Count ?? -1);
        return hash.ToHashCode();
    }
}

/// <summary>Fixed rules of the meal planner.</summary>
public static class MealPlanRules
{
    /// <summary>The longest range one read or one shopping-list push may cover (days, both ends included): a quarter.</summary>
    public const int MaxRangeDays = 100;

    /// <summary>The most entries one day may hold (all slots together).</summary>
    public const int MaxEntriesPerDay = 20;

    /// <summary>Servings bounds of an entry.</summary>
    public const int MinServings = 1;

    /// <summary>Servings bounds of an entry.</summary>
    public const int MaxServings = 24;

    /// <summary>The largest position (sort key) a client may send.</summary>
    public const int MaxPosition = 10_000;

    /// <summary>The earliest and latest dates the planner accepts at all.</summary>
    public static readonly DateOnly MinDate = new(2000, 1, 1);

    /// <summary>The earliest and latest dates the planner accepts at all.</summary>
    public static readonly DateOnly MaxDate = new(2100, 12, 31);

    /// <summary>
    /// "Today" for the horizon: the latest calendar date anywhere on Earth now (UTC+14), so no user is refused a day
    /// that is already "tomorrow" in their own time zone.
    /// </summary>
    public static DateOnly Today(DateTimeOffset utcNow) => DateOnly.FromDateTime(utcNow.UtcDateTime.AddHours(14));

    /// <summary>The last plannable day for a horizon, or null when there is none.</summary>
    public static DateOnly? LastPlannableDate(int? daysAhead, DateTimeOffset utcNow) =>
        daysAhead is { } days ? Today(utcNow).AddDays(Math.Max(0, days)) : null;

    /// <summary>Inclusive length of a range in days.</summary>
    public static int Days(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber + 1;
}

/// <summary>Fixed rules of custom menus and cookbooks.</summary>
public static class KitchenRules
{
    /// <summary>Names of custom menus, cookbooks and saved menus.</summary>
    public const int MaxNameLength = 80;

    /// <summary>Cookbook descriptions.</summary>
    public const int MaxDescriptionLength = 300;

    /// <summary>Courses of one custom menu.</summary>
    public const int MaxMenuItems = 12;

    /// <summary>Entries of one cookbook.</summary>
    public const int MaxCookbookEntries = 200;

    /// <summary>Hits per search group.</summary>
    public const int MaxSearchHits = 50;

    /// <summary>Search text bounds.</summary>
    public const int MinSearchLength = 2;

    /// <summary>Search text bounds.</summary>
    public const int MaxSearchLength = 80;

    internal static KitchenItemKind ToItemKind(this KitchenTargetKind kind) => kind switch
    {
        KitchenTargetKind.SavedMenu => KitchenItemKind.SavedMenu,
        KitchenTargetKind.CustomMenu => KitchenItemKind.KitchenMenu,
        _ => KitchenItemKind.Recipe,
    };

    internal static KitchenTargetKind ToTargetKind(this KitchenItemKind kind) => kind switch
    {
        KitchenItemKind.SavedMenu => KitchenTargetKind.SavedMenu,
        KitchenItemKind.KitchenMenu => KitchenTargetKind.CustomMenu,
        _ => KitchenTargetKind.Recipe,
    };

    /// <summary>Trimmed text, or null when null or blank.</summary>
    internal static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
