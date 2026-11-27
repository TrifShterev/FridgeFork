namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The SQL Server test collections. Every database-backed test class joins exactly one of them with
/// <c>[Collection(DatabaseCollection.A)]</c> (or <c>B</c>, <c>C</c>, <c>D</c>, <c>Serial</c>) plus a matching
/// <c>[Trait("DbGroup", "A")]</c> and <c>[Trait("Category", "Database")]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each collection has its own <see cref="SqlServerFixture"/>: its own database (and runtime user) on the one shared server, so
/// the four groups run in parallel while the classes inside a group run one at a time, which keeps
/// <see cref="SqlServerFixture.ResetAsync"/> between tests safe. <see cref="Serial"/> never runs together with any other
/// collection: it holds what looks at machine-wide state (the files a scan may leave in the temp folder and the image store).
/// </para>
/// <para>
/// <c>--filter-trait "DbGroup=A"</c> runs one group (CI shards); <c>--filter-not-trait "Category=Database"</c> runs none of them
/// (no Docker needed).
/// </para>
/// </remarks>
public static class DatabaseCollection
{
    public const string A = "Database.A";
    public const string B = "Database.B";
    public const string C = "Database.C";
    public const string D = "Database.D";
    public const string Serial = "Database.Serial";
}

[CollectionDefinition(DatabaseCollection.A)]
public sealed class DatabaseCollectionA : ICollectionFixture<SqlServerFixture>;

[CollectionDefinition(DatabaseCollection.B)]
public sealed class DatabaseCollectionB : ICollectionFixture<SqlServerFixture>;

[CollectionDefinition(DatabaseCollection.C)]
public sealed class DatabaseCollectionC : ICollectionFixture<SqlServerFixture>;

[CollectionDefinition(DatabaseCollection.D)]
public sealed class DatabaseCollectionD : ICollectionFixture<SqlServerFixture>;

[CollectionDefinition(DatabaseCollection.Serial, DisableParallelization = true)]
public sealed class DatabaseCollectionSerial : ICollectionFixture<SqlServerFixture>;
