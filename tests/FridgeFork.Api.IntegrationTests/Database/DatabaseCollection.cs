namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// Test classes that need SQL Server join this collection: <c>[Collection(DatabaseCollection.Name)]</c>.
/// They share one container and run one class at a time, so <see cref="SqlServerFixture.ResetAsync"/> between
/// tests is safe. Mark them <c>[Trait("Category", "Database")]</c> so a Docker-less run can skip them with
/// <c>--filter-not-trait "Category=Database"</c>.
/// </summary>
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "Database";
}
