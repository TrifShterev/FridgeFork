namespace FridgeFork.Application.Common;

/// <summary>
/// A handler's own role or ownership check failed (defence in depth behind the endpoint's authorization policy).
/// Maps to <b>401</b> when <see cref="IsAuthenticated"/> is false, otherwise <b>403</b>.
/// </summary>
public sealed class AccessDeniedException : Exception
{
    public AccessDeniedException(bool isAuthenticated)
        : base(isAuthenticated ? "The caller may not do this." : "The caller is not signed in.")
    {
        IsAuthenticated = isAuthenticated;
    }

    public AccessDeniedException()
        : this(isAuthenticated: false)
    {
    }

    public AccessDeniedException(string message)
        : base(message)
    {
    }

    public AccessDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public bool IsAuthenticated { get; }
}
