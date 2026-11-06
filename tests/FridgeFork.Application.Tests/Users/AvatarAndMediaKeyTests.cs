using FridgeFork.Application.Users;

namespace FridgeFork.Application.Tests.Users;

/// <summary>The preset avatar whitelist and the media key format: the only gate between a URL and the image store.</summary>
public sealed class AvatarAndMediaKeyTests
{
    private const string Hex = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void ThereAreTwelvePresets_WithUniqueLowerCaseIds()
    {
        AvatarPresets.All.Count.ShouldBe(12);
        AvatarPresets.All.Distinct(StringComparer.Ordinal).Count().ShouldBe(12);
        AvatarPresets.All.ShouldAllBe(id => id == id.ToLowerInvariant() && id.All(c => char.IsAsciiLetterLower(c) || c == '-'));
        AvatarPresets.All.ShouldBe(
            ["tomato", "avocado", "carrot", "egg", "lemon", "mushroom", "pepper", "broccoli", "strawberry", "cheese", "croissant", "chef-hat"],
            ignoreOrder: true);
    }

    [Fact]
    public void EveryPreset_IsKnown() => AvatarPresets.All.ShouldAllBe(id => AvatarPresets.IsKnown(id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Tomato")]      // exact, case-sensitive
    [InlineData("TOMATO")]
    [InlineData("tomato ")]
    [InlineData("chef_hat")]
    [InlineData("pizza")]
    [InlineData("../tomato")]
    public void AnythingElse_IsNotKnown(string? id) => AvatarPresets.IsKnown(id).ShouldBeFalse();

    [Fact]
    public void ANewAvatarKey_IsValid_AndUnique()
    {
        var first = MediaKeys.NewAvatarKey("webp");
        var second = MediaKeys.NewAvatarKey("webp");

        MediaKeys.IsValid(first).ShouldBeTrue();
        first.ShouldStartWith("avatars/");
        first.ShouldNotBe(second);
        MediaKeys.PublicPath(first).ShouldBe("/api/v1/media/" + first);
        MediaKeys.ContentTypeOf(first).ShouldBe("image/webp");
    }

    [Fact]
    public void AWellFormedKey_IsValid() => MediaKeys.IsValid($"avatars/{Hex}.webp").ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("avatars/")]
    [InlineData("avatars/0123456789abcdef0123456789abcde.webp")]        // 31 hex
    [InlineData("avatars/0123456789abcdef0123456789abcdef0.webp")]      // 33 hex
    [InlineData("avatars/0123456789ABCDEF0123456789ABCDEF.webp")]       // upper-case hex
    [InlineData("Avatars/0123456789abcdef0123456789abcdef.webp")]       // folder case
    [InlineData("avatars/0123456789abcdef0123456789abcdef.WEBP")]       // extension case
    [InlineData("avatars/0123456789abcdef0123456789abcdef.png")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.webp.tmp")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.webp/")]
    [InlineData("/avatars/0123456789abcdef0123456789abcdef.webp")]
    [InlineData("../avatars/0123456789abcdef0123456789abcdef.webp")]
    [InlineData("avatars/../avatars/0123456789abcdef0123456789abcdef.webp")]
    [InlineData("avatars/..%2F0123456789abcdef0123456789abcdef.webp")]
    [InlineData("avatars\\0123456789abcdef0123456789abcdef.webp")]
    [InlineData("other/0123456789abcdef0123456789abcdef.webp")]
    [InlineData("avatars/../../appsettings.json")]
    [InlineData("..")]
    [InlineData("avatars/0123456789abcdef0123456789abcdeg.webp")]       // not hex
    public void ATraversalOrMalformedKey_IsNotValid(string? key) => MediaKeys.IsValid(key).ShouldBeFalse();

    // DEFECT (application-api): MediaKeys.KeyPattern ends in `$`, which also matches before a final "\n", so a key with a
    // trailing line feed is accepted. Use `\z`. Un-skip when fixed. Not exploitable today (the file system store finds no file).
    [Fact]
    public void AKeyWithATrailingNewline_IsNotValid() => MediaKeys.IsValid($"avatars/{Hex}.webp\n").ShouldBeFalse();

    [Fact]
    public void AnUnknownExtension_IsServedAsBinary() =>
        MediaKeys.ContentTypeOf($"avatars/{Hex}.png").ShouldBe("application/octet-stream");
}
