using System.Text;
using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Api.Middleware;
using FridgeFork.Application.Billing;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Payments;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Subscription billing: the checkout (<c>/me/billing/*</c>), the signed-in user's subscription (<c>/me/subscription*</c>),
/// the payment-provider webhook (<c>/billing/webhooks/stripe</c>) and, in the Testing environment only, the fake checkout
/// driver. Every <c>/me</c> handler takes the user from the access token. Every response is <c>no-store</c>.
/// </summary>
internal static class BillingEndpoints
{
    public const string BillingTag = "Billing";

    public static RouteGroupBuilder MapBilling(this RouteGroupBuilder v1, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        MapCheckout(v1);
        MapMySubscription(v1);
        MapWithdrawal(v1);
        MapPublicWithdrawal(v1);
        MapRenewal(v1);
        MapAdminBilling(v1);
        MapWebhooks(v1);
        if (environment.IsEnvironment("Testing"))
        {
            MapFakeDriver(v1);
        }

        return v1;
    }

    private static void MapCheckout(RouteGroupBuilder v1)
    {
        var billing = v1.MapGroup("/me/billing")
            .WithTags(BillingTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .RequireRateLimiting(RateLimits.Checkout)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        billing.MapPost("/checkout-quote", async (
                CheckoutQuoteRequest request,
                GetCheckoutQuoteHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken)))
            .WithValidation<CheckoutQuoteRequest>()
            .WithName("GetCheckoutQuote")
            .WithSummary("Price with VAT and the terms for the checkout page")
            .WithDescription(
                "`plan` (`proMonthly` … `premiumYearly`), `methodGroup` (`autoRenew`: card, Klarna, SEPA Direct Debit; " +
                "`prepaid`: MobilePay, bank transfer, yearly plans only — else 400 `code` = `prepaid-yearly-only`) and the " +
                "billing `country` (ISO alpha-2). Returns net, VAT, the rate and the **total** (`amountGross`, show this), " +
                "whether it renews, `startNowText` (the information shown next to Pay: show it exactly; plain text; there is " +
                "no checkbox), `wordingVersion` (send it back), `compensationMayApply` (always false), the free trial " +
                "(`trialDays`: 7 when the account never had one, else 0; `trialEndsAt`: when it would end) and the withdrawal " +
                "deadline for a purchase now. " +
                "403 `feature-disabled` while checkout is off, `plan-managed-by-company` for company members, " +
                "`plan-not-purchasable` for staff; 409 `subscription-exists` while a subscription runs; 400 `code` = " +
                "`billing-country-unsupported` when the provider cannot tax the billing `country` (e.g. `US`, which needs a " +
                "postcode): a user fix, ask for another billing country (nothing was charged); 502 `payment-provider-error` " +
                "only when the provider failed or did not answer; 503 `code` = `tax-not-configured` when the provider's tax " +
                "set-up is incomplete (an operator fix, not transient: show \"checkout temporarily unavailable\", never an " +
                "untaxed price).");

        billing.MapPost("/checkout", async (
                StartCheckoutRequest request,
                StartCheckoutHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(
                    new StartCheckoutCommand(request, context.GetRequestLanguage(), UserAgentOf(context)), cancellationToken)))
            .WithValidation<StartCheckoutRequest>()
            .WithName("StartCheckout")
            .WithSummary("Start a hosted checkout")
            .WithDescription(
                "Every purchase starts at once. Stores the \"start now\" consent with the shown `wordingVersion` (an " +
                "outdated one is 400 `code` = `consent-wording-outdated`: reload the quote). **Auto-renew**: creates " +
                "the payment page (with the free trial when eligible: no charge until `trialEndsAt` of the quote) and returns " +
                "`redirectUrl`: send the browser there. After it the provider returns to " +
                "`/{lang}/checkout/return?session_id=…`; poll `GET /me/subscription` until `status` is `trialing` or " +
                "`active` (or `pendingStart` for a delayed payment), then call `POST /auth/refresh` so the token " +
                "carries the plan. **Prepaid with a trial**: no payment page; the trial starts at once (`trialEndsAt` set, " +
                "`redirectUrl` = the return page): refresh the token. The contract confirmation e-mail, sent at once, has the " +
                "link to pay for the year any time during the trial (reminders follow while it is unpaid); the paid year " +
                "starts when the trial ends, and an unpaid trial ends without access. After that payment the provider returns " +
                "to the same page with its own `session_id` (not `trial_…`): poll until `status` is `active`. Prepaid without a trial: the payment page as above. The payment page pre-selects the profile " +
                "country (else `country`) as the billing address country; the buyer can change it there. Same 400 " +
                "`billing-country-unsupported` / 403 / 409 / 502 / 503 rules as the quote.");
    }

    private static void MapMySubscription(RouteGroupBuilder v1)
    {
        var me = v1.MapGroup("/me/subscription")
            .WithTags(BillingTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        me.MapGet(string.Empty, async (GetMySubscriptionHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetMySubscription")
            .WithSummary("My subscription, payments and refunds")
            .WithDescription(
                "`subscription`: the running one (else the newest ended one, else null) with `status` (`pendingStart`, `trialing`, " +
                "`active`, `cancelAtPeriodEnd`, `ended`, `withdrawn`; by the clock, so a trial whose end has passed is `active` " +
                "or, prepaid and unpaid, `ended`), `renewsAt` (the next charge, always in the future; null also while a payment " +
                "is open) / `endsAt`, the withdrawal deadline and " +
                "`canWithdraw` (show \"Withdraw from contract here\" while true), `canCancel`, `canResume`, `trialEndsAt` (the free " +
                "trial's end, or null; still ahead while `status` is `active` for a prepaid year paid during its trial: free until " +
                "`trialEndsAt`, then paid until `endsAt`), `organizationId` and `quantity` (a company's Business subscription, shown to its " +
                "Owner: all three flags false), `paymentFailedAt` (a charge failed: the provider retries and access " +
                "continues; null otherwise) and `payInvoiceUrl` (while `paymentFailedAt` is set: the provider's https page " +
                "to pay the open invoice with another card; null when unavailable: then point to the Plan page). Plus every " +
                "payment and refund of the account, and `checkoutEnabled`. Only the caller's own data.");

        me.MapPost("/cancel", async (CancelMySubscriptionHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .RequireRateLimiting(RateLimits.Account)
            .AllowPendingLegalAcceptance()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("CancelMySubscription")
            .WithSummary("Stop the renewal (access continues to the period end)")
            .WithDescription(
                "The subscription will not renew; the plan stays until `endsAt` and nothing is refunded (a refund within " +
                "14 days is a withdrawal). Sends a confirmation e-mail. Repeating it is harmless. 409 `no-subscription`, or " +
                "`subscription-not-renewing` for a prepaid year, `organization-subscription` for a company's Business " +
                "subscription. During a free trial nothing is charged and access stays until the trial end. Returns the " +
                "subscription.");

        me.MapPost("/resume", async (ResumeMySubscriptionHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("ResumeMySubscription")
            .WithSummary("Turn the renewal back on")
            .WithDescription(
                "Undoes a cancel while the paid period (or the free trial) still runs, and e-mails the plan, the next charge and " +
                "how to cancel again. Repeating it is harmless (no second e-mail). 409 `no-subscription`, or " +
                "`subscription-not-canceled` (prepaid), `organization-subscription`. Returns the subscription.");
    }

    private static void MapWithdrawal(RouteGroupBuilder v1)
    {
        // The online withdrawal function (CRD art. 11a). Open while legal documents are pending: withdrawing must never
        // wait for a terms re-acceptance.
        var me = v1.MapGroup("/me/subscription/withdraw")
            .WithTags(BillingTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        me.MapGet("/preview", async (GetWithdrawalPreviewHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetWithdrawalPreview")
            .WithSummary("Step 1 of \"Withdraw from contract here\": the refund estimate")
            .WithDescription(
                "What withdrawing the caller's subscription now would refund: `paidGross`, `compensation` (0 unless the " +
                "proportionate-compensation rule applies; `compensationApplied`), `refundAmount`, `currency`, `noPayment` " +
                "(nothing charged yet: it just ends), `withdrawalDeadline`. `canWithdraw` false with `ineligibleCode` " +
                "`withdrawal-period-over` / `withdrawal-not-eligible`, or `alreadyWithdrawn`. The final amount is computed at " +
                "the confirmation. 409 `no-subscription`. Only the caller's own subscription.");

        me.MapPost(string.Empty, async (
                WithdrawMySubscriptionRequest request,
                WithdrawMySubscriptionHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken)))
            .WithValidation<WithdrawMySubscriptionRequest>()
            .RequireRateLimiting(RateLimits.Account)
            .AllowPendingLegalAcceptance()
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("WithdrawMySubscription")
            .WithSummary("Step 2: \"Confirm withdrawal\"")
            .WithDescription(
                "`confirm` must be true. Withdraws from the caller's contract: refunds (in full unless the compensation rule " +
                "applies) to the original payment method, ends the subscription at once, the plan becomes Free and the other " +
                "sessions end (then call `POST /auth/refresh`). Returns the receipt: `receivedAt` (show the date **and time**), " +
                "`status` (`refunded`, `noPayment`, or `received` = the refund is completed by hand by `refundDueBy`), the " +
                "amounts and `ackSentAt` (the e-mail acknowledgement). Repeating it returns the earlier receipt with " +
                "`alreadyReceived` true. During a free trial nothing was paid: `noPayment`, access ends now. 409 " +
                "`withdrawal-period-over`, `withdrawal-not-eligible`, `no-subscription`, `organization-subscription`. Works while " +
                "legal documents are pending.");
    }

    private static void MapPublicWithdrawal(RouteGroupBuilder v1)
    {
        v1.MapPost("/withdrawals", async Task<Results<Accepted<PublicWithdrawalAck>, ProblemHttpResult>> (
                SubmitPublicWithdrawalRequest request,
                SubmitPublicWithdrawalHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.HandleAsync(new SubmitPublicWithdrawalCommand(request, context.GetRequestLanguage()), cancellationToken);
                return result.Outcome == PublicWithdrawalOutcome.TurnstileFailed
                    ? Problems.Create(context, StatusCodes.Status400BadRequest, ProblemTypes.TurnstileFailed, ProblemMessages.TitleTurnstileFailed)
                    : TypedResults.Accepted((string?)null, result.Ack!);
            })
            .WithTags(BillingTag)
            .AllowAnonymous()
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .WithValidation<SubmitPublicWithdrawalRequest>()
            .RequireRateLimiting(RateLimits.Withdrawal)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SubmitPublicWithdrawal")
            .WithSummary("The public withdrawal form (no sign-in)")
            .WithDescription(
                "`name`, `email` (the account's), `contractRef` (from the confirmation e-mail) and the Turnstile token. When " +
                "the reference and the e-mail match a contract, the withdrawal is processed like the online function and the " +
                "acknowledgement goes to the account's e-mail; otherwise it is stored for a person to handle. The answer is " +
                "always 202 with `reference` and `receivedAt` (show the date and time) and never tells whether it matched. " +
                "400 `validation` / `turnstile-failed`; 5 an hour per IP, then 429. Works before launch too.");
    }

    private static void MapRenewal(RouteGroupBuilder v1)
    {
        // The link in the prepaid renewal reminder: a browser navigation, so it answers with redirects only (to the provider's
        // page, or to the web app's plan tab with renew=<reason>). Not in the OpenAPI contract: no client calls it.
        v1.MapGet("/billing/renew", async (
                [FromQuery(Name = "token")] string? token,
                RenewPrepaidHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.HandleAsync(token, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Redirect(result.Location.AbsoluteUri);
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Checkout)
            .ExcludeFromDescription()
            .WithName("RenewPrepaid");

        // The link in the Business checkout e-mail a SuperAdmin sends to an Owner: a browser navigation, so it answers
        // with redirects only (to the provider's page, or to the web app's company page with business=<reason>). Not in the
        // OpenAPI contract: no client calls it.
        v1.MapGet("/billing/business-checkout", async (
                [FromQuery(Name = "token")] string? token,
                StartBusinessCheckoutHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.HandleAsync(token, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Redirect(result.Location.AbsoluteUri);
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Checkout)
            .ExcludeFromDescription()
            .WithName("StartBusinessCheckout");
    }

    private static void MapAdminBilling(RouteGroupBuilder v1)
    {
        var admin = v1.MapGroup("/admin")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("/users/{id:guid}/billing", async Task<Results<Ok<AdminUserBillingDto>, ValidationProblem>> (
                Guid id,
                GetUserBillingHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AdminUserBillingQuery(id);
                if (await ValidationFilter<AdminUserBillingQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetUserBilling")
            .WithSummary("A user's billing records (Admin)")
            .WithDescription(
                "Admin and above (2FA), the user-management reach (403 `cannot-manage-self` / `user-not-manageable`). " +
                "Subscriptions (with provider ids), payments (with `remaining`), refunds (with reason and issuer), the " +
                "\"start now\" consents (stored IP and user agent included) and withdrawal notices (with `calculationJson`, " +
                "plain text). `hasCurrentSubscription`: the role change answers 409 `plan-managed-by-subscription`. 404 " +
                "unknown user. Audited (`billing.viewed`).");

        admin.MapPost("/users/{id:guid}/refunds", async Task<Results<Created<IssueRefundResponse>, ValidationProblem>> (
                Guid id,
                IssueRefundRequest body,
                IssueRefundHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new IssueRefundCommand(id, body);
                if (await ValidationFilter<IssueRefundCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var result = await handler.HandleAsync(command, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/users/{id}/billing", result);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("IssueRefund")
            .WithSummary("Refund a payment for a service defect or as goodwill (Admin)")
            .WithDescription(
                "`paymentId` (must belong to the user in the URL, else 404), `kind` `serviceDefect` | `goodwill`, `amount` " +
                "(2 decimals, up to `remaining`; omit for all of it), `reason` (1–500, required, stored and audited) and " +
                "`endAccess` (also end the subscription now: the plan becomes Free and every session ends). Refunds to the " +
                "original payment method; the customer gets an e-mail. 409 `refund-exceeds-remaining` (with `remaining`) or " +
                "`payment-not-refundable`; 502 `payment-provider-error` (the refund may be unconfirmed: the same request with " +
                "the same `requestId` can be sent again). 201 with the refund (`status` `pending` until the provider " +
                "confirms). Audited (`billing.refund-issued`).");

        admin.MapPost("/withdrawals", async Task<Results<Created<AdminWithdrawalDto>, ValidationProblem>> (
                RecordWithdrawalRequest body,
                RecordWithdrawalHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<RecordWithdrawalRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var result = await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken);
                var location = result.UserId is { } userId
                    ? $"{ApiV1Endpoints.Prefix}/admin/users/{userId}/billing"
                    : $"{ApiV1Endpoints.Prefix}/admin/withdrawals";
                return TypedResults.Created(location, result);
            })
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RecordWithdrawal")
            .WithSummary("Record a withdrawal received by e-mail or post (Admin)")
            .WithDescription(
                "`receivedAt` (when it arrived; not in the future; the 14-day period is checked against it), `contractRef` " +
                "and / or `userId` (the reference must belong to the user when both are given: 400), optional `name` and " +
                "`email`. Processed like the online withdrawal (refund, end, acknowledgement e-mail to the account); a late or " +
                "ineligible notice is stored `rejected`; nothing matching is stored `unmatched`. 201 with the notice. " +
                "Audited (`billing.withdrawal-received`).");

        admin.MapGet("/withdrawals", async Task<Results<Ok<WithdrawalQueueDto>, ValidationProblem>> (
                [AsParameters] WithdrawalQueueParameters parameters,
                ListWithdrawalQueueHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var request = parameters.ToRequest();
                if (await ValidationFilter<WithdrawalQueueRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListWithdrawalQueue")
            .WithSummary("The withdrawal queue (Admin)")
            .WithDescription(
                "Notices that need a person: `unmatched`, or `received` with the refund not done (`overdue` once past " +
                "`refundDueBy`). `overdueOnly=true` keeps the overdue ones. Oldest first; `page` (default 1), `pageSize` " +
                "1–100 (default 25). Audited.");
    }

    /// <summary>Query string of <c>GET /admin/withdrawals</c>.</summary>
    internal readonly record struct WithdrawalQueueParameters(
        [FromQuery(Name = "overdueOnly")] bool? OverdueOnly,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize)
    {
        public WithdrawalQueueRequest ToRequest() => new(OverdueOnly ?? false, Page ?? 1, PageSize ?? 25);
    }

    private static void MapWebhooks(RouteGroupBuilder v1)
    {
        // Server-to-server: anonymous (the signature is the authentication), the raw body, no rate limit, outside /me and
        // /admin (so the legal-acceptance gate never applies), and not in the OpenAPI contract (no client calls it).
        v1.MapPost("/billing/webhooks/stripe", async Task<Results<Ok<PaymentWebhookAck>, ValidationProblem>> (
                HttpContext context,
                HandlePaymentWebhookHandler handler,
                CancellationToken cancellationToken) =>
            {
                using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
                var request = new PaymentWebhookRequest(
                    await reader.ReadToEndAsync(cancellationToken),
                    context.Request.Headers["Stripe-Signature"].FirstOrDefault());
                if (await ValidationFilter<PaymentWebhookRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                var outcome = await handler.HandleAsync(request, cancellationToken);
                return TypedResults.Ok(new PaymentWebhookAck(outcome));
            })
            .AllowAnonymous()
            .ExcludeFromDescription()
            .WithName("ReceiveStripeWebhook");
    }

    private static void MapFakeDriver(RouteGroupBuilder v1)
    {
        // Testing only (never mapped elsewhere): drives the fake provider so E2E and integration tests can finish a checkout.
        // The deliveries go through the real webhook handler, signature included.
        v1.MapPost("/billing/fake/checkout/{checkoutId}/complete", async Task<Results<Ok<FakeCheckoutResult>, ProblemHttpResult>> (
                string checkoutId,
                FakeCheckoutCompleteRequest? request,
                FakePaymentGateway fake,
                BillingOptions options,
                HandlePaymentWebhookHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (options.Provider != BillingProvider.Fake)
                {
                    return Problems.NotFound(context);
                }

                IReadOnlyList<FakeWebhookDelivery> deliveries;
                try
                {
                    deliveries = fake.Simulate(checkoutId, request?.Outcome ?? FakeCheckoutOutcome.Paid, request?.VatNumber);
                }
                catch (KeyNotFoundException)
                {
                    return Problems.NotFound(context);
                }
                catch (InvalidOperationException)
                {
                    var (type, title) = ProblemTypes.ForStatus(StatusCodes.Status409Conflict);
                    return Problems.Create(context, StatusCodes.Status409Conflict, type, title);
                }

                var outcomes = new List<PaymentWebhookOutcome>(deliveries.Count);
                foreach (var delivery in deliveries)
                {
                    outcomes.Add(await handler.HandleAsync(new PaymentWebhookRequest(delivery.Body, delivery.Signature), cancellationToken));
                }

                return TypedResults.Ok(new FakeCheckoutResult(deliveries.Count, outcomes));
            })
            .AllowAnonymous()
            .ExcludeFromDescription()
            .WithName("CompleteFakeCheckout");
    }

    private static string? UserAgentOf(HttpContext context) => context.Request.Headers.UserAgent.FirstOrDefault();
}

/// <summary>The webhook acknowledgement (any 2xx stops the provider's retries).</summary>
/// <param name="Outcome">What happened to the delivery.</param>
internal sealed record PaymentWebhookAck(PaymentWebhookOutcome Outcome);

/// <summary>Testing only: what the fake provider should do with the checkout.</summary>
/// <param name="Outcome">
/// <c>paid</c> (default), <c>pending</c>, <c>asyncSucceeded</c>, <c>asyncFailed</c>, <c>renew</c>, <c>end</c>,
/// <c>failNextRefund</c>, <c>trialWillEnd</c> (the 3-day reminder of a free trial), <c>trialEnd</c> (the trial ends: first
/// charge, or the end when it was cancelled), <c>paymentFailed</c> (the next charge fails: an open invoice with a hosted pay
/// URL and <c>invoice.payment_failed</c>; repeat it for a provider retry; <c>renew</c> then pays it, <c>end</c> gives up).
/// </param>
/// <param name="VatNumber">
/// What the buyer types in the page's VAT number field (<c>paid</c> or <c>pending</c> of a Business checkout), or null. 409 when
/// the page shows no such field (the customer has a number already) or refuses the number.
/// </param>
internal sealed record FakeCheckoutCompleteRequest(FakeCheckoutOutcome? Outcome, string? VatNumber = null);

/// <summary>Testing only: the deliveries the fake sent through the webhook handler.</summary>
/// <param name="Deliveries">How many webhook events were delivered.</param>
/// <param name="Outcomes">The handler's outcome for each, in order.</param>
internal sealed record FakeCheckoutResult(int Deliveries, IReadOnlyList<PaymentWebhookOutcome> Outcomes);
