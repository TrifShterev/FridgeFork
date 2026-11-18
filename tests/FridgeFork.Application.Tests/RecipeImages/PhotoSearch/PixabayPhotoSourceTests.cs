using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.PhotoSearch;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The Pixabay search source over a canned HTTP handler and a manual clock: no network, no Pixabay calls. The mapping
/// (<see cref="PixabayPhotoSource.Map"/>, title and credit) is pure; the rest checks the request, the 24-hour cache, the
/// 429 wait, the local limiter, the daily download cap and that the API key never reaches an exception or a log.
/// </summary>
public sealed class PixabayPhotoSourceTests
{
    private const string Key = "pix-SECRET-key-7731";
    private static readonly DateTimeOffset Start = new(2026, 11, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] Hosts = ["pixabay.com", "cdn.pixabay.com"];

    private sealed class Rig(PixabayPhotoSource source, CannedHandler handler, ManualClock clock, PhotoSourceBudget budget, CapturingLogger<PixabayPhotoSource> logs) : IDisposable
    {
        public PixabayPhotoSource Source { get; } = source;

        public CannedHandler Handler { get; } = handler;

        public ManualClock Clock { get; } = clock;

        public PhotoSourceBudget Budget { get; } = budget;

        public CapturingLogger<PixabayPhotoSource> Logs { get; } = logs;

        public void Dispose() => Source.Dispose();
    }

    private static RecipeImageOptions Options(int perWindow = 90, int dailyCap = 1500) => new()
    {
        Search = new PhotoSearchOptions
        {
            Enabled = true,
            Pixabay = new PixabayOptions
            {
                ApiKey = Key,
                RequestsPerWindow = perWindow,
                MaxDownloadsPerDay = dailyCap,
                AllowedImageHosts = Hosts,
            },
        },
    };

    private static Rig Build(Func<HttpRequestMessage, HttpResponseMessage>? respond = null, int perWindow = 90, int dailyCap = 1500, ManualClock? clock = null)
    {
        var now = clock ?? new ManualClock(Start);
        var options = Options(perWindow, dailyCap);
        var handler = new CannedHandler(respond ?? (_ => CannedHandler.Json(Body(Hit(42)))));
        var budget = new PhotoSourceBudget(options, now);
        var logs = new CapturingLogger<PixabayPhotoSource>();
        var source = new PixabayPhotoSource(new CannedClientFactory(handler), options, budget, now, logs);
        return new Rig(source, handler, now, budget, logs);
    }

    private static object Hit(
        long id,
        string? page = "https://pixabay.com/photos/pizza-42/",
        string? image = "https://cdn.pixabay.com/photo/2020/01/pizza_640.jpg",
        string? tags = "pizza, food, italian",
        string? user = "jane") => new { id, pageURL = page, largeImageURL = image, tags, user };

    private static string Body(params object[] hits) => JsonSerializer.Serialize(new { hits });

    private static IReadOnlyList<StockPhoto> MapJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return PixabayPhotoSource.Map(document.RootElement, Hosts);
    }

    private static HttpResponseMessage TooMany() => new((HttpStatusCode)429);

    [Fact]
    public void Map_TurnsAHitIntoAPhotoWithItsSlugTitleUrlsAndCredit()
    {
        var photo = MapJson(Body(Hit(42))).ShouldHaveSingleItem();

        photo.Slug.ShouldBe("pixabay-42");
        photo.Title.ShouldBe("pizza food italian");
        photo.PageUrl.AbsoluteUri.ShouldBe("https://pixabay.com/photos/pizza-42/");
        photo.ImageUrl.AbsoluteUri.ShouldBe("https://cdn.pixabay.com/photo/2020/01/pizza_640.jpg");
        photo.Attribution.ShouldBe("jane / Pixabay");
    }

    [Fact]
    public void TheSourceIsNamedPixabay()
    {
        using var rig = Build();

        rig.Source.Name.ShouldBe("pixabay");
    }

    [Fact]
    public void TheTitleIsTheTagsAsWords_AtMost200Characters_WithWholeWordsOnly()
    {
        var tags = string.Join(", ", Enumerable.Range(0, 100).Select(i => "tag" + i));

        var title = PixabayPhotoSource.TitleFromTags(tags);

        title.Length.ShouldBeLessThanOrEqualTo(200);
        title.Length.ShouldBeGreaterThan(0);
        foreach (var word in title.Split(' '))
        {
            word.ShouldStartWith("tag");
            int.TryParse(word[3..], out _).ShouldBeTrue(word);
        }
    }

    [Fact]
    public void ALongUserName_IsCutSoThePixabaySuffixSurvives()
    {
        var credit = PixabayPhotoSource.AttributionOf(new string('j', 120));

        credit.Length.ShouldBeLessThanOrEqualTo(StockPhotoAttribution.MaxLength);
        credit.ShouldEndWith(" / Pixabay");
        credit.ShouldStartWith("jjjj");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankUser_IsCreditedToPixabayAlone(string? user)
    {
        PixabayPhotoSource.AttributionOf(user).ShouldBe("Pixabay");
    }

    [Theory]
    [InlineData("http://pixabay.com/photos/pizza-42/", "https://cdn.pixabay.com/photo/a.jpg", 42L, "pizza")] // page not https
    [InlineData("https://evil.example.com/photos/pizza-42/", "https://cdn.pixabay.com/photo/a.jpg", 42L, "pizza")] // page host
    [InlineData("https://pixabay.com/photos/pizza-42/", "https://evil.example.com/a.jpg", 42L, "pizza")] // image host
    [InlineData("https://pixabay.com/photos/pizza-42/", "http://cdn.pixabay.com/photo/a.jpg", 42L, "pizza")] // image not https
    [InlineData("https://pixabay.com:8443/photos/pizza-42/", "https://cdn.pixabay.com/photo/a.jpg", 42L, "pizza")] // page port
    [InlineData("https://pixabay.com/photos/pizza-42/", "https://cdn.pixabay.com:444/photo/a.jpg", 42L, "pizza")] // image port
    [InlineData("https://pixabay.com/photos/pizza-42/", "https://cdn.pixabay.com/photo/a.jpg", 0L, "pizza")] // id zero
    [InlineData("https://pixabay.com/photos/pizza-42/", "https://cdn.pixabay.com/photo/a.jpg", -5L, "pizza")] // id negative
    [InlineData("https://pixabay.com/photos/pizza-42/", null, 42L, "pizza")] // no image
    [InlineData("https://pixabay.com/photos/pizza-42/", "https://cdn.pixabay.com/photo/a.jpg", 42L, "")] // no title words
    public void AHitThatIsNotUsable_IsDropped(string page, string? image, long id, string tags)
    {
        var json = Body(Hit(id, page, image, tags));

        MapJson(json).ShouldBeEmpty();
    }

    [Fact]
    public void ADuplicateId_IsDroppedAfterTheFirst()
    {
        var photos = MapJson(Body(Hit(42, tags: "pizza"), Hit(42, tags: "salad")));

        photos.ShouldHaveSingleItem().Title.ShouldBe("pizza");
    }

    [Fact]
    public void AnIdThatIsNotANumber_IsDropped()
    {
        MapJson("""{"hits":[{"id":"42","pageURL":"https://pixabay.com/photos/x-42/","largeImageURL":"https://cdn.pixabay.com/a.jpg","tags":"pizza"}]}""")
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"hits":"nope"}""")]
    [InlineData("""["not","an","object"]""")]
    public void AnAnswerWithoutAUsableHitList_IsEmpty(string json)
    {
        MapJson(json).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheRequest_CarriesTheFixedParameters_AndAnEncodedQuery()
    {
        using var rig = Build();

        await rig.Source.SearchAsync("mac & cheese", 20, TestContext.Current.CancellationToken);

        var url = rig.Handler.Urls.ShouldHaveSingleItem();
        url.Scheme.ShouldBe("https");
        url.Host.ShouldBe("pixabay.com");
        url.AbsolutePath.ShouldBe("/api/");
        url.Query.ShouldContain("q=mac%20%26%20cheese");
        url.Query.ShouldContain("image_type=photo");
        url.Query.ShouldContain("category=food");
        url.Query.ShouldContain("safesearch=true");
        url.Query.ShouldContain("per_page=20");
        url.Query.ShouldContain("lang=en");
    }

    [Fact]
    public async Task ABlankQuery_OrNoRoom_SendsNothing()
    {
        using var rig = Build();

        (await rig.Source.SearchAsync("   ", 20, TestContext.Current.CancellationToken)).ShouldBeEmpty();
        (await rig.Source.SearchAsync("pizza", 0, TestContext.Current.CancellationToken)).ShouldBeEmpty();

        rig.Handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task TheResultIsCappedAtTheRequestedMax()
    {
        using var rig = Build(_ => CannedHandler.Json(Body(Hit(1), Hit(2), Hit(3))));

        var photos = await rig.Source.SearchAsync("pizza", 2, TestContext.Current.CancellationToken);

        photos.Select(p => p.Slug).ShouldBe(["pixabay-1", "pixabay-2"]);
    }

    [Fact]
    public async Task ASecondSearchWithinTwentyFourHours_IsServedFromTheCache_WithoutARequest()
    {
        using var rig = Build();
        var ct = TestContext.Current.CancellationToken;
        await rig.Source.SearchAsync("pizza", 20, ct);

        rig.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
        var again = await rig.Source.SearchAsync("PIZZA", 20, ct);

        again.ShouldHaveSingleItem().Slug.ShouldBe("pixabay-42");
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
    public async Task A429WithRetryAfterSeconds_ThrowsWithThatWait_AndIsNotRetried()
    {
        using var rig = Build(_ =>
        {
            var response = TooMany();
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
            var response = TooMany();
            response.Headers.RetryAfter = new RetryConditionHeaderValue(Start.AddSeconds(120));
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(120));
    }

    [Fact]
    public async Task A429WithoutRetryAfter_UsesTheRateLimitResetHeader()
    {
        using var rig = Build(_ =>
        {
            var response = TooMany();
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", "45");
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task ARetryAfterWinsOverTheRateLimitResetHeader()
    {
        using var rig = Build(_ =>
        {
            var response = TooMany();
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", "45");
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A429WithNoHint_WaitsTheSixtySecondDefault()
    {
        using var rig = Build(_ => TooMany());

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(60));
        ex.RetryAfter.ShouldBe(PhotoSourceThrottledException.DefaultRetryAfter);
    }

    [Fact]
    public async Task AWaitLongerThanAnHour_IsCappedAtAnHour()
    {
        using var rig = Build(_ =>
        {
            var response = TooMany();
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7200));
            return response;
        });

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        ex.RetryAfter.ShouldBe(TimeSpan.FromHours(1));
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
        rig.Budget.RecordDownload("pixabay");

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));

        rig.Handler.Requests.ShouldBe(0);
        ex.RetryAfter.ShouldBe(TimeSpan.FromHours(14));
    }

    [Fact]
    public async Task AFullDailyCap_IsCheckedBeforeTheCache()
    {
        using var rig = Build(dailyCap: 1);
        var ct = TestContext.Current.CancellationToken;
        await rig.Source.SearchAsync("pizza", 20, ct);
        rig.Budget.RecordDownload("pixabay");

        await Should.ThrowAsync<PhotoSourceThrottledException>(() => rig.Source.SearchAsync("pizza", 20, ct));
    }

    [Fact]
    public async Task AServerError_IsAnHttpFailure_NotAThrottle()
    {
        using var rig = Build(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Should.ThrowAsync<HttpRequestException>(() =>
            rig.Source.SearchAsync("pizza", 20, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheApiKey_NeverAppearsInAnExceptionOrALog()
    {
        var ct = TestContext.Current.CancellationToken;
        var texts = new List<string>();

        using (var throttled = Build(_ => TooMany()))
        {
            var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() => throttled.Source.SearchAsync("pizza", 20, ct));
            texts.Add(ex.ToString());
            texts.Add(ex.Message);
            texts.AddRange(throttled.Logs.Lines);
            throttled.Handler.Urls.ShouldHaveSingleItem().Query.ShouldContain(Key);
        }

        using (var failed = Build(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)))
        {
            var ex = await Should.ThrowAsync<HttpRequestException>(() => failed.Source.SearchAsync("pizza", 20, ct));
            texts.Add(ex.ToString());
            texts.Add(ex.Message);
            texts.AddRange(failed.Logs.Lines);
        }

        using (var ok = Build())
        {
            await ok.Source.SearchAsync("pizza", 20, ct);
            texts.AddRange(ok.Logs.Lines);
        }

        texts.ShouldNotBeEmpty();
        foreach (var text in texts)
        {
            text.ShouldNotContain(Key);
        }
    }
}
