using FridgeFork.Application.Admin.Recipes;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>The strong ETag of a translation row (<c>"base64url"</c> of the SQL Server rowversion).</summary>
public sealed class RowVersionTagTests
{
    private static readonly byte[] RowVersion = [0, 0, 0, 0, 0, 0, 0x0F, 0xA1];

    [Fact]
    public void Format_IsQuotedBase64Url_WithoutPadding()
    {
        var tag = RowVersionTag.Format(RowVersion);

        tag.ShouldStartWith("\"");
        tag.ShouldEndWith("\"");
        tag.ShouldNotContain("=");
        tag.ShouldNotContain("+");
        tag.ShouldNotContain("/");
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0xFB, 0xEF, 0x3E, 0x3F, 0x00, 0x7C })] // base64 would contain '+' and '/'
    [InlineData(new byte[] { 1, 2, 3 })]
    public void Format_ThenTryParse_RoundTrips(byte[] rowVersion)
    {
        RowVersionTag.TryParse(RowVersionTag.Format(rowVersion), out var parsed).ShouldBeTrue();

        parsed.ShouldBe(rowVersion);
    }

    [Fact]
    public void Format_UsesTheUrlSafeAlphabet_ForBytesThatNeedPlusAndSlash()
    {
        // 0xFB 0xEF 0xBE would be "++++" and 0xFF 0xFF 0xFF "////" in plain base64.
        RowVersionTag.Format([0xFB, 0xEF, 0xBE, 0xFF, 0xFF, 0xFF]).ShouldBe("\"----____\"");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\"")]
    [InlineData("\"\"")]                      // empty body
    [InlineData("AAAAAAAAD6E")]               // not quoted
    [InlineData("W/\"AAAAAAAAD6E\"")]         // weak validators are not accepted
    [InlineData("\"AAAAAAAAD6E")]             // unbalanced quote
    [InlineData("\"AAAA\"AAAA\"")]            // quote inside
    [InlineData("\"!!!not base64!!!\"")]
    [InlineData("*")]
    public void TryParse_RejectsAnythingButAQuotedBase64UrlValue(string? tag)
    {
        RowVersionTag.TryParse(tag, out var parsed).ShouldBeFalse();

        parsed.ShouldBeEmpty();
    }

    [Fact]
    public void TryParse_RejectsOverlongTags()
    {
        var tag = "\"" + new string('A', 65) + "\"";

        RowVersionTag.TryParse(tag, out _).ShouldBeFalse();
    }

    [Fact]
    public void TryParse_AcceptsSurroundingWhitespace()
    {
        RowVersionTag.TryParse("  " + RowVersionTag.Format(RowVersion) + " ", out var parsed).ShouldBeTrue();

        parsed.ShouldBe(RowVersion);
    }
}
