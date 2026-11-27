namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>The test authenticator against the RFC 6238 test vectors (secret "12345678901234567890", SHA-1, last 6 digits).</summary>
[Trait("DbGroup", "NonDb")]
public sealed class TotpTests
{
    private const string Rfc6238Secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void CodeAt_MatchesTheRfcVectors(long unixSeconds, string expected) =>
        Totp.CodeAt(Rfc6238Secret, DateTimeOffset.FromUnixTimeSeconds(unixSeconds)).ShouldBe(expected);

    [Fact]
    public void Key_MayBeLowerCaseAndGroupedLikeTheApiShowsIt() =>
        Totp.CodeAt("gezd gnbv gy3t qojq gezd gnbv gy3t qojq", DateTimeOffset.FromUnixTimeSeconds(59)).ShouldBe("287082");

    [Fact]
    public void WrongCode_IsNeverOneOfTheAcceptedCodes()
    {
        var wrong = Totp.WrongCode(Rfc6238Secret);

        Enumerable.Range(-2, 5).Select(offset => Totp.Code(Rfc6238Secret, offset)).ShouldNotContain(wrong);
    }
}
