namespace FridgeFork.ArchitectureTests;

/// <summary>
/// Names (assembly, package or namespace prefixes) a layer must never depend on.
/// </summary>
internal static class Forbidden
{
    /// <summary>EF Core, SQL clients and Dapper: persistence belongs to Infrastructure.</summary>
    public static readonly string[] Persistence =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Data.SqlClient",
        "System.Data.SqlClient",
        "Dapper",
    ];

    /// <summary>ASP.NET Core (hosting, HTTP, Identity types live under Microsoft.AspNetCore.*) and Identity stores.</summary>
    public static readonly string[] AspNetCore =
    [
        "Microsoft.AspNetCore",
        "Microsoft.Extensions.Identity",
    ];

    /// <summary>The concrete generic host (composition roots only). Hosting.Abstractions stays allowed.</summary>
    public const string GenericHost = "Microsoft.Extensions.Hosting";

    /// <summary>
    /// True when <paramref name="name"/> is <paramref name="prefix"/> or a dotted child of it
    /// ("Microsoft.AspNetCore" matches "Microsoft.AspNetCore.Http" but not "Microsoft.AspNetCoreX").
    /// </summary>
    public static bool Matches(string name, string prefix) =>
        name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);

    public static bool MatchesAny(string name, IEnumerable<string> prefixes) => prefixes.Any(p => Matches(name, p));
}
