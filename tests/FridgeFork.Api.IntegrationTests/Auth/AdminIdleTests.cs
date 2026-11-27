using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>
/// Admin sessions end after 30 minutes without a request. The API's clock is moved with <see cref="MutableTimeProvider"/>
/// (the JWT itself stays valid for its 15 minutes on the real clock, so the idle rule is what answers 401).
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class AdminIdleTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string ReviewQueue = "/api/v1/admin/review-queue";

    [Fact]
    public async Task AfterThirtyOneIdleMinutes_AdminEndpointsAnswer401_AndTheSessionIsAudited()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);
        App.Clock.Advance(TimeSpan.FromMinutes(31));

        using var response = await App.GetAsync(ReviewQueue, session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var row = (await App.AuditAsync("auth.session-idle-expired")).ShouldHaveSingleItem();
        row.ActorId.ShouldBe(admin.Id);
        row.DetailsJson.ShouldNotBeNull().ShouldContain("access-token");
    }

    [Fact]
    public async Task AfterThirtyOneIdleMinutes_RefreshIsRefused_ThenTheSessionIsGoneForGood()
    {
        await StartAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        App.Clock.Advance(TimeSpan.FromMinutes(31));

        using var refresh = await App.RefreshAsync(session.RefreshToken);

        await refresh.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
        (await App.AuditAsync("auth.session-idle-expired")).ShouldHaveSingleItem();

        // The family is revoked: the same cookie stays dead and the access token with it.
        App.Clock.Advance(TimeSpan.FromSeconds(-30 * 60)); // even if the clock were back inside the window
        using var again = await App.RefreshAsync(session.RefreshToken);
        await again.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
        using var queue = await App.GetAsync(ReviewQueue, session.AccessToken);
        queue.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RequestsInsideTheWindow_KeepTheSessionAlive()
    {
        await StartAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        for (var i = 0; i < 3; i++)
        {
            App.Clock.Advance(TimeSpan.FromMinutes(20));
            using var response = await App.GetAsync(ReviewQueue, session.AccessToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"request {i + 1}, {20 * (i + 1)} minutes after sign-in");
        }

        (await App.AuditAsync("auth.session-idle-expired")).ShouldBeEmpty();
    }

    [Fact]
    public async Task RotatingTheCookie_IsNotActivity_ATabThatRefreshesByItselfCannotKeepAnIdleSessionAlive()
    {
        await StartAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        App.Clock.Advance(TimeSpan.FromMinutes(20));
        using var first = await App.RefreshAsync(session.RefreshToken);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cookie = TestApp.RefreshCookieOf(first).ShouldNotBeNull().Value;

        App.Clock.Advance(TimeSpan.FromMinutes(11)); // 31 minutes after sign-in, 11 after the rotation
        using var second = await App.RefreshAsync(cookie);

        await second.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
    }

    [Fact]
    public async Task AnActiveRequest_ResetsTheIdleClock_ForTheNextRefresh()
    {
        await StartAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        App.Clock.Advance(TimeSpan.FromMinutes(25));
        using var active = await App.GetAsync(ReviewQueue, session.AccessToken);
        active.StatusCode.ShouldBe(HttpStatusCode.OK);
        App.Clock.Advance(TimeSpan.FromMinutes(10)); // 35 minutes after sign-in, but only 10 after the request
        using var refresh = await App.RefreshAsync(session.RefreshToken);

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task NormalUsers_HaveNoIdleTimeout()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());
        App.Clock.Advance(TimeSpan.FromHours(3));

        using var refresh = await App.RefreshAsync(session.RefreshToken);

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await App.AuditAsync("auth.session-idle-expired")).ShouldBeEmpty();
    }
}
