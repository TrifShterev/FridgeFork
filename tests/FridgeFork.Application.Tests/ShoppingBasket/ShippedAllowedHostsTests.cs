using System.Text.Json;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Tests.ShoppingBasket;

/// <summary>
/// The allowlist exactly as shipped: <c>ShoppingBasket:AllowedHostSuffixes</c> read from <c>src/FridgeFork.Api/appsettings.json</c>.
/// A unit test on purpose: the integration host runs in the Testing environment, whose <c>appsettings.Testing.json</c> replaces
/// the array (adding <c>e2e.test</c>), so only reading the shipped file proves what production will enforce. Pure and DB-free.
/// </summary>
public sealed class ShippedAllowedHostsTests
{
    private static readonly string[] ExpectedSuffixes = ["s-kaupat.fi", "k-ruoka.fi", "meiranova.fi", "valioaimo.fi", "ebag.bg"];

    private const string EbagTemplate = "https://ebag.bg/search/?products%5Bquery%5D={q}";

    private static ShoppingBasketOptions Shipped()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")) && !File.Exists(Path.Combine(dir.FullName, "FridgeFork.slnx")))
        {
            dir = dir.Parent;
        }

        dir.ShouldNotBeNull("repo root (FridgeFork.sln) not found above " + AppContext.BaseDirectory);
        var path = Path.Combine(dir.FullName, "src", "FridgeFork.Api", "appsettings.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var suffixes = json.RootElement.GetProperty("ShoppingBasket").GetProperty("AllowedHostSuffixes").EnumerateArray().Select(e => e.GetString()!).ToArray();
        return new ShoppingBasketOptions { AllowedHostSuffixes = suffixes };
    }

    private static RetailerWriteRequest Request(string home, string search, string code = "shop") =>
        new(code, "Shop", "FI", RetailerKind.Consumer, RetailerVisibility.Public, true, null, home, search, null, Language.Fi);

    private static RetailerRecord Ebag() =>
        new(Guid.NewGuid(), "ebag", "eBag", "BG", RetailerKind.Consumer, RetailerVisibility.Public, true, 0, "https://ebag.bg/", EbagTemplate, null,
            Language.Bg, RetailerCapabilities.SearchLink, DateTime.UtcNow, DateTime.UtcNow);

    [Fact]
    public void TheShippedList_IsExactlyThePhaseOneHosts() =>
        Shipped().HostSuffixes().ShouldBe(ExpectedSuffixes, ignoreOrder: true);

    [Fact]
    public void ValioAimo_Home_WithATemplateOnTheSameHost_IsAccepted()
    {
        var validator = new RetailerWriteRequestValidator(Shipped());

        var result = validator.Validate(Request("https://pikatukku.valioaimo.fi/en/", "https://pikatukku.valioaimo.fi/en/search?q={q}", "valio-aimo"));

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Errors.Select(e => e.ErrorMessage)));
    }

    [Fact]
    public void Ebag_Home_WithTheConfirmedSearchTemplate_IsAccepted()
    {
        var validator = new RetailerWriteRequestValidator(Shipped());

        var result = validator.Validate(Request("https://ebag.bg/", EbagTemplate, "ebag"));

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Errors.Select(e => e.ErrorMessage)));
    }

    [Theory]
    [InlineData("https://heinotukku.fi/", "https://heinotukku.fi/search?q={q}")]
    [InlineData("https://www.heinotukku.fi/", "https://www.heinotukku.fi/haku?q={q}")]
    [InlineData("https://evil-valioaimo.fi/", "https://evil-valioaimo.fi/s?q={q}")]
    [InlineData("https://ebag.bg.evil.com/", "https://ebag.bg.evil.com/s?q={q}")]
    [InlineData("https://shop.e2e.test/", "https://shop.e2e.test/search?q={q}")]
    public void AHostOutsideTheShippedList_IsRefused_OnTheHomeUrl(string home, string search)
    {
        var validator = new RetailerWriteRequestValidator(Shipped());

        var result = validator.Validate(Request(home, search));

        result.IsValid.ShouldBeFalse();
        result.Errors.Select(e => e.PropertyName.ToLowerInvariant()).ShouldContain("homeurl");
    }

    [Fact]
    public void Ebag_TwoWordCyrillicTerm_IsEncodedExactly()
    {
        var link = RetailerLinkBuilder.Search(Ebag(), "кисело мляко", Shipped().HostSuffixes());

        link.ShouldBe("https://ebag.bg/search/?products%5Bquery%5D=%D0%BA%D0%B8%D1%81%D0%B5%D0%BB%D0%BE%20%D0%BC%D0%BB%D1%8F%D0%BA%D0%BE");
    }
}
