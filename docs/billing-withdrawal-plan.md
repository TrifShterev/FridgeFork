<!-- Source of truth for the subscription billing + withdrawal/refund round (feature/subscription-billing). Legal texts and rules here are DRAFT and need lawyer review before production. -->

> **Superseded in part (2026-12-13)** by `docs/plans-pricing-update-plan.md`: prices are now VAT-inclusive Stripe prices per region (lookup keys `*_eu` / `*_bg`), every paid plan has a 7-day trial, the "start now" deferred-start path is removed (consent still logged, withdrawals still refund in full), and Business is billed per kitchen through a SuperAdmin checkout link. The withdrawal and refund model below is unchanged.
# Subscription billing, cancellation, withdrawal and refunds (Stripe)

## Context

The request assumes existing payment and mobile code. Neither exists.
- **Payments.** There is no payment provider. A user "requests" a plan (`PUT /me/plan-request` → `ApplicationUser.RequestedPlan`). An admin grants it by hand (`PUT /admin/users/{id}/role` → role + `ProExpiresAt`).
- **Downgrades.** The only self-service step is the downgrade `PUT /me/plan` (`ChangeMyPlan.cs`), and it takes effect at once.
- **Docs.** `docs/implementation-plan.md:502` already lists "Stripe Checkout + webhook that sets Pro and ProExpiresAt" as the follow-up.
- **Mobile.** There is no React Native app.
- **Prices.** They are in `PlansOptions` (`Plans.cs`): Pro €4.99/mo or €53.89/yr, Premium €99/mo or €1,068/yr. They are shown "excl. VAT".

So this round adds the real payment layer and builds withdrawal and refunds into it. Entitlements keep using the roles + `ProExpiresAt` + capabilities path, so no second subscription system appears.

**User decisions (2026-11-29):**
- **Provider:** Stripe Billing, with a Fake gateway for tests and E2E.
- **Mobile:** server-side only. A `Provider` column leaves room for App Store and Google Play later.
- **"Start now" box is TICKED by default** (user decision, which overrides "initially unticked" in the original brief). If the customer unticks it, access and the first charge start after the 14-day withdrawal period (`trial_end`).
  - **Legal consequence, built into the rules:** a pre-ticked box is not an "express request" (CRD art. 7(3)/8(8); Commission CRD guidance; CJEU C-673/17 *Planet49* on pre-ticked boxes). So while the box starts ticked, **no compensation is ever deducted**, and every withdrawal refunds in full.
  - The default is a config switch, `Billing:Withdrawal:StartNowDefaultTicked` (default `true`). Each consent row stores the box's initial state. Compensation can apply only to consents given with the switch set to `false`, meaning the customer ticked the box themselves. There is no override for this rule.
- **VAT:** Stripe Tax, with prices shown including VAT.
- **Real Stripe build:** set up the real Stripe integration in this round (Wave S: CLI, `stripe agent setup`, `stripe_implementation_planner`, test-mode products and keys).
- **Payment methods.** Checked against Stripe docs on 2026-11-29; MobilePay and customer_balance cannot recur in Checkout subscription mode.

  | Group | Methods | Plans | Stripe mode | Renewal |
  |---|---|---|---|---|
  | **Auto-renewing** | Debit/credit card, Klarna, SEPA Direct Debit | Pro and Premium, monthly and yearly | Checkout `mode=subscription` | automatic |
  | **Prepaid year** | MobilePay, bank transfer (EUR virtual IBAN, `customer_balance` / `eu_bank_transfer`) | yearly only | Checkout `mode=payment` | none: a reminder email with a new pay link before expiry |

  Each prepaid purchase is a new contract, so it gets its own 14-day withdrawal window.

## Legal model (built in, configurable; every point needs lawyer review before production)

- **Classification.** A FridgeFork subscription is a contract for a **digital service** (Directive 2019/770 art. 2(2); CRD 2011/83/EU art. 2(16)). Finland implements it in the Consumer Protection Act (KSL 38/1978) ch. 6 (distance selling) and ch. 5a (digital content and services). It is **not** "digital content not on a tangible medium", so the art. 16(m) loss of the withdrawal right does not apply. Instead, **art. 14(3)** applies: if the consumer expressly asked for an early start, they owe an amount *proportionate to what was supplied*.
- **No compensation without consent and information.** The consumer owes nothing for the period already supplied when either holds (art. 14(4)(a)):
  - the trader did not give the art. 6(1)(h)/(j) information, or
  - the consumer did not expressly ask for the service to start during the withdrawal period (art. 7(3)/8(8)).
- **Fully performed.** Art. 16(a) "fully performed" never applies within 14 days to a monthly or yearly period, so the right stays.
- **Three distinct processes:**
  1. **Cancellation.** It stops renewal (`cancel_at_period_end`). Paid access continues until `ProExpiresAt`. There is no refund.
  2. **Statutory withdrawal.** It must be sent within 14 days of contract conclusion. Access ends. The refund is the payment minus the permitted compensation, paid within 14 days (art. 13) through the original payment method.
  3. **Service-defect refund.** This is the Directive 2019/770 art. 14 price reduction or termination. An admin issues it as a full or partial amount with a reason. It is separate from the 14-day window.
- **Online withdrawal function** (CRD art. 11a, added by Directive 2023/2673, applies from 19 June 2026):
  - a "Withdraw from contract here" button, shown for as long as the period runs;
  - a second step, "Confirm withdrawal";
  - an acknowledgement on a durable medium (email), with the date and time of receipt.
- **Scope.** Only consumer subscriptions qualify. Company members and staff are excluded. The right covers the initial contract only, not renewals.

## Configuration (read lazily in `Program.cs`, like `Limits:*`)

```
Billing:Provider                    Fake | Stripe          (default Fake; Testing = Fake)
Billing:CheckoutEnabled             false                  (false → today's request-a-plan flow stays unchanged)
Billing:Stripe:SecretKey / WebhookSecret                   (user-secrets / env only)
Billing:Stripe:Prices:{ProMonthly,ProYearly,PremiumMonthly,PremiumYearly}   price ids (tax_behavior=exclusive)
Billing:Stripe:AutomaticTax         true
Billing:Withdrawal:PeriodDays       14
Billing:Withdrawal:TimeZone         Europe/Helsinki
Billing:Withdrawal:ProportionateCompensationEnabled   false   (off everywhere until legal sign-off)
Billing:Withdrawal:StartNowDefaultTicked              true    (pre-ticked → consents never qualify for compensation)
Billing:Withdrawal:ApprovedConsentWordingVersions     ["2026-12-01"]
Plans:DisplayVatRatePercent         25.5                   (display estimate for /plans; exact VAT at checkout)
```
Start-up makes no Stripe calls, because the OpenAPI build runs `Program.cs`.

## Data model (domain-data): `Domain/Billing/*`, EF configs, migration `Billing_SubscriptionsWithdrawals`

- **`Subscription`**:
  - `Id`, `UserId`, `Provider` (Stripe/Fake; AppStore/GooglePlay reserved), `ProviderCustomerId`, `ProviderSubscriptionId` (unique, null for prepaid), `ProviderCheckoutId`
  - `RenewalMode` (AutoRenew/Prepaid), `PaymentMethodType` (card/klarna/sepa_debit/mobilepay/bank_transfer), `ServiceStartsAt` (deferred start for an unticked prepaid purchase = withdrawal deadline)
  - `Tier` (Pro/Premium), `Period` (Monthly/Yearly), `Status` (PendingStart/Active/CancelAtPeriodEnd/Ended/Withdrawn)
  - `ContractConcludedAt`, `ServiceStartedAt`, `CurrentPeriodStart`, `CurrentPeriodEnd`, `CanceledAt`, `WithdrawalDeadline`
- **`SubscriptionPayment`**:
  - `ProviderInvoiceId` (unique), `ProviderPaymentRef`, `PeriodStart`, `PeriodEnd`, `PaidAt`
  - amounts: `AmountNet`, `Vat`, `AmountGross` as `decimal(19,4)`, plus `Currency`
  - `RefundedAmount`, `IsInitial`
- **`ImmediateStartConsent`** (append-only):
  - who and when: `UserId`, `CheckoutId`, `Ticked`, `InitiallyTicked` (the box's default when shown), `ConsentedAt`
  - wording: `WordingVersion`, `WordingTextHash`, `Language`
  - terms of the purchase: `Tier`, `Period`, `QuotedGross`, `Currency`
  - request data: `Ip`, `UserAgent`
  - `SubscriptionId` (linked when the webhook arrives), `ConfirmationSentAt` (proof of the art. 8(7)(b) durable-medium confirmation)
- **`WithdrawalRequest`**:
  - what was received: `SubscriptionId?`, `UserId?`, `Channel` (Account/PublicForm/AdminRecorded), `ReceivedAt`, `Name`, `Email`, `ContractRef`
  - outcome: `Status` (Received/Refunded/NoPayment/Unmatched/Rejected), `CompensationAmount`, `RefundAmount`, `CalculationJson` (inputs and rule outcomes), `AckSentAt`, `RefundDueBy`
- **`Refund`**: `PaymentId`, `Kind` (Withdrawal/ServiceDefect/Goodwill), `Amount`, `Reason`, `InitiatedBy`, `ProviderRefundId`, `Status` (Pending/Succeeded/Failed), `CreatedAt`, `CompletedAt`.
- **`PaymentWebhookEvent`**: `ProviderEventId` (unique, for idempotency), `Type`, `ReceivedAt`, `ProcessedAt`, `Error`.
- **Pure domain logic**, with no I/O:
  - `WithdrawalCompensation.Calculate(paidGross, periodStart, periodEnd, serviceStartedAt, noticeAt)`:
    - `elapsed / periodLength` on actual UTC ticks, so real month and year lengths and leap years are exact;
    - all `decimal` arithmetic;
    - compensation is **rounded down** to the cent (in the consumer's favour); refund = paid − compensation.
  - `WithdrawalWindow.Deadline(concludedAt, days, tz)`: the end of day 14 in Helsinki time, moved to the next weekday if it falls on a Saturday or Sunday (Reg. 1182/71).
- **No cascade delete from users.** Billing rows survive account erase (accounting retention). Erasure anonymises `Ip` and `UserAgent` on consents.
- Apply the migration to the dev database **and** `FridgeFork_E2E`.
- **Store** (W2b): `BillingStore` implements `IBillingStore` and is registered in `AddPersistence()`.

## Backend (application-api): `Application/Billing/**`, `Infrastructure/Payments/**`, `Api/Endpoints/BillingEndpoints.cs`

**Ports** (`Application/Abstractions/Billing`):
- `IPaymentGateway`:
  - `CreateCheckoutAsync(user, tier, period, methodGroup, startImmediately, consentId, country)` returns a URL.
    - **Auto-renewing:** `mode=subscription`, `payment_method_types=[card, klarna, sepa_debit]`. When not starting now, `trial_end` = withdrawal deadline.
    - **Prepaid:** `mode=payment` with the yearly amount, `payment_method_types=[mobilepay, customer_balance]` (`eu_bank_transfer`). When not starting now, the payment is taken at once and access starts at `ServiceStartsAt`; withdrawing before then gives a full refund.
    - The planner in Wave S may prefer a Dashboard `payment_method_configuration` over hard-coded types.
    - **Klarna with `trial_end`:** verify this combination in test mode during Wave S. If it fails, Klarna buyers must tick the box or pick another method, and the UI says so.
  - `QuoteAsync(tier, period, country)` (Stripe Tax calculation)
  - `CancelAtPeriodEndAsync`, `ResumeAsync`, `CancelNowAsync`, `ChangeTierAsync`
  - `RefundAsync(paymentRef, amount, idempotencyKey)`
  - `ParseWebhook(body, signature)`
- `IBillingStore`.

**Implementations:**
- `StripePaymentGateway` (Stripe.net; the version goes in `Directory.Packages.props`).
- `FakePaymentGateway` (deterministic VAT table; completes checkout through a Testing-only endpoint).
- `AddPayments()` picks one from `Billing:Provider`.

**Handlers** (one per use case, each with a FluentValidation validator):
- `GetCheckoutQuote`, `StartCheckout`:
  - stores `ImmediateStartConsent` with `Ticked` true or false, the wording version, a hash of the wording text and the quote;
  - rejects company members, staff and anyone who already has an active subscription.
- `HandleStripeWebhook`, idempotent by event id. Events handled:
  - `checkout.session.completed` → Subscription
  - `invoice.paid` → Payment, and `SetRoleAsync(tier, ProExpiresAt = period end, clearPlanRequest: true)`
  - `customer.subscription.updated/deleted`
  - `charge.refunded` and `refund.updated` → Refund status
  - **Delayed methods** (SEPA, bank transfer):
    - `checkout.session.async_payment_succeeded` / `_failed`, `payment_intent.succeeded` (prepaid), `invoice.payment_failed`;
    - access starts **only when the payment has succeeded**, never on session completion alone;
    - a partly funded bank transfer gives no access, and Stripe keeps the balance on the customer.
- `SendPrepaidRenewalReminders`: a `BackgroundService` (off by default, `Billing:RenewalReminders:Enabled`) that emails a pay link 14 and 3 days before `ProExpiresAt` for prepaid years. It must not touch the database during the OpenAPI build, so it starts with a delay and is gated by the option.
- `CancelMySubscription`, `ResumeMySubscription`. Cancel keeps the role and `ProExpiresAt`. Both send an e-mail (resuming: since 2027-01-01).
- `GetMySubscription`, which returns status, renewal date, `canWithdraw`, the deadline, payments and refunds.
- `WithdrawMySubscription` (step 2 confirm) and `SubmitPublicWithdrawal` (Turnstile; it matches by contract ref + email, and anything unmatched is stored for the admin queue). Both share `WithdrawalProcessor`:
  1. Check eligibility (consumer, before the deadline, initial contract).
  2. If nothing has been paid yet (deferred start): cancel → `NoPayment`.
  3. Otherwise apply the compensation rule. The **deduction is used only if all of these hold**, otherwise it is 0:
     - the option is enabled;
     - the consent is ticked and dated before `ServiceStartedAt`;
     - the consent was **not** pre-ticked (`InitiallyTicked == false`), so it counts as an express request;
     - the wording version is approved;
     - `ConfirmationSentAt` is set.
  4. `RefundAsync`, then `CancelNowAsync`.
  5. Role → User and `ProExpiresAt` null, then end the sessions.
  6. Send the acknowledgement email, audit the action, and set `RefundDueBy` = ReceivedAt + 14 days.
- **Admin** (Admin+, every action writes `AuditLog`):
  - list a user's billing;
  - `IssueRefund` (ServiceDefect/Goodwill, full or partial ≤ remaining, reason required, optional end access);
  - `RecordWithdrawal` (received by email or post, with its received-at time);
  - the withdrawal queue (unmatched or overdue).
- **Changes to existing flows:**
  - **`ChangeMyPlanHandler`**: a user with an active subscription goes through the gateway. Free → cancel at period end. Premium → Pro → change scheduled for renewal. Manually granted plans behave as today.
  - **`ChangeUserRoleHandler`**: returns 409 `plan-managed-by-subscription` for a user with an active subscription, unless the admin cancels the subscription first.
- **Emails** (static bg/en/fi classes, like `PasswordResetEmail`):
  - `SubscriptionConfirmationEmail`, the art. 8(7) durable confirmation. It contains:
    - plan, total incl. VAT, period, renewal and cancellation terms;
    - the withdrawal info, a link to the withdrawal function and the model withdrawal form;
    - the consent statement, or the deferred-start date.
  - `CancellationConfirmedEmail`
  - `WithdrawalReceivedEmail` (with the date and time of receipt)
  - `RefundIssuedEmail` (with the compensation breakdown)
- **Endpoints**:
  - `GET /plans`: add `PriceInclVat` and `MonthlyEquivalentInclVat` to `PlanPriceDto`.
  - `POST /me/billing/checkout-quote`, `POST /me/billing/checkout`, `GET /me/subscription`, `POST /me/subscription/cancel`, `POST /me/subscription/resume`, `POST /me/subscription/withdraw`.
  - `POST /withdrawals` (public, rate-limited).
  - `POST /billing/webhooks/stripe` (anonymous, raw body, signature verified, excluded from `LegalAcceptanceMiddleware`).
  - `GET /admin/users/{id}/billing`, `POST /admin/users/{id}/refunds`, `POST /admin/withdrawals`, `GET /admin/withdrawals`.
  - Testing-only: `POST /billing/fake/checkout/{id}/complete`.
  - Expose `checkoutEnabled` on `/plans` or capabilities.
  - Regenerate `openapi/v1.json`.
- **Legal version:**
  - add a `LegalDocuments.History` entry (Terms: plans and payments, cancellation, withdrawal, compensation, defects);
  - bump `CurrentVersion`;
  - re-seed E2E.

## Frontend: `web/src/features/billing/*`, plus `pro/`, `account/PlanTab.tsx`, `admin/`, `legal/`

- **Plans page.** `ProPage` and `PlanChoiceCards` show prices incl. VAT ("incl. VAT 25.5 %, final VAT at checkout"). When `checkoutEnabled`, "Request plan" becomes "Subscribe" → `/:lang/checkout?plan=…`. The sign-up plan step continues to checkout too.
- **`CheckoutPage`**:
  - billing country, then the quote (net, VAT, **total**), period and renewal terms;
  - the payment-method group, shown as radio cards:
    - "Renews automatically — card, Klarna, SEPA Direct Debit";
    - "Pay once for a year — MobilePay, bank transfer" (yearly only; says there is no auto-renewal and that a bank transfer activates when the money arrives);
  - a ToS link, the withdrawal info and the model form link;
  - a **separate** box "Start my subscription now…". It is **ticked by default** (it reads `startNowDefaultTicked` from the quote response, never hard-coded). Its text explains the early start and the withdrawal right. The proportionate-compensation sentence appears only when the server says compensation can apply. When the customer unticks it, the start date shown is the day after the deadline;
  - Pay → redirect to Stripe, then `/checkout/return`, which polls `GET /me/subscription` and refreshes the token and `/me`.
- **`PlanTab`**:
  - subscription status and the renewal or end date;
  - Cancel / Resume;
  - while `canWithdraw`, a **"Withdraw from contract here"** button. It opens a two-step dialog that shows the refund estimate and a **"Confirm withdrawal"** button, then a receipt with a timestamp;
  - the payments and refunds history.
- **Public `/:lang/withdraw` page:** name, email and contract reference (from the confirmation email), with Turnstile and the model withdrawal form text. Link it from the footer `LegalLinks`.
- **Admin `UsersPage`:** a user billing panel (payments, refund form with kind, amount and reason, record withdrawal). Add a withdrawals queue page.
- **Rules:** i18n keys in bg/en/fi; `data-cy="billing-*"` on everything interactive; CSS Modules with tokens; follow the PlansDesktop/Mobile and AccountDesktop/Mobile screens.
- **Terms:** update the `legal.terms.sections.*` texts, bump `legalVersion.ts`, and mark every text "draft — needs legal review".

## Wave S results (2026-11-29). These override the backend details above where they differ.

- **Planner** (`stripe tools plan`, guide `iguide_61VqZhEtmg83MPUl8413oEvpVPlq5`, accepted). Saved in `.local/stripe/plan-*.json`. It confirms the design:
  - hosted Checkout in subscription mode;
  - `checkout.session.completed`, `invoice.paid` and `invoice.payment_failed` drive provisioning;
  - flat-rate pricing, pay up front, custom management through the API, Smart Retries with Stripe's emails, Stripe Tax with collection.
- **Planner points we adopt:**
  - `subscription_data[billing_mode][type]=flexible` on every subscription;
  - Checkout URLs are short-lived, so links in emails (prepaid renewal reminder) go to our endpoint `GET /billing/renew?token=…`, which creates a fresh session;
  - Smart Retries and failed-payment emails turned on in the Dashboard.
- **Planner points we do not adopt:**
  - **Managed Payments:** it takes over tax, compliance and support, which conflicts with our own withdrawal flow and the Stripe Tax decision;
  - **Adaptive Pricing:** refunds and compensation stay in EUR.
- **Sandbox findings** (account "FridgeFork sandbox"):
  - **`payment_method_types` is removed for Checkout Sessions** (changelog 2026-09-30). Use **`allowed_payment_method_types`**.
  - **Managed Payments is ON by default** on the account. Every session must pass `managed_payments[enabled]=false`, and the user should also turn it off in the Dashboard (Settings → Managed Payments).
  - **Bank transfer** `eu_bank_transfer[country]` must be one of DE/FR/IE/NL (the country of the virtual IBAN). Use **NL**, configurable as `Billing:Stripe:BankTransferCountry`. A bank-transfer session needs an existing `customer`, so create the Stripe Customer before checkout and store its id on the user's subscription row.
  - **Verified in sessions:**
    - subscription mode accepts `[card, klarna, sepa_debit]`;
    - Klarna + `trial_end` and SEPA + `trial_end` both create sessions (whether a Klarna trial completes still has to be tested by hand in the browser);
    - payment mode accepts `[mobilepay, customer_balance]`;
    - `automatic_tax[enabled]=true` works.
- **Catalogue:** created by `docs/billing/stripe-setup.ps1`, which can be re-run and uses `-Live` for live mode.
  - Products: Pro `prod_Vid1CZ4i4XLZSa` and Premium `prod_Vid13d6LiDYEEk`, tax code `txcd_10103000`.
  - Lookup keys: `pro_monthly`, `pro_yearly`, `premium_monthly`, `premium_yearly` (recurring), and `pro_yearly_prepaid`, `premium_yearly_prepaid` (one-time, for `mode=payment`).
  - Config uses **lookup keys**, not price ids: `Billing:Stripe:LookupKeys:*`.
- **Secrets:** `Billing:Stripe:SecretKey` is set in user-secrets. `WebhookSecret` comes later from `stripe listen`.

## Wave S: Stripe setup (orchestrator with the user, before any code)

Business context for Stripe: www.fridgefork.com, "The app creates food recipes and menus based on what is in your fridge". Product: **Billing**. This machine has Node 24 and npm 11; the Stripe CLI is **not** installed.

1. **Install the CLI:** `npm install -g @stripe/cli`, then check `stripe --version`.
2. **Log in:** `stripe login`. This pairs with the account in a browser, so **the user runs it** (`! stripe login`).
3. **Agent setup:** `stripe agent setup` installs the Stripe agent plugin/skills and MCP for Claude Code. If its MCP tools don't show up in this session, restart Claude Code. The Stripe connector currently needs authorization; the user does that through `/mcp` or the claude.ai connector settings.
4. **Run the planner:** call the `stripe_implementation_planner` MCP tool with the business context above. There is no existing integration, so it produces a fresh plan.
   - Compare its output with this plan. Adopt its best practices where they differ, for example: lookup keys instead of price ids, Checkout Session settings, Customer Portal, Entitlements, Stripe Tax setup, webhook event list.
   - Write the differences into `docs/billing-withdrawal-plan.md` and update this plan's backend section before Wave 2.
5. **Test-mode objects**, created with the CLI and recorded as a script in `docs/billing-withdrawal-plan.md` so they can be recreated in live mode:
   - **Products and prices:** Products `FridgeFork Pro` and `FridgeFork Premium`. Four recurring EUR Prices with `tax_behavior=exclusive` and lookup keys `pro_monthly`, `pro_yearly`, `premium_monthly`, `premium_yearly`. Amounts come from `PlansOptions`: 4.99, 53.89, 99.00, 1068.00. Config switches to `Billing:Stripe:LookupKeys:*`.
   - **Stripe Tax:** head office FI and FI registration. This is a Dashboard step done by the user.
   - **Payment methods:** in the Dashboard (a user step), turn on cards, Klarna, SEPA Direct Debit, MobilePay and Bank transfers (EUR, FI account). Check that each appears in a test Checkout Session.
  - **Customer Portal:** only payment-method updates and invoice history. Cancellation and withdrawal stay in FridgeFork, so the legal flow has one owner; the webhook still syncs anything changed in the portal.
6. **API keys (test mode only in this round).** The user puts them into user-secrets so they never pass through the chat or the repo:
   `dotnet user-secrets set "Billing:Stripe:SecretKey" "sk_test_…" --project src/FridgeFork.Api`.
   - **Local webhooks:** `stripe listen --forward-to http://localhost:<api-port>/api/v1/billing/webhooks/stripe` prints a `whsec_…`. Store it the same way as `Billing:Stripe:WebhookSecret`.
   - Hosted Checkout needs no publishable key.
   - **Production:** a restricted key that can only write to Checkout, Subscriptions, Refunds and Customers, kept in Container Apps secrets.

## Waves (orchestrator dispatches; main checkout, one dotnet agent at a time; qa-test alone at the end)

0. **Orchestrator:**
   - `git checkout main && git checkout -b feature/subscription-billing`;
   - in `AGENTS.md`, give `src/FridgeFork.Infrastructure/Payments/**` to application-api;
   - write `docs/billing-withdrawal-plan.md` (this plan plus the legal analysis and open issues);
   - save the progress memory.
1. **domain-data:** entities, enums, `WithdrawalCompensation`, `WithdrawalWindow`, configs, migration.
2. **application-api:** ports, options, gateways, handlers, emails, endpoints, middleware exclusions, legal version, OpenAPI.
   - **2b. domain-data:** `BillingStore`; apply the migration to dev and E2E; an E2E seed user with a subscription.
3. **frontend:** run `generate:api`, then build the screens above; lint and typecheck.
4. **qa-test** (Sonnet 5.5, only touched or new specs; see below).
5. **Orchestrator:** the final summary (changes, migration, API, UI, test results, deployment, open issues). Commit only when asked.

## Verification (qa-test writes; the user runs full suites)

- **Unit (`Application.Tests`):**
  - `WithdrawalCompensationTests` theory across {Pro, Premium} × {monthly, yearly} × elapsed {0, 1 s, 3 d, 13 d 23 h}. Also: Feb/leap-year periods, rounding in the consumer's favour, and compensation + refund = paid.
  - Rule gates: option off, unticked, **pre-ticked (`InitiallyTicked`)**, consent after start, unapproved wording, no confirmation → 0.
  - `WithdrawalWindowTests`: DST, a weekend roll-over, after the deadline → ineligible.
  - Eligibility: company member, staff, renewal invoice, deferred start → NoPayment.
  - Webhook mapping and idempotency.
- **Integration (Fake gateway, `-DbGroup` of the new class):**
  - checkout stores the consent;
  - a fake signed webhook → role + `ProExpiresAt`, and a replay is a no-op;
  - cancel keeps access;
  - withdraw → refund, role removed, ack email in the pickup folder;
  - public form matched and unmatched;
  - admin full and partial defect refund, with an audit row;
  - IDOR on another user's subscription; guest 401; 409 on an admin role change; existing `ChangeMyPlan` and `RequestPlan` tests still green.
  - **Method groups (Fake gateway):**
    - the prepaid group is rejected for monthly plans (400);
    - a prepaid MobilePay year → access, no renewal, reminder email sent;
    - a delayed SEPA or bank-transfer payment gives no access until it succeeds;
    - an async payment failure → no access;
    - a prepaid withdrawal before `ServiceStartsAt` → full refund.
- **Cypress component:** `CheckoutPage` (box ticked by default, unticking shows the deferred date, total incl. VAT, compensation sentence hidden when the server says it can't apply), `PlanTab` subscription states, the two-step withdraw dialog, the admin refund form.
- **E2E:** `billing-checkout-withdraw.cy.ts`. A Pro yearly fake checkout → Pro active → withdraw → refund shown → back to Free. A Premium monthly cancel → access kept.
- Commands: `dotnet test ... --filter "FullyQualifiedName~Billing|Withdrawal"`, `e2e-local.ps1 -Spec cypress/e2e/billing-*.cy.ts`, `component.ps1 -Spec 'Checkout*'`.
- **Real Stripe test mode** (manual, run by the orchestrator with the user after Wave 3). Run the dev API with `Billing:Provider=Stripe` and `CheckoutEnabled=true`, with `stripe listen` running.
  - **Pro monthly, box ticked:** card `4242 4242 4242 4242`. Expect `invoice.paid` → Pro on `/me`.
    - Withdraw on day 0 → refund = full amount.
    - With the compensation switch on, the box still pre-ticked, and a test clock at +3 days: the refund is still the **full** amount.
    - Set `StartNowDefaultTicked=false` and have the buyer tick the box themselves. Withdraw at +3 days → partial refund = paid − proportionate compensation, visible in the Stripe Dashboard.
  - **Premium yearly, box unticked:** the subscription is in `trial_end`, so there is no charge and no access. Withdraw → no payment. A second run moves a **test clock** past the deadline: charge happens → Premium active → the withdraw button is gone.
  - **Cancel:** `cancel_at_period_end` and access kept. Move the test clock past the period end → `customer.subscription.deleted` → Free.
  - **Admin partial defect refund** → `charge.refunded` → refund status Succeeded.
  - `stripe trigger` replays of the same event id are no-ops.
  - **Each method in test mode:**
    - card `4242…`;
    - Klarna test flow;
    - SEPA test IBAN `AT611904300234573201` (succeeds after a delay) and `AT861904300235473202` (fails → no access);
    - MobilePay test redirect (Premium yearly prepaid);
    - bank transfer funded with `stripe test_helpers customers fund_cash_balance`: a partial amount → no access, then the full amount → access.
  - **Refunds by method:** a withdrawal refund on each method; the bank-transfer refund asks for the customer's bank details.

## Deployment notes (for the final summary)

- **Stripe:**
  - create the 4 Prices (EUR, tax-exclusive) and turn Stripe Tax on (FI registration, OSS);
  - **Stripe Tax registrations are required, or VAT is 0 % everywhere** (found in the sandbox test 2026-11-30): add TWO registrations for FI: `standard` (`country_options[fi][standard][place_of_supply_scheme]=standard`) and `oss_union`. Verify with a tax calculation per country (FI 25.5 %, DE 19 %, BG 20 %, …). Head office FI and default tax code `txcd_10103000`, tax behaviour exclusive.
  - create a webhook endpoint for the 6 events;
  - set `Billing__Stripe__*` secrets in Container Apps.
- **Switches:** keep `Billing:CheckoutEnabled=false` until legal sign-off, and `ProportionateCompensationEnabled=false` until the wording and calculation are approved.

## Outstanding legal and technical issues (go in the docs and the final summary)

- **Lawyer review needed** of:
  - **the pre-ticked "start now" box.** As built, it forfeits compensation, and FridgeFork refunds in full. To deduct compensation, set `StartNowDefaultTicked=false` once a lawyer approves the wording;
  - the consent and information wording;
  - whether "initial contract only" is right, and how a Pro → Premium upgrade counts (default: an amendment, no new window);
  - the weekend/holiday deadline rule (Finnish public holidays are not modelled);
  - treating every self-service buyer as a consumer.
- **Payment-method risks:**
  - **Klarna:** the Consumer Credit Directive 2023/2225 applies from 20 Nov 2026, and Klarna is the lender. A withdrawal from the service also ends the linked credit (CRD art. 15). Klarna and Stripe handle the credit side, but our withdrawal text must mention it.
  - **Bank-transfer refunds:** they depend on the customer providing bank details. The 14-day refund deadline still runs, so the admin queue flags overdue refunds.
  - **MobilePay:** if Stripe adds recurring support, MobilePay can move into the auto-renewing group.
- **Not built in this round:**
  - App Store and Google Play: Apple runs its own refunds; IAP webhooks are not built;
  - renewal reminders for yearly plans;
  - dunning (handled by Stripe's own emails);
  - Finnish holiday calendar.
- **Records:** retention of accounting records (Kirjanpitolaki) versus GDPR erasure, which needs a note in `snapmyfridge-gdpr-review.md` or a new GDPR note; Stripe DPA.
