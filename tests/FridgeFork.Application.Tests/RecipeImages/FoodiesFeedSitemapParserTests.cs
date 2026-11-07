using System.Xml.Linq;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>The FoodiesFeed sitemap parser over inline fixtures (no network, no file system).</summary>
public sealed class FoodiesFeedSitemapParserTests
{
    private const string SitemapNs = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private const string ImageNs = "http://www.google.com/schemas/sitemap-image/1.1";
    private const string R2 = "https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string SiteHost = "www.foodiesfeed.com";

    private static readonly Uri IndexUrl = new("https://www.foodiesfeed.com/sitemap.xml");

    private static readonly FoodiesFeedOptions Options = new()
    {
        AllowedImageHosts = ["pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev"],
    };

    private const string IndexFixture = """
        <?xml version="1.0" encoding="UTF-8"?>
        <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
          <sitemap><loc>https://www.foodiesfeed.com/sitemaps/photos-1.xml</loc></sitemap>
          <sitemap><loc>https://www.foodiesfeed.com/sitemaps/photos-2.xml</loc></sitemap>
          <sitemap><loc>https://www.foodiesfeed.com/sitemaps/pages.xml</loc></sitemap>
          <sitemap><loc>http://www.foodiesfeed.com/sitemaps/photos-3.xml</loc></sitemap>
          <sitemap><loc>https://evil.example.com/sitemaps/photos-4.xml</loc></sitemap>
          <sitemap><loc>https://www.foodiesfeed.com/sitemaps/photos-5.xml?x=1</loc></sitemap>
          <sitemap><loc>https://www.foodiesfeed.com/sitemaps/photos-1.xml</loc></sitemap>
        </sitemapindex>
        """;

    private const string PhotosFixture = """
        <?xml version="1.0" encoding="UTF-8"?>
        <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/pizza.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/recipes/chicken-soup</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/soup.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photos/plural-prefix</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/plural.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>http://www.foodiesfeed.com/free-food-photo/http-page</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/http-page.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://other.example.com/free-food-photo/other-host</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/other-host.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photo/nested/slug</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/nested.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photo/http-image</loc>
            <image:image><image:loc>http://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/http-image.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photo/disallowed-image-host</loc>
            <image:image><image:loc>https://evil.example.com/legacy/masters/evil.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com:8443/free-food-photo/nondefault-port</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/port.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://user@www.foodiesfeed.com/free-food-photo/userinfo</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/userinfo.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photo/first-allowed-wins</loc>
            <image:image><image:loc>https://evil.example.com/legacy/masters/first.jpg</image:loc></image:image>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/second.jpg</image:loc></image:image>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/third.jpg</image:loc></image:image>
          </url>
          <url>
            <loc>https://www.foodiesfeed.com/free-food-photo/tomato-basil-plate</loc>
            <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/tomato.jpg</image:loc></image:image>
          </url>
        </urlset>
        """;

    private static XDocument Parse(string xml) => XDocument.Parse(xml);

    [Fact]
    public void ChildSitemaps_KeepOnlyHttpsPhotoFilesOnTheIndexHost()
    {
        var children = FoodiesFeedSitemapParser.ParseChildSitemaps(Parse(IndexFixture), IndexUrl);

        children.Select(c => c.AbsoluteUri).ShouldBe(["https://www.foodiesfeed.com/sitemaps/photos-1.xml", "https://www.foodiesfeed.com/sitemaps/photos-2.xml"]);
    }

    [Fact]
    public void ChildSitemaps_OfAUrlset_AreEmpty()
    {
        FoodiesFeedSitemapParser.ParseChildSitemaps(Parse(PhotosFixture), IndexUrl).ShouldBeEmpty();
    }

    [Fact]
    public void Photos_KeepOnlyTheUsablePhotoEntries()
    {
        var photos = FoodiesFeedSitemapParser.ParsePhotos(Parse(PhotosFixture), Options, SiteHost).ToList();

        photos.Select(p => p.Slug).ShouldBe(["pizza-salami-close-up", "first-allowed-wins", "tomato-basil-plate"]);
    }

    [Fact]
    public void Photos_SkipNonPhotoPagesHttpPages_OtherHosts_NestedSlugs_HttpImages_DisallowedImageHosts_PortsAndUserInfo()
    {
        var photos = FoodiesFeedSitemapParser.ParsePhotos(Parse(PhotosFixture), Options, SiteHost).ToList();

        var slugs = photos.Select(p => p.Slug).ToHashSet(StringComparer.Ordinal);
        slugs.ShouldNotContain("chicken-soup");
        slugs.ShouldNotContain("plural-prefix");
        slugs.ShouldNotContain("http-page");
        slugs.ShouldNotContain("other-host");
        slugs.ShouldNotContain("nested/slug");
        slugs.ShouldNotContain("http-image");
        slugs.ShouldNotContain("disallowed-image-host");
        slugs.ShouldNotContain("nondefault-port");
        slugs.ShouldNotContain("userinfo");
        photos.ShouldAllBe(p => p.PageUrl.Scheme == "https" && p.PageUrl.Host == SiteHost);
        photos.ShouldAllBe(p => p.ImageUrl.Scheme == "https" && p.ImageUrl.Host == "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev");
    }

    [Fact]
    public void Photos_TheFirstAllowedImageOfAnEntryWins()
    {
        var photo = FoodiesFeedSitemapParser.ParsePhotos(Parse(PhotosFixture), Options, SiteHost).Single(p => p.Slug == "first-allowed-wins");

        photo.ImageUrl.AbsoluteUri.ShouldBe(R2 + "/legacy/masters/second.jpg");
    }

    [Fact]
    public void Photos_TitleComesFromTheSlug()
    {
        var photo = FoodiesFeedSitemapParser.ParsePhotos(Parse(PhotosFixture), Options, SiteHost).Single(p => p.Slug == "pizza-salami-close-up");

        photo.Title.ShouldBe("pizza salami close up");
        photo.PageUrl.AbsoluteUri.ShouldBe("https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up");
        photo.ImageUrl.AbsoluteUri.ShouldBe(R2 + "/legacy/masters/pizza.jpg");
    }

    [Fact]
    public void Photos_OfAWrongRoot_AreNothing()
    {
        FoodiesFeedSitemapParser.ParsePhotos(Parse(IndexFixture), Options, SiteHost).ShouldBeEmpty();
    }

    [Fact]
    public void Photos_WithATrailingSlashOnThePage_KeepTheSlugWithoutIt()
    {
        const string xml = """
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">
              <url>
                <loc>https://www.foodiesfeed.com/free-food-photo/trailing-slash/</loc>
                <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/t.jpg</image:loc></image:image>
              </url>
            </urlset>
            """;

        FoodiesFeedSitemapParser.ParsePhotos(Parse(xml), Options, SiteHost).Select(p => p.Slug).ShouldBe(["trailing-slash"]);
    }

    [Fact]
    public void Photos_WithAQueryOnThePage_AreRebuiltWithoutIt()
    {
        const string xml = """
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">
              <url>
                <loc>https://www.foodiesfeed.com/free-food-photo/with-query?utm=1#frag</loc>
                <image:image><image:loc>https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/q.jpg</image:loc></image:image>
              </url>
            </urlset>
            """;

        var photo = FoodiesFeedSitemapParser.ParsePhotos(Parse(xml), Options, SiteHost).Single();

        photo.PageUrl.AbsoluteUri.ShouldBe("https://www.foodiesfeed.com/free-food-photo/with-query");
    }

    [Fact]
    public void Photos_WithoutAnImage_AreSkipped()
    {
        const string xml = """
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url><loc>https://www.foodiesfeed.com/free-food-photo/no-image</loc></url>
            </urlset>
            """;

        FoodiesFeedSitemapParser.ParsePhotos(Parse(xml), Options, SiteHost).ShouldBeEmpty();
    }

    [Fact]
    public void SitemapNamespaces_AreTheStandardOnes()
    {
        // Guards the fixtures themselves: a typo in a namespace would make every test above pass vacuously.
        Parse(PhotosFixture).Root!.Name.ShouldBe(XNamespace.Get(SitemapNs) + "urlset");
        Parse(PhotosFixture).Descendants(XNamespace.Get(ImageNs) + "loc").ShouldNotBeEmpty();
    }
}
