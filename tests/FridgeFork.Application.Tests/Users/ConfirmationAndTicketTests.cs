using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth.External;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The pieces of sign-up that need no host: the confirmation e-mail (language, link, one-per-two-minutes throttle), the
/// Google / Facebook sign-up ticket (a Data Protection token that expires after 15 minutes), the external identity read from
/// the cookie's claims, and which providers the configuration switches on.
/// </summary>
public sealed class ConfirmationAndTicketTests
{
    private sealed class MovableClock : TimeProvider
    {
        // Starts at the real time: Data Protection checks a token's expiry against the real clock too.
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    // ---------------------------------------------------------------- the confirmation e-mail

    [Fact]
    public void TheLink_IsAnAbsoluteUrl_UnderTheLanguage_WithTheEscapedToken()
    {
        var userId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

        var link = EmailConfirmationPolicy.Link("https://fridgefork.test", Language.Fi, userId, "CfDJ8+/=token&x");

        link.AbsoluteUri.ShouldBe("https://fridgefork.test/fi/confirm-email?uid=3f2504e0-4f89-11d3-9a0c-0305e82c3301&token=CfDJ8%2B%2F%3Dtoken%26x");
    }

    [Theory]
    [InlineData(Language.Bg, "Потвърдете имейла си във FridgeFork", "Здравейте")]
    [InlineData(Language.En, "Confirm your FridgeFork e-mail", "Hello")]
    [InlineData(Language.Fi, "Vahvista FridgeFork-sähköpostisi", "Hei")]
    public void TheMessage_IsPlainText_InTheChosenLanguage_WithTheLinkOnce(Language language, string subject, string greeting)
    {
        var link = new Uri("https://fridgefork.test/en/confirm-email?uid=1&token=abc");

        var message = EmailConfirmationEmail.Create("cook@example.com", language, link);

        message.To.ShouldBe("cook@example.com");
        message.Subject.ShouldBe(subject);
        message.HtmlBody.ShouldBeNull();
        message.TextBody.ShouldStartWith(greeting);
        message.TextBody.Split(link.AbsoluteUri).Length.ShouldBe(2, "the link appears exactly once");
    }

    [Fact]
    public void TheThrottle_AllowsOneMailPerAccountEveryTwoMinutes()
    {
        var clock = new MovableClock();
        var throttle = new EmailConfirmationThrottle(clock);
        var ann = Guid.NewGuid();
        var bob = Guid.NewGuid();

        throttle.TryAcquire(ann).ShouldBeTrue();
        throttle.TryAcquire(ann).ShouldBeFalse();
        throttle.TryAcquire(bob).ShouldBeTrue("another account has its own turn");
        clock.Advance(TimeSpan.FromSeconds(119));
        throttle.TryAcquire(ann).ShouldBeFalse();
        clock.Advance(TimeSpan.FromSeconds(1));
        throttle.TryAcquire(ann).ShouldBeTrue();
        throttle.TryAcquire(ann).ShouldBeFalse("the clock starts again from the last mail");
    }

    [Fact]
    public void TheRules_AreThreeDaysAndTwoMinutes()
    {
        EmailConfirmationPolicy.TokenLifetime.ShouldBe(TimeSpan.FromDays(3));
        EmailConfirmationPolicy.EmailInterval.ShouldBe(TimeSpan.FromMinutes(2));
    }

    // ---------------------------------------------------------------- the sign-up ticket

    private static DataProtectionExternalSignUpTickets Tickets(TimeProvider clock) =>
        new(DataProtectionProvider.Create("fridgefork-tests-" + Guid.NewGuid().ToString("N")), clock);

    [Fact]
    public void ATicket_RoundTrips_ProviderKeyEmailAndName_AndRevealsNoneOfThem()
    {
        var tickets = Tickets(new MovableClock());
        var identity = new ExternalIdentity(ExternalProvider.Facebook, "fb-12345", "gina@example.com", "Gina Ünicode");

        var ticket = tickets.Issue(identity);

        ticket.ShouldNotContain("gina", Case.Insensitive);
        ticket.ShouldNotContain("fb-12345");
        ticket.ShouldMatch("^[A-Za-z0-9_-]+$"); // URL safe
        tickets.Read(ticket).ShouldBe(identity);
    }

    [Fact]
    public void ATicket_ExpiresAfterFifteenMinutes()
    {
        var clock = new MovableClock();
        var tickets = Tickets(clock);
        var ticket = tickets.Issue(new ExternalIdentity(ExternalProvider.Google, "g-1", "a@example.com", null));

        clock.Advance(TimeSpan.FromMinutes(14));
        tickets.Read(ticket).ShouldNotBeNull();
        clock.Advance(TimeSpan.FromMinutes(2));

        tickets.Read(ticket).ShouldBeNull();
        DataProtectionExternalSignUpTickets.Lifetime.ShouldBe(TimeSpan.FromMinutes(15));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-ticket")]
    [InlineData("AAAA")]
    public void AnythingThatIsNotATicket_ReadsAsNull_NeverThrows(string? ticket) =>
        Tickets(new MovableClock()).Read(ticket!).ShouldBeNull();

    [Fact]
    public void ATicketOfAnotherKeyRing_OrATamperedOne_ReadsAsNull()
    {
        var clock = new MovableClock();
        var mine = Tickets(clock);
        var theirs = Tickets(clock);
        var ticket = mine.Issue(new ExternalIdentity(ExternalProvider.Google, "g-1", "a@example.com", null));

        theirs.Read(ticket).ShouldBeNull();
        mine.Read(ticket[..^2] + (ticket.EndsWith("AA", StringComparison.Ordinal) ? "BB" : "AA")).ShouldBeNull();
        mine.Read(ticket + "x").ShouldBeNull();
    }

    // ---------------------------------------------------------------- the identity in the external cookie

    private static AuthenticateResult Result(string? provider, string? key, string? email = null, string? name = null)
    {
        var claims = new List<Claim>();
        if (key is not null)
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, key));
        }

        if (email is not null)
        {
            claims.Add(new Claim(ClaimTypes.Email, email));
        }

        if (name is not null)
        {
            claims.Add(new Claim(ClaimTypes.Name, name));
        }

        var properties = new AuthenticationProperties();
        if (provider is not null)
        {
            properties.Items[ExternalAuth.ProviderItem] = provider;
        }

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), properties, ExternalAuth.CookieScheme));
    }

    [Fact]
    public void TheIdentity_ComesFromTheClaims_AndTheProviderFromTheRoundTrip()
    {
        var identity = ExternalAuth.IdentityOf(Result("google", "g-1", " gina@example.com ", " Gina "));

        identity.ShouldBe(new ExternalIdentity(ExternalProvider.Google, "g-1", "gina@example.com", "Gina"));
    }

    [Theory]
    [InlineData(null, "g-1")]            // no provider item
    [InlineData("twitter", "g-1")]       // unknown provider
    [InlineData("google", null)]         // no key
    [InlineData("google", "")]
    [InlineData("google", "   ")]
    public void WithoutAProviderOrAKey_ThereIsNoIdentity(string? provider, string? key) =>
        ExternalAuth.IdentityOf(Result(provider, key, "a@example.com")).ShouldBeNull();

    [Fact]
    public void ATooLongKey_IsNoIdentity() =>
        ExternalAuth.IdentityOf(Result("google", new string('k', 129))).ShouldBeNull();

    [Fact]
    public void AFailedOrEmptyResult_IsNoIdentity()
    {
        ExternalAuth.IdentityOf(AuthenticateResult.NoResult()).ShouldBeNull();
        ExternalAuth.IdentityOf(AuthenticateResult.Fail("cancelled")).ShouldBeNull();
    }

    [Fact]
    public void ABlankOrOversizedEmail_BecomesNull_AndALongNameIsCut()
    {
        ExternalAuth.IdentityOf(Result("facebook", "k", "  ")).ShouldNotBeNull().Email.ShouldBeNull();
        ExternalAuth.IdentityOf(Result("facebook", "k", new string('e', 250) + "@x.test")).ShouldNotBeNull().Email.ShouldBeNull();
        ExternalAuth.IdentityOf(Result("facebook", "k", "a@example.com", new string('n', 500))).ShouldNotBeNull().DisplayName!.Length.ShouldBe(ProfileLimits.MaxDisplayNameLength);
    }

    [Fact]
    public void TheChallenge_CarriesTheProvider_TheLanguage_AndOnlyASafeNext()
    {
        var safe = ExternalAuth.ChallengeProperties(ExternalProvider.Facebook, Language.Fi, "/fi/fridge");
        var unsafeNext = ExternalAuth.ChallengeProperties(ExternalProvider.Google, Language.En, "//evil.example");

        safe.RedirectUri.ShouldBe("/api/v1/auth/external/complete");
        safe.Items[ExternalAuth.ProviderItem].ShouldBe("facebook");
        safe.Items[ExternalAuth.LanguageItem].ShouldBe("fi");
        safe.Items[ExternalAuth.NextItem].ShouldBe("/fi/fridge");
        unsafeNext.Items.ShouldNotContainKey(ExternalAuth.NextItem);
        ExternalAuth.LanguageOf(safe).ShouldBe(Language.Fi);
        ExternalAuth.NextOf(safe).ShouldBe("/fi/fridge");
        ExternalAuth.LanguageOf(null).ShouldBe(Language.Bg);
        ExternalAuth.NextOf(new AuthenticationProperties(new Dictionary<string, string?> { [ExternalAuth.NextItem] = "https://evil.example" })).ShouldBeNull();
    }

    [Fact]
    public void TheCallbackPaths_AreTheOnesToRegisterWithTheProviders()
    {
        ExternalAuth.CallbackPath(ExternalProvider.Google).ShouldBe("/api/v1/auth/external/google/callback");
        ExternalAuth.CallbackPath(ExternalProvider.Facebook).ShouldBe("/api/v1/auth/external/facebook/callback");
    }

    // ---------------------------------------------------------------- which providers are switched on

    [Fact]
    public void AProvider_IsOn_OnlyWithBothItsClientIdAndItsSecret()
    {
        var options = new ExternalAuthOptions
        {
            Google = new ExternalProviderOptions { ClientId = "id", ClientSecret = "secret" },
            Facebook = new ExternalProviderOptions { ClientId = "id-only" },
        };

        options.Enabled().ShouldBe([ExternalProvider.Google]);
        new ExternalAuthOptions().Enabled().ShouldBeEmpty();
        new ExternalAuthOptions
        {
            Google = new ExternalProviderOptions { ClientId = " ", ClientSecret = "s" },
            Facebook = new ExternalProviderOptions { ClientId = "a", ClientSecret = "b" },
        }.Enabled().ShouldBe([ExternalProvider.Facebook]);
    }
}
