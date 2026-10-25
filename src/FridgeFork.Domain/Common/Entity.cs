namespace FridgeFork.Domain.Common;

/// <summary>
/// Base for entities with a GUID key. The key is assigned by persistence on insert
/// (sequential GUIDs), unless the caller sets one first.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; set; }
}
