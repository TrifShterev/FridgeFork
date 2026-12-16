# App store prices (Google Play, App Store)

<!-- Plans + pricing round, docs/plans-pricing-update-plan.md §3.4. No mobile app exists yet; React Native is a separate task. This page prepares price parity. -->

The consumer pays **the same amount on mobile as on the web**. Every amount below includes VAT, as on the web.

## Subscriptions

Each plan has two base plans: monthly and yearly. Each base plan has a **7-day free-trial offer**, for new subscribers only.

| Product | Base plan | Bulgaria (BG storefront) | Every other EEA storefront |
|---|---|---|---|
| Pro | monthly | €2.99 | €4.99 |
| Pro | yearly | €29.99 | €49.99 |
| Premium | monthly | €5.99 | €8.99 |
| Premium | yearly | €59.99 | €89.99 |

- **Business** is not sold in the apps: it is B2B, sold per kitchen through a SuperAdmin checkout link on the web.
- **Storefronts outside the EEA:** use the Europe amounts converted by the store, then round to the store's nearest price point.
- **Apple price points:** check that €2.99, €4.99, €5.99, €8.99, €29.99, €49.99, €59.99 and €89.99 all exist for each storefront.

## How the store region differs from the web

- **Web:** the price region comes from the country the account registered with (BG → Bulgaria), or, for guests, from the BG language.
- **Stores:** the store charges by the **country of the customer's store account**, so the regions can differ. A BG-registered user with a Finnish Play account pays the Play FI price.
- **What the app shows:** the app must show the store's own localized price on the purchase button. The store billing APIs return it. The app's plans screen may show `GET /plans` for comparison, but the button shows the store price.

## VAT and payouts (confirm with the accountant)

In the EU, Google Play and Apple are the deemed supplier.
- The store price **includes** the consumer's VAT, and the store pays that VAT itself.
- FridgeFork's supply to the store is B2B at 0 %, but on the amount **net of the consumer VAT**.

Example, Pro monthly in Bulgaria, €2.99:

| Channel | Consumer pays | VAT (20 %) | Fee | FridgeFork receives |
|---|---|---|---|---|
| Web (Stripe) | €2.99 | €0.50 | Stripe fee | about €2.49 minus the Stripe fee |
| Google Play | €2.99 | €0.50 (paid by Google) | 15 % of €2.49 | about €2.12 |

## When the app is built

- Record purchases with `PaymentProvider.GooglePlay` / `AppStore` on `Subscription` (already reserved).
- Map the store subscription states (trial, active, grace, cancelled) onto `SubscriptionStatus` (`Trialing`, `Active`, `CancelAtPeriodEnd`, `Ended`).
- Apple runs its own refunds.
- The EU withdrawal flow for store purchases goes through the store.
