using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.PhotoSearch;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The Wikimedia Commons search source over a canned HTTP handler and a manual clock: no network. Covers the request, the
/// 24-hour cache, the throttle signals (429, maxlag and ratelimited API errors, the MediaWiki-API-Error header), the local
/// request limiter, the daily download cap, and that other API errors are failures rather than throttles.
/// </summary>
public sealed class WikimediaPhotoSourceTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 11, 10, 0, 0, TimeSpan.Zero);

    private sealed class Rig(WikimediaPhotoSource source, CannedHandler handler, ManualClock clock, PhotoSourceBudget budget) : IDisposable
    {
        public WikimediaPhotoSource Source { get; } = source;

        public CannedHandler Handler { get; } = handler;

        public ManualClock Clock { get; } = clock;

        public PhotoSourceBudget Budget { get; } = budget;

        public void Dispose() => Source.Dispose();
    }

    private static Rig Build(
        Func<HttpRequestMessage, HttpResponseMessage>? respond = null,
        int perWindow = 60,
        int dailyCap = 2000,
        ManualClock? clock = null)
    {
        var now = clock ?? new ManualClock(Start);
        var options = new RecipeImageOptions
        {
            Search = new PhotoSearchOptions
            {
                Enabled = true,
                Wikimedia = new WikimediaOptions { RequestsPerWindow = perWindow, MaxDownloadsPerDay = dailyCap },
            },
        };
        var handler = new CannedHandler(respond ?? (_ => CannedHandler.Json(Body(Hit(42)))));
        var budget = new PhotoSourceBudget(options, now);
        var source = new WikimediaPhotoSource(
            new CannedClientFactory(handler),
            options,
            budget,
            now,
            new CapturingLogger<WikimediaPhotoSource>());
        return new Rig(source, handler, now, budget);
    }

    /// <summary>A usable file (1200 x 900 JPEG, CC BY-SA 4.0, credited to Jane).</summary>
    private static object Hit(long id, string? mime = "image/jpeg", int width = 1200, int height = 900) => new
    {
        pageid = id,
        ns = 6,
        title = "File:Pizza_" + id + ".jpg",
        index = 1,
        imageinfo = new[]
        {
            new
            {
                url = "https://upload.wikimedia.org/full/" + id + ".jpg",
                thumburl = "https://upload.wikimedia.org/thumb/" + id + ".jpg",
                descriptionurl = "https://commons.wikimedia.org/wiki/File:Pizza_" + id + ".jpg",
                mime,
                width,
                height,
                extmetadata = new
                {
                    License = new { value = "cc-by-sa-4.0" },
                    LicenseShortName = new { value = "CC BY-SA 4.0" },
                    Artist = new { value = "Jane" },
                },
            },
        },
    };

    private static string Body(params object[] pages) => JsonSerializer.Serialize(new { batchcomplete = true, query = new { pages } });

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    private static HttpResponseMessage ApiError(string code)
    {
        return CannedHandler.Json("{\"error\":{\"code\":\"" + code + "\",\"info\":\"slow down\"}}");
    }

    [Fact]
    public void TheSourceIsNamedWikimedia()
    {
        using var rig = Build();

        rig.Source.Name.ShouldBe("wikimedia");
    }

    [Fact]
    public async Task TheRequest_IsTheCommonsSearchForTheNormalisedQuery()
    {
        using var rig = Build();

        await rig.Source.SearchAsync("  Pizza  \"Margherita\" ", 20, TestContext.Current.CancellationToken);

        rig.Handler.Urls.ShouldHaveSingleItem().ShouldBe(WikimediaPhotoSource.RequestUri("Pizza Margherita"));
    }

    [Fact]
    public async Task AnAnswer_BecomesPhotosWithTheirCredit()
    {
        using var rig = Build();

        var photo = (await rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        photo.Slug.ShouldBe("wikimedia-42");
        photo.Attribution.ShouldBe("Jane / Wikimedia (CC BY-SA 4.0)");
        photo.PageUrl.Host.ShouldBe("commons.wikimedia.org");
    }

    [Fact]
    public async Task AnUnusableHitInTheAnswer_IsLeftOut()
    {
        using var rig = Build(_ => CannedHandler.Json(Body(Hit(1, mime: "image/gif"), Hit(2))));

        var photos = await rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken);

        photos.Select(p => p.Slug).ShouldBe(["wikimedia-2"]);
    }

    [Fact]
    public async Task TheResultIsCappedAtTheRequestedMax()
    {
        using var rig = Build(_ => CannedHandler.Json(Body(Hit(1), Hit(2), Hit(3))));

        var photos = await rig.Source.SearchAsync("pizza", 2, TestContext.Current.CancellationToken);

        photos.Select(p => p.Slug).ShouldBe(["wikimedia-1", "wikimedia-2"]);
    }

    [Fact]
    public async Task ABlankQuery_OrNoRoom_SendsNothing()
    {
        using var rig = Build();
        var ct = TestContext.Current.CancellationToken;

        (await rig.Source.SearchAsync("   ", 20, ct)).ShouldBeEmpty();
        (await rig.Source.SearchAsync("pizza", 0, ct)).ShouldBeEmpty();

        rig.Handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task ASecondSearchWithinTwentyFourHours_IsServedFromTheCache_IgnoringCase()
    {
        using var rig = Build();
        var ct = TestContext.Current.CancellationToken;
        await rig.Source.SearchAsync("pizza", 20, ct);

        rig.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
        var again = await rig.Source.SearchAsync("PIZZA", 20, ct);

        again.ShouldHaveSingleItem().Slug.ShouldBe("wikimedia-42");
        rig.Handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task AfterTwentyFourHours_TheSearchIsSentAgain()
    {
        using var rig = Build();
        var ct = TestContext.Current.CancellationToken;
        await rig.Source.SearchAsync("pizza", 20, ct);

        rig.Clock.Advance(TimeSpan.FromHours(24));
        await rig.Source.SearchAsync("pizza", 20, ct);

        rig.Handler.Requests.ShouldBe(2);
    }

    [Fact]
    public async Task AThrottledAnswer_IsNotCached()
    {
        var calls = 0;
        using var rig = Build(_ => ++calls == 1 ? Status(HttpStatusCode.TooManyRequests) : CannedHandler.Json(Body(Hit(42))));
        var ct = TestContext.Current.CancellationToken;

        await Should.ThrowAsync<PhotoSourceThrottledException>(() => rig.Source.SearchAsync("pizza", 20, ct));
        (await rig.Source.SearchAsync("pizza", 20, ct)).ShouldHaveSingleItem();

        rig.Handler.Requests.ShouldBe(2);
    }

    [Fact]
    public async Task A429WithRetryAfterSeconds_ThrowsWithThatWait_AndIsNotRetried()
    {
        using var rig = Build(_ =>
        {
            var response = Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(90));
        rig.Handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task A429WithRetryAfterDate_WaitsUntilThatDate()
    {
        using var rig = Build(_ =>
        {
            var response = Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(Start.AddSeconds(120));
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(120));
    }

    [Fact]
    public async Task A429WithNoHint_WaitsTheSixtySecondDefault()
    {
        using var rig = Build(_ => Status(HttpStatusCode.TooManyRequests));

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(PhotoSourceThrottledException.DefaultRetryAfter);
    }

    [Fact]
    public async Task AWaitLongerThanAnHour_IsCappedAtAnHour()
    {
        using var rig = Build(_ =>
        {
            var response = Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7200));
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromHours(1));
    }

    [Theory]
    [InlineData("maxlag")]
    [InlineData("ratelimited")]
    public async Task AnApiSlowDownError_InAnOkAnswer_IsAThrottle_WithTheDefaultWait(string code)
    {
        using var rig = Build(_ => ApiError(code));

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(PhotoSourceThrottledException.DefaultRetryAfter);
        rig.Handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task AnApiSlowDownError_WithRetryAfter_WaitsThatLong()
    {
        using var rig = Build(_ =>
        {
            var response = ApiError("ratelimited");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task AMediaWikiApiErrorHeaderOfMaxlag_IsAThrottle_EvenWithAnAnswerBody()
    {
        using var rig = Build(_ =>
        {
            var response = CannedHandler.Json(Body(Hit(42)));
            response.Headers.TryAddWithoutValidation("MediaWiki-API-Error", "maxlag");
            return response;
        });

        await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("badvalue")]
    [InlineData("badtoken")]
    [InlineData("permissiondenied")]
    public async Task OtherApiErrorCodes_AreFailures_NotThrottles(string code)
    {
        using var rig = Build(_ => ApiError(code));

        await Should.ThrowAsync<HttpRequestException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        rig.Handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task AServerError_IsAnHttpFailure_NotAThrottle()
    {
        using var rig = Build(_ => Status(HttpStatusCode.InternalServerError));

        await Should.ThrowAsync<HttpRequestException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WhenTheLocalRequestBudgetIsUsedUp_ThrowsWithoutSendingAnotherRequest()
    {
        using var rig = Build(perWindow: 2);
        var ct = TestContext.Current.CancellationToken;
        await rig.Source.SearchAsync("alpha", 20, ct);
        await rig.Source.SearchAsync("beta", 20, ct);

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() => rig.Source.SearchAsync("gamma", 20, ct));

        ex.RetryAfter.ShouldBeGreaterThan(TimeSpan.Zero);
        rig.Handler.Requests.ShouldBe(2);
    }

    [Fact]
    public async Task WhenTheDailyDownloadCapIsFull_ThrowsBeforeAnyRequest_WithTheTimeToMidnight()
    {
        using var rig = Build(dailyCap: 1);
        rig.Budget.RecordDownload("wikimedia");

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        rig.Handler.Requests.ShouldBe(0);
        ex.RetryAfter.ShouldBe(TimeSpan.FromHours(14));
    }

    [Fact]
    public async Task ADownloadCountedForAnotherSource_DoesNotStopWikimedia()
    {
        using var rig = Build(dailyCap: 1);
        rig.Budget.RecordDownload("pixabay");

        var photos = await rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken);

        photos.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AFullDailyCap_IsCheckedBeforeTheCache()
    {
        using var rig = Build(dailyCap: 1);
        var ct = TestContext.Current.CancellationToken;
        await rig.Source.SearchAsync("pizza", 20, ct);
        rig.Budget.RecordDownload("wikimedia");

        await Should.ThrowAsync<PhotoSourceThrottledException>(() => rig.Source.SearchAsync("pizza", 20, ct));
    }

    [Theory]
    [InlineData("maxlag", true)]
    [InlineData("ratelimited", true)]
    [InlineData(" MAXLAG ", true)]
    [InlineData("badvalue", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsThrottleCode_IsOnlyTheSlowDownPair(string? code, bool throttle)
    {
        WikimediaPhotoSource.IsThrottleCode(code).ShouldBe(throttle);
    }

    [Fact]
    public void ApiErrorCode_IsTheCodeOfAnError_OrNullWhenThereIsNone()
    {
        using var ok = JsonDocument.Parse("{\"query\":{}}");
        using var coded = JsonDocument.Parse("{\"error\":{\"code\":\"maxlag\"}}");
        using var bare = JsonDocument.Parse("{\"error\":\"oops\"}");

        WikimediaPhotoSource.ApiErrorCode(ok.RootElement).ShouldBeNull();
        WikimediaPhotoSource.ApiErrorCode(coded.RootElement).ShouldBe("maxlag");
        WikimediaPhotoSource.ApiErrorCode(bare.RootElement).ShouldBe("unknown");
    }
}
