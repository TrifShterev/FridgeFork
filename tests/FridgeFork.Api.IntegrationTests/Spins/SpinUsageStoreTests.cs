using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Spins;

/// <summary>
/// <see cref="ISpinUsageStore"/> against SQL Server, called directly with the runtime login (no schema rights): the
/// charge outcomes, the null limit, the repeat of a charged spin at the limit, the rolling window, the per-kind counts, the
/// race at the last slot, the argument checks and the purge in batches.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class SpinUsageStoreTests(SqlServerFixture database) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);

    private static readonly TimeSpan Window = TimeSpan.FromHours(24);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbContextOptions<FridgeForkDbContext> _options = null!;

    private SqlServerFixture Database { get; } = database;

    public async ValueTask InitializeAsync()
    {
        await Database.ResetAsync(Token);
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(Database.ApiConnectionString, enableRetryOnFailure: false);
        _options = builder.Options;
        await using var db = Database.CreateDbContext();
        await ShoppingSeed.SeedAsync(db);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---------------------------------------------------------------- helpers

    private ISpinUsageStore Store => new SpinUsageStore(_options);

    private static byte[] Key(byte seed) => Enumerable.Repeat(seed, 32).ToArray();

    private async Task<Guid> NewUserAsync()
    {
        await using var db = Database.CreateDbContext();
        var id = Guid.NewGuid();
        var name = id.ToString("N") + "@spin.test";
        db.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            Email = name,
            NormalizedEmail = name.ToUpperInvariant(),
            DisplayName = "Spinner",
            CreatedAt = Now,
        });
        await db.SaveChangesAsync(Token);
        return id;
    }

    private Task<SpinReservation> ReserveAsync(Guid user, SpinKind kind, byte[] key, int round, int? limit, DateTime? at = null) =>
        Store.ReserveAsync(user, kind, key, round, limit, at ?? Now, Window, Token);

    private async Task<int> RowsAsync(Guid user) => await WithAdminAsync(db => db.SpinUses.CountAsync(s => s.UserId == user, Token));

    private async Task<T> WithAdminAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    // ---------------------------------------------------------------- the charge

    [Fact]
    public async Task AFirstSpin_UnderALimit_IsCharged_AndRecorded()
    {
        var user = await NewUserAsync();

        var reservation = await ReserveAsync(user, SpinKind.Recipe, Key(1), round: 1, limit: 1);

        reservation.Outcome.ShouldBe(SpinReserveOutcome.Charged);
        reservation.Used.ShouldBe(1);
        reservation.OldestInWindow.ShouldBe(Now);
        (await RowsAsync(user)).ShouldBe(1);
    }

    [Fact]
    public async Task ASpinOverTheLimit_IsQuotaExceeded_AndWritesNothing()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: 1);

        var refused = await ReserveAsync(user, SpinKind.Recipe, Key(2), 1, limit: 1, at: Now.AddMinutes(5));

        refused.Outcome.ShouldBe(SpinReserveOutcome.QuotaExceeded);
        refused.Used.ShouldBe(1);
        refused.OldestInWindow.ShouldBe(Now);
        (await RowsAsync(user)).ShouldBe(1);
    }

    [Fact]
    public async Task TheSameSearchAndRound_AtTheLimit_IsAlreadyCharged_NotRefused()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: 1);

        var repeat = await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: 1, at: Now.AddMinutes(3));

        repeat.Outcome.ShouldBe(SpinReserveOutcome.AlreadyCharged);
        repeat.Used.ShouldBe(1);
        (await RowsAsync(user)).ShouldBe(1, "a repeat writes no second row");
    }

    [Fact]
    public async Task TheSameSearchWithANewRound_IsAFreshSpin_AndRefusedAtTheLimit()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: 1);

        var nextRound = await ReserveAsync(user, SpinKind.Recipe, Key(1), 2, limit: 1, at: Now.AddMinutes(1));

        nextRound.Outcome.ShouldBe(SpinReserveOutcome.QuotaExceeded);
    }

    [Fact]
    public async Task ANullLimit_StillRecordsEverySpin()
    {
        var user = await NewUserAsync();

        for (var i = 0; i < 3; i++)
        {
            var reservation = await ReserveAsync(user, SpinKind.Recipe, Key((byte)(10 + i)), 1, limit: null, at: Now.AddMinutes(i));
            reservation.Outcome.ShouldBe(SpinReserveOutcome.Charged);
            reservation.Used.ShouldBe(i + 1);
        }

        (await RowsAsync(user)).ShouldBe(3);
    }

    [Fact]
    public async Task AWithinLimitOfTwo_TheThirdIsRefused_WithTheOldestOfTheTwo()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Menu, Key(1), 1, limit: 2, at: Now.AddHours(-3));
        await ReserveAsync(user, SpinKind.Menu, Key(2), 1, limit: 2, at: Now.AddHours(-1));

        var refused = await ReserveAsync(user, SpinKind.Menu, Key(3), 1, limit: 2);

        refused.Outcome.ShouldBe(SpinReserveOutcome.QuotaExceeded);
        refused.Used.ShouldBe(2);
        refused.OldestInWindow.ShouldBe(Now.AddHours(-3));
    }

    // ---------------------------------------------------------------- the rolling window

    [Fact]
    public async Task RowsOutsideTheWindow_DoNotCount()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: null, at: Now.AddHours(-25));

        var reservation = await ReserveAsync(user, SpinKind.Recipe, Key(2), 1, limit: 1);

        reservation.Outcome.ShouldBe(SpinReserveOutcome.Charged);
        reservation.Used.ShouldBe(1, "the 25-hour-old spin has left the window");
        reservation.OldestInWindow.ShouldBe(Now);
    }

    [Fact]
    public async Task ARowExactlyAtTheWindowStart_StillCounts()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: null, at: Now.AddHours(-24));

        var usage = await Store.GetUsageAsync(user, Now - Window, Token);

        usage.Recipes.Used.ShouldBe(1);
    }

    [Fact]
    public async Task AfterTheOldestLeavesTheWindow_ASpinIsFreeAgain()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: 1, at: Now.AddHours(-24).AddMinutes(-1));

        var later = await ReserveAsync(user, SpinKind.Recipe, Key(2), 1, limit: 1, at: Now);

        later.Outcome.ShouldBe(SpinReserveOutcome.Charged);
    }

    // ---------------------------------------------------------------- per kind and per user

    [Fact]
    public async Task RecipeAndMenuSpins_HaveSeparateLimits()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: 1);

        var menu = await ReserveAsync(user, SpinKind.Menu, Key(1), 1, limit: 1);

        menu.Outcome.ShouldBe(SpinReserveOutcome.Charged);
        menu.Used.ShouldBe(1);
    }

    [Fact]
    public async Task AnotherUsersSpins_DoNotCount()
    {
        var first = await NewUserAsync();
        var second = await NewUserAsync();
        await ReserveAsync(first, SpinKind.Recipe, Key(1), 1, limit: 1);

        var other = await ReserveAsync(second, SpinKind.Recipe, Key(1), 1, limit: 1);

        other.Outcome.ShouldBe(SpinReserveOutcome.Charged, "the same search is charged to each account");
    }

    [Fact]
    public async Task GetUsage_ReportsEachKindSeparately()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: null, at: Now.AddHours(-2));
        await ReserveAsync(user, SpinKind.Recipe, Key(2), 1, limit: null, at: Now.AddHours(-1));
        await ReserveAsync(user, SpinKind.Menu, Key(3), 1, limit: null, at: Now.AddHours(-5));

        var usage = await Store.GetUsageAsync(user, Now - Window, Token);

        usage.Recipes.Used.ShouldBe(2);
        usage.Recipes.OldestInWindow.ShouldBe(Now.AddHours(-2));
        usage.Menus.Used.ShouldBe(1);
        usage.Menus.OldestInWindow.ShouldBe(Now.AddHours(-5));
    }

    [Fact]
    public async Task GetUsage_WithNothing_IsZeroAndNoOldest()
    {
        var user = await NewUserAsync();

        var usage = await Store.GetUsageAsync(user, Now - Window, Token);

        usage.Recipes.ShouldBe(SpinKindUsage.None);
        usage.Menus.ShouldBe(SpinKindUsage.None);
    }

    [Fact]
    public async Task GetUsage_ReadsNothingBeforeTheSinceCut()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: null, at: Now.AddHours(-30));

        var usage = await Store.GetUsageAsync(user, Now - Window, Token);

        usage.Recipes.ShouldBe(SpinKindUsage.None);
    }

    // ---------------------------------------------------------------- the race

    [Fact]
    public async Task ParallelSpins_AtTheLastSlot_ExactlyOneIsCharged()
    {
        var user = await NewUserAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            ReserveAsync(user, SpinKind.Recipe, Key((byte)(100 + i)), 1, limit: 1)));

        results.Count(r => r.Outcome == SpinReserveOutcome.Charged).ShouldBe(1);
        results.Count(r => r.Outcome == SpinReserveOutcome.QuotaExceeded).ShouldBe(7);
        (await RowsAsync(user)).ShouldBe(1);
    }

    // ---------------------------------------------------------------- the argument checks

    [Fact]
    public async Task AKeyThatIsNot32Bytes_IsAnArgumentException()
    {
        var user = await NewUserAsync();

        await Should.ThrowAsync<ArgumentException>(() => ReserveAsync(user, SpinKind.Recipe, new byte[31], 1, limit: null));
        await Should.ThrowAsync<ArgumentException>(() => ReserveAsync(user, SpinKind.Recipe, new byte[33], 1, limit: null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(256)]
    [InlineData(-1)]
    public async Task ARoundOutsideOneToTwoFiftyFive_IsAnArgumentOutOfRange(int round)
    {
        var user = await NewUserAsync();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => ReserveAsync(user, SpinKind.Recipe, Key(1), round, limit: null));
    }

    [Fact]
    public async Task Round255_IsTheLargestAllowed()
    {
        var user = await NewUserAsync();

        (await ReserveAsync(user, SpinKind.Recipe, Key(1), 255, limit: null)).Outcome.ShouldBe(SpinReserveOutcome.Charged);
    }

    // ---------------------------------------------------------------- the purge

    [Fact]
    public async Task ThePurge_RemovesOldRows_InBatches_AndKeepsTheRest()
    {
        var user = await NewUserAsync();
        var oldAt = Now.AddDays(-5);
        await using (var seed = Database.CreateDbContext())
        {
            // More than one 5,000-row batch of old rows.
            for (var batch = 0; batch < 6; batch++)
            {
                seed.SpinUses.AddRange(Enumerable.Range(0, 1000).Select(i => new SpinUse
                {
                    UserId = user,
                    Kind = SpinUse.RecipeKind,
                    QueryKey = Key((byte)(i % 250)),
                    Round = 1,
                    At = oldAt.AddSeconds(batch * 1000 + i),
                }));
                await seed.SaveChangesAsync(Token);
            }
        }

        await ReserveAsync(user, SpinKind.Recipe, Key(9), 1, limit: null, at: Now);

        var deleted = await Store.PurgeOlderThanAsync(Now - TimeSpan.FromDays(3), Token);

        deleted.ShouldBe(6000);
        (await RowsAsync(user)).ShouldBe(1, "only the recent spin survives");
    }

    [Fact]
    public async Task ThePurge_WithNothingOld_DeletesNothing()
    {
        var user = await NewUserAsync();
        await ReserveAsync(user, SpinKind.Recipe, Key(1), 1, limit: null, at: Now);

        (await Store.PurgeOlderThanAsync(Now - TimeSpan.FromDays(3), Token)).ShouldBe(0);
        (await RowsAsync(user)).ShouldBe(1);
    }
}
