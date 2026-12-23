using System.Globalization;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>The 7-day free trial (plans + pricing update, decisions D1 to D5): auto-renew and prepaid.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class TrialTests(SqlServerFixture database) : BillingTestBase(database)
{
    [Fact]
    public async Task TheQuote_OffersTheTrial_UntilTheAccountHasUsedIt()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();

        var first = await QuoteAsync(session.AccessToken);
        first.GetProperty("trialDays").GetInt32().ShouldBe(7);
        first.GetProperty("trialEndsAt").ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null);
        first.GetProperty("amountGross").GetDecimal().ShouldBe(49.99m);

        await MarkTrialUsedAsync(session.AccessToken);
        var second = await QuoteAsync(session.AccessToken);
        second.GetProperty("trialDays").GetInt32().ShouldBe(0);
        second.GetProperty("trialEndsAt").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task AnAutoRenewTrial_GrantsAccessAtOnce_ChargesNothing_AndMarksTheTrialUsed()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);

        (await StatusAsync(session.AccessToken)).ShouldBe("trialing");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        (await StoredUserAsync(user.Id)).TrialUsedAt.ShouldNotBeNull();
        var subscription = await StoredSubscriptionAsync(user.Id);
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        subscription.TrialEndsAt.ShouldNotBeNull();
        (await DbAsync(db => db.SubscriptionPayments.SumAsync(p => p.AmountGross, Token))).ShouldBe(0m);
    }

    [Fact]
    public async Task ASecondPurchase_AfterTheTrial_GetsNoSecondTrial()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        await CompleteAsync(checkoutId, "end"); // the provider ends it
        (await StoredUserAsync(user.Id)).TrialUsedAt.ShouldNotBeNull();

        var quote = await QuoteAsync(session.AccessToken);

        quote.GetProperty("trialDays").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task TheTrialWillEndReminder_SendsTheEmail()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, trial: true);
        var before = MailTo(user.Email).Count();

        await CompleteAsync(checkoutId, "trialWillEnd");

        MailTo(user.Email).Count().ShouldBe(before + 1);
    }

    // ---------------------------------------------------------------- the plan(s) the trial-ending reminder names

    [Theory]
    [InlineData("en")]
    [InlineData("bg")]
    [InlineData("fi")]
    public async Task APremiumTrialMovingToPro_TheReminder_NamesThePremiumTrial_AndProAsWhatStartsThen(string lang)
    {
        var (user, bearer, checkoutId, proPrice, premiumPrice) = await PremiumTrialAsync();
        await SetLanguageAsync(user.Id, lang);
        using (var move = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = "pro" }, bearer))
        {
            move.StatusCode.ShouldBe(HttpStatusCode.NoContent, await move.Content.ReadAsStringAsync(Token));
        }

        var subscription = await StoredSubscriptionAsync(user.Id);
        subscription.Tier.ShouldBe(BillingTier.Pro);
        subscription.Period.ShouldBe(BillingPeriod.Yearly);
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        (await RolesOfAsync(user.Id)).ShouldBe(Roles.StoredRolesFor(RoleLevel.Premium), ignoreOrder: true);

        var mail = await TrialReminderAsync(user.Email, checkoutId);

        var when = TrialEndText(subscription, lang);
        var price = YearlyPriceText(proPrice, lang);
        var (subject, sentences) = lang switch
        {
            "bg" => (
                $"Безплатният Ви пробен период FridgeFork Premium изтича на {when}",
                $"Безплатният Ви пробен период FridgeFork Premium изтича на {when}. Тогава започва FridgeFork Pro и ще бъдат таксувани {price}. Абонаментът ще продължи автоматично."),
            "fi" => (
                $"Maksuton FridgeFork Premium -kokeilujaksosi päättyy {when}",
                $"Maksuton FridgeFork Premium -kokeilujaksosi päättyy {when}. Silloin FridgeFork Pro alkaa ja veloitetaan {price}. Tilaus jatkuu automaattisesti."),
            _ => (
                $"Your free FridgeFork Premium trial ends on {when}",
                $"Your free FridgeFork Premium trial ends on {when}. Then FridgeFork Pro starts and {price} will be charged. The subscription continues automatically."),
        };
        var actual = "Actual e-mail:\n" + mail.Subject + "\n" + mail.TextBody;
        mail.Subject.ShouldBe(subject, actual);
        mail.TextBody.ShouldContain(sentences, Case.Sensitive, actual);
        mail.TextBody.ShouldNotContain(Money(premiumPrice, lang), Case.Sensitive, actual);
        mail.TextBody.ShouldContain($"https://fridgefork.test/{lang}/account?tab=plan", Case.Sensitive, actual);
        mail.TextBody.ShouldContain(BillingPlans.ContractRef(subscription.Id), Case.Sensitive, actual);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("bg")]
    [InlineData("fi")]
    public async Task APremiumTrialWithoutAMove_TheReminder_NamesPremiumOnly_WithThePremiumPrice(string lang)
    {
        var (user, _, checkoutId, _, premiumPrice) = await PremiumTrialAsync();
        await SetLanguageAsync(user.Id, lang);
        var subscription = await StoredSubscriptionAsync(user.Id);

        var mail = await TrialReminderAsync(user.Email, checkoutId);

        var when = TrialEndText(subscription, lang);
        var price = YearlyPriceText(premiumPrice, lang);
        var (subject, sentences) = lang switch
        {
            "bg" => (
                $"Безплатният Ви пробен период FridgeFork Premium изтича на {when}",
                $"Безплатният Ви пробен период FridgeFork Premium изтича на {when}. Тогава ще бъдат таксувани {price} и абонаментът ще продължи автоматично."),
            "fi" => (
                $"Maksuton FridgeFork Premium -kokeilujaksosi päättyy {when}",
                $"Maksuton FridgeFork Premium -kokeilujaksosi päättyy {when}. Silloin veloitetaan {price} ja tilaus jatkuu automaattisesti."),
            _ => (
                $"Your free FridgeFork Premium trial ends on {when}",
                $"Your free FridgeFork Premium trial ends on {when}. Then {price} will be charged and the subscription continues automatically."),
        };
        var actual = "Actual e-mail:\n" + mail.Subject + "\n" + mail.TextBody;
        mail.Subject.ShouldBe(subject, actual);
        mail.TextBody.ShouldContain(sentences, Case.Sensitive, actual);
        mail.TextBody.ShouldNotContain("FridgeFork Pro", Case.Sensitive, actual);
    }

    [Fact]
    public async Task AProTrialWithAHandSetPremiumRole_TheReminder_IsThePlainProText()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var proPrice = (await QuoteAsync(session.AccessToken)).GetProperty("amountGross").GetDecimal();
        var checkoutId = await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        await SetLanguageAsync(user.Id, "en");
        await ReplaceProRoleWithPremiumAsync(user.Id);
        var subscription = await StoredSubscriptionAsync(user.Id);

        var mail = await TrialReminderAsync(user.Email, checkoutId);

        var when = TrialEndText(subscription, "en");
        var actual = "Actual e-mail:\n" + mail.Subject + "\n" + mail.TextBody;
        mail.Subject.ShouldBe($"Your free FridgeFork Pro trial ends on {when}", actual);
        mail.TextBody.ShouldContain(
            $"Your free FridgeFork Pro trial ends on {when}. Then {YearlyPriceText(proPrice, "en")} will be charged and the subscription continues automatically.",
            Case.Sensitive,
            actual);
        mail.TextBody.ShouldNotContain("starts", Case.Sensitive, actual);
        mail.TextBody.ShouldNotContain("FridgeFork Premium", Case.Sensitive, actual);
    }

    /// <summary>An auto-renew Premium yearly trial, with the quoted gross yearly prices of both tiers and one refreshed bearer.</summary>
    private async Task<(TestUser User, string Bearer, string CheckoutId, decimal ProPrice, decimal PremiumPrice)> PremiumTrialAsync()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var proPrice = (await QuoteAsync(session.AccessToken)).GetProperty("amountGross").GetDecimal();
        var premiumPrice = (await QuoteAsync(session.AccessToken, "premiumYearly")).GetProperty("amountGross").GetDecimal();
        proPrice.ShouldNotBe(premiumPrice);
        var checkoutId = await BuyAsync(session.AccessToken, "premiumYearly", "autoRenew", trial: true);
        return (user, await RefreshedTokenAsync(session), checkoutId, proPrice, premiumPrice);
    }

    /// <summary>Delivers <c>trial_will_end</c> and returns the one e-mail it sent to the address.</summary>
    private async Task<EmailMessage> TrialReminderAsync(string email, string checkoutId)
    {
        List<EmailMessage> Sent() => [.. App.Emails.Sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase))];
        var before = Sent().Count;

        await CompleteAsync(checkoutId, "trialWillEnd");

        return Sent().Skip(before).ToList().ShouldHaveSingleItem();
    }

    private Task SetLanguageAsync(Guid userId, string lang)
    {
        Language? language = lang switch { "bg" => Language.Bg, "fi" => Language.Fi, _ => Language.En };
        return DbAsync(async db => await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PreferredLanguage, language), Token));
    }

    private static CultureInfo CultureOf(string lang) =>
        CultureInfo.GetCultureInfo(lang switch { "bg" => "bg-BG", "fi" => "fi-FI", _ => "en-IE" });

    private static string Money(decimal amount, string lang) => string.Create(CultureOf(lang), $"{amount:N2} EUR");

    /// <summary>The amount, "per year" and the VAT note, as the reminder writes them.</summary>
    private static string YearlyPriceText(decimal amount, string lang) => lang switch
    {
        "bg" => $"{Money(amount, lang)} на година (с ДДС)",
        "fi" => $"{Money(amount, lang)} vuodessa (sis. ALV)",
        _ => $"{Money(amount, lang)} per year (VAT included)",
    };

    /// <summary>The trial end in the withdrawal time zone, as the reminder writes it.</summary>
    private string TrialEndText(Subscription subscription, string lang)
    {
        var zone = App.Factory.Services.GetRequiredService<BillingOptions>().Withdrawal.ResolveTimeZone();
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(subscription.TrialEndsAt.ShouldNotBeNull(), DateTimeKind.Utc), zone);
        return string.Create(CultureOf(lang), $"{local:yyyy-MM-dd HH:mm} ({zone.Id})");
    }

    /// <summary>Changes the role by hand, without the subscription: Pro is removed and Premium added.</summary>
    private async Task ReplaceProRoleWithPremiumAsync(Guid userId)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var entity = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        (await users.RemoveFromRoleAsync(entity, Roles.Pro)).Succeeded.ShouldBeTrue();
        if (!await roles.RoleExistsAsync(Roles.Premium))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(Roles.Premium))).Succeeded.ShouldBeTrue();
        }

        (await users.AddToRoleAsync(entity, Roles.Premium)).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheTrialEnds_TheFirstChargeMakesItActive()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, trial: true);

        await CompleteAsync(checkoutId, "trialEnd");

        (await StatusAsync(session.AccessToken)).ShouldBe("active");
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.AmountGross > 0m, Token))).ShouldBe(1);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task CancellingDuringTheTrial_EndsItAtTheTrialEnd_WithNoCharge()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, trial: true);

        using var cancel = await App.PostAsync(Mine + "/cancel", new { }, session.AccessToken);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync(Token));
        await CompleteAsync(checkoutId, "trialEnd");

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.AmountGross > 0m, Token))).ShouldBe(0);
    }

    [Fact]
    public async Task WithdrawingDuringTheTrial_IsNoPayment_AndEndsIt()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, trial: true);

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);

        (await JsonOfAsync(response)).GetProperty("status").GetString().ShouldBe("noPayment");
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await DbAsync(db => db.Refunds.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task APrepaidTrial_NeedsNoPaymentPage_GrantsAccess_AndLapsesWhenUnpaid()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);

        checkoutId.ShouldStartWith("trial_");
        (await StatusAsync(session.AccessToken)).ShouldBe("trialing");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        var subscription = await StoredSubscriptionAsync(user.Id);
        subscription.RenewalMode.ShouldBe(RenewalMode.Prepaid);
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(0);

        App.Clock.Advance(TimeSpan.FromDays(8));
        await RunJobAsync();

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    private async Task RunJobAsync()
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<FridgeFork.Application.Billing.EndExpiredPrepaidTrialsHandler>();
        await handler.HandleAsync(Token);
    }
}
