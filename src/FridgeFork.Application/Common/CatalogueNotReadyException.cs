namespace FridgeFork.Application.Common;

/// <summary>
/// The in-memory catalogue index has not been loaded yet (start-up, or the database was unreachable).
/// Maps to <b>503 Service Unavailable</b> with <c>Retry-After</c> and Problem type <c>catalogue-not-ready</c>.
/// </summary>
public sealed class CatalogueNotReadyException : Exception
{
    public CatalogueNotReadyException()
        : base("The catalogue is still loading.")
    {
    }

    public CatalogueNotReadyException(string message)
        : base(message)
    {
    }

    public CatalogueNotReadyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
