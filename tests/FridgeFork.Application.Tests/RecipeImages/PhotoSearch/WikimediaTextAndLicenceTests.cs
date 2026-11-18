using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.PhotoSearch;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The pure helpers of the Wikimedia Commons source: the licence filter, the plain text of the HTML fields, the photo title
/// and the credit. No network, no clock.
/// </summary>
public sealed class WikimediaTextAndLicenceTests
{
    [Theory]
    [InlineData("cc0", "CC0")]
    [InlineData("CC0", "CC0")]
    [InlineData("pd", "Public domain")]
    [InlineData("PD-old", "Public domain")]
    [InlineData("Public domain", "Public domain")]
    [InlineData("cc-by-4.0", "CC BY 4.0")]
    [InlineData("cc-by-sa-3.0-de", null)]
    [InlineData("CC BY 2.0", null)]
    [InlineData("CC BY-SA 4.0", "CC BY-SA 4.0")]
    [InlineData("cc-by-sa-3.0-migrated", "CC BY-SA 3.0")]
    [InlineData("cc-by-sa-4.0", null)]
    public void ALicenceThatAllowsCommercialUse_IsKept(string? license, string? shortName)
    {
        WikimediaPhotoSource.IsAllowedLicence(license, shortName).ShouldBeTrue();
    }

    [Theory]
    [InlineData("cc-by-nc-4.0", "CC BY-NC 4.0")]
    [InlineData("cc-by-nd-4.0", "CC BY-ND 4.0")]
    [InlineData("cc-by-nc-sa-4.0", "CC BY-NC-SA 4.0")]
    [InlineData("cc-by-sa-4.0", "CC BY-NC 4.0")]
    [InlineData("GFDL", "GFDL")]
    [InlineData("GFDL", "GFDL plus CC BY-SA 3.0")]
    [InlineData("Attribution", "Attribution")]
    [InlineData("unknown text", "unknown")]
    [InlineData("cc-by-sa-4.0", "Copyrighted")]
    public void ALicenceThatIsNotFreeForCommercialUse_IsDropped(string license, string shortName)
    {
        WikimediaPhotoSource.IsAllowedLicence(license, shortName).ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("   ", null)]
    [InlineData(null, "  ")]
    public void ALicenceWithBothFieldsMissingOrBlank_IsDropped(string? license, string? shortName)
    {
        WikimediaPhotoSource.IsAllowedLicence(license, shortName).ShouldBeFalse();
    }

    [Fact]
    public void TheCommonsCc0Pair_IsKept()
    {
        // Commons CC0 files carry the License code "cc0" and the short name "CC0" (checked against live Commons data).
        WikimediaPhotoSource.IsAllowedLicence("cc0", "CC0").ShouldBeTrue();
    }

    [Fact]
    public void PlainText_StripsTags()
    {
        WikimediaPhotoSource.PlainText("<b>Hello</b> <i>world</i>").ShouldBe("Hello world");
    }

    [Fact]
    public void PlainText_DropsTheContentOfScriptAndStyleElements()
    {
        WikimediaPhotoSource.PlainText("before<script>alert('x')</script>after").ShouldBe("before after");
        WikimediaPhotoSource.PlainText("a<style>p { color: red }</style>b").ShouldBe("a b");
    }

    [Fact]
    public void PlainText_DecodesEntities()
    {
        WikimediaPhotoSource.PlainText("Tom &amp; Jerry &eacute; &#39;x&#39;").ShouldBe("Tom & Jerry é 'x'");
    }

    [Fact]
    public void AnEscapedTag_NeverComesBackAsMarkup()
    {
        var text = WikimediaPhotoSource.PlainText("&lt;b&gt;bold&lt;/b&gt; &lt;script&gt;x&lt;/script&gt; &lt;img src=x&gt;");

        text.ShouldNotContain("<");
        text.ShouldNotContain(">");
        text.ShouldContain("bold");
    }

    [Fact]
    public void AnUnclosedTag_DropsTheRestOfTheText()
    {
        WikimediaPhotoSource.PlainText("Keep this <b never closed and this").ShouldBe("Keep this");
    }

    [Fact]
    public void PlainText_CollapsesWhiteSpace()
    {
        WikimediaPhotoSource.PlainText("  a \r\n\t  b c  ").ShouldBe("a b c");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PlainText_OfBlankInput_IsEmpty(string? html)
    {
        WikimediaPhotoSource.PlainText(html).ShouldBeEmpty();
    }

    [Fact]
    public void TitleOf_RemovesTheFilePrefixAndExtension_AndMakesUnderscoresSpaces()
    {
        WikimediaPhotoSource.TitleOf("File:Spaghetti_alla_carbonara.jpg", null).ShouldBe("Spaghetti alla carbonara");
    }

    [Fact]
    public void TitleOf_AppendsThePlainTextOfTheDescription()
    {
        WikimediaPhotoSource.TitleOf("File:Spaghetti_alla_carbonara.jpg", "<p>Pasta with <b>egg</b> and guanciale</p>")
            .ShouldBe("Spaghetti alla carbonara Pasta with egg and guanciale");
    }

    [Fact]
    public void TitleOf_IsCutAt200Characters_KeepingWholeWordsOnly()
    {
        var description = string.Join(' ', Enumerable.Range(1, 80).Select(i => "tag" + i));

        var title = WikimediaPhotoSource.TitleOf(null, description);

        title.Length.ShouldBeLessThanOrEqualTo(200);
        title.Length.ShouldBeGreaterThan(150);
        title.ShouldNotEndWith(" ");
        var words = title.Split(' ');
        words.ShouldBe(Enumerable.Range(1, words.Length).Select(i => "tag" + i));
        (title + " tag" + (words.Length + 1)).Length.ShouldBeGreaterThan(200, "the next word does not fit, so it is not partly kept");
    }

    [Fact]
    public void TitleOf_WithOneWordLongerThan200_IsEmpty_NotACutWord()
    {
        WikimediaPhotoSource.TitleOf(null, new string('x', 250)).ShouldBeEmpty();
    }

    [Fact]
    public void TitleOf_OfNothing_IsEmpty()
    {
        WikimediaPhotoSource.TitleOf(null, null).ShouldBeEmpty();
        WikimediaPhotoSource.TitleOf("", "").ShouldBeEmpty();
    }

    [Fact]
    public void AttributionOf_IsAtMostFiftyCharacters_ShorteningTheArtistFirst()
    {
        var credit = WikimediaPhotoSource.AttributionOf(new string('j', 120), "CC BY-SA 4.0");

        credit.Length.ShouldBeLessThanOrEqualTo(StockPhotoAttribution.MaxLength);
        credit.ShouldEndWith(" / Wikimedia (CC BY-SA 4.0)");
        credit.ShouldStartWith("jjjj");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void AttributionOf_WithoutAnArtist_IsWikimediaAndTheLicence(string? artist)
    {
        WikimediaPhotoSource.AttributionOf(artist, "CC0").ShouldBe("Wikimedia (CC0)");
    }

    [Fact]
    public void AttributionOf_AnArtistLinkInHtml_BecomesPlainText()
    {
        WikimediaPhotoSource.AttributionOf("<a href=\"https://commons.wikimedia.org/wiki/User:Jane\">Jane Doe</a>", "CC BY 2.0")
            .ShouldBe("Jane Doe / Wikimedia (CC BY 2.0)");
    }
}
