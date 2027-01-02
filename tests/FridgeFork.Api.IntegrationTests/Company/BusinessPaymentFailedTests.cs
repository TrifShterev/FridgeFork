using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Billing;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Payments;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// Per-kitchen Business, decisions of 2026-12-15: E (a failed charge: message + one e-mail to the company admin, access kept),
/// K (more kitchens are charged at once, fewer are a credit on the next invoice) and L (Business prices exclude VAT: the next
/// charge is the net, with the provider's VAT when it can preview it).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BusinessPaymentFailedTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private static readonly Dictionary<string, string?> Billing = new()
    {
        ["App:PublicWebBaseUrl"] = "https://fridgefork.test",
        ["Billing:CheckoutEnabled"] = "true",
        ["Billing:AccessGraceDays"] = "3",
    };

    private static string Business(Guid id, string suffix = "") => $"{OrganizationsUrl}/{id}/business{suffix}";

    private FakePaymentGateway Fake() => App.Factory.Services.GetRequiredService<FakePaymentGateway>();

    private static bool IsFailureMail(EmailLike mail) => mail.Subject.Contains("payment failed", StringComparison.OrdinalIgnoreCase);

    private readonly record struct EmailLike(string To, string Subject, string Body);

    private IEnumerable<EmailLike> MailsTo(string email) =>
        App.Emails.Sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase)).Select(m => new EmailLike(m.To, m.Subject, m.TextBody));

    private async Task<string> SuperAdminTokenAsync()
    {
        var user = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (await App.LoginAdminAsync(user)).AccessToken;
    }

    /// <summary>A tenant whose organization is in Germany (19 % VAT in the fake) with the checkout enabled.</summary>
    private async Task<(Tenant Tenant, string SuperAdmin)> StartAsync()
    {
        var tenant = await StartTenantAsync(Billing);
        await WithDbAsync(async db => await db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.CountryCode, "DE"), Token));
        return (tenant, await SuperAdminTokenAsync());
    }

    private async Task<string> SubscribeAsync(Tenant tenant, string superAdmin, int kitchens = 3, string period = "monthly")
    {
        using var send = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), superAdmin, new { kitchens, period });
        var url = (await JsonOkAsync(send)).GetProperty("checkoutUrl").GetString()!;
        using var follow = await App.SendAsync(HttpMethod.Get, new Uri(url).PathAndQuery);
        follow.StatusCode.ShouldBe(HttpStatusCode.Redirect, await follow.Content.ReadAsStringAsync(Token));
        var sessionId = System.Web.HttpUtility.ParseQueryString(new Uri(follow.Headers.Location!.ToString()).Query)["session_id"]!;
        await CompleteAsync(sessionId, "paid");
        return sessionId;
    }

    private async Task CompleteAsync(string sessionId, string outcome)
    {
        using var complete = await App.PostAsync($"/api/v1/billing/fake/checkout/{sessionId}/complete", new { outcome });
        await JsonOkAsync(complete);
    }

    private Task<Subscription> StoredAsync(Guid organizationId) =>
        WithDbAsync(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.OrganizationId == organizationId, Token));

    private Task<DateTime> ExpiresAsync(Guid organizationId) =>
        WithDbAsync(async db => (await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.BusinessExpiresAt).SingleAsync(Token)).ShouldNotBeNull());

    private async Task<HttpResponseMessage> PostWebhookAsync(FakeWebhookDelivery delivery)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhooks/stripe")
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        request.Headers.Add("Stripe-Signature", delivery.Signature);
        return await App.Client.SendAsync(request, Token);
    }

    private async Task<JsonElement> CompanyBusinessAsync(Tenant tenant)
    {
        using var response = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken);
        return await JsonOkAsync(response);
    }

    private async Task<JsonElement> MeAsync(string bearer)
    {
        using var response = await GetAsync("/api/v1/me", bearer);
        return await JsonOkAsync(response);
    }

    private static bool IsSet(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    private async Task SetKitchensAsync(Tenant tenant, string superAdmin, int kitchens)
    {
        using var response = await SendAsync(HttpMethod.Put, Business(tenant.OrganizationId, "-kitchens"), superAdmin, new { kitchens });
        await JsonOkAsync(response);
    }

    // ---------------------------------------------------------------- E

    [Fact]
    public async Task AFailedBusinessCharge_EmailsTheCompanyAdmin_ShowsOnTheReads_AndKeepsAccess()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");
        var expiresBefore = await ExpiresAsync(tenant.OrganizationId);
        var periodEndBefore = (await StoredAsync(tenant.OrganizationId)).CurrentPeriodEnd;
        var member = await MemberAsync(tenant.OrganizationId);

        await CompleteAsync(sessionId, "paymentFailed");

        var stored = await StoredAsync(tenant.OrganizationId);
        stored.PaymentFailedAt.ShouldNotBeNull();
        var hosted = FakePaymentGateway.HostedUrlBase + stored.PaymentFailedInvoiceId;

        var mails = MailsTo(tenant.Admin.Email).Where(IsFailureMail).ToList();
        mails.Count.ShouldBe(1, "exactly one e-mail, to the company admin who bought the plan");
        mails[0].Body.ShouldContain(hosted);
        mails[0].Subject.ShouldContain("Business");
        MailsTo(member.User.Email).Count(IsFailureMail).ShouldBe(0, "a member is not mailed");

        var mine = await CompanyBusinessAsync(tenant);
        IsSet(mine, "paymentFailedAt").ShouldBeTrue();
        mine.GetProperty("payInvoiceUrl").GetString().ShouldBe(hosted);
        using var adminRead = await GetAsync(Business(tenant.OrganizationId), superAdmin);
        var adminJson = await JsonOkAsync(adminRead);
        IsSet(adminJson, "paymentFailedAt").ShouldBeTrue();
        adminJson.GetProperty("payInvoiceUrl").GetString().ShouldBe(hosted);

        IsSet(await MeAsync(tenant.AdminSession.AccessToken), "paymentFailedAt").ShouldBeTrue("the company admin's /me drives the banner");
        IsSet(await MeAsync(member.Session.AccessToken), "paymentFailedAt").ShouldBeFalse("a member never sees the company's billing problem");

        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore, "an unpaid renewal neither cuts nor extends access");
        stored.CurrentPeriodEnd.ShouldBe(periodEndBefore, "the unpaid period is not entered on the row");
        mine.GetProperty("active").GetBoolean().ShouldBeTrue();
        var audit = await App.AuditAsync("billing.payment-failed");
        audit.Count.ShouldBe(1);
        audit[0].TargetId.ShouldBe(stored.Id.ToString());
    }

    [Fact]
    public async Task ARepeatedBusinessFailure_SendsOneEmail_AndAPaidRetryClearsTheFailure()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");

        await CompleteAsync(sessionId, "paymentFailed");
        await CompleteAsync(sessionId, "paymentFailed");

        MailsTo(tenant.Admin.Email).Count(IsFailureMail).ShouldBe(1);
        (await App.AuditAsync("billing.payment-failed")).Count.ShouldBe(1);

        var failed = Fake().Invoice((await StoredAsync(tenant.OrganizationId)).PaymentFailedInvoiceId.ShouldNotBeNull());

        await CompleteAsync(sessionId, "renew");

        var stored = await StoredAsync(tenant.OrganizationId);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.PaymentFailedInvoiceId.ShouldBeNull();
        stored.CurrentPeriodEnd.ShouldBe(failed.PeriodEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(failed.PeriodEnd.AddDays(3), "the paid retry extends access: the new period end + AccessGraceDays");
        var mine = await CompanyBusinessAsync(tenant);
        IsSet(mine, "paymentFailedAt").ShouldBeFalse();
        IsSet(mine, "payInvoiceUrl").ShouldBeFalse();
        IsSet(await MeAsync(tenant.AdminSession.AccessToken), "paymentFailedAt").ShouldBeFalse();
    }

    [Fact]
    public async Task TheProviderGivingUpOnABusinessSubscription_ClearsTheFailure()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");
        await CompleteAsync(sessionId, "paymentFailed");

        await CompleteAsync(sessionId, "end");

        var stored = await StoredAsync(tenant.OrganizationId);
        stored.Status.ShouldBe(SubscriptionStatus.Ended);
        stored.PaymentFailedAt.ShouldBeNull();
        IsSet(await MeAsync(tenant.AdminSession.AccessToken), "paymentFailedAt").ShouldBeFalse();
    }

    // ---------------------------------------------------------------- K

    [Fact]
    public async Task MoreKitchens_OnAnActiveSubscription_AreInvoicedAtOnce_AndTheProrationDoesNotMoveThePeriod()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin, kitchens: 3);
        await CompleteAsync(sessionId, "trialEnd");
        var before = await StoredAsync(tenant.OrganizationId);
        var expiresBefore = await ExpiresAsync(tenant.OrganizationId);
        var payments = await WithDbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == before.Id, Token));

        await SetKitchensAsync(tenant, superAdmin, 5);

        var change = Fake().QuantityChanges(before.ProviderSubscriptionId!).Last();
        change.From.ShouldBe(3);
        change.To.ShouldBe(5);
        change.ProrationBehavior.ShouldBe("always_invoice");
        var invoiceId = change.InvoiceId.ShouldNotBeNull("a paid proration invoice");

        using var paid = await PostWebhookAsync(Fake().CreateDelivery("evt_proration_paid", "invoice.paid", invoiceId));
        paid.StatusCode.ShouldBe(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync(Token));

        (await WithDbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == before.Id, Token))).ShouldBe(payments + 1);
        var after = await StoredAsync(tenant.OrganizationId);
        after.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd, "a proration bills the rest of the period, it never moves it");
        after.CurrentPeriodStart.ShouldBe(before.CurrentPeriodStart);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore);
    }

    [Fact]
    public async Task FewerKitchens_AreACreditOnTheNextInvoice_NoInvoiceNow()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin, kitchens: 5);
        await CompleteAsync(sessionId, "trialEnd");
        var providerId = (await StoredAsync(tenant.OrganizationId)).ProviderSubscriptionId!;

        await SetKitchensAsync(tenant, superAdmin, 2);

        var change = Fake().QuantityChanges(providerId).Last();
        change.From.ShouldBe(5);
        change.To.ShouldBe(2);
        change.ProrationBehavior.ShouldBe("create_prorations");
        change.InvoiceId.ShouldBeNull();
    }

    [Fact]
    public async Task MoreKitchens_DuringTheTrial_AreNotInvoiced()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant, superAdmin, kitchens: 3);
        var stored = await StoredAsync(tenant.OrganizationId);
        stored.Status.ShouldBe(SubscriptionStatus.Trialing);

        await SetKitchensAsync(tenant, superAdmin, 6);

        var change = Fake().QuantityChanges(stored.ProviderSubscriptionId!).Last();
        change.ProrationBehavior.ShouldBe("always_invoice");
        change.InvoiceId.ShouldBeNull("nothing is charged during a free trial");
    }

    // ---------------------------------------------------------------- L

    [Fact]
    public async Task TheNextBusinessCharge_IsTheNetPlusTheProvidersVat_AndNullOnceCancelled()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin, kitchens: 3);
        await CompleteAsync(sessionId, "trialEnd");

        var next = await CompanyBusinessAsync(tenant);

        next.GetProperty("nextAmountNet").GetDecimal().ShouldBe(299.97m);
        next.GetProperty("nextVatAmount").GetDecimal().ShouldBe(56.99m, "DE 19 % of 299.97, half away from zero");
        next.GetProperty("nextAmount").GetDecimal().ShouldBe(356.96m);
        (next.GetProperty("nextAmountNet").GetDecimal() + next.GetProperty("nextVatAmount").GetDecimal()).ShouldBe(next.GetProperty("nextAmount").GetDecimal());

        using var cancel = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-cancel"), superAdmin, new { });
        await JsonOkAsync(cancel);

        var cancelled = await CompanyBusinessAsync(tenant);
        IsSet(cancelled, "nextAmount").ShouldBeFalse("a cancelled subscription is not charged again");
        IsSet(cancelled, "nextAmountNet").ShouldBeFalse();
        IsSet(cancelled, "nextVatAmount").ShouldBeFalse();
    }

    [Fact]
    public async Task TheNextBusinessCharge_ShowsBeforeTheFirstPayment_DuringTheTrial()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant, superAdmin, kitchens: 2);

        var next = await CompanyBusinessAsync(tenant);

        next.GetProperty("nextAmountNet").GetDecimal().ShouldBe(199.98m);
        next.GetProperty("nextVatAmount").GetDecimal().ShouldBe(38.00m);
        next.GetProperty("nextAmount").GetDecimal().ShouldBe(237.98m);
    }

    [Fact]
    public async Task TheAdminBusinessRead_ShowsTheSameNextCharge()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant, superAdmin, kitchens: 2);

        using var response = await GetAsync(Business(tenant.OrganizationId), superAdmin);
        var json = await JsonOkAsync(response);

        json.GetProperty("nextAmountNet").GetDecimal().ShouldBe(199.98m);
        json.GetProperty("nextAmount").GetDecimal().ShouldBe(237.98m);
    }

    // ---------------------------------------------------------------- an unpaid renewal never extends the plan

    private const int Grace = 3;

    private async Task PostOkAsync(FakeWebhookDelivery delivery)
    {
        using var response = await PostWebhookAsync(delivery);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    private Task<int> PaymentCountAsync(Guid subscriptionId) =>
        WithDbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == subscriptionId, Token));

    private Task<Subscription> LatestAsync(Guid organizationId) =>
        WithDbAsync(db => db.Subscriptions.AsNoTracking().Where(s => s.OrganizationId == organizationId).OrderByDescending(s => s.ContractConcludedAt).FirstAsync(Token));

    private sealed record OpenFailure(Tenant Tenant, string SuperAdmin, string SessionId, Subscription Row, InvoiceSnapshot Failed, DateTime ExpiresBefore);

    /// <summary>A paid Business month [Tt,T1] whose next renewal F [T1,T2] failed: the row holds T1, access runs to T1 + grace.</summary>
    private async Task<OpenFailure> OpenFailureAsync(int kitchens = 3)
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin, kitchens);
        await CompleteAsync(sessionId, "trialEnd");
        var paid = await StoredAsync(tenant.OrganizationId);
        await CompleteAsync(sessionId, "paymentFailed");
        var row = await StoredAsync(tenant.OrganizationId);
        row.PaymentFailedAt.ShouldNotBeNull();
        row.CurrentPeriodEnd.ShouldBe(paid.CurrentPeriodEnd, "the unpaid period is not entered");
        var failed = Fake().Invoice(row.PaymentFailedInvoiceId.ShouldNotBeNull());
        failed.PeriodStart.ShouldBe(paid.CurrentPeriodEnd.ShouldNotBeNull());
        var expires = await ExpiresAsync(tenant.OrganizationId);
        expires.ShouldBe(paid.CurrentPeriodEnd.Value.AddDays(Grace));
        return new OpenFailure(tenant, superAdmin, sessionId, row, failed, expires);
    }

    /// <summary>
    /// Raises the kitchens like the SuperAdmin does. The fake makes the paid proration invoice at "now" (inside the paid
    /// month); a real renewal fails at the period end, so <paramref name="startAfterPaidThrough"/> moves its start just after T1.
    /// </summary>
    private async Task<string> RaiseKitchensAsync(OpenFailure open, int to, bool startAfterPaidThrough)
    {
        await SetKitchensAsync(open.Tenant, open.SuperAdmin, to);
        var invoiceId = Fake().QuantityChanges(open.Row.ProviderSubscriptionId!).Last().InvoiceId.ShouldNotBeNull();
        if (startAfterPaidThrough)
        {
            Fake().AddInvoice(Fake().Invoice(invoiceId) with { PeriodStart = open.Failed.PeriodStart.AddHours(1) });
        }

        return invoiceId;
    }

    [Fact]
    public async Task APastDueUpdate_ArrivingBeforeTheFailure_KeepsTheExpiryAndThePeriod()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");
        var before = await StoredAsync(tenant.OrganizationId);
        var expiresBefore = await ExpiresAsync(tenant.OrganizationId);
        var deliveries = Fake().Simulate(sessionId, FakeCheckoutOutcome.PaymentFailed); // [invoice.payment_failed, customer.subscription.updated]

        await PostOkAsync(deliveries[1]);
        var afterUpdate = await StoredAsync(tenant.OrganizationId);
        afterUpdate.PaymentFailedAt.ShouldBeNull("the failure event has not arrived yet");
        afterUpdate.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd, "past due alone holds the paid-through period");
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore);

        await PostOkAsync(deliveries[0]);
        var afterFailure = await StoredAsync(tenant.OrganizationId);
        afterFailure.PaymentFailedAt.ShouldNotBeNull();
        afterFailure.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore);
        MailsTo(tenant.Admin.Email).Count(IsFailureMail).ShouldBe(1);
    }

    [Fact]
    public async Task AnActiveUpdate_ThatAdvancedThePeriodBeforeTheFailure_IsPulledBackByThePastDueUpdate()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");
        var before = await StoredAsync(tenant.OrganizationId);
        var expiresBefore = await ExpiresAsync(tenant.OrganizationId);
        var providerId = before.ProviderSubscriptionId!;
        var deliveries = Fake().Simulate(sessionId, FakeCheckoutOutcome.PaymentFailed);
        var failed = Fake().Invoice(Fake().OpenInvoiceOf(providerId));

        // The provider already moved the period to [T1,T2] but still says active when this update is read back.
        Fake().SetStatus(providerId, ProviderSubscriptionStatus.Active);
        await PostOkAsync(deliveries[1]);
        (await StoredAsync(tenant.OrganizationId)).CurrentPeriodEnd.ShouldBe(failed.PeriodEnd, "the scenario: the row was advanced while nothing said unpaid");
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(failed.PeriodEnd.AddDays(Grace));

        Fake().SetStatus(providerId, ProviderSubscriptionStatus.PastDue);
        await PostOkAsync(deliveries[0]);
        await PostOkAsync(Fake().CreateDelivery("evt_past_due_again", "customer.subscription.updated", providerId));

        var after = await StoredAsync(tenant.OrganizationId);
        after.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd, "back at the last paid period end");
        after.CurrentPeriodStart.ShouldBe(before.CurrentPeriodStart);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore, "and access back at the last paid period end + grace");
    }

    [Fact]
    public async Task AFailedYearlyRenewal_DoesNotJumpTheExpiryByAYear()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin, period: "yearly");
        await CompleteAsync(sessionId, "trialEnd");
        var before = await StoredAsync(tenant.OrganizationId);
        var expiresBefore = await ExpiresAsync(tenant.OrganizationId);
        expiresBefore.ShouldBe(before.CurrentPeriodEnd.ShouldNotBeNull().AddDays(Grace));

        await CompleteAsync(sessionId, "paymentFailed");

        var after = await StoredAsync(tenant.OrganizationId);
        after.PaymentFailedAt.ShouldNotBeNull();
        after.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore, "no one-year jump for an unpaid year");
    }

    [Fact]
    public async Task AFailedFirstCharge_AfterTheTrial_KeepsTheExpiryAtTheTrialEndPlusGrace()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        var trial = await StoredAsync(tenant.OrganizationId);
        var trialEnd = trial.TrialEndsAt.ShouldNotBeNull();
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(trialEnd.AddDays(Grace));

        await CompleteAsync(sessionId, "paymentFailed");

        var after = await StoredAsync(tenant.OrganizationId);
        after.PaymentFailedAt.ShouldNotBeNull();
        after.CurrentPeriodEnd.ShouldBe(trialEnd, "nothing is paid after the trial");
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(trialEnd.AddDays(Grace));
        MailsTo(tenant.Admin.Email).Count(IsFailureMail).ShouldBe(1);
    }


    [Fact]
    public async Task SettingKitchens_WhilePastDue_FollowsTheKitchens_KeepsTheUserLimit_AndNeverMovesTheExpiryForward()
    {
        var open = await OpenFailureAsync(kitchens: 3);
        var limitBefore = (await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == open.Tenant.Admin.Id).Select(u => u.CompanyUserLimit).SingleAsync(Token)));

        await SetKitchensAsync(open.Tenant, open.SuperAdmin, 5);

        (await WithDbAsync(db => db.Organizations.AsNoTracking().Where(o => o.Id == open.Tenant.OrganizationId).Select(o => o.BusinessKitchens).SingleAsync(Token))).ShouldBe(5);
        (await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == open.Tenant.Admin.Id).Select(u => u.CompanyUserLimit).SingleAsync(Token))).ShouldBe(limitBefore, "paid kitchens are not user seats");
        var row = await StoredAsync(open.Tenant.OrganizationId);
        row.Quantity.ShouldBe(5);
        row.CurrentPeriodEnd.ShouldBe(open.Row.CurrentPeriodEnd);
        row.PaymentFailedAt.ShouldBe(open.Row.PaymentFailedAt);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.ExpiresBefore);
    }

    [Fact]
    public async Task ACancel_WhilePastDue_EndsAccessAtExactlyThePaidPeriodEnd()
    {
        var open = await OpenFailureAsync();

        using var cancel = await SendAsync(HttpMethod.Post, Business(open.Tenant.OrganizationId, "-cancel"), open.SuperAdmin, new { });
        await JsonOkAsync(cancel);

        var row = await StoredAsync(open.Tenant.OrganizationId);
        row.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        row.CurrentPeriodEnd.ShouldBe(open.Row.CurrentPeriodEnd);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.Row.CurrentPeriodEnd.ShouldNotBeNull(), "the paid period end, no grace and not the unpaid period");
    }

    // ---------------------------------------------------------------- a proration paid during an open failure

    [Fact]
    public async Task AProrationPaid_DuringAnOpenRenewalFailure_IsRecordedOnly_ThenThePaidRenewalClearsAndMovesThePeriod()
    {
        var open = await OpenFailureAsync();
        var proration = await RaiseKitchensAsync(open, 5, startAfterPaidThrough: true);
        var payments = await PaymentCountAsync(open.Row.Id);
        var audits = (await App.AuditAsync("billing.payment-failed")).Count;
        var mails = MailsTo(open.Tenant.Admin.Email).Count(IsFailureMail);

        await PostOkAsync(Fake().CreateDelivery("evt_proration_paid", "invoice.paid", proration));

        var row = await StoredAsync(open.Tenant.OrganizationId);
        (await PaymentCountAsync(open.Row.Id)).ShouldBe(payments + 1, "recorded");
        row.PaymentFailedAt.ShouldBe(open.Row.PaymentFailedAt);
        row.PaymentFailedInvoiceId.ShouldBe(open.Row.PaymentFailedInvoiceId);
        row.CurrentPeriodEnd.ShouldBe(open.Row.CurrentPeriodEnd);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.ExpiresBefore);
        (await App.AuditAsync("billing.payment-failed")).Count.ShouldBe(audits);
        MailsTo(open.Tenant.Admin.Email).Count(IsFailureMail).ShouldBe(mails);

        foreach (var delivery in Fake().Simulate(open.SessionId, FakeCheckoutOutcome.Renew))
        {
            await PostOkAsync(delivery);
        }

        var cleared = await StoredAsync(open.Tenant.OrganizationId);
        cleared.PaymentFailedAt.ShouldBeNull();
        cleared.PaymentFailedInvoiceId.ShouldBeNull();
        cleared.CurrentPeriodStart.ShouldBe(open.Failed.PeriodStart);
        cleared.CurrentPeriodEnd.ShouldBe(open.Failed.PeriodEnd);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.Failed.PeriodEnd.AddDays(Grace));
        (await PaymentCountAsync(open.Row.Id)).ShouldBe(payments + 2);
    }

    [Fact]
    public async Task TheRenewalPaidFirst_ThenTheProration_KeepsThePeriodAndTheExpiry()
    {
        var open = await OpenFailureAsync();
        var proration = await RaiseKitchensAsync(open, 5, startAfterPaidThrough: true);
        var payments = await PaymentCountAsync(open.Row.Id);

        foreach (var delivery in Fake().Simulate(open.SessionId, FakeCheckoutOutcome.Renew))
        {
            await PostOkAsync(delivery);
        }

        (await StoredAsync(open.Tenant.OrganizationId)).PaymentFailedAt.ShouldBeNull();
        await PostOkAsync(Fake().CreateDelivery("evt_proration_late", "invoice.paid", proration));

        var row = await StoredAsync(open.Tenant.OrganizationId);
        (await PaymentCountAsync(open.Row.Id)).ShouldBe(payments + 2);
        row.PaymentFailedAt.ShouldBeNull();
        row.CurrentPeriodStart.ShouldBe(open.Failed.PeriodStart);
        row.CurrentPeriodEnd.ShouldBe(open.Failed.PeriodEnd, "a proration never moves the period");
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.Failed.PeriodEnd.AddDays(Grace));
    }

    [Fact]
    public async Task APastDueUpdate_AfterAPaidProration_StillHoldsThePeriodAtThePaidThroughPoint()
    {
        var open = await OpenFailureAsync();
        var proration = await RaiseKitchensAsync(open, 5, startAfterPaidThrough: true);
        await PostOkAsync(Fake().CreateDelivery("evt_proration_paid", "invoice.paid", proration));

        await PostOkAsync(Fake().CreateDelivery("evt_past_due_after_proration", "customer.subscription.updated", open.Row.ProviderSubscriptionId));

        var row = await StoredAsync(open.Tenant.OrganizationId);
        row.CurrentPeriodEnd.ShouldBe(open.Row.CurrentPeriodEnd, "the paid proration does not count as paid-through time");
        row.PaymentFailedAt.ShouldNotBeNull();
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.ExpiresBefore);
    }

    [Fact]
    public async Task AFailedProration_InAPaidPeriod_ThenPaid_ClearsTheFailure_AndKeepsThePeriod()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");
        var before = await StoredAsync(tenant.OrganizationId);
        var expiresBefore = await ExpiresAsync(tenant.OrganizationId);
        await SetKitchensAsync(tenant, superAdmin, 5);
        var proration = Fake().QuantityChanges(before.ProviderSubscriptionId!).Last().InvoiceId.ShouldNotBeNull();
        Fake().MakeUnpaid(proration);

        await PostOkAsync(Fake().CreateDelivery("evt_proration_failed", "invoice.payment_failed", proration));

        var failed = await StoredAsync(tenant.OrganizationId);
        failed.PaymentFailedAt.ShouldNotBeNull();
        failed.PaymentFailedInvoiceId.ShouldBe(proration);
        failed.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore);
        MailsTo(tenant.Admin.Email).Count(IsFailureMail).ShouldBe(1);

        Fake().MakePaid(proration, DateTime.UtcNow);
        await PostOkAsync(Fake().CreateDelivery("evt_proration_retry_paid", "invoice.paid", proration));

        var paid = await StoredAsync(tenant.OrganizationId);
        paid.PaymentFailedAt.ShouldBeNull();
        paid.PaymentFailedInvoiceId.ShouldBeNull();
        paid.CurrentPeriodStart.ShouldBe(before.CurrentPeriodStart);
        paid.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(expiresBefore);
    }

    [Fact]
    public async Task AProrationFailing_WhileARenewalFailureIsOpen_ThenPaid_DoesNotClear_UntilTheRenewalIsPaid()
    {
        var open = await OpenFailureAsync();
        var proration = await RaiseKitchensAsync(open, 5, startAfterPaidThrough: true);
        Fake().MakeUnpaid(proration);

        await PostOkAsync(Fake().CreateDelivery("evt_proration_failed", "invoice.payment_failed", proration));

        var failedRow = await StoredAsync(open.Tenant.OrganizationId);
        failedRow.PaymentFailedAt.ShouldBe(open.Row.PaymentFailedAt, "the first failure time is kept");
        failedRow.PaymentFailedInvoiceId.ShouldBe(proration);

        Fake().MakePaid(proration, DateTime.UtcNow);
        await PostOkAsync(Fake().CreateDelivery("evt_proration_retry_paid", "invoice.paid", proration));

        var afterProration = await StoredAsync(open.Tenant.OrganizationId);
        afterProration.PaymentFailedAt.ShouldNotBeNull("the unpaid renewal is still open");
        afterProration.CurrentPeriodEnd.ShouldBe(open.Row.CurrentPeriodEnd);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.ExpiresBefore);

        foreach (var delivery in Fake().Simulate(open.SessionId, FakeCheckoutOutcome.Renew))
        {
            await PostOkAsync(delivery);
        }

        var cleared = await StoredAsync(open.Tenant.OrganizationId);
        cleared.PaymentFailedAt.ShouldBeNull();
        cleared.PaymentFailedInvoiceId.ShouldBeNull();
        cleared.CurrentPeriodEnd.ShouldBe(open.Failed.PeriodEnd);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(open.Failed.PeriodEnd.AddDays(Grace));
    }

    [Fact]
    public async Task ARedeliveredClearingInvoicePaid_RecordsOnePayment_AndChangesNothingTheSecondTime()
    {
        var open = await OpenFailureAsync();
        var payments = await PaymentCountAsync(open.Row.Id);
        var deliveries = Fake().Simulate(open.SessionId, FakeCheckoutOutcome.Renew); // [invoice.paid, customer.subscription.updated]

        await PostOkAsync(deliveries[0]);
        var first = await StoredAsync(open.Tenant.OrganizationId);
        var expires = await ExpiresAsync(open.Tenant.OrganizationId);
        await PostOkAsync(deliveries[0]); // the very same event
        await PostOkAsync(Fake().CreateDelivery("evt_same_invoice_again", "invoice.paid", open.Failed.InvoiceId)); // a new event for the same invoice

        (await PaymentCountAsync(open.Row.Id)).ShouldBe(payments + 1);
        var again = await StoredAsync(open.Tenant.OrganizationId);
        again.PaymentFailedAt.ShouldBeNull();
        again.CurrentPeriodStart.ShouldBe(first.CurrentPeriodStart);
        again.CurrentPeriodEnd.ShouldBe(open.Failed.PeriodEnd);
        (await ExpiresAsync(open.Tenant.OrganizationId)).ShouldBe(expires);
        expires.ShouldBe(open.Failed.PeriodEnd.AddDays(Grace));
    }

    // ---------------------------------------------------------------- the first paid invoice still moves the period

    [Fact]
    public async Task ATrialsFirstPaidInvoice_MovesThePeriodAndTheExpiry()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        var trial = await StoredAsync(tenant.OrganizationId);
        var trialEnd = trial.TrialEndsAt.ShouldNotBeNull();
        trial.CurrentPeriodEnd.ShouldBe(trialEnd);

        await CompleteAsync(sessionId, "trialEnd");

        var row = await StoredAsync(tenant.OrganizationId);
        var provider = (await Fake().GetSubscriptionAsync(row.ProviderSubscriptionId!, Token)).ShouldNotBeNull();
        row.Status.ShouldBe(SubscriptionStatus.Active);
        row.CurrentPeriodStart.ShouldBe(trialEnd);
        row.CurrentPeriodEnd.ShouldBe(provider.CurrentPeriodEnd);
        row.CurrentPeriodEnd.ShouldNotBeNull().ShouldBeGreaterThan(trialEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(provider.CurrentPeriodEnd.ShouldNotBeNull().AddDays(Grace));
    }

    [Fact]
    public async Task ANoTrialFirstPayment_MovesThePeriodAndTheExpiry()
    {
        var (tenant, superAdmin) = await StartAsync();
        var first = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(first, "end"); // the trial is used up

        await SubscribeAsync(tenant, superAdmin, kitchens: 2);

        var row = await LatestAsync(tenant.OrganizationId);
        row.TrialEndsAt.ShouldBeNull("the organization had its Business trial");
        row.Status.ShouldBe(SubscriptionStatus.Active);
        var provider = (await Fake().GetSubscriptionAsync(row.ProviderSubscriptionId!, Token)).ShouldNotBeNull();
        row.CurrentPeriodEnd.ShouldBe(provider.CurrentPeriodEnd);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(provider.CurrentPeriodEnd.ShouldNotBeNull().AddDays(Grace));
    }
}
