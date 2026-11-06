using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>Where an external (Google / Facebook) sign-in ends in the web app, and which <c>next</c> paths may be followed.</summary>
public sealed class ExternalSignInRedirectsTests
{
    private const string Base = "https://fridgefork.test";

    // ---- SafeNext: a local path only

    [Theory]
    [InlineData("/en/fridge")]
    [InlineData("/")]
    [InlineData("/bg/recipes/potatoes-eggs-cheese?servings=4")]
    [InlineData("/fi/account#security")]
    public void ALocalPath_IsKept(string next) => ExternalSignInRedirects.SafeNext(next).ShouldBe(next);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("en/fridge")]                    // not rooted
    [InlineData("//evil.example/x")]            // protocol-relative
    [InlineData("///evil.example")]
    [InlineData("https://evil.example/x")]
    [InlineData("http://evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/\\evil.example")]             // backslash is treated as a slash by browsers
    [InlineData("\\\\evil.example")]
    [InlineData("/en/fridge\r\nSet-Cookie: x=1")]
    [InlineData("/en/\tfridge")]
    [InlineData("/en/fridge\0")]
    public void AnythingElse_IsDropped(string? next) => ExternalSignInRedirects.SafeNext(next).ShouldBeNull();

    [Fact]
    public void TheLengthLimit_IsFiveHundredAndTwelve()
    {
        var atLimit = "/" + new string('a', ExternalSignInRedirects.MaxNextLength - 1);
        var over = atLimit + "a";

        ExternalSignInRedirects.SafeNext(atLimit).ShouldBe(atLimit);
        ExternalSignInRedirects.SafeNext(over).ShouldBeNull();
        ExternalSignInRedirects.MaxNextLength.ShouldBe(512);
    }

    // ---- For: one redirect per outcome

    [Fact]
    public void SignedIn_GoesToTheDonePage_WithTheEscapedNext()
    {
        var outcome = new ExternalSignInOutcome(ExternalSignInStatus.SignedIn);

        ExternalSignInRedirects.For(outcome, Base, Language.En, "/en/fridge?a=1&b=2").AbsoluteUri
            .ShouldBe($"{Base}/en/auth/external/done?next=%2Fen%2Ffridge%3Fa%3D1%26b%3D2");
        ExternalSignInRedirects.For(outcome, Base, Language.Fi, null).AbsoluteUri.ShouldBe($"{Base}/fi/auth/external/done");
    }

    [Fact]
    public void AnUnsafeNext_IsLeftOutOfTheRedirect() =>
        ExternalSignInRedirects.For(new ExternalSignInOutcome(ExternalSignInStatus.SignedIn), Base, Language.Bg, "https://evil.example")
            .AbsoluteUri.ShouldBe($"{Base}/bg/auth/external/done");

    [Fact]
    public void TwoFactorRequired_GoesToLogin_WithTheChallenge_AndTheNext()
    {
        var outcome = new ExternalSignInOutcome(ExternalSignInStatus.TwoFactorRequired, ChallengeToken: "a+b/c=");

        ExternalSignInRedirects.For(outcome, Base, Language.En, null).AbsoluteUri
            .ShouldBe($"{Base}/en/login?challenge=a%2Bb%2Fc%3D");
        ExternalSignInRedirects.For(outcome, Base, Language.En, "/en/fridge").AbsoluteUri
            .ShouldBe($"{Base}/en/login?challenge=a%2Bb%2Fc%3D&next=%2Fen%2Ffridge");
    }

    [Fact]
    public void ANewUser_GoesToSignUp_WithTheTicket()
    {
        var outcome = new ExternalSignInOutcome(ExternalSignInStatus.NewUser, Ticket: "tick+et/1");

        ExternalSignInRedirects.For(outcome, Base, Language.Bg, "/bg/fridge").AbsoluteUri
            .ShouldBe($"{Base}/bg/signup?ext=tick%2Bet%2F1");
    }

    [Theory]
    [InlineData(ExternalSignInStatus.EmailExists, "external-email-exists")]
    [InlineData(ExternalSignInStatus.Refused, "external-refused")]
    [InlineData(ExternalSignInStatus.EmailMissing, "external-email-missing")]
    [InlineData(ExternalSignInStatus.LockedOut, "locked-out")]
    [InlineData(ExternalSignInStatus.Failed, "external-failed")]
    public void EveryRefusal_GoesToLogin_WithItsErrorCode(ExternalSignInStatus status, string error) =>
        ExternalSignInRedirects.For(new ExternalSignInOutcome(status), Base, Language.Fi, "/fi/fridge").AbsoluteUri
            .ShouldBe($"{Base}/fi/login?error={error}");

    [Fact]
    public void ATrailingSlashOnTheBaseUrl_IsIgnored() =>
        ExternalSignInRedirects.For(new ExternalSignInOutcome(ExternalSignInStatus.Failed), Base + "/", Language.En, null).AbsoluteUri
            .ShouldBe($"{Base}/en/login?error=external-failed");

    [Fact]
    public void NoOutcome_CarriesATokenInTheUrl_ExceptTheChallengeAndTheTicket()
    {
        var session = new ExternalSignInOutcome(ExternalSignInStatus.SignedIn, Cookie: null);

        ExternalSignInRedirects.For(session, Base, Language.En, null).Query.ShouldBeEmpty();
    }

    [Fact]
    public void TheOutcome_NeverPrintsItsTokens()
    {
        var outcome = new ExternalSignInOutcome(ExternalSignInStatus.NewUser, Ticket: "secret-ticket", ChallengeToken: "secret-challenge");

        outcome.ToString().ShouldNotContain("secret");
    }

    [Theory]
    [InlineData("google", "en", true)]
    [InlineData("facebook", null, true)]
    [InlineData("GOOGLE", "bg", true)]
    [InlineData("twitter", "en", false)]
    [InlineData("google", "de", false)]
    [InlineData("", "en", false)]
    public void TheStartQuery_NeedsAKnownProviderAndLanguage(string provider, string? lang, bool valid) =>
        new ExternalStartQueryValidator().Validate(new ExternalStartQuery(provider, lang, "/en/fridge")).IsValid.ShouldBe(valid);
}
