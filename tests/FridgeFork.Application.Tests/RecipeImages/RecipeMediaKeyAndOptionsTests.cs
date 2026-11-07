using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Users;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>The media keys of recipe photos: the only gate between a URL and the image store (AGENTS rule 11 and the media route).</summary>
public sealed class RecipeMediaKeyTests
{
    private const string Hex = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void ANewRecipeKey_IsValid_UnderTheRecipesFolder_AndUnique()
    {
        var first = MediaKeys.NewRecipeKey("webp");
        var second = MediaKeys.NewRecipeKey("webp");

        MediaKeys.IsValid(first).ShouldBeTrue();
        first.ShouldStartWith("recipes/");
        first.ShouldNotBe(second);
        MediaKeys.ContentTypeOf(first).ShouldBe("image/webp");
        MediaKeys.PublicPath(first).ShouldBe("/api/v1/media/" + first);
    }

    [Theory]
    [InlineData("recipes/" + Hex + ".webp")]
    [InlineData("avatars/" + Hex + ".webp")]
    public void WellFormedKeys_InBothFolders_AreAccepted(string key) => MediaKeys.IsValid(key).ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("recipes/")]
    [InlineData("recipes/" + Hex + ".jpg")]                        // only .webp is served
    [InlineData("recipes/" + Hex + ".WEBP")]                       // extension case
    [InlineData("recipes/" + Hex + ".png")]
    [InlineData("recipes/" + Hex + ".webp.tmp")]
    [InlineData("recipes/" + Hex + ".webp/")]
    [InlineData("recipes/0123456789ABCDEF0123456789ABCDEF.webp")]  // upper-case hex
    [InlineData("recipes/0123456789abcdef0123456789abcde.webp")]   // 31 hex
    [InlineData("recipes/0123456789abcdef0123456789abcdef0.webp")] // 33 hex
    [InlineData("recipes/0123456789abcdef0123456789abcdeg.webp")]  // not hex
    [InlineData("Recipes/" + Hex + ".webp")]                       // folder case
    [InlineData("recipe/" + Hex + ".webp")]                        // singular folder
    [InlineData("recipes2/" + Hex + ".webp")]
    [InlineData("photos/" + Hex + ".webp")]                        // other folder
    [InlineData("recipes/../avatars/" + Hex + ".webp")]            // traversal
    [InlineData("../recipes/" + Hex + ".webp")]
    [InlineData("recipes/..%2F" + Hex + ".webp")]
    [InlineData("recipes\\" + Hex + ".webp")]                      // backslash
    [InlineData("/recipes/" + Hex + ".webp")]                      // rooted
    [InlineData("recipes/" + Hex + ".webp\n")]                     // trailing line feed
    [InlineData("recipes/" + Hex + "\n.webp")]
    [InlineData("..")]
    public void AnythingElse_IsRejected(string? key) => MediaKeys.IsValid(key).ShouldBeFalse();

    [Fact]
    public void PublicPathOrNull_IsNullForAMalformedRecipeKey()
    {
        MediaKeys.PublicPathOrNull("recipes/../secret.webp").ShouldBeNull();
        MediaKeys.PublicPathOrNull(null).ShouldBeNull();
        MediaKeys.PublicPathOrNull("recipes/" + Hex + ".webp").ShouldBe("/api/v1/media/recipes/" + Hex + ".webp");
    }
}

/// <summary>The <c>RecipeImages</c> options checks (run with <c>ValidateOnStart</c>).</summary>
public sealed class RecipeImageOptionsValidatorTests
{
    private static RecipeImageOptions Valid() => new()
    {
        FoodiesFeed = new FoodiesFeedOptions
        {
            AllowedImageHosts = ["pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev"],
        },
    };

    [Fact]
    public void ValidOptions_HaveNoProblems() => RecipeImageOptionsValidator.Validate(Valid()).ShouldBeEmpty();

    [Fact]
    public void BatchSizeAbove20_Fails()
    {
        var options = Valid();
        options.BatchSize = 21;

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("BatchSize", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BatchSizeBelowOne_Fails(int batchSize)
    {
        var options = Valid();
        options.BatchSize = batchSize;

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("BatchSize", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://www.foodiesfeed.com/sitemap.xml")]
    [InlineData("ftp://www.foodiesfeed.com/sitemap.xml")]
    [InlineData("/sitemap.xml")]
    [InlineData("not a url")]
    [InlineData("")]
    public void ANonHttpsSitemapUrl_Fails(string url)
    {
        var options = Valid();
        options.FoodiesFeed.SitemapIndexUrl = url;

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("SitemapIndexUrl", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptyHostList_Fails()
    {
        var options = Valid();
        options.FoodiesFeed.AllowedImageHosts = [];

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("AllowedImageHosts", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://pub-aaa.r2.dev")]
    [InlineData("pub-aaa.r2.dev/legacy")]
    [InlineData("  ")]
    public void AHostWithAScheme_PathOrBlank_Fails(string host)
    {
        var options = Valid();
        options.FoodiesFeed.AllowedImageHosts = [host];

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("AllowedImageHosts", StringComparison.Ordinal));
    }

    [Fact]
    public void ShortlistAboveTen_Fails()
    {
        var options = Valid();
        options.ShortlistSize = 11;

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("ShortlistSize", StringComparison.Ordinal));
    }

    [Fact]
    public void MaxImageBytesAboveTheRecipeLimit_Fails()
    {
        var options = Valid();
        options.FoodiesFeed.MaxImageBytes = 26L * 1024 * 1024;

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("MaxImageBytes", StringComparison.Ordinal));
    }

    [Fact]
    public void MinScoreOutsideZeroToOne_Fails()
    {
        var options = Valid();
        options.MinShortlistScore = 1.5;

        RecipeImageOptionsValidator.Validate(options).ShouldContain(e => e.Contains("MinShortlistScore", StringComparison.Ordinal));
    }

    [Fact]
    public void Defaults_AreAnHourIdle_AndAHalfHourCooldown()
    {
        var options = new RecipeImageOptions();

        options.IdleInterval.ShouldBe(TimeSpan.FromHours(1));
        options.RunCooldown.ShouldBe(TimeSpan.FromMinutes(30));
        RecipeImageOptionsValidator.Validate(Valid()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(31)]
    public void RunCooldownNotPositiveOrAboveThirtyDays_Fails(int days)
    {
        var options = Valid();
        options.RunCooldown = days == 0 ? TimeSpan.Zero : days < 0 ? TimeSpan.FromMinutes(-30) : TimeSpan.FromDays(days);

        RecipeImageOptionsValidator.Validate(options)
            .ShouldContain("RecipeImages:RunCooldown must be positive and at most 30 days.");
    }

    [Fact]
    public void RunCooldownOfThirtyDays_IsAccepted()
    {
        var options = Valid();
        options.RunCooldown = TimeSpan.FromDays(30);

        RecipeImageOptionsValidator.Validate(options).ShouldBeEmpty();
    }

    [Fact]
    public void RunCooldownOfThirtyMinutes_IsAccepted()
    {
        var options = Valid();
        options.RunCooldown = TimeSpan.FromMinutes(30);

        RecipeImageOptionsValidator.Validate(options).ShouldBeEmpty();
    }
}
