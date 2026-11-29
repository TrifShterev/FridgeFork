using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

public enum MealSlot
{
    Breakfast,
    Lunch,
    Dinner,
    Snack,
}

/// <summary>One planned recipe or menu on a calendar day. Exactly one target is set, matching <see cref="Kind"/>.</summary>
public class MealPlanEntry : Entity
{
    public Guid UserId { get; set; }

    public DateOnly Date { get; set; }

    public MealSlot Slot { get; set; }

    /// <summary>Optional time of day, whole minutes. Null means no time.</summary>
    public TimeOnly? Time { get; set; }

    public int Position { get; set; }

    public KitchenItemKind Kind { get; set; }

    public Guid? RecipeId { get; set; }

    public Guid? SavedMenuId { get; set; }

    public Guid? KitchenMenuId { get; set; }

    public int? Servings { get; set; }

    public DateTime CreatedAt { get; set; }
}
