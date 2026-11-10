using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin.GoLive;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>
/// The go-live numbers: reviewed vs total per language, the 8-week series, the 4-week pace (approvals per week) and the
/// estimated finish date. Pure: a fake stats reader and a fixed clock.
/// </summary>
public sealed class GoLiveStatusTests
{
    // Wednesday 2026-10-28. The week starts on Monday 2026-10-26.
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 28);
    private static readonly DateOnly ThisMonday = new(2026, 10, 26);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeStats(GoLiveStats stats) : IGoLiveStatsReader
    {
        public DateTime? RequestedSince { get; private set; }

        public Task<GoLiveStats> GetAsync(DateTime approvalsSinceUtc, CancellationToken cancellationToken)
        {
            RequestedSince = approvalsSinceUtc;
            return Task.FromResult(stats);
        }
    }

    private sealed class Caller(bool opsKey = false, bool admin = true) : ICurrentUser
    {
        public bool IsAuthenticated => admin;
        public Guid? UserId => admin ? Guid.NewGuid() : null;
        public Guid? SessionId => null;
        public bool IsInRole(string role) => admin && role == Roles.Admin;
        public bool HasMultiFactor => admin;
        public bool HasOpsKey => opsKey;
        public string? IpAddress => null;
    }

    private static GoLiveLanguageStats Lang(Language lang, int reviewed, int total, params (DateOnly Week, int Count)[] weeks) =>
        new(lang, reviewed, total, [.. weeks.Select(w => new WeeklyApprovals(w.Week, w.Count))]);

    private static Task<GoLiveStatusResponse> RunAsync(GoLiveStats stats, ICurrentUser? caller = null, FakeStats? reader = null) =>
        new GetGoLiveStatusHandler(reader ?? new FakeStats(stats), caller ?? new Caller(), new FixedClock(Now)).HandleAsync(CancellationToken.None);

    private static GoLiveLanguageDto Of(GoLiveStatusResponse response, Language lang) => response.Languages.Single(l => l.Lang == lang);

    [Fact]
    public async Task Pace_IsTheApprovalsOfTheLastFourWeeksDividedByFour()
    {
        var stats = new GoLiveStats(1000,
        [
            Lang(Language.En, 100, 1000,
                (ThisMonday, 40),                // this week counts
                (ThisMonday.AddDays(-7), 20),
                (ThisMonday.AddDays(-14), 10),
                (ThisMonday.AddDays(-21), 10),   // the 4th week back is the last one counted
                (ThisMonday.AddDays(-28), 500)), // older: shown in the series, not in the pace
            Lang(Language.Fi, 0, 1000),
        ]);

        var en = Of(await RunAsync(stats), Language.En);

        en.WeeklyPace.ShouldBe(20.0);
    }

    [Fact]
    public async Task EstimatedFinish_IsTodayPlusRemainingOverPaceInWeeks()
    {
        // remaining 900, pace 20/week -> 45 weeks = 315 days.
        var weeks = new[] { (ThisMonday, 40), (ThisMonday.AddDays(-7), 20), (ThisMonday.AddDays(-14), 10), (ThisMonday.AddDays(-21), 10) };
        var stats = new GoLiveStats(1000, [Lang(Language.En, 100, 1000, weeks), Lang(Language.Fi, 100, 1000, weeks)]);

        var response = await RunAsync(stats);

        Of(response, Language.En).EstimatedFinishDate.ShouldBe(Today.AddDays(315));
    }

    [Fact]
    public async Task EstimatedFinish_RoundsAPartialDayUp()
    {
        // remaining 10, pace 3/week (12 in 4 weeks) -> 10 / 3 * 7 = 23.33 days -> 24.
        var stats = new GoLiveStats(100, [Lang(Language.En, 90, 100, (ThisMonday, 12)), Lang(Language.Fi, 90, 100, (ThisMonday, 12))]);

        var response = await RunAsync(stats);

        Of(response, Language.En).EstimatedFinishDate.ShouldBe(Today.AddDays(24));
    }

    [Fact]
    public async Task OverallFinish_IsTheLaterOfTheTwoLanguages()
    {
        var stats = new GoLiveStats(100,
        [
            Lang(Language.En, 50, 100, (ThisMonday, 20)),   // pace 5/week, 50 left -> 70 days
            Lang(Language.Fi, 50, 100, (ThisMonday, 8)),    // pace 2/week, 50 left -> 175 days
        ]);

        var response = await RunAsync(stats);

        Of(response, Language.En).EstimatedFinishDate.ShouldBe(Today.AddDays(70));
        Of(response, Language.Fi).EstimatedFinishDate.ShouldBe(Today.AddDays(175));
        response.EstimatedFinishDate.ShouldBe(Today.AddDays(175));
    }

    [Fact]
    public async Task NoApprovalsInFourWeeks_MeansNoFinishDate_AndNoOverallFinishDate()
    {
        var stats = new GoLiveStats(100,
        [
            Lang(Language.En, 50, 100, (ThisMonday.AddDays(-35), 50)),  // too old for the pace
            Lang(Language.Fi, 50, 100, (ThisMonday, 10)),
        ]);

        var response = await RunAsync(stats);

        Of(response, Language.En).WeeklyPace.ShouldBe(0);
        Of(response, Language.En).EstimatedFinishDate.ShouldBeNull();
        response.EstimatedFinishDate.ShouldBeNull();
    }

    [Fact]
    public async Task AFinishedLanguage_FinishesToday_EvenWithoutPace()
    {
        var stats = new GoLiveStats(100, [Lang(Language.En, 100, 100), Lang(Language.Fi, 100, 100)]);

        var response = await RunAsync(stats);

        Of(response, Language.En).EstimatedFinishDate.ShouldBe(Today);
        Of(response, Language.En).Remaining.ShouldBe(0);
        response.EstimatedFinishDate.ShouldBe(Today);
    }

    [Theory]
    [InlineData(100, 100, 100, true)]
    [InlineData(100, 99, 100, false)]
    [InlineData(100, 100, 3, false)]
    [InlineData(0, 0, 0, false)]      // an empty catalogue never meets the gate
    public async Task LaunchGate_IsMetOnlyWhenEveryEnAndFiTranslationIsReviewed(int total, int enReviewed, int fiReviewed, bool expected)
    {
        var stats = new GoLiveStats(total, [Lang(Language.En, enReviewed, total), Lang(Language.Fi, fiReviewed, total)]);

        var response = await RunAsync(stats);

        response.LaunchGateMet.ShouldBe(expected);
    }

    [Fact]
    public async Task PercentReviewed_IsRoundedToOneDecimal_AndZeroForAnEmptyLanguage()
    {
        var stats = new GoLiveStats(3, [Lang(Language.En, 1, 3), Lang(Language.Fi, 0, 0)]);

        var response = await RunAsync(stats);

        Of(response, Language.En).PercentReviewed.ShouldBe(33.3);
        Of(response, Language.Fi).PercentReviewed.ShouldBe(0);
    }

    [Fact]
    public async Task Series_HasEightWeeks_OldestFirst_WithZeroForQuietWeeks_AndSumsDuplicates()
    {
        var stats = new GoLiveStats(10,
        [
            Lang(Language.En, 1, 10, (ThisMonday, 2), (ThisMonday, 3), (ThisMonday.AddDays(-49), 7)),
            Lang(Language.Fi, 0, 10),
        ]);
        var reader = new FakeStats(stats);

        var response = await RunAsync(stats, reader: reader);

        var series = Of(response, Language.En).ApprovalsPerWeek;
        series.Count.ShouldBe(8);
        series[0].WeekStart.ShouldBe(ThisMonday.AddDays(-49));
        series[0].Count.ShouldBe(7);
        series[7].WeekStart.ShouldBe(ThisMonday);
        series[7].Count.ShouldBe(5);
        series.Skip(1).Take(6).ShouldAllBe(w => w.Count == 0);
        reader.RequestedSince.ShouldBe(ThisMonday.AddDays(-49).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
    }

    [Theory]
    [InlineData(10, true)]  // English-source imports leave Bulgarian drafts to review: BG is listed
    [InlineData(0, false)]  // Bulgarian-source recipes only: Total excludes the Source rows, so BG is not listed
    public async Task Languages_BulgarianIsListedOnlyWhenItHasTranslationsToReview(int bgTotal, bool bgListed)
    {
        var stats = new GoLiveStats(10, [Lang(Language.Bg, 0, bgTotal), Lang(Language.Fi, 0, 10), Lang(Language.En, 0, 10)]);

        var response = await RunAsync(stats);

        var expected = bgListed ? new[] { Language.Bg, Language.En, Language.Fi } : new[] { Language.En, Language.Fi };
        response.Languages.Select(l => l.Lang).ShouldBe(expected);
    }

    [Fact]
    public async Task OnSunday_TheWeekStillStartsOnTheMondayBefore()
    {
        var sunday = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var stats = new GoLiveStats(10, [Lang(Language.En, 0, 10, (ThisMonday, 4)), Lang(Language.Fi, 0, 10)]);

        var response = await new GetGoLiveStatusHandler(new FakeStats(stats), new Caller(), new FixedClock(sunday)).HandleAsync(CancellationToken.None);

        Of(response, Language.En).ApprovalsPerWeek[^1].WeekStart.ShouldBe(ThisMonday);
        Of(response, Language.En).ApprovalsPerWeek[^1].Count.ShouldBe(4);
    }

    // ---- who may ask

    [Fact]
    public async Task TheOpsKey_IsEnoughWithoutASignedInAdmin()
    {
        var stats = new GoLiveStats(1, [Lang(Language.En, 0, 1), Lang(Language.Fi, 0, 1)]);

        var response = await RunAsync(stats, new Caller(opsKey: true, admin: false));

        response.TotalRecipes.ShouldBe(1);
    }

    [Fact]
    public async Task AGuest_WithoutTheOpsKey_IsNotSignedIn()
    {
        var stats = new GoLiveStats(1, []);

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => RunAsync(stats, new Caller(admin: false)));

        ex.IsAuthenticated.ShouldBeFalse();
    }
}
