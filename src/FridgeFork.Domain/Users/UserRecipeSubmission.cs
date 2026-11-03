using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>
/// One submit or edit of a user recipe. The rows are the ledger of the daily submission limit: each submit or edit
/// adds one, including an attempt that was refused because the recipe's language is not supported, which stores no
/// recipe (<see cref="RecipeId"/> is then null). A row stays when its recipe is deleted for good.
/// </summary>
public class UserRecipeSubmission : Entity
{
    public Guid UserId { get; set; }

    /// <summary>The recipe that was submitted or edited; null when the attempt stored no recipe.</summary>
    public Guid? RecipeId { get; set; }

    /// <summary>When the attempt was made (UTC).</summary>
    public DateTime At { get; set; }
}
