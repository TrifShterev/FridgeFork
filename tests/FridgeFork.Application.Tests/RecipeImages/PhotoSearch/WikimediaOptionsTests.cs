using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The <c>RecipeImages:Search:Wikimedia</c> rules of the options validator, the source order that lists it, the per-source
/// download cap and the download allow list that it feeds.
/// </summary>
public sealed class WikimediaOptionsTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string CommonsImages = "upload.wikimedia.org";
    private const string ThumbImages = "thumb.wikimedia.org";

    private static RecipeImageOptions Valid() => new()
    {
        FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [FoodiesHost] },
    };

    /// <summary>Valid options with Wikimedia switched on and its section changed by <paramref name="change"/>.</summary>
    private static RecipeImageOptions WithWikimedia(Action<WikimediaOptions> change)
    {
        var options = Valid();
        options.Search.Enabled = true;
        options.Search.Wikimedia.Enabled = true;
        change(options.Search.Wikimedia);
        return options;
    }

    private static List<string> Errors(RecipeImageOptions options) => [.. RecipeImageOptionsValidator.Validate(options)];

    [Fact]
    public void TheDefaultWikimediaSection_IsValid()
    {
        Errors(WithWikimedia(_ => { })).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    public void RequestsPerWindow_OneToTwoHundred_IsValid(int value)
    {
        Errors(WithWikimedia(w => w.RequestsPerWindow = value)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void RequestsPerWindow_OutsideOneToTwoHundred_IsRejected(int value)
    {
        Errors(WithWikimedia(w => w.RequestsPerWindow = value)).ShouldHaveSingleItem().ShouldContain("Wikimedia:RequestsPerWindow");
    }

    [Fact]
    public void Window_OneHourExactly_IsValid()
    {
        Errors(WithWikimedia(w => w.Window = TimeSpan.FromHours(1))).ShouldBeEmpty();
    }

    [Fact]
    public void Window_Zero_IsRejected()
    {
        Errors(WithWikimedia(w => w.Window = TimeSpan.Zero)).ShouldHaveSingleItem().ShouldContain("Wikimedia:Window");
    }

    [Fact]
    public void Window_MoreThanAnHour_IsRejected()
    {
        Errors(WithWikimedia(w => w.Window = TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1)))
            .ShouldHaveSingleItem()
            .ShouldContain("Wikimedia:Window");
    }

    [Fact]
    public void MaxDownloadsPerDay_Zero_IsValid_AsAnOffSwitch()
    {
        Errors(WithWikimedia(w => w.MaxDownloadsPerDay = 0)).ShouldBeEmpty();
    }

    [Fact]
    public void MaxDownloadsPerDay_Negative_IsRejected()
    {
        Errors(WithWikimedia(w => w.MaxDownloadsPerDay = -1)).ShouldHaveSingleItem().ShouldContain("Wikimedia:MaxDownloadsPerDay");
    }

    [Theory]
    [InlineData("upload.wikimedia.org")]
    [InlineData("upload.wikimedia.org", "commons.wikimedia.org")]
    public void AllowedImageHosts_HostNames_AreValid(params string[] hosts)
    {
        Errors(WithWikimedia(w => w.AllowedImageHosts = hosts)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("https://upload.wikimedia.org")]
    [InlineData("upload.wikimedia.org/w")]
    [InlineData("upload.wikimedia.org:443")]
    [InlineData("")]
    [InlineData("   ")]
    public void AllowedImageHosts_WithASchemePortPathOrBlank_IsRejected(string host)
    {
        Errors(WithWikimedia(w => w.AllowedImageHosts = [host])).ShouldHaveSingleItem().ShouldContain("Wikimedia:AllowedImageHosts");
    }

    [Fact]
    public void AMissingWikimediaSection_IsRejected()
    {
        var options = Valid();
        options.Search.Wikimedia = null!;

        Errors(options).ShouldHaveSingleItem().ShouldContain("Wikimedia is missing");
    }

    [Theory]
    [InlineData("FridgeForkImageBot/1.0")]
    [InlineData("FridgeForkImageBot/1.0 (a contact page)")]
    public void UserAgent_OneLine_IsValid(string agent)
    {
        Errors(WithWikimedia(w => w.UserAgent = agent)).ShouldBeEmpty();
    }

    [Fact]
    public void UserAgent_OfExactly200Characters_IsValid()
    {
        Errors(WithWikimedia(w => w.UserAgent = new string('a', 200))).ShouldBeEmpty();
    }

    [Fact]
    public void UserAgent_LongerThan200Characters_IsRejected()
    {
        Errors(WithWikimedia(w => w.UserAgent = new string('a', 201))).ShouldHaveSingleItem().ShouldContain("Wikimedia:UserAgent");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bot\r\nX-Injected: yes")]
    public void UserAgent_BlankOrMultiLine_IsRejected(string agent)
    {
        Errors(WithWikimedia(w => w.UserAgent = agent)).ShouldHaveSingleItem().ShouldContain("Wikimedia:UserAgent");
    }

    [Theory]
    [InlineData("wikimedia")]
    [InlineData("pixabay", "wikimedia")]
    [InlineData(" Wikimedia ")]
    public void Order_ListingWikimedia_IsValid(params string[] order)
    {
        var options = Valid();
        options.Search.Order = order;

        Errors(options).ShouldBeEmpty();
    }

    [Fact]
    public void Order_WithAnUnknownSource_NamingCommons_IsRejected()
    {
        var options = Valid();
        options.Search.Order = ["commons"];

        Errors(options).ShouldHaveSingleItem().ShouldContain("Order");
    }

    [Fact]
    public void Order_Empty_IncludesWikimediaAfterPixabay()
    {
        Valid().Search.EffectiveOrder().ShouldBe(["pixabay", "wikimedia"]);
    }

    [Fact]
    public void Order_ListedWikimediaFirst_IsTheOrderAsGiven()
    {
        var options = Valid();
        options.Search.Order = ["wikimedia", "pixabay"];

        options.Search.EffectiveOrder().ShouldBe(["wikimedia", "pixabay"]);
    }

    [Fact]
    public void TheCommonsImageHost_IsAllowedForDownloads_WhenSearchAndWikimediaAreOn()
    {
        var options = WithWikimedia(_ => { });

        options.AllowedDownloadHosts().ShouldContain(CommonsImages);
        options.AllowedDownloadHosts().ShouldContain(FoodiesHost);
    }

    [Fact]
    public void TheCommonsImageHost_IsNotAllowed_WhenSearchIsOff()
    {
        var options = WithWikimedia(_ => { });
        options.Search.Enabled = false;

        options.AllowedDownloadHosts().ShouldBe([FoodiesHost]);
    }

    [Fact]
    public void TheCommonsImageHost_IsNotAllowed_WhenWikimediaIsOff()
    {
        var options = WithWikimedia(_ => { });
        options.Search.Wikimedia.Enabled = false;

        options.AllowedDownloadHosts().ShouldBe([FoodiesHost]);
    }

    [Fact]
    public void ConfiguredImageHosts_ReplaceTheDefault()
    {
        var options = WithWikimedia(w => w.AllowedImageHosts = ["images.example.org"]);

        options.AllowedDownloadHosts().ShouldContain("images.example.org");
        options.AllowedDownloadHosts().ShouldNotContain(CommonsImages);
    }

    [Fact]
    public void EffectiveImageHosts_DefaultToTheCommonsImageAndThumbHosts()
    {
        new WikimediaOptions().EffectiveAllowedImageHosts().ShouldBe([CommonsImages, ThumbImages]);
    }

    [Fact]
    public void TheThumbImageHost_IsAllowedForDownloads_WhenSearchAndWikimediaAreOn()
    {
        var options = WithWikimedia(_ => { });

        options.AllowedDownloadHosts().ShouldContain(ThumbImages);
    }

    [Fact]
    public void TheThumbImageHost_IsNotAllowed_WhenWikimediaIsOff()
    {
        var options = WithWikimedia(_ => { });
        options.Search.Wikimedia.Enabled = false;

        options.AllowedDownloadHosts().ShouldNotContain(ThumbImages);
    }

    [Fact]
    public void ConfiguredImageHosts_ReplaceTheThumbHostToo()
    {
        var options = WithWikimedia(w => w.AllowedImageHosts = [CommonsImages]);

        options.AllowedDownloadHosts().ShouldNotContain(ThumbImages);
    }

    [Fact]
    public void LimitFor_Wikimedia_IsItsOwnDailyCap()
    {
        var options = Valid();
        options.Search.Wikimedia.MaxDownloadsPerDay = 7;
        options.Search.Pixabay.MaxDownloadsPerDay = 1500;
        var budget = new PhotoSourceBudget(options, new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.LimitFor("wikimedia").ShouldBe(7);
        budget.LimitFor("WIKIMEDIA").ShouldBe(7);
        budget.LimitFor("pixabay").ShouldBe(1500);
    }

    [Fact]
    public void LimitFor_Wikimedia_DefaultsTo2000()
    {
        var budget = new PhotoSourceBudget(Valid(), new ManualClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)));

        budget.LimitFor("wikimedia").ShouldBe(2000);
    }
}
