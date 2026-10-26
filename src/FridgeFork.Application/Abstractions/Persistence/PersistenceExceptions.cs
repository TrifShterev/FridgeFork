namespace FridgeFork.Application.Abstractions.Persistence;

// Application-level failures that persistence implementations throw instead of EF Core / SqlClient exceptions.
// The API maps each one to a fixed status code (see FridgeFork.Api/Middleware/ApiExceptionHandler.cs).
// Implementations must translate provider exceptions (DbUpdateConcurrencyException, unique-key violations, ...)
// into these types and never let EF types escape the port.

/// <summary>
/// The caller's version of a row is stale: the <c>RowVersion</c> it sent (the HTTP <c>If-Match</c> ETag) no longer
/// matches the stored one. Nothing was changed. Maps to <b>412 Precondition Failed</b>.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException()
        : base("The resource was changed by someone else.")
    {
    }

    public ConcurrencyConflictException(string message)
        : base(message)
    {
    }

    public ConcurrencyConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A bulk command was confirmed for <see cref="Expected"/> items, but the server-side selection now holds
/// <see cref="Actual"/>. Nothing was changed. Maps to <b>409 Conflict</b> with <c>expectedCount</c> and
/// <c>actualCount</c> extensions, so the admin can re-confirm.
/// </summary>
public sealed class CountMismatchException : Exception
{
    public CountMismatchException(int expected, int actual)
        : base($"Expected {expected} items, found {actual}.")
    {
        Expected = expected;
        Actual = actual;
    }

    public CountMismatchException()
        : base("The item count changed.")
    {
    }

    public CountMismatchException(string message)
        : base(message)
    {
    }

    public CountMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public int Expected { get; }

    public int Actual { get; }
}

/// <summary>
/// The command is not allowed in the resource's current state (e.g. undoing a batch that is already undone).
/// <see cref="Code"/> is a stable kebab-case reason, sent as the Problem Details <c>code</c> extension.
/// Maps to <b>409 Conflict</b>.
/// </summary>
public sealed class StateConflictException : Exception
{
    public StateConflictException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public StateConflictException()
        : this("state-conflict", "The resource is not in a state that allows this action.")
    {
    }

    public StateConflictException(string message)
        : this("state-conflict", message)
    {
    }

    public StateConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = "state-conflict";
    }

    public string Code { get; } = "state-conflict";
}

/// <summary>
/// A command targeted an entity that does not exist (or that the caller may not see). Maps to <b>404 Not Found</b>.
/// Queries return null instead; this is for commands whose target id came from the caller.
/// </summary>
public sealed class EntityNotFoundException : Exception
{
    public EntityNotFoundException(string entity, string id)
        : base($"{entity} '{id}' was not found.")
    {
        Entity = entity;
        Id = id;
    }

    public EntityNotFoundException()
        : base("The entity was not found.")
    {
    }

    public EntityNotFoundException(string message)
        : base(message)
    {
    }

    public EntityNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public string? Entity { get; }

    public string? Id { get; }
}
