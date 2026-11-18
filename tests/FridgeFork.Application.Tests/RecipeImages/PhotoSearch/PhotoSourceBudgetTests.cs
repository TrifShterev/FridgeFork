using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>The daily download cap of the photo search sources, on a manual clock (no real waiting).</summary>
public sealed class PhotoSourceBudgetTests
{
    private static RecipeImageOptions Options(int pixabayCap) => new()
    {
        Search = new PhotoSearchOptions { Pixabay = new PixabayOptions { MaxDownloadsPerDay = pixabayCap } },
    };

    [Fact]
    public void TheCapCountsDownloads_AndRunsOutAtTheLimit()
    {
        var budget = new PhotoSourceBudget(Options(2), new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.HasDownloadsLeft("pixabay").ShouldBeTrue();
        budget.RecordDownload("pixabay");
        budget.HasDownloadsLeft("pixabay").ShouldBeTrue();
        budget.RecordDownload("pixabay");

        budget.HasDownloadsLeft("pixabay").ShouldBeFalse();
        budget.UsedToday("pixabay").ShouldBe(2);
    }

    [Fact]
    public void TheCapResetsAtTheUtcDayChange()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 11, 23, 59, 30, TimeSpan.Zero));
        var budget = new PhotoSourceBudget(Options(1), clock);
        budget.RecordDownload("pixabay");
        budget.HasDownloadsLeft("pixabay").ShouldBeFalse();

        clock.Advance(TimeSpan.FromSeconds(60));

        budget.HasDownloadsLeft("pixabay").ShouldBeTrue();
        budget.UsedToday("pixabay").ShouldBe(0);
    }

    [Fact]
    public void TheResetFollowsTheUtcDay_InTheLastHalfHourOfTheDay()
    {
        // 23:30 UTC; the reset is at 00:00 UTC, whatever the local zone of the machine.
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 11, 23, 30, 0, TimeSpan.Zero));
        var budget = new PhotoSourceBudget(Options(1), clock);
        budget.RecordDownload("pixabay");

        clock.Advance(TimeSpan.FromMinutes(31));

        budget.HasDownloadsLeft("pixabay").ShouldBeTrue();
    }

    [Fact]
    public void UntilReset_IsTheTimeToTheNextUtcMidnight()
    {
        var budget = new PhotoSourceBudget(Options(1), new ManualClock(new DateTimeOffset(2026, 11, 11, 23, 0, 0, TimeSpan.Zero)));

        budget.UntilReset().ShouldBe(TimeSpan.FromHours(1));
    }

    [Fact]
    public void AZeroCap_AllowsNoDownloadAtAll()
    {
        var budget = new PhotoSourceBudget(Options(0), new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.HasDownloadsLeft("pixabay").ShouldBeFalse();
        budget.UsedToday("pixabay").ShouldBe(0);
    }

    [Fact]
    public void ASourceWithoutACap_IsUnlimited()
    {
        var budget = new PhotoSourceBudget(Options(1), new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.LimitFor("flickr").ShouldBeNull();
        for (var i = 0; i < 5; i++)
        {
            budget.RecordDownload("flickr");
        }

        budget.HasDownloadsLeft("flickr").ShouldBeTrue();
    }

    [Fact]
    public void ThePixabayCapComesFromTheOptions()
    {
        var budget = new PhotoSourceBudget(Options(7), new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.LimitFor("pixabay").ShouldBe(7);
    }

    [Fact]
    public void TheCountsAreKeptPerSource()
    {
        var budget = new PhotoSourceBudget(Options(1), new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.RecordDownload("pixabay");

        budget.HasDownloadsLeft("pixabay").ShouldBeFalse();
        budget.UsedToday("pixabay").ShouldBe(1);
        budget.UsedToday("flickr").ShouldBe(0);
    }
}
