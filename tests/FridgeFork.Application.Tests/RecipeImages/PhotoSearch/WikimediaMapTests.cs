using System.Text.Json;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.PhotoSearch;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The mapping of a Commons API answer to photos, and the request address. Pure: the answers are JSON built in the test, no
/// network.
/// </summary>
public sealed class WikimediaMapTests
{
    /// <summary>The default image hosts (the originals and the thumbnails), as <see cref="WikimediaOptions.DefaultImageHosts"/>.</summary>
    private static readonly string[] Hosts = ["upload.wikimedia.org", "thumb.wikimedia.org"];

    /// <summary>The thumburl shape the live API returns for a 1280 px step (the query string included).</summary>
    private const string LiveThumb =
        "https://thumb.wikimedia.org/wikipedia/commons/thumb/e/e8/Miso_Soup_001.jpg/1280px-Miso_Soup_001.jpg?utm_source=commons.wikimedia.org&utm_campaign=imageinfo&utm_content=thumbnail";

    /// <summary>One usable file's imageinfo: a 1200 x 900 JPEG, CC BY-SA 4.0, credited to Jane Doe (as HTML).</summary>
    private static Dictionary<string, object?> Info() => new()
    {
        ["url"] = "https://upload.wikimedia.org/wikipedia/commons/a/ab/Carbonara_full.jpg",
        ["thumburl"] = LiveThumb,
        ["descriptionurl"] = "https://commons.wikimedia.org/wiki/File:Spaghetti_alla_carbonara.jpg",
        ["mime"] = "image/jpeg",
        ["width"] = 1200,
        ["height"] = 900,
        ["extmetadata"] = new Dictionary<string, object?>
        {
            ["License"] = new { value = "cc-by-sa-4.0" },
            ["LicenseShortName"] = new { value = "CC BY-SA 4.0" },
            ["Artist"] = new { value = "<a href=\"https://commons.wikimedia.org/wiki/User:Jane\">Jane Doe</a>" },
            ["ImageDescription"] = new { value = "<p>Pasta with <b>egg</b></p>" },
        },
    };

    private static Dictionary<string, object?> Page(long id, int index = 1, Dictionary<string, object?>? info = null) => new()
    {
        ["pageid"] = id,
        ["ns"] = 6,
        ["title"] = "File:Spaghetti_alla_carbonara.jpg",
        ["index"] = index,
        ["imageinfo"] = new[] { info ?? Info() },
    };

    /// <summary>A page with one thing wrong (or missing), for the drop tests.</summary>
    private static Dictionary<string, object?> Broken(string kind)
    {
        var info = Info();
        var page = Page(42, info: info);
        switch (kind)
        {
            case "http page":
                info["descriptionurl"] = "http://commons.wikimedia.org/wiki/File:A.jpg";
                break;
            case "page off commons":
                info["descriptionurl"] = "https://en.wikipedia.org/wiki/File:A.jpg";
                break;
            case "image host not allowed":
                info["url"] = "https://evil.example.com/a.jpg";
                info["thumburl"] = "https://evil.example.com/a.jpg";
                break;
            case "image not https":
                info["url"] = "http://upload.wikimedia.org/a.jpg";
                info["thumburl"] = "http://upload.wikimedia.org/a.jpg";
                break;
            case "gif":
                info["mime"] = "image/gif";
                break;
            case "svg":
                info["mime"] = "image/svg+xml";
                break;
            case "short edge":
                info["width"] = 599;
                info["height"] = 400;
                break;
            case "non-commercial licence":
                ((Dictionary<string, object?>)info["extmetadata"]!)["License"] = new { value = "cc-by-nc-4.0" };
                ((Dictionary<string, object?>)info["extmetadata"]!)["LicenseShortName"] = new { value = "CC BY-NC 4.0" };
                break;
            case "no-derivatives licence":
                ((Dictionary<string, object?>)info["extmetadata"]!)["License"] = new { value = "cc-by-nd-4.0" };
                ((Dictionary<string, object?>)info["extmetadata"]!)["LicenseShortName"] = new { value = "CC BY-ND 4.0" };
                break;
            case "GFDL licence":
                ((Dictionary<string, object?>)info["extmetadata"]!)["License"] = new { value = "GFDL" };
                ((Dictionary<string, object?>)info["extmetadata"]!)["LicenseShortName"] = new { value = "GFDL" };
                break;
            case "no licence metadata":
                info.Remove("extmetadata");
                break;
            case "missing pageid":
                page.Remove("pageid");
                break;
            case "missing imageinfo":
                page.Remove("imageinfo");
                break;
            case "empty imageinfo":
                page["imageinfo"] = Array.Empty<Dictionary<string, object?>>();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown case.");
        }

        return page;
    }

    public static TheoryData<string> UnusableKinds => new()
    {
        "http page",
        "page off commons",
        "image host not allowed",
        "image not https",
        "gif",
        "svg",
        "short edge",
        "non-commercial licence",
        "no-derivatives licence",
        "GFDL licence",
        "no licence metadata",
        "missing pageid",
        "missing imageinfo",
        "empty imageinfo",
    };

    private static IReadOnlyList<StockPhoto> Map(params Dictionary<string, object?>[] pages) => MapWith(Hosts, pages);

    private static IReadOnlyList<StockPhoto> MapWith(string[] hosts, params Dictionary<string, object?>[] pages)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { batchcomplete = true, query = new { pages } }));
        return WikimediaPhotoSource.Map(document.RootElement, hosts);
    }

    /// <summary>A usable file of the given size, with the given thumburl (null: no thumburl key).</summary>
    private static Dictionary<string, object?> Sized(int width, int height, string? thumb = LiveThumb)
    {
        var info = Info();
        info["width"] = width;
        info["height"] = height;
        if (thumb is null)
        {
            info.Remove("thumburl");
        }
        else
        {
            info["thumburl"] = thumb;
        }

        return info;
    }

    private const string DisallowedThumb = "https://evil.example.com/thumb/a.jpg";

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2))
        .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : string.Empty), StringComparer.Ordinal);

    [Fact]
    public void AUsableFile_IsMappedWithItsSlugTitleUrlsAndCredit()
    {
        var photo = Map(Page(4242)).ShouldHaveSingleItem();

        photo.Slug.ShouldBe("wikimedia-4242");
        photo.Title.ShouldBe("Spaghetti alla carbonara Pasta with egg");
        photo.PageUrl.AbsoluteUri.ShouldBe("https://commons.wikimedia.org/wiki/File:Spaghetti_alla_carbonara.jpg");
        photo.ImageUrl.AbsoluteUri.ShouldBe(LiveThumb);
        photo.Attribution.ShouldBe("Jane Doe / Wikimedia (CC BY-SA 4.0)");
    }

    [Fact]
    public void AThumbWikimediaThumburl_IsUsedAsTheImage_WithItsQueryString()
    {
        var photo = Map(Page(8)).ShouldHaveSingleItem();

        photo.ImageUrl.Host.ShouldBe("thumb.wikimedia.org");
        photo.ImageUrl.Query.ShouldBe("?utm_source=commons.wikimedia.org&utm_campaign=imageinfo&utm_content=thumbnail");
    }

    [Theory]
    [InlineData(1200, 900)]
    [InlineData(1600, 1000)]
    [InlineData(1000, 1600)]
    public void ADisallowedThumburl_FallsBackToTheOriginal_WhenItsLongEdgeIsAtMostSixteenHundred(int width, int height)
    {
        var photo = Map(Page(9, info: Sized(width, height, DisallowedThumb))).ShouldHaveSingleItem();

        photo.ImageUrl.AbsoluteUri.ShouldBe("https://upload.wikimedia.org/wikipedia/commons/a/ab/Carbonara_full.jpg");
    }

    [Theory]
    [InlineData(1601, 900)]
    [InlineData(2400, 1800)]
    [InlineData(900, 3000)]
    public void ADisallowedThumburl_OnAnOriginalLargerThanSixteenHundred_DropsTheHit(int width, int height)
    {
        Map(Page(10, info: Sized(width, height, DisallowedThumb))).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1601, 900)]
    [InlineData(2400, 1800)]
    public void AMissingThumburl_OnAnOriginalLargerThanSixteenHundred_DropsTheHit(int width, int height)
    {
        Map(Page(11, info: Sized(width, height, thumb: null))).ShouldBeEmpty();
    }

    [Fact]
    public void AMissingThumburl_OnAnOriginalOfExactlySixteenHundred_KeepsTheOriginal()
    {
        var photo = Map(Page(12, info: Sized(1600, 1200, thumb: null))).ShouldHaveSingleItem();

        photo.ImageUrl.AbsoluteUri.ShouldBe("https://upload.wikimedia.org/wikipedia/commons/a/ab/Carbonara_full.jpg");
    }

    [Fact]
    public void ALargeOriginal_WithAUsableThumb_KeepsTheThumbNotTheOriginal()
    {
        var photo = Map(Page(13, info: Sized(3000, 2000))).ShouldHaveSingleItem();

        photo.ImageUrl.AbsoluteUri.ShouldBe(LiveThumb);
    }

    [Fact]
    public void ConfiguredHosts_ReplaceTheDefaults_SoAThumbHostNoLongerCounts()
    {
        // Only the originals' host is configured: the thumb.wikimedia.org thumburl is refused, the 1200 px original is used.
        var photo = MapWith(["upload.wikimedia.org"], Page(14)).ShouldHaveSingleItem();

        photo.ImageUrl.AbsoluteUri.ShouldBe("https://upload.wikimedia.org/wikipedia/commons/a/ab/Carbonara_full.jpg");
    }

    [Fact]
    public void ConfiguredHosts_WithNeitherWikimediaHost_DropTheHit()
    {
        MapWith(["images.example.org"], Page(15)).ShouldBeEmpty();
    }

    [Fact]
    public void WithoutAThumbnail_TheFullImageUrlIsUsed()
    {
        var info = Info();
        info.Remove("thumburl");

        Map(Page(1, info: info)).ShouldHaveSingleItem().ImageUrl.AbsoluteUri
            .ShouldBe("https://upload.wikimedia.org/wikipedia/commons/a/ab/Carbonara_full.jpg");
    }

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    public void JpegPngAndWebp_AreKept(string mime)
    {
        var info = Info();
        info["mime"] = mime;

        Map(Page(5, info: info)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(600, 300)]
    [InlineData(300, 600)]
    public void ALongEdgeOfSixHundredPixels_IsTheLeastKept(int width, int height)
    {
        var info = Info();
        info["width"] = width;
        info["height"] = height;

        Map(Page(6, info: info)).ShouldHaveSingleItem();
    }

    [Theory]
    [MemberData(nameof(UnusableKinds))]
    public void AnUnusableFile_IsDropped(string kind)
    {
        Map(Broken(kind)).ShouldBeEmpty();
    }

    [Fact]
    public void ARepeatedPageId_IsDroppedAfterTheFirst()
    {
        var photos = Map(Page(7, index: 1), Page(7, index: 2));

        photos.ShouldHaveSingleItem().Slug.ShouldBe("wikimedia-7");
    }

    [Fact]
    public void PhotosAreSortedBySearchRank()
    {
        var photos = Map(Page(30, index: 3), Page(10, index: 1), Page(20, index: 2));

        photos.Select(p => p.Slug).ShouldBe(["wikimedia-10", "wikimedia-20", "wikimedia-30"]);
    }

    [Fact]
    public void AnAnswerWithoutAUsablePageList_IsEmpty()
    {
        using var document = JsonDocument.Parse("""{"query":{"pages":"nope"}}""");

        WikimediaPhotoSource.Map(document.RootElement, Hosts).ShouldBeEmpty();
    }

    [Fact]
    public void TheRequest_GoesToTheCommonsApiOverHttps()
    {
        var uri = WikimediaPhotoSource.RequestUri("pizza");

        uri.Scheme.ShouldBe("https");
        uri.Host.ShouldBe("commons.wikimedia.org");
        uri.AbsolutePath.ShouldBe("/w/api.php");
    }

    [Fact]
    public void TheRequest_CarriesTheFixedParameters()
    {
        var query = Query(WikimediaPhotoSource.RequestUri("pizza"));

        query["action"].ShouldBe("query");
        query["format"].ShouldBe("json");
        query["formatversion"].ShouldBe("2");
        query["generator"].ShouldBe("search");
        query["gsrnamespace"].ShouldBe("6");
        query["gsrlimit"].ShouldBe("20");
        query["prop"].ShouldBe("imageinfo");
        query["iiprop"].ShouldBe("url|size|mime|extmetadata");
        query["iiurlwidth"].ShouldBe("1280");
        query["iiextmetadatafilter"].ShouldBe("LicenseShortName|License|Artist|ImageDescription|UsageTerms|AttributionRequired");
    }

    [Fact]
    public void TheSearchText_IsEscaped_AndEndsWithTheBitmapFilter()
    {
        var uri = WikimediaPhotoSource.RequestUri("mac & cheese");

        uri.Query.ShouldNotContain("mac & cheese");
        uri.Query.ShouldContain("%26");
        Query(uri)["gsrsearch"].ShouldBe("mac & cheese filetype:bitmap");
    }

    [Fact]
    public void ASearchText_CannotAddAParameter()
    {
        var query = Query(WikimediaPhotoSource.RequestUri("x&action=evil&gsrlimit=500"));

        query["action"].ShouldBe("query");
        query["gsrlimit"].ShouldBe("20");
        query["gsrsearch"].ShouldBe("x&action=evil&gsrlimit=500 filetype:bitmap");
    }
}
