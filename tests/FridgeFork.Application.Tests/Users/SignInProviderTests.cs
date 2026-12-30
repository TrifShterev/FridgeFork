using System.Security.Cryptography;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth.External;
using Microsoft.AspNetCore.DataProtection;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The pure parts of sign-in with Google, Facebook and Apple: which providers the configuration switches on and in what
/// order, the check of Apple's key, the sign-up and connect tickets, the redirects of a connect round-trip and the
/// validators of connect and disconnect.
/// </summary>
public sealed class SignInProviderTests
{
    private const string Base = "https://fridgefork.test";

    private sealed class MovableClock : TimeProvider
    {
        // Starts at the real time: Data Protection checks a token's expiry against the real clock too.
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static string P256Pem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKeyPem();
    }

    private static AppleProviderOptions Apple(string? key) =>
        new() { ClientId = "com.fridgefork.web", TeamId = "TEAM123456", KeyId = "KEY1234567", PrivateKey = key };

    private static ExternalProviderOptions Keys() => new() { ClientId = "id", ClientSecret = "secret" };

    private static IDataProtectionProvider Protection() => DataProtectionProvider.Create("fridgefork-tests-" + Guid.NewGuid().ToString("N"));

    // ---------------------------------------------------------------- which providers are on

    [Fact]
    public void TheOrder_IsGoogleFacebookApple()
    {
        var all = new ExternalAuthOptions { Google = Keys(), Facebook = Keys(), Apple = Apple(P256Pem()) };

        all.Enabled().ShouldBe([ExternalProvider.Google, ExternalProvider.Facebook, ExternalProvider.Apple]);
        new ExternalAuthOptions { Fake = true }.Enabled().ShouldBe([ExternalProvider.Google, ExternalProvider.Facebook, ExternalProvider.Apple]);
        new ExternalAuthOptions { Apple = Apple(P256Pem()), Google = Keys() }.Enabled().ShouldBe([ExternalProvider.Google, ExternalProvider.Apple]);
        Enum.GetValues<ExternalProvider>().Select(p => p.RouteName()).ShouldBe(["google", "facebook", "apple"]);
    }

    [Theory]
    [InlineData("ClientId")]
    [InlineData("TeamId")]
    [InlineData("KeyId")]
    [InlineData("PrivateKey")]
    public void Apple_WithOneValueMissing_IsOff(string missing)
    {
        foreach (var blank in new[] { null, "", "   " })
        {
            var apple = Apple(P256Pem());
            typeof(AppleProviderOptions).GetProperty(missing)!.SetValue(apple, blank);

            apple.IsConfigured.ShouldBeFalse($"{missing} is '{blank}'");
            new ExternalAuthOptions { Apple = apple }.Enabled().ShouldBeEmpty();
        }
    }

    // ---------------------------------------------------------------- Apple's key

    [Fact]
    public void AP256PrivateKey_HasNoProblem_AlsoWithBackslashNInsteadOfLineBreaks()
    {
        var pem = P256Pem();

        Apple(pem).FindKeyProblem().ShouldBeNull();
        Apple(pem.ReplaceLineEndings("\\n")).FindKeyProblem().ShouldBeNull("environment variables often carry \\n");
        Apple(pem.ReplaceLineEndings("\\r\\n")).FindKeyProblem().ShouldBeNull();
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("truncated")]
    [InlineData("public")]
    [InlineData("p384")]
    [InlineData("rsa")]
    public void AnUnusableKey_IsNamed_AndTheMessageNeverHoldsIt(string kind)
    {
        var key = kind switch
        {
            "garbage" => "not-a-key-SECRETMARKER",
            "truncated" => P256Pem()[..80],
            "public" => Export(k => k.ExportSubjectPublicKeyInfoPem(), ECCurve.NamedCurves.nistP256),
            "p384" => Export(k => k.ExportPkcs8PrivateKeyPem(), ECCurve.NamedCurves.nistP384),
            _ => RsaPem(),
        };

        var problem = Apple(key).FindKeyProblem();

        problem.ShouldNotBeNull();
        problem.ShouldContain("Auth:External:Apple:PrivateKey");
        foreach (var line in key.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 16 && !l.StartsWith("-----", StringComparison.Ordinal)))
        {
            problem.ShouldNotContain(line);
        }

        problem.ShouldNotContain("SECRETMARKER");
        Apple(key).ToString().ShouldNotContain("PRIVATE KEY");

        static string Export(Func<ECDsa, string> export, ECCurve curve)
        {
            using var ec = ECDsa.Create(curve);
            return export(ec);
        }

        static string RsaPem()
        {
            using var rsa = RSA.Create(2048);
            return rsa.ExportPkcs8PrivateKeyPem();
        }
    }

    // ---------------------------------------------------------------- the tickets

    [Fact]
    public void TheSignUpTicket_CarriesApplesRefreshToken_Encrypted()
    {
        var tickets = new DataProtectionExternalSignUpTickets(Protection(), new MovableClock());
        var identity = new ExternalIdentity(ExternalProvider.Apple, "001.abc", "a@privaterelay.appleid.com", "An Apple", "r-refresh-SECRETMARKER");

        var ticket = tickets.Issue(identity);

        tickets.Read(ticket).ShouldBe(identity);
        ticket.ShouldNotContain("SECRETMARKER");
        ticket.ShouldNotContain("privaterelay");
        identity.ToString().ShouldNotContain("SECRETMARKER");
    }

    [Fact]
    public void TheSignUpTicket_WithTheLongestRefreshToken_StillRoundTrips()
    {
        var tickets = new DataProtectionExternalSignUpTickets(Protection(), new MovableClock());
        var identity = new ExternalIdentity(ExternalProvider.Apple, "001.abc", "a@example.test", null, new string('r', ExternalIdentity.MaxRefreshTokenLength));

        tickets.Read(tickets.Issue(identity)).ShouldBe(identity);
    }

    [Fact]
    public void TheConnectTicket_WorksForFiveMinutes_AndIsNotASignUpTicket()
    {
        var clock = new MovableClock();
        var protection = Protection();
        var links = new DataProtectionExternalLinkTickets(protection, clock);
        var signUps = new DataProtectionExternalSignUpTickets(protection, clock);
        var ticket = new ExternalLinkTicket(Guid.NewGuid(), Guid.NewGuid(), ExternalProvider.Facebook);

        var value = links.Issue(ticket);

        links.Lifetime.ShouldBe(TimeSpan.FromMinutes(5));
        links.Read(value).ShouldBe(ticket);
        value.ShouldNotContain(ticket.UserId.ToString("N"));
        links.Read(null).ShouldBeNull();
        links.Read("nonsense").ShouldBeNull();
        links.Read(value[..^4] + (value.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA")).ShouldBeNull();
        links.Read(signUps.Issue(new ExternalIdentity(ExternalProvider.Facebook, "k", "a@example.test", null))).ShouldBeNull();
        signUps.Read(value).ShouldBeNull();
        clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        links.Read(value).ShouldBe(ticket);
        clock.Advance(TimeSpan.FromSeconds(2));
        links.Read(value).ShouldBeNull();
    }

    // ---------------------------------------------------------------- the end of a connect round-trip

    [Theory]
    [InlineData(LoginLinkStatus.Linked, ExternalProvider.Google, "linked=google")]
    [InlineData(LoginLinkStatus.Linked, ExternalProvider.Apple, "linked=apple")]
    [InlineData(LoginLinkStatus.LoginTaken, ExternalProvider.Google, "linkError=external-login-taken")]
    [InlineData(LoginLinkStatus.ProviderLinked, ExternalProvider.Google, "linkError=external-provider-linked")]
    [InlineData(LoginLinkStatus.Refused, ExternalProvider.Google, "linkError=external-refused")]
    [InlineData(LoginLinkStatus.Failed, ExternalProvider.Google, "linkError=external-failed")]
    [InlineData(LoginLinkStatus.Linked, null, "linkError=external-failed")]
    public void TheConnectRoundTrip_EndsOnTheSecurityTab(LoginLinkStatus status, ExternalProvider? provider, string query)
    {
        LoginLinkRedirects.For(status, provider, Base + "/", Language.Fi).AbsoluteUri
            .ShouldBe($"{Base}/fi/account?tab=security&{query}");
    }

    [Theory]
    [InlineData(Language.Bg, "bg")]
    [InlineData(Language.En, "en")]
    [InlineData(Language.Fi, "fi")]
    public void TheConnectRedirect_UsesTheLanguageOfTheRoundTrip(Language language, string prefix) =>
        LoginLinkRedirects.For(LoginLinkStatus.Failed, null, Base, language).AbsolutePath.ShouldBe($"/{prefix}/account");

    // ---------------------------------------------------------------- validators

    [Theory]
    [InlineData("google", null, Language.En, null)]
    [InlineData("facebook", "p", Language.Bg, null)]
    [InlineData("apple", "p", Language.Fi, null)]
    [InlineData("twitter", "p", Language.En, "Provider")]
    [InlineData("", "p", Language.En, "Provider")]
    [InlineData("google", "p", null, "Lang")]
    [InlineData("google", "p", (Language)99, "Lang")]
    [InlineData("google", "LONG", Language.En, "Password")]
    public void TheLinkValidator(string provider, string? password, Language? lang, string? invalid)
    {
        var command = new LinkLoginCommand(provider, password == "LONG" ? new string('x', 2000) : password, lang);

        var errors = new LinkLoginCommandValidator().Validate(command).Errors.Select(e => e.PropertyName).Distinct().ToArray();

        errors.ShouldBe(invalid is null ? [] : [invalid]);
    }

    [Theory]
    [InlineData("google", null, null)]
    [InlineData("apple", "p", null)]
    [InlineData("github", null, "Provider")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaa", null, "Provider")]
    [InlineData("google", "LONG", "Password")]
    public void TheUnlinkValidator(string provider, string? password, string? invalid)
    {
        var command = new UnlinkLoginCommand(provider, password == "LONG" ? new string('x', 2000) : password);

        var errors = new UnlinkLoginCommandValidator().Validate(command).Errors.Select(e => e.PropertyName).Distinct().ToArray();

        errors.ShouldBe(invalid is null ? [] : [invalid]);
    }

    [Fact]
    public void ThePasswords_NeverAppearInToString()
    {
        new LinkLoginRequest("Secret-1!", Language.En).ToString().ShouldNotContain("Secret");
        new LinkLoginCommand("google", "Secret-1!", Language.En).ToString().ShouldNotContain("Secret");
        new UnlinkLoginRequest("Secret-1!").ToString().ShouldNotContain("Secret");
        new UnlinkLoginCommand("google", "Secret-1!").ToString().ShouldNotContain("Secret");
        new ExternalRefreshToken(Guid.NewGuid(), ExternalProvider.Apple, "Secret").ToString().ShouldNotContain("Secret");
    }
}
