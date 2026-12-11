using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Tests.ShoppingBasket;

/// <summary>The URL rules and the link builder of the Smart Shopping Basket (plan §6, "Template validation"). Pure.</summary>
public sealed class RetailerUrlTests
{
    private static readonly IReadOnlyList<string> AnyHost = [];

    private static RetailerRecord Retailer(string home = "https://shop.e2e.test", string search = "https://shop.e2e.test/search?q={q}") =>
        new(Guid.NewGuid(), "shop", "Shop", "FI", RetailerKind.Consumer, RetailerVisibility.Public, true, 0, home, search, null, Language.Fi,
            RetailerCapabilities.SearchLink, DateTime.UtcNow, DateTime.UtcNow);

    // ---------------------------------------------------------------- TryParseHome

    [Theory]
    [InlineData("https://shop.e2e.test")]
    [InlineData("https://shop.e2e.test/")]
    [InlineData("https://shop.e2e.test:8443/fi")]
    [InlineData("HTTPS://Shop.E2E.test/")]
    public void Home_ValidHttpsUrls_Parse(string url) => RetailerUrlRules.TryParseHome(url, out var home).ShouldBeTrue(url + " " + home);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://shop.e2e.test")]
    [InlineData("ftp://shop.e2e.test")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//shop.e2e.test")]
    [InlineData("shop.e2e.test")]
    [InlineData("https://user:pw@shop.e2e.test")]
    [InlineData("https://user@shop.e2e.test")]
    [InlineData("https://shop.e2e.test/#top")]
    [InlineData("https://shop.e2e.test/{q}")]
    [InlineData("https://shop.e2e.test/a b")]
    public void Home_Invalid_IsRefused(string? url) => RetailerUrlRules.TryParseHome(url, out _).ShouldBeFalse();

    [Fact]
    public void Home_LongerThanThreeHundred_IsRefused()
    {
        var ok = "https://shop.e2e.test/" + new string('a', RetailerUrlRules.MaxUrlLength - "https://shop.e2e.test/".Length);
        RetailerUrlRules.TryParseHome(ok, out _).ShouldBeTrue();
        RetailerUrlRules.TryParseHome(ok + "a", out _).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- IsHostAllowed

    [Theory]
    [InlineData("s-kaupat.fi", "s-kaupat.fi", true)]
    [InlineData("www.s-kaupat.fi", "s-kaupat.fi", true)]
    [InlineData("WWW.S-Kaupat.FI", "s-kaupat.fi", true)]
    [InlineData("a.b.s-kaupat.fi", "s-kaupat.fi", true)]
    [InlineData("evil-s-kaupat.fi", "s-kaupat.fi", false)]
    [InlineData("s-kaupat.fi.evil.com", "s-kaupat.fi", false)]
    [InlineData("kaupat.fi", "s-kaupat.fi", false)]
    [InlineData("xs-kaupat.fi", "s-kaupat.fi", false)]
    public void Host_AllowlistMatchesExactOrSubdomainOnly(string host, string suffix, bool expected) =>
        RetailerUrlRules.IsHostAllowed(host, [suffix]).ShouldBe(expected);

    [Fact]
    public void Host_EmptyAllowlist_AllowsAnyHost() => RetailerUrlRules.IsHostAllowed("whatever.example", AnyHost).ShouldBeTrue();

    [Fact]
    public void Host_AnyOfSeveralSuffixes_Passes() =>
        RetailerUrlRules.IsHostAllowed("www.k-ruoka.fi", ["s-kaupat.fi", "k-ruoka.fi"]).ShouldBeTrue();

    [Fact]
    public void Options_HostSuffixes_AreNormalised()
    {
        var options = new ShoppingBasketOptions { AllowedHostSuffixes = [" .S-Kaupat.fi ; k-ruoka.fi,", "", "K-RUOKA.fi", ";"] };

        options.HostSuffixes().ShouldBe(["s-kaupat.fi", "k-ruoka.fi"]);
    }

    [Fact]
    public void Options_Defaults_AreEnabledAndAnyHost()
    {
        var options = new ShoppingBasketOptions();

        options.Enabled.ShouldBeTrue();
        options.HostSuffixes().ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- IsValidTemplate

    private static bool Valid(string? template, string home = "https://shop.e2e.test") =>
        RetailerUrlRules.TryParseHome(home, out var uri) && RetailerUrlRules.IsValidTemplate(template, uri!);

    [Theory]
    [InlineData("https://shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test/search?a=1&q={q}")]
    [InlineData("https://shop.e2e.test/hae/{q}")]
    [InlineData("https://shop.e2e.test/hae/{q}?x=1")]
    [InlineData("https://SHOP.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test/search?q=a/b/{q}")]
    public void Template_ValidPlaceholderPositions_Pass(string template) => Valid(template).ShouldBeTrue(template);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://shop.e2e.test/search")]
    [InlineData("https://shop.e2e.test/search?q={q}&r={q}")]
    [InlineData("https://shop.e2e.test/{q}/x")]
    [InlineData("https://shop.e2e.test/search?q={q}#frag")]
    [InlineData("https://shop.e2e.test/search?q={x}")]
    [InlineData("https://shop.e2e.test/search?q={q}{")]
    [InlineData("https://shop.e2e.test/search?q={q}}")]
    [InlineData("https://shop.e2e.test/search?q=a b{q}")]
    [InlineData("https://{q}/search")]
    [InlineData("https://shop.e2e.test{q}")]
    [InlineData("http://shop.e2e.test/search?q={q}")]
    [InlineData("https://user:pw@shop.e2e.test/search?q={q}")]
    [InlineData("https://other.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test:8443/search?q={q}")]
    [InlineData("https://shop.e2e.test.evil.com/search?q={q}")]
    public void Template_Invalid_IsRefused(string? template) => Valid(template).ShouldBeFalse(template);

    [Fact]
    public void Template_HomeWithPort_NeedsTheSamePort()
    {
        Valid("https://shop.e2e.test:8443/s?q={q}", "https://shop.e2e.test:8443").ShouldBeTrue();
        Valid("https://shop.e2e.test/s?q={q}", "https://shop.e2e.test:8443").ShouldBeFalse();
    }

    [Fact]
    public void Template_LongerThanThreeHundred_IsRefused()
    {
        var prefix = "https://shop.e2e.test/s?q={q}&x=";
        Valid(prefix + new string('a', RetailerUrlRules.MaxUrlLength - prefix.Length)).ShouldBeTrue();
        Valid(prefix + new string('a', RetailerUrlRules.MaxUrlLength - prefix.Length + 1)).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- RetailerLinkBuilder

    [Theory]
    [InlineData("maito", "https://shop.e2e.test/search?q=maito")]
    [InlineData("  maito  ", "https://shop.e2e.test/search?q=maito")]
    [InlineData("täysmaito", "https://shop.e2e.test/search?q=t%C3%A4ysmaito")]
    [InlineData("ö", "https://shop.e2e.test/search?q=%C3%B6")]
    [InlineData("salt & pepper", "https://shop.e2e.test/search?q=salt%20%26%20pepper")]
    [InlineData("a#b", "https://shop.e2e.test/search?q=a%23b")]
    [InlineData("a/b?c=d", "https://shop.e2e.test/search?q=a%2Fb%3Fc%3Dd")]
    [InlineData("100%", "https://shop.e2e.test/search?q=100%25")]
    [InlineData("a+b", "https://shop.e2e.test/search?q=a%2Bb")]
    public void Search_EscapesTheTerm(string term, string expected) =>
        RetailerLinkBuilder.Search(Retailer(), term, AnyHost).ShouldBe(expected);

    [Fact]
    public void Search_TermCannotChangeTheHost()
    {
        var link = RetailerLinkBuilder.Search(Retailer(), "@evil.com/\\.evil.com", AnyHost).ShouldNotBeNull();

        new Uri(link).Host.ShouldBe("shop.e2e.test");
        link.ShouldNotContain("@");
        link.ShouldStartWith("https://shop.e2e.test/search?q=");
    }

    [Fact]
    public void Search_PlaceholderInThePath_IsFilled() =>
        RetailerLinkBuilder.Search(Retailer(search: "https://shop.e2e.test/hae/{q}"), "kana muna", AnyHost)
            .ShouldBe("https://shop.e2e.test/hae/kana%20muna");

    [Fact]
    public void Search_KeepsThePortOfTheHome() =>
        RetailerLinkBuilder.Search(Retailer("https://shop.e2e.test:8443/", "https://shop.e2e.test:8443/s?q={q}"), "x", AnyHost)
            .ShouldBe("https://shop.e2e.test:8443/s?q=x");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Search_EmptyTerm_IsNull(string term) => RetailerLinkBuilder.Search(Retailer(), term, AnyHost).ShouldBeNull();

    [Theory]
    [InlineData("http://shop.e2e.test", "http://shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test", "https://elsewhere.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test", "https://shop.e2e.test/search")]
    [InlineData("https://shop.e2e.test", "https://shop.e2e.test/search?q={q}&z={q}")]
    [InlineData("https://shop.e2e.test", "https://shop.e2e.test/search?q={q}#x")]
    [InlineData("https://shop.e2e.test", "https://u:p@shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test/#x", "https://shop.e2e.test/search?q={q}")]
    [InlineData("not a url", "https://shop.e2e.test/search?q={q}")]
    public void Search_BadStoredUrls_DropTheLink(string home, string template) =>
        RetailerLinkBuilder.Search(Retailer(home, template), "milk", AnyHost).ShouldBeNull();

    [Fact]
    public void Search_HostOutsideTheAllowlist_DropsTheLink()
    {
        RetailerLinkBuilder.Search(Retailer(), "milk", ["e2e.test"]).ShouldNotBeNull();
        RetailerLinkBuilder.Search(Retailer(), "milk", ["s-kaupat.fi"]).ShouldBeNull();
        RetailerLinkBuilder.Search(Retailer("https://evil-e2e.test", "https://evil-e2e.test/s?q={q}"), "milk", ["e2e.test"]).ShouldBeNull();
    }

    [Fact]
    public void Build_UsesTheGivenTemplate() =>
        RetailerLinkBuilder.Build("https://shop.e2e.test", "https://shop.e2e.test/p/{q}", "123", AnyHost).ShouldBe("https://shop.e2e.test/p/123");

    // ---------------------------------------------------------------- SearchTemplate

    [Fact]
    public void SearchTemplate_ValidRetailer_ReturnsTheRawTemplate() =>
        RetailerLinkBuilder.SearchTemplate(Retailer(), AnyHost).ShouldBe("https://shop.e2e.test/search?q={q}");

    [Fact]
    public void SearchTemplate_ValidRetailer_InsideTheAllowlist_ReturnsTheRawTemplate() =>
        RetailerLinkBuilder.SearchTemplate(Retailer(), ["e2e.test"]).ShouldBe("https://shop.e2e.test/search?q={q}");

    [Theory]
    [InlineData("http://shop.e2e.test", "http://shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test", "https://elsewhere.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test", "https://shop.e2e.test/search")]
    [InlineData("https://shop.e2e.test", "https://shop.e2e.test/search?q={q}&z={q}")]
    [InlineData("https://shop.e2e.test", "https://shop.e2e.test/search?q={q}#x")]
    [InlineData("https://shop.e2e.test", "https://u:p@shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test/#x", "https://shop.e2e.test/search?q={q}")]
    [InlineData("not a url", "https://shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test", "")]
    public void SearchTemplate_BadStoredUrls_IsNull(string home, string template) =>
        RetailerLinkBuilder.SearchTemplate(Retailer(home, template), AnyHost).ShouldBeNull();

    [Fact]
    public void SearchTemplate_NullTemplate_IsNull() =>
        RetailerLinkBuilder.SearchTemplate(Retailer(search: null!), AnyHost).ShouldBeNull();

    [Fact]
    public void SearchTemplate_HostOutsideTheAllowlist_IsNull()
    {
        RetailerLinkBuilder.SearchTemplate(Retailer(), ["s-kaupat.fi"]).ShouldBeNull();
        RetailerLinkBuilder.SearchTemplate(Retailer("https://evil-e2e.test", "https://evil-e2e.test/s?q={q}"), ["e2e.test"]).ShouldBeNull();
    }

    public static TheoryData<string, string, string[]> TemplateCases => new()
    {
        { "https://shop.e2e.test", "https://shop.e2e.test/search?q={q}", [] },
        { "https://shop.e2e.test", "https://shop.e2e.test/hae/{q}", [] },
        { "https://shop.e2e.test", "https://shop.e2e.test/search?q={q}", ["e2e.test"] },
        { "https://shop.e2e.test", "https://shop.e2e.test/search?q={q}", ["s-kaupat.fi"] },
        { "http://shop.e2e.test", "http://shop.e2e.test/search?q={q}", [] },
        { "https://shop.e2e.test", "https://elsewhere.e2e.test/search?q={q}", [] },
        { "https://shop.e2e.test", "https://shop.e2e.test/search", [] },
    };

    [Theory]
    [MemberData(nameof(TemplateCases))]
    public void SearchTemplate_IsNullExactlyWhenSearchIsNull_AndOtherwiseFillsToTheSameLink(string home, string template, string[] allow)
    {
        var retailer = Retailer(home, template);
        string[] terms = ["milk", "kisel mlyako", "salt & pepper", "a/b", "кисело мляко", "täysmaito öljy", "wow!'()*"];

        var tpl = RetailerLinkBuilder.SearchTemplate(retailer, allow);

        (tpl is null).ShouldBe(RetailerLinkBuilder.Search(retailer, "milk", allow) is null);
        foreach (var term in terms)
        {
            var link = RetailerLinkBuilder.Search(retailer, term, allow);
            if (tpl is null)
            {
                link.ShouldBeNull();
            }
            else
            {
                tpl.Replace("{q}", Uri.EscapeDataString(term), StringComparison.Ordinal).ShouldBe(link);
            }
        }
    }

    [Fact]
    public void Build_NullTemplate_IsNull() => RetailerLinkBuilder.Build("https://shop.e2e.test", null, "123", AnyHost).ShouldBeNull();
}
