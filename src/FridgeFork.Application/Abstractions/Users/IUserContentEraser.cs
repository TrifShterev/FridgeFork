namespace FridgeFork.Application.Abstractions.Users;

/// <summary>
/// The persistence part of a permanent account erase: what the foreign keys cannot do on their own when the
/// <c>AspNetUsers</c> row is deleted. Implemented by domain-data in <c>Infrastructure/Persistence/Stores</c>, registered
/// <b>scoped</b> by <c>AddPersistence()</c>. Called only by <c>IUserAdministration.EraseAsync</c> (application-api,
/// <c>Infrastructure/Auth</c>), after it has checked that the account exists and is soft-deleted.
/// <para>
/// <b>Transaction.</b> The call runs <b>inside the caller's transaction</b>: the implementation uses the request's scoped
/// <c>FridgeForkDbContext</c> (the one the caller opened the transaction on), never begins, commits or rolls back a
/// transaction, never creates its own execution strategy, and writes only with set-based statements
/// (<c>ExecuteUpdate</c> / <c>ExecuteDelete</c> or parameterized SQL), so it never saves unrelated tracked entities. The
/// caller then deletes the Identity user (the remaining graph cascades or is set to null by the foreign keys) and commits
/// once: either everything is erased or nothing is.
/// </para>
/// </summary>
public interface IUserContentEraser
{
    /// <summary>
    /// Prepares the account's content for the delete of its <c>AspNetUsers</c> row, in this order:
    /// <list type="number">
    /// <item><b>Admin history.</b> When any <c>ApprovalBatches</c> row has <c>AdminId</c> = <paramref name="userId"/>, write
    /// nothing and return <see cref="UserContentErasure.AdminHistory"/> (the caller refuses with 409
    /// <c>user-has-admin-history</c>). Review history is never rewritten.</item>
    /// <item><b>Public recipes</b> (<c>Recipes.AuthorId</c> = <paramref name="userId"/> and <c>Visibility</c> = Public,
    /// soft-deleted or not): set <c>AuthorId</c> = null. They stay in the catalogue without an author.</item>
    /// <item><b>Every other recipe</b> of the author (Private, Pending, Rejected): delete it with everything that hangs off
    /// it (ingredient lines, steps, translations, revisions, reports, comments, and other users' saved recipes, saved menus
    /// and shopping-list lines that point to it), explicitly where a foreign key does not cascade. Collect their non-null
    /// <c>ImageKey</c> values first.</item>
    /// </list>
    /// Everything else the foreign keys handle when the caller deletes the user: saved items, shopping list, fridge, scans,
    /// spin uses, refresh tokens, the user's own revisions, reports and submissions, and the Identity tables cascade;
    /// <c>Comments.AuthorId</c> and <c>WebSearchLogs.UserId</c> are set to null; <c>AuditLogs</c> have no foreign key and
    /// stay.
    /// </summary>
    /// <param name="userId">The account being erased.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was done, and the storage keys of the deleted recipes' photos (deleted by the caller after the commit).</returns>
    Task<UserContentErasure> EraseUserContentAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>The outcome of <see cref="IUserContentEraser.EraseUserContentAsync"/>.</summary>
/// <param name="HasAdminHistory">True when the account has review history (<c>ApprovalBatches</c>); nothing was written and the erase must stop.</param>
/// <param name="RecipesAnonymised">Public recipes whose author was set to null.</param>
/// <param name="RecipesDeleted">Private, pending and rejected recipes deleted.</param>
/// <param name="ImageKeys">Storage keys of the deleted recipes' photos (never of the anonymised ones); empty when none.</param>
public sealed record UserContentErasure(bool HasAdminHistory, int RecipesAnonymised, int RecipesDeleted, IReadOnlyList<string> ImageKeys)
{
    /// <summary>The account has review history: nothing was written.</summary>
    public static UserContentErasure AdminHistory { get; } = new(true, 0, 0, []);
}
