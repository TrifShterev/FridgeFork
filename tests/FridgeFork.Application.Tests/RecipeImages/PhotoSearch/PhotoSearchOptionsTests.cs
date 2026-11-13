using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>The <c>RecipeImages:Search</c> rules of the options validator, and the download allow list that the search settings feed.</summary>
public sealed class PhotoSearchOptionsTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";

    /// <summary>Options that pass every rule: the FoodiesFeed host is set, the Search section is the default one.</summary>
    private static RecipeImageOptions Valid() => new()
    {
        FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [FoodiesHost] },
    };

    /// <summary>Valid options with the Pixabay section changed by <paramref name="change"/>.</summary>
    private static RecipeImageOptions WithPixabay(Action<PixabayOptions> change)
    {
        var options = Valid();
        options.Search.Enabled = true;
        options.Search.Pixabay.ApiKey = "test-key";
        options.Search.Pixabay.AllowedImageHosts = ["pixabay.com", "cdn.pixabay.com"];
        change(options.Search.Pixabay);
        return options;
    }

    private static List<string> Errors(RecipeImageOptions options) => [.. RecipeImageOptionsValidator.Validate(options)];

    [Fact]
    public void TheDefaultSearchSection_IsValid()
    {
        Errors(Valid()).ShouldBeEmpty();
    }

    [Fact]
    public void ASearchSectionWithAKeyAndTheHosts_IsValid()
    {
        Errors(WithPixabay(_ => { })).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void PerSourceMax_BetweenOneAndTen_IsValid(int value)
    {
        var options = Valid();
        options.Search.PerSourceMax = value;

        Errors(options).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void PerSourceMax_OutsideOneToTen_IsRejected(int value)
    {
        var options = Valid();
        options.Search.PerSourceMax = value;

        Errors(options).ShouldHaveSingleItem().ShouldContain("PerSourceMax");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.35)]
    [InlineData(1.0)]
    public void MinScore_ZeroToOne_IsValid(double value)
    {
        var options = Valid();
        options.Search.MinScore = value;

        Errors(options).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void MinScore_OutsideZeroToOne_IsRejected(double value)
    {
        var options = Valid();
        options.Search.MinScore = value;

        Errors(options).ShouldHaveSingleItem().ShouldContain("MinScore");
    }

    [Fact]
    public void MinScore_NotANumber_IsRejected()
    {
        var options = Valid();
        options.Search.MinScore = double.NaN;

        Errors(options).ShouldHaveSingleItem().ShouldContain("MinScore");
    }

    [Theory]
    [InlineData("pixabay")]
    [InlineData("Pixabay")]
    [InlineData(" pixabay ")]
    [InlineData("pixabay", "pixabay")]
    public void Order_ListingKnownSources_IsValid(params string[] order)
    {
        var options = Valid();
        options.Search.Order = order;

        Errors(options).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("flickr")]
    [InlineData("pixabay", "unsplash")]
    public void Order_WithAnUnknownSource_IsRejected(params string[] order)
    {
        var options = Valid();
        options.Search.Order = order;

        Errors(options).ShouldHaveSingleItem().ShouldContain("Order");
    }

    [Fact]
    public void Order_Empty_MeansEveryKnownSourceInTheDefaultOrder()
    {
        var options = Valid();

        options.Search.EffectiveOrder().ShouldBe(["pixabay", "wikimedia"]);
        Errors(options).ShouldBeEmpty();
    }

    [Fact]
    public void Order_RepeatsAreIgnoredByTheEffectiveOrder()
    {
        var options = Valid();
        options.Search.Order = ["pixabay", " Pixabay "];

        options.Search.EffectiveOrder().ShouldBe(["pixabay"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void RequestsPerWindow_OneToOneHundred_IsValid(int value)
    {
        Errors(WithPixabay(p => p.RequestsPerWindow = value)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void RequestsPerWindow_OutsideOneToOneHundred_IsRejected(int value)
    {
        Errors(WithPixabay(p => p.RequestsPerWindow = value)).ShouldHaveSingleItem().ShouldContain("RequestsPerWindow");
    }

    [Fact]
    public void Window_OneHourExactly_IsValid()
    {
        Errors(WithPixabay(p => p.Window = TimeSpan.FromHours(1))).ShouldBeEmpty();
    }

    [Fact]
    public void Window_Zero_IsRejected()
    {
        Errors(WithPixabay(p => p.Window = TimeSpan.Zero)).ShouldHaveSingleItem().ShouldContain("Window");
    }

    [Fact]
    public void Window_MoreThanAnHour_IsRejected()
    {
        Errors(WithPixabay(p => p.Window = TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1)))
            .ShouldHaveSingleItem()
            .ShouldContain("Window");
    }

    [Fact]
    public void MaxDownloadsPerDay_Zero_IsValid_AsAnOffSwitch()
    {
        Errors(WithPixabay(p => p.MaxDownloadsPerDay = 0)).ShouldBeEmpty();
    }

    [Fact]
    public void MaxDownloadsPerDay_Negative_IsRejected()
    {
        Errors(WithPixabay(p => p.MaxDownloadsPerDay = -1)).ShouldHaveSingleItem().ShouldContain("MaxDownloadsPerDay");
    }

    [Theory]
    [InlineData("https://pixabay.com")]
    [InlineData("pixabay.com/api")]
    [InlineData("pixabay.com:443")]
    [InlineData("")]
    [InlineData("   ")]
    public void AllowedImageHosts_WithASchemePortOrPath_IsRejected(string host)
    {
        Errors(WithPixabay(p => p.AllowedImageHosts = [host])).ShouldHaveSingleItem().ShouldContain("AllowedImageHosts");
    }

    [Fact]
    public void AllowedImageHosts_Required_WhenSearchIsOnAndTheKeyIsSet()
    {
        var options = WithPixabay(p => p.AllowedImageHosts = []);

        Errors(options).ShouldHaveSingleItem().ShouldContain("at least one host");
    }

    [Fact]
    public void AllowedImageHosts_NotRequired_WhenSearchIsOff()
    {
        var options = WithPixabay(p => p.AllowedImageHosts = []);
        options.Search.Enabled = false;

        Errors(options).ShouldBeEmpty();
    }

    [Fact]
    public void AllowedImageHosts_NotRequired_WhenNoKeyIsSet()
    {
        var options = WithPixabay(p => p.AllowedImageHosts = []);
        options.Search.Pixabay.ApiKey = null;

        Errors(options).ShouldBeEmpty();
    }

    [Fact]
    public void AMissingSearchSection_IsRejected()
    {
        var options = Valid();
        options.Search = null!;

        Errors(options).ShouldHaveSingleItem().ShouldContain("Search is missing");
    }

    [Fact]
    public void AMissingPixabaySection_IsRejected()
    {
        var options = Valid();
        options.Search.Pixabay = null!;

        Errors(options).ShouldHaveSingleItem().ShouldContain("Pixabay is missing");
    }

    [Fact]
    public void PixabayHosts_AreAllowedForDownloads_OnlyWhenSearchIsOnAndTheKeyIsSet()
    {
        var options = WithPixabay(_ => { });

        options.AllowedDownloadHosts().ShouldContain("cdn.pixabay.com");
        options.AllowedDownloadHosts().ShouldContain(FoodiesHost);
    }

    [Fact]
    public void PixabayHosts_AreNotAllowed_WhenSearchIsOff()
    {
        var options = WithPixabay(_ => { });
        options.Search.Enabled = false;

        options.AllowedDownloadHosts().ShouldBe([FoodiesHost]);
    }

    [Fact]
    public void PixabayHosts_AreNotAllowed_WhenNoKeyIsSet()
    {
        var options = WithPixabay(_ => { });
        options.Search.Pixabay.ApiKey = "   ";

        options.AllowedDownloadHosts().ShouldBe([FoodiesHost]);
    }

    [Fact]
    public void FoodiesFeedHosts_AreAlwaysAllowed()
    {
        var options = Valid();

        options.AllowedDownloadHosts().ShouldBe([FoodiesHost]);
    }
}
