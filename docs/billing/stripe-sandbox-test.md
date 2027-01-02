# Stripe sandbox test: new plans and prices (2026-12-14)

<!-- Plans + pricing round (docs/plans-pricing-update-plan.md). Manual end-to-end test against Stripe TEST mode before Billing:CheckoutEnabled=true. -->

Test mode only. Use Stripe's published test cards, never a real card.

## Setup

1. Restart the API on 5180 from the current branch, so it has this round's code. Set `Billing:CheckoutEnabled = true` in user-secrets (`Billing:Provider = Stripe` is already set).
2. Forward the webhooks: `powershell -File docs/billing/stripe-listen.ps1`. Keep it running.
3. Check the sandbox prices once: `stripe prices list --lookup-keys pro_monthly_bg --lookup-keys pro_monthly_eu`. Expect 299 and 499, both `tax_behavior=inclusive`.
4. Register two fresh accounts, one with country **Bulgaria** (BG) and one with **Finland** (FI).

## Cases

| # | Account | Steps | Expected in the app | Expected in Stripe (Dashboard, test mode) |
|---|---|---|---|---|
| 1 | BG | /en/pro shows Pro €2.99 / €29.99 and Premium €5.99 / €59.99, all "incl. VAT" | BG prices even in English | – |
| 2 | FI | /en/pro | Pro €4.99 / €49.99 and Premium €8.99 / €89.99 | – |
| 3 | Guest | /bg/pro, then /en/pro | BG prices in bg, EU prices in en | – |
| 4 | BG | Pro monthly → "Start free trial". Checkout with card `4242 4242 4242 4242`, any future date, any CVC, billing address in Bulgaria | Back in the app: plan Pro, status "trial", ends in 7 days, nothing charged today | Subscription `trialing`, trial end in 7 days. The first invoice is €2.99 incl. 20 % VAT (€0.50) |
| 5 | FI | Premium yearly, card 4242, address in Finland | Premium, trialing | First invoice €89.99 incl. 25.5 % VAT (€18.28) |
| 6 | FI | After case 5, start another checkout | No second trial: "Subscribe" and a charge today | `trial_period_days` absent, invoice paid now |
| 7 | BG | End the trial early: Dashboard → subscription → "End trial now", or `stripe subscriptions update <sub> --trial-end now` | Status active; the receipt email (`.local/` mail pickup) | Invoice paid €2.99 |
| 8 | BG | Trial-ending email: a test clock (below), advanced to 3 days before the trial end | The "trial ends soon" email | `customer.subscription.trial_will_end` delivered (200 in `stripe listen`) |
| 9 | Any | Checkout with a card that is declined after the trial: `4000 0000 0000 0341` | Trial starts. At trial end the payment fails and the plan lapses | `invoice.payment_failed`, then cancelled |
| 10 | FI | Cancel in the account Plan tab during the trial | Plan ends at trial end; no charge | `cancel_at_period_end = true` |
| 11 | Business org (SuperAdmin) | Admin → Organizations → org: country Germany, VAT number `DE123456789`. Then Business: 3 kitchens, yearly, send the checkout link; open it as the Owner; enter a German address. Repeat with a company without a VAT number: Stripe's page then shows its own field | Org shows Business, 3 kitchens, until +1 year; kitchens get unlimited limits | Quantity 3 × €999. Reverse charge, VAT 0 (the test VAT ID validates as pending, which is fine) |
| 12 | Business | Change kitchens 3 → 4 | 4 kitchens; the Owner's user limit does not change | Quantity 4, prorated invoice |
| 13 | Any | 14-day withdrawal: withdraw within 14 days of a paid (non-trial) subscription | Full refund, plan back to Free | Refund created |

## Test clock (case 8)

The Dashboard's test clocks are the easiest way: Billing → Test clocks → New. Create a customer on the clock, start the checkout for that customer, then advance the clock by 4 days. Checkout cannot attach an existing app customer to a clock, so as a fallback, check that the `trial_will_end` handler sends the email by replaying it: `stripe trigger customer.subscription.trial_will_end`. That checks the email path only, not the real account.

## After the test

- Record the results in `docs/plans-pricing-update-plan.md` §12.
- Before launch, set `Billing:CheckoutEnabled = true` in the production configuration, then run `docs/billing/stripe-setup.ps1 -Live -ArchiveOld` against the live account.
