using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The sign-up migration (<c>20261106_SignUp</c>) on a clean SQL Server 2025 database, the model matching the migrations,
/// and the <c>UserConsent</c> rows following their user into the grave.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class SignUpMigrationTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string SignUpMigration = "_20261106_SignUp";

    /// <summary>A brand-new empty database on the same server, dropped by the caller's using.</summary>
    private sealed class ScratchDatabase(SqlServerFixture fixture, string name) : IAsyncDisposable
    {
        public string Name { get; } = name;

        public string ConnectionString { get; } = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = name }.ConnectionString;

        public static async Task<ScratchDatabase> CreateAsync(SqlServerFixture fixture, CancellationToken token)
        {
            var name = "FridgeFork_Mig_" + Guid.NewGuid().ToString("N")[..10];
            await using var master = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            await master.OpenAsync(token);
            await using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}] COLLATE {SqlServerFixture.Collation};";
            await command.ExecuteNonQueryAsync(token);
            return new ScratchDatabase(fixture, name);
        }

        public FridgeForkDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
            options.UseFridgeForkSqlServer(ConnectionString, enableRetryOnFailure: false);
            return new FridgeForkDbContext(options.Options);
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await using var master = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText = $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}];";
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task AllMigrations_ApplyOnACleanDatabase_IncludingSignUp_AndCreateItsColumnsAndTable()
    {
        await using var scratch = await ScratchDatabase.CreateAsync(Database, Token);
        await using var db = scratch.CreateContext();

        await db.Database.MigrateAsync(Token);

        (await db.Database.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        (await db.Database.GetAppliedMigrationsAsync(Token)).ShouldContain(m => m.EndsWith(SignUpMigration, StringComparison.Ordinal));
        var columns = await ColumnsAsync(scratch, "AspNetUsers");
        columns.ShouldContain("AddressLine");
        columns.ShouldContain("City");
        columns.ShouldContain("PostCode");
        columns.ShouldContain("CountryCode");
        columns.ShouldContain("AvatarKind");
        columns.ShouldContain("AvatarPresetId");
        columns.ShouldContain("AvatarImageKey");
        columns.ShouldContain("RequestedPlan");
        columns.ShouldContain("PlanRequestedAt");
        var consentColumns = await ColumnsAsync(scratch, "UserConsents");
        consentColumns.ShouldBe(["AcceptedAt", "DocumentVersion", "Id", "Kind", "UserId"], ignoreOrder: true);
    }

    [Fact]
    public async Task TheModel_HasNoPendingChanges_AgainstTheMigrations()
    {
        await using var db = Database.CreateDbContext();

        var migrator = db.GetService<IMigrator>();

        migrator.HasPendingModelChanges().ShouldBeFalse("add a migration for every model change (domain-data)");
    }

    [Fact]
    public async Task ExistingRows_SurviveTheSignUpColumns_WithSafeDefaults()
    {
        await StartAccountAsync();
        var admin = await App.CreateUserAsync();

        var stored = await StoredUserAsync(admin.Id);

        stored.AvatarKind.ShouldBe(AvatarKind.None);
        stored.RequestedPlan.ShouldBe(RequestedPlan.None);
        stored.PlanRequestedAt.ShouldBeNull();
        stored.AvatarPresetId.ShouldBeNull();
        stored.AvatarImageKey.ShouldBeNull();
    }

    [Fact]
    public async Task DeletingAUser_DeletesTheirConsentRows_AndOnlyTheirs()
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();
        var bob = await RegisterAsync();
        (await ConsentsOfAsync(ann.UserId)).Count.ShouldBe(4);

        await WithDbAsync(async db =>
        {
            db.RefreshTokens.RemoveRange(db.RefreshTokens.Where(t => t.UserId == ann.UserId));
            db.Users.Remove(db.Users.Single(u => u.Id == ann.UserId));
            await db.SaveChangesAsync(Token);
            return 0;
        });

        (await ConsentsOfAsync(ann.UserId)).ShouldBeEmpty("the foreign key cascades");
        (await ConsentsOfAsync(bob.UserId)).Count.ShouldBe(4);
    }

    [Fact]
    public async Task AUserWhoAcceptedAnOlderVersion_SeesThatVersionAndTheCurrentOne()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        // The user accepted the previous documents a while ago; the current version is 2026-11-26.
        await WithDbAsync(async db =>
        {
            db.UserConsents.RemoveRange(db.UserConsents.Where(c => c.UserId == user.UserId));
            foreach (var kind in Enum.GetValues<ConsentKind>())
            {
                db.UserConsents.Add(new UserConsent { UserId = user.UserId, Kind = kind, DocumentVersion = "2026-11-06", AcceptedAt = DateTime.UtcNow.AddDays(-30) });
            }

            await db.SaveChangesAsync(Token);
            return 0;
        });

        var me = await MeAsync(user.AccessToken);

        me.GetProperty("acceptedLegalVersion").GetString().ShouldBe("2026-11-06");
        me.GetProperty("legalVersion").GetString().ShouldBe("2026-11-26");
        me.GetProperty("legalVersion").GetString().ShouldBe(CurrentLegalVersion);
    }

    [Fact]
    public async Task AConsentRow_NeedsAnExistingUser()
    {
        await StartAccountAsync();

        var insert = async () => await WithDbAsync(async db =>
        {
            db.UserConsents.Add(new UserConsent { UserId = Guid.NewGuid(), Kind = ConsentKind.Terms, DocumentVersion = "2026-11-06", AcceptedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Token);
            return 0;
        });

        await Should.ThrowAsync<DbUpdateException>(insert);
    }

    [Fact]
    public async Task TheConsentVersion_IsLimitedToTwentyCharacters()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        var insert = async () => await WithDbAsync(async db =>
        {
            db.UserConsents.Add(new UserConsent { UserId = user.UserId, Kind = ConsentKind.Terms, DocumentVersion = new string('v', 21), AcceptedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Token);
            return 0;
        });

        await Should.ThrowAsync<DbUpdateException>(insert);
    }

    private static async Task<string[]> ColumnsAsync(ScratchDatabase scratch, string table)
    {
        await using var connection = new SqlConnection(scratch.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @table";
        command.Parameters.AddWithValue("@table", table);
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return [.. names];
    }
}
