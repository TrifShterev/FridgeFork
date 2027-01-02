<!-- Source of truth for the plans + pricing update round (feature/plans-pricing-update). Status: APPROVED 2026-12-13 (all ★ recommendations in §9 accepted); the Business onboarding fee is quoted and invoiced separately, outside the app (D4). -->
# Plans and pricing update: regional prices incl. VAT, 7-day trials, Business plan, web search removed

## 1. Request (user, 2026-12-13)

| Plan | Europe (monthly / yearly) | Bulgaria (monthly / yearly) |
|---|---|---|
| Pro | €4.99 / €49.99 | €2.99 / €29.99 |
| Premium | €8.99 / €89.99 | €5.99 / €59.99 |
| Business | €99.99 / €999 + onboarding fee | €59.99 / €599 + onboarding fee |

- All prices **include VAT** (ALV). Every paid plan has a **7-day trial**. Mobile prices are the same as web.
- Remove **"Recipe search on the web"** everywhere: the app, the plans page and the blog.

Limits (Free stays as it is):

| | Pro | Premium | Business (per kitchen) |
|---|---|---|---|
| Spin the Fork (each: recipes and menus) | 9 / 24 h | unlimited | unlimited |
| Saved recipes | 49 | 99 | unlimited |
| Saved menus | 49 | 99 | unlimited |
| Extra fridges | 1 | 3 | unlimited |
| Menus you build | 19 | 99 | unlimited |
| Cookbooks | 19 | 99 | unlimited |
| Meal planner | 14 days | 366 days | 366 days |
| SnapMyFridge photos | 9 / 24 h | unlimited | unlimited |
| Printing | shopping list + saved recipes | shopping list + any recipe | shopping list + any recipe |
| Shop the Fork | yes | yes | yes |

Business adds: manage availability, expiry dates and amounts of every product in every fridge of every kitchen; recipes and menus private to the business; weekly, monthly or seasonal menus per restaurant; shopping from FridgeFork to chosen suppliers.

## 2. What exists today (checked 2026-12-13 on main 4a27003)

- **Prices** come from `PlansOptions` (`Application/Users/Plans.cs`, `appsettings.json` `Plans`): one price list, **net**, Pro €4.99/mo, Premium €99/mo and €89/mo yearly, a computed yearly discount, and a display VAT estimate of 25.5 %. Since the user's 2026-11-30 decision the UI shows **net "+ VAT"**. This round reverses that: prices are gross.
- **Stripe** (`Infrastructure/Payments/StripePaymentGateway.cs`, `docs/billing/stripe-setup.ps1`): 2 products, 6 EUR prices with `tax_behavior=exclusive`, found by lookup key (`pro_monthly`, …, `premium_yearly_prepaid`). Stripe Tax with FI `standard` + `oss_union` registrations. `Billing:CheckoutEnabled=false` in production, so **no live customer pays yet**; only sandbox subscriptions exist.
- **Trials** exist only as "deferred start": if the buyer unticks "start now", the subscription is a Stripe trial **without access** until the 14-day withdrawal deadline. The webhook grants access only on a paid invoice.
- **Limits** live in `PlanLimitsOptions` (`Limits:*`) and `SnapFridge:ProDailyLimit` (3); `Capabilities.cs` builds the matrix; `GET /plans` exposes it; the plans page (`web/src/features/pro/ProPage.tsx`) reads every number from there.
- **Business** does not exist as a product. Company accounts (CompanyAdmin + member accounts = "kitchens") are created by SuperAdmin; the CA picks User/Pro/Premium per member; `CompanyUserLimit` caps how many accounts a CA may create. Nothing is billed.
- **"Shop the Fork"** is not a name in the app yet. The matching feature is the Smart Shopping Basket ("Shop missing products", Pro and above, ships OFF behind an Admin switch).
- **Web search was never built.** No `Suggestions/Web` code, 0 rows in `WebSearchLogs`, 0 recipes with `Origin.Web` (checked on the dev database). What remains is scaffolding and copy (§6).
- **Mobile:** no app. `PaymentProvider` already reserves `AppStore` and `GooglePlay`.

## 3. Prices and VAT

### 3.1 Price model

- Stripe prices become **tax-inclusive** (`tax_behavior=inclusive`). The buyer pays exactly the listed amount in every country; Stripe Tax works the VAT out of it. *(2026-12-15, decision L: this applies to Pro and Premium only. Business prices are **tax-exclusive**: €999 / €599 per kitchen per year (€99.99 / €59.99 monthly) net, VAT added where it applies.)* Example, Pro monthly:

  | Buyer country | Gross | VAT | Net to FridgeFork (before fees) |
  |---|---|---|---|
  | Bulgaria (20 %) | €2.99 | €0.50 | €2.49 |
  | Finland (25.5 %) | €4.99 | €1.01 | €3.98 |
  | Germany (19 %) | €4.99 | €0.80 | €4.19 |

- `tax_behavior` cannot be changed on an existing Stripe price, so **new prices** are created and the old ones archived.
- Two price regions: **Bulgaria** and **Europe**. Bulgaria applies to an account registered with country BG, or to a guest using the BG language; everything else is Europe (§3.3, user rule 2026-12-13).
- Yearly prices are fixed amounts, not a computed discount. The "save x %" badge is computed by the server: Pro EU 17 %, Pro BG 16 %, Premium 17 %, Business 17 %.

### 3.2 New configuration (replaces `PlansOptions` prices and `DisplayVatRatePercent`)

```
Plans:Currency                         EUR
Plans:PricesIncludeVat                 true
Plans:TrialDays                        7
Plans:DefaultRegion                    Europe
Plans:RegionByCountry                  { "BG": "Bulgaria" }      (registered users: the account's registration country)
Plans:RegionByLanguage                 { "bg": "Bulgaria" }      (guests only: the UI language)
Plans:Regions:Europe:Pro               { Monthly: 4.99,  Yearly: 49.99 }
Plans:Regions:Europe:Premium           { Monthly: 8.99,  Yearly: 89.99 }
Plans:Regions:Europe:Business          { Monthly: 99.99, Yearly: 999.00 }
Plans:Regions:Bulgaria:Pro             { Monthly: 2.99,  Yearly: 29.99 }
Plans:Regions:Bulgaria:Premium         { Monthly: 5.99,  Yearly: 59.99 }
Plans:Regions:Bulgaria:Business        { Monthly: 59.99, Yearly: 599.00 }
Billing:Stripe:LookupKeys:<Region>:<Plan><Period>[Prepaid]   e.g. pro_monthly_eu, pro_yearly_prepaid_bg, business_monthly_eu, business_yearly_bg
```

The display amounts in config must equal the Stripe prices. A start-up-free check (an admin "billing health" call, or a unit test on `stripe-setup.ps1` values) catches drift; start-up still makes no Stripe call.

### 3.3 Which region a buyer gets

**Rule (user, 2026-12-13): Bulgarian prices are visible only to**
- a **registered user whose registration country is BG**, or
- an **unregistered visitor who uses the BG language** (`/bg/...`).

Everyone else sees, and pays, Europe prices.

- **Server decides, never the browser.** `GET /plans` reads the caller's account when signed in, otherwise the `lang` of the request. There is no `country` parameter, no IP lookup and no "Change" link. The response names the region it used.
- **Registration country.** Sign-up already requires `CountryCode`. A new `ApplicationUser.PriceRegion` is set from it once, at registration.
  - A later profile-country edit does not change it, so the price follows the country "at registration". Only an Admin can change it (D11).
  - Existing accounts are backfilled from their `CountryCode`; null → Europe.
  - Accounts created by an Admin or a CompanyAdmin get the region of the country entered for them, else Europe.
- **Sign-up plan step.** The wizard shows the region of the country chosen in the wizard, not of the language. So a guest who browsed in BG but registers with FI sees Europe prices from the plan step on. The plans page shows no extra note about this (user, 2026-12-13).
- **Checkout and VAT.** Checkout charges the account's region price (`StartCheckout` rejects a plan whose region does not match the account).
  - VAT is left to Stripe: Checkout collects the customer's address (`billing_address_collection=required`, `customer_update[address]=auto`), and Stripe Tax charges the VAT of the country where the customer lives. For example, Pro BG €2.99 includes 25.5 % if the customer lives in Finland and 20 % if they live in Bulgaria.
  - Our own billing-country field becomes a VAT preview only. There is no extra evidence check (user, 2026-12-13).
- **Existing subscription.** It keeps the price it was bought at; a region change by an Admin applies to the next checkout.

### 3.4 Mobile (no app is built in this round)

- React Native is a separate task (do not start). This round only **prepares** parity:
  - a price table for Google Play and the App Store in `docs/billing/store-prices.md`: per-country prices (BG = Bulgaria amounts, every other EEA country = Europe amounts; other storefronts decided in D2), base plans monthly + yearly, each with a 7-day free-trial offer;
  - `GET /plans` stays the one price source for the app, so the app shows the same numbers;
  - caveat: Google Play and the App Store charge by the **store account's country**, not by our registration country. A user registered with BG whose Play account is Finnish would get the Play FI price (€4.99). The app should show the store's own localized price on the purchase button (the store APIs return it), and our plans screen should say so;
  - Business is not sold in the apps (B2B, sold on the web only).
- **VAT correction to the brief.** In the EU, Google Play and Apple are the deemed supplier: the store price is **VAT-inclusive** and the store pays the consumer's VAT out of it. So a €2.99 Bulgarian Play subscription gives €2.49 before the store fee (15 % on subscriptions), about €2.12, not €2.99. The developer's supply to Google is B2B at 0 % VAT, but on the net amount. The consumer still pays €2.99 on both web and mobile, which is what the brief asks for. Confirm the payout figures with the accountant.

## 4. Trials (7 days, every paid plan)

### 4.1 Auto-renewing methods (card, Klarna, SEPA)

- Checkout: `subscription_data[trial_period_days]=7`, `payment_method_collection=always`, `trial_settings[end_behavior][missing_payment_method]=cancel`.
- **Access starts at once.** The webhook grants the tier on `customer.subscription.created` / `updated` with status `trialing`: `ProExpiresAt = trial_end` (+ the existing `AccessGraceDays`). `invoice.paid` at day 7 extends it as today.
- `customer.subscription.trial_will_end` (3 days before) sends our own `TrialEndingEmail` (bg/en/fi): date, amount incl. VAT, how to cancel. Card schemes require a reminder before a free trial turns paid.
- Cancel during the trial: no charge, access until the trial ends.

### 4.2 Prepaid year (MobilePay, bank transfer)

`mode=payment` cannot have a trial. Recommendation (D5): the buyer starts a 7-day trial **without paying**; on day 4 and day 6 the app emails a pay link (`GET /billing/renew?token=…`, built for prepaid renewals); access continues once the payment succeeds, else it ends at day 7.

*Changed 2027-01-01 (user decision):* the pay link is already in the confirmation e-mail, so the buyer can pay at once; the paid year still starts when the trial ends. Days 4 and 6 are reminders for unpaid trials only.

### 4.3 One trial per account

- New `ApplicationUser.TrialUsedAt` (set when any trial starts). A second checkout skips the trial.
- Option (D6): also block repeat trials by card fingerprint (Stripe `payment_method.card.fingerprint`, stored hashed on the subscription row).

### 4.4 Withdrawal and the "start now" box

- The withdrawal period still runs 14 days from contract conclusion (the trial start).
  - Withdraw during the trial → `NoPayment`, cancel, access ends.
  - Withdraw on day 7–14, after the first charge → full refund (the box is pre-ticked, so no compensation; unchanged rule).
- The **deferred-start path** (untick → no access until day 14) no longer makes sense next to a free trial. Recommendation (D7): remove the unticked path; keep the information text and the consent log so the rules engine is unchanged. Needs lawyer sign-off, like the rest of the withdrawal model.

## 5. Plan limits and the Business plan

### 5.1 Pro and Premium limits (config only)

- `Limits:Pro` → RecipeSpins 9, MenuSpins 9, SavedRecipes 49, SavedMenus 49, CustomMenus 19, Cookbooks 19, PlannerDaysAhead 14, ExtraFridges 1.
- `SnapFridge:ProDailyLimit` → 9.
- Premium already matches the request; no change. Printing rules (`RecipePrintFor`) already match.
- Update the defaults in `PlanLimitsOptions` and `SnapFridgeOptions` too, so the code and `appsettings.json` agree.
- **Downgrade effect:** nobody loses data. Existing caps only hide items above the limit, and every Pro limit goes up.

### 5.2 Business tier (D3, D4 decide the details)

Recommendation:
- **No new role on the ladder.** Business is a property of the **organization**: `Organization.Plan` (None/Business), `BusinessKitchens` (paid quantity), `BusinessExpiresAt`.
- A kitchen = a member account of the organization (as in the B2B articles). Every member account of an active Business organization gets the new `Limits:Business` tier (everything `null` = unlimited, planner 366 days) and Premium's features (print any recipe, SnapMyFridge, Shop the Fork). `Capabilities.For(account, …)` already special-cases company admins and gets one more branch.
- **Billing:** one Stripe subscription per organization, `quantity` = kitchens, price per kitchen (D3). The 7-day trial applies to the subscription. The **onboarding fee is not part of checkout**: it depends on each business and is invoiced separately (D4).
  - ~~`CompanyUserLimit` follows the paid quantity.~~ *Changed 2027-01-01: kitchens and the user limit are separate; only SuperAdmin sets the limit.*
  - Adding a kitchen raises the quantity with proration.
- **Sales flow (sales-led, matches the B2B blog "set up with you"):**
  1. SuperAdmin creates the organization (with its VAT number) and its Owner (the `CompanyAdmin` role).
  2. SuperAdmin presses **"Send Business checkout"** (kitchens, monthly/yearly, region).
  3. The CA gets an email with a link to our endpoint, which opens a fresh Stripe Checkout with `tax_id_collection` and billing address.
- **B2B tax:** Stripe Tax applies the reverse charge for a valid EU VAT ID outside Finland. ~~With tax-inclusive prices, a reverse-charged business pays the full €99.99 with 0 % VAT.~~ *(2026-12-15, decision L: Business prices are tax-exclusive. Every business pays €99.99 / €999 (BG €59.99 / €599) net per kitchen; a Finnish business pays +25.5 % VAT on top, an EU business with a VAT ID 0 % by reverse charge.)* See D8. *(2027-01-01: the SuperAdmin enters the VAT number in the company form, `Organization.VatNumber`. FridgeFork stores it as `eu_vat` on the Stripe customer before checkout and when it changes. Without it, Stripe's own optional field stays, and a company that skips it is charged VAT.)*
- **No consumer withdrawal right** for Business (B2B). The withdrawal UI is hidden for organization subscriptions; the Terms get a short B2B section.
- **"Shop directly from FridgeFork to chosen suppliers"** (clarified by the user 2026-12-13). "Chosen" means suppliers **chosen by FridgeFork**: the Admin-managed retailer list of the Smart Shopping Basket.
  - That list is filtered by country. Restricted wholesalers such as Meira Nova and Valio Aimo can be granted per organization.
  - FridgeFork links the shopping list's products to that supplier's products (reviewed shop terms and packs).
  - The claim matches the feature. Keep the user's wording, plus one short qualifier, because the order and payment are finished on the supplier's site (FridgeFork never checks out, `smart-shopping-basket-plan.md` §1).
  - EN copy: "Shop directly from FridgeFork at suppliers we have selected: your shopping list is matched to their products, and you finish the order on their site."
  - Give a Business organization the restricted wholesalers by default: an org grant at onboarding, done by SuperAdmin.

## 6. Remove "Recipe search on the web"

Search done 2026-12-13 across `src`, `web`, `tests`, `docs` and the blog. **The published blog (`web/content/blog/{bg,en,fi}`) and the drafts never mention it**, so no article changes. Every other place:

| Owner | What goes |
|---|---|
| frontend | `ProPage.tsx` row `web` and `pro.compare.rows.web`; "Found on the web" badges and `attributionWeb` (`RecipeCard`, `RecipeTicket`, i18n lines ~290/597/1093); `rateLimited` web-search text (~331); `problem.ts` `web-search-limit`; `session.ts` `canWebSearch`; admin AI feature copy `webRecipeSearch`; the Terms AI sentence mentioning "Found on the web" (bg/en/fi); `web/public/llms.txt` line 23; regenerate the client |
| application-api | `CapabilitiesDto.CanWebSearch`; `Problems.WebSearchLimit`; comments in `ISuggestionEngine` and `IUserContentEraser`; the `pro` rate-limit policy if nothing else uses it; `openapi/v1.json` |
| ai-integration | `AiFeatureKeys.WebRecipeSearch` and its `AiFeatureCatalog` row; the web-search plugin parts of `OpenRouterRequestBuilder`, `AiOptions`, `GeminiRequestGate`; the `AiConfigSeeder` row |
| domain-data | migration `Remove_WebSearch`: drop `WebSearchLogs`, delete the `web-recipe-search` AI feature/route rows; remove `WebSearchLog`, `Origin.Web`, `ContentSource.Web` (0 rows, verified again in the migration with a guard) and the eraser line |
| qa-test | `CapabilitiesMatrixTests`, `PremiumRoleTests`, `PremiumAccessTests`, AI routing tests (`AiRoutingParityTests`, `AiCompatibilityCheckerTests`, `OpenRouterModelRoutingTests`, `AiModelIdAnchorTests`, test doubles), `AdminAiFeaturesAndModelsApiTests`, `guest-gates.cy.ts`, `accountFixtures.ts`, `mountConnected.ts`, `RecipeCard.cy.tsx` |
| orchestrator | `AGENTS.md` (stack line, "Web search endpoint" and "Both suggestion engines" seams, rules 7–8, Phase 4 row), `.claude/agents/*.md`, `docs/implementation-plan.md`, `docs/design/kitchen/screens/PlansDesktop.dc.html`, `docs/smart-shopping-basket-plan.md` |

## 7. UI changes (frontend)

- **Plans page** (`ProPage`, `PlanChoiceCards`, sign-up plan step):
  - four cards: Free, Pro, Premium, Business;
  - prices "incl. VAT" (`sis. ALV`, `с ДДС`) instead of "+ VAT";
  - a "7 days free" badge and "then €x.xx/month" on every paid card;
  - no region switch: signed-in users see their registration region; guests see the region of the language (no extra note);
  - new rows "Shop the Fork" (D9 naming) and "Kitchens" (Business);
  - no web row;
  - the Business card CTA is "Talk to us" (partners form) unless D3 picks self-service.
- **Checkout:**
  - trial wording ("Free until {{date}}, then {{price}} incl. VAT each month");
  - the price is the account's region price; the billing-country field only previews the VAT, and Stripe collects the real address;
  - the deferred-start toggle goes (D7).
- **Account → Plan tab:** the trialing state ("Trial ends {{date}}"), cancel during the trial.
- **Company area:** a Business status panel (plan, kitchens, next charge); SuperAdmin → Organizations: "Send Business checkout".
- **Upsell texts** that quote numbers keep reading them from `GET /plans`; check every `UpsellPrompt` / `ProGateBanner` string for hard-coded "3" or "5".
- **i18n** bg/en/fi parity (lint checks it). The FI and BG copy needs a native review.

## 8. Legal

> **2026-12-14, user decision:** the Terms and Privacy texts of version 2026-12-13 are accepted as they are. No lawyer review or signature is needed before `CheckoutEnabled=true`. The remaining launch gates are the native FI and BG copy review and the manual Stripe sandbox test (§11).
>
> **2026-12-23, user decision:** the Terms no longer mention the Bulgarian or the European prices, because the app may also be used outside the EU. They now say only that the price list of an account is set at registration. The prices themselves and the region rule (§3.3) do not change. The legal version stays 2026-12-13, because nothing is deployed and no customer has accepted it.

- **Terms** "Plans and payments":
  - prices incl. VAT and regional prices;
  - the 7-day trial and its conversion, cancel any time during the trial;
  - the Business B2B section (no withdrawal right, onboarding fee agreed and invoiced separately, reverse charge);
  - the removal of the "Found on the web" AI sentence.
- **Bump** `LegalDocuments.CurrentVersion`, add a `History` entry [Terms], bump `legalVersion.ts`, then re-seed E2E.
- **L1, geo-pricing: closed by the user (2026-12-13), no lawyer check.** The region follows the country the customer registers with (§3.3). Stripe charges VAT by the address the customer enters in Checkout, so no extra evidence check is built.
- **L2, price indication:** the Price Indication Directive 98/6 and the Finnish rules want the total consumer price shown. Gross display fixes the open risk noted on 2026-11-30.

## 9. Decisions (2026-12-13: the user accepted every ★ recommendation; D2 and the "Shop the Fork" wording were settled by the user directly)

| # | Question | Options |
|---|---|---|
| D1 | "Spin the Fork: 9" | ★ 9 recipe spins **and** 9 menu spins per 24 h (as today's "each") · 9 shared |
| D2 | Who gets the Bulgaria price | **Decided (user, 2026-12-13):** registration country BG, or a guest using BG language; everyone else → Europe. Open part: are non-EU countries sold at Europe prices? ★ yes · EU only |
| D3 | Business €99.99: per kitchen or per business? Self-service or sales-led? | ★ per kitchen (quantity), sales-led checkout link sent by SuperAdmin · flat per business · public self-service checkout |
| D4 | Onboarding fee | **Decided (user, 2026-12-13):** depends on the business requirements, quoted and invoiced separately, outside the app and Stripe Checkout. The app only shows "+ onboarding fee" on the Business card. |
| D5 | Trial with MobilePay / bank transfer | ★ trial without payment, pay link before day 7 · trial only with card/Klarna/SEPA · drop prepaid methods |
| D6 | Repeat-trial abuse | ★ one trial per account · plus card fingerprint |
| D7 | The "start now" box | ★ remove the deferred-start path, keep info + consent log · keep both |
| D8 | Business price for reverse-charged EU businesses | ~~★ same €99.99 (incl. VAT, 0 % applied)~~ · **net + VAT (B2B norm), user decision L 2026-12-15** |
| D9 | "Shop the Fork" | ★ the plans-page name of the Smart Shopping Basket (shop at FridgeFork-selected suppliers, products matched, order finished on the supplier's site); the row is shown only while the switch is on · always shown |
| D10 | Existing sandbox subscriptions on old prices | ★ cancel them, archive the old prices (sandbox only, nobody pays live) |
| D11 | User changes their profile country after registration | ★ price region stays as at registration (only an Admin changes it) · region follows the current profile country |

## 10. Waves (main checkout, one dotnet agent at a time; qa-test alone at the end)

0. **Orchestrator:** branch `feature/plans-pricing-update` (done); this plan; progress memory; §9 answered 2026-12-13.
- **WS, Stripe sandbox (orchestrator with the user; the user logs in):**
  - extend `docs/billing/stripe-setup.ps1`:
    - Business product (tax code `txcd_10103000`);
    - inclusive prices per region with the new lookup keys, prepaid one-time years, Business per-unit prices (no onboarding price);
    - `-ArchiveOld` to deactivate the 6 old prices;
  - verify tax calculations for BG, FI, DE and one reverse-charge VAT ID;
  - add `customer.subscription.created` and `customer.subscription.trial_will_end` to the webhook endpoint.
1. **domain-data:**
   - migrations `Plans_TrialsBusiness` and `Remove_WebSearch`:
     - `ApplicationUser.TrialUsedAt` and `PriceRegion` (backfilled from `CountryCode`, null → Europe);
     - `Organization.Plan` / `BusinessKitchens` / `BusinessExpiresAt`;
     - `Subscription.OrganizationId`, `Quantity`, `TrialEndsAt`, `Region`;
     - drop web search;
   - apply to dev and `FridgeFork_E2E`; seed a Business organization for E2E.
2. **ai-integration:** remove the web-search AI parts (§6).
3. **application-api:**
   - regional `PlansOptions` and `GET /plans?country`;
   - limits defaults and the `Limits:Business` tier;
   - capabilities: Business branch, no `CanWebSearch`;
   - trial checkout and webhook (`trialing` grants access, `trial_will_end` email);
   - Business checkout link and org subscription sync (`CompanyUserLimit`);
   - remove `WebSearchLimit`;
   - Terms version bump;
   - `openapi/v1.json`.
4. **frontend:** `generate:api`, then §7 and the frontend rows of §6; lint and typecheck.
5. **qa-test** (Sonnet 5.5, touched specs only):
   - unit: price/region resolver, yearly-saving percent, capability matrix per tier including Business, trial webhook mapping;
   - integration (Fake gateway): trial grants access, cancel in trial, no second trial, withdraw during trial → NoPayment, Business quantity → member limits, web-search capability gone;
   - component: plan cards (incl. VAT, trial badge, region change, Business card);
   - E2E: `billing-checkout-withdraw` updated for the trial, signup plan step, guest-gates;
   - visual baselines refreshed in the container only.
6. **Orchestrator:**
   - docs: `AGENTS.md`, `docs/billing-withdrawal-plan.md`, `docs/implementation-plan.md`, `docs/billing/store-prices.md`;
   - a manual Stripe test with the user: card trial → charge at day 7 with a test clock, BG vs FI VAT split, Business with quantity 3 + VAT ID;
   - summary; commit and PR only when asked.

## 11. Deployment notes

- Live Stripe: run `stripe-setup.ps1 -Live`, archive the old live prices, add the webhook events, check the FI `standard` + `oss_union` registrations.
- Turn on "Send emails about upcoming trial endings" in the Stripe Billing settings, or rely on `TrialEndingEmail` (not both).
- `Billing:CheckoutEnabled` stays false until the manual Stripe sandbox test passes (the lawyer review of §8 was dropped by the user on 2026-12-14).

## 12. Wave results

- **WS, Stripe sandbox (done 2026-12-13, orchestrator):**
  - `docs/billing/stripe-setup.ps1` was rewritten. It creates the products Pro, Premium and Business (`prod_VnpItFp8TuN8Lb`, tax code `txcd_10103001`, SaaS business use).
  - It creates 16 **inclusive** EUR prices, `transfer_lookup_key=true`. Lookup keys:
    - `pro_|premium_` + `monthly|yearly|yearly_prepaid` + `_eu|_bg`;
    - `business_monthly|yearly` + `_eu|_bg`.
  - Run with `-ArchiveOld -CancelOldSubscriptions`: the 6 old tax-exclusive prices are archived and their lookup keys removed, and 2 sandbox subscriptions on them are canceled.
  - Tax calculations checked:
    - BG €2.99 → €0.50 VAT (20 %);
    - FI €4.99 → €1.01 (25.5 %);
    - DE €4.99 → €0.80 (19 %);
    - FI Business €99.99 → €20.32 (25.5 %);
    - DE Business with a VAT ID → €0, `reverse_charge`.
  - `stripe-listen.ps1` now also forwards `customer.subscription.created` and `customer.subscription.trial_will_end`.
  - The application config (`Billing:Stripe:LookupKeys:*`) still names the old keys until W3. Real-Stripe checkout is broken in dev until then; the Fake gateway is unaffected.
- **W1, domain-data (done 2026-12-13):**
  - Migrations `20261213_Plans_TrialsBusiness` and `20261213_Remove_WebSearch` are applied to `FridgeFork` and `FridgeFork_E2E`. The second one stops if any web-search data exists.
  - Enums:
    - `PriceRegion {Europe, Bulgaria}`;
    - `OrganizationPlan {None, Business}`;
    - `BillingTier` + `Business`;
    - `SubscriptionStatus` + `Trialing`.
  - New fields:
    - `Subscription.OrganizationId/Quantity/TrialEndsAt/Region`;
    - `Organization.Plan/BusinessKitchens/BusinessExpiresAt`;
    - `ApplicationUser.TrialUsedAt/PriceRegion` (backfilled from BG).
  - E2E seed:
    - org "E2E Business Kitchens" (3 kitchens);
    - `businessadmin@`, `kitchen1@`, `kitchen2@` and `bguser@` `e2e.fridgefork.test`.
  - `Origin.Web` and `ContentSource.Web` are still there; they are removed in W3b.
- **W2, ai-integration (done 2026-12-13):**
  - Removed `AiFeatureKeys.WebRecipeSearch` (Domain file, edit accepted by the orchestrator for domain-data), its catalogue row and seeder branch, and `OpenRouterOptions.WebSearchModel`. No route row was re-inserted.
  - Application.Tests has 8 compile errors on the removed symbols, for qa-test: AdminAiValidatorTests:222, OpenRouterModelRoutingTests:52/333, AiCompatibilityCheckerTests:66-67, AiModelTesterTests:73, AiRoutingParityTests:138-142, AiRoutingTestDoubles:276, AiModelIdAnchorTests:58.
- **W3 split:**
  - W3a application-api: regional prices, limits, Business access, price region, inclusive checkout, web search, legal version.
  - W3b domain-data: stores, and removing `Origin.Web` / `ContentSource.Web`.
  - W3c application-api: trials and Business billing.
  - W3d domain-data, if needed.
- **W3a, application-api (done 2026-12-13):**
  - `PlansOptions` holds the regions; `GET /plans?country=` (country counts for guests only) returns `region`, `pricesIncludeVat`, `trialDays`, `savePercent`, `business*` and `limits.business`.
  - `PlanAccessResolver` / `EffectivePlan` (`Application/Users/PlanAccess.cs`) gives Business limits on the server everywhere.
  - Pro limits are 9/9/49/49/19/19/14/1 and SnapMyFridge Pro is 9.
  - `PriceRegion` is set at registration. New `PUT /admin/users/{id}/price-region`.
  - Checkout uses the account's region with inclusive Stripe/Fake quotes, `billing_address_collection=required` and `customer_update[address]=auto`.
  - `canWebSearch` and `web-search-limit` are removed; `capabilities.hasBusinessPlan` and `company.plan/businessKitchens/businessExpiresAt/businessActive` are added.
  - Legal version 2026-12-13 (Terms).
  - Application.Tests no longer compiles (old PlansOptions/handler signatures), for qa-test.
- **W3b, domain-data (done 2026-12-13):**
  - `CompanyDirectory` returns Plan, BusinessKitchens and BusinessExpiresAt.
  - `BillingStore.CurrentStatuses` includes Trialing.
  - The export fields wait for app-api's record changes (W3c).
- **W3c, application-api (done 2026-12-13):**
  - **Trials:**
    - auto-renew trials: the webhook sets `Trialing` and grants access, `TrialUsedAt` is set, `TrialEndingEmail` is sent;
    - the deferred start is removed: `startNow` is gone and the consent wording version is 2026-12-13;
    - the prepaid trial has no Stripe session, pay links go out on days 4 and 6 (since 2027-01-01 the link is already in the confirmation e-mail, days 4 and 6 are reminders), and an unpaid trial lapses.
  - **Business:**
    - per-kitchen checkout link from SuperAdmin; admin endpoints for business checkout, kitchens, cancel and status; `GET /company/business`; `GET /billing/business-checkout?token=`;
    - ~~`OrganizationBillingSync` keeps `CompanyUserLimit` equal to the kitchens~~ (removed 2027-01-01);
    - a new 409 `organization-subscription`.
  - `RecipeVisibility` shows `Machine` for `User` recipes only.
  - The export records carry the new fields.
- **W3d, domain-data (done 2026-12-13):**
  - The org and prepaid-trial store methods are implemented, and the export fields filled.
  - `Origin.Web` and `ContentSource.Web` are removed (stored by name, 0 rows; no migration).
  - `AddSubscriptionIfNew` deduplicates by `ProviderSubscriptionId`.
- **W4, frontend (done 2026-12-13):**
  - The plans page has 4 cards, everything "incl. VAT", trial badges, the Business card ("Talk to us" → `/contact#partners`), and the Shop the Fork row.
  - Checkout trial text with no checkbox; trialing states; Company Business card; SuperAdmin org Business section; admin price-region editor and country pickers.
  - Web search and "Found on the web" removed; Terms (ai/plans/withdrawal/business) updated; `legalVersion.ts` 2026-12-13.
  - Lint green; typecheck fails only in qa-owned `RecipeCard.cy.tsx`.
- **W4b follow-up:**
  - The Privacy notice still named web search, so it gets a version bump.
  - `GET /plans.shopTheForkEnabled`, so guests also follow the basket switch.
  - Stale ai comments.
- **W4b/W4c and the ai comments (done 2026-12-13):**
  - Legal version 2026-12-13 now covers Terms **and** Privacy; "web recipe search" is removed from the Privacy text.
  - `GET /plans.shopTheForkEnabled` drives the Shop the Fork row for guests and users.
  - The last web-search comments are gone.
- **W5 qa-test (Sonnet, alone):** dispatched 2026-12-13.
- **Stripe sandbox test (2026-12-14, orchestrator with the user; `docs/billing/stripe-sandbox-test.md`):**
  - Setup: the stored `Billing:Stripe:WebhookSecret` was stale (every webhook got 400 `WebhookSignatureException`); updated to the current `stripe listen --print-secret` value, then all events got 200.
  - **Pass:**
    - 1/2/3: BG account and `bg` guests see €2.99/€29.99, €5.99/€59.99, €59.99/€599; FI account and `en` guests see €4.99/€49.99, €8.99/€89.99, €99.99/€999. `GET /plans` sends `private, no-cache`.
    - 4: BG Pro monthly trial: 7 days, €0 today, app `Trialing` until Dec 21, Stripe `trialing`.
    - 5: FI Premium yearly trial; after "end trial now" the invoice is €89.99 incl. €18.28 VAT (25.5 %), the same as the app's preview.
    - 6: after a used trial the checkout says "Pay €4.99" and Stripe "Subscribe … €4.99 per month" (no trial).
    - 7: BG "end trial now": invoice paid €2.99 incl. €0.50 VAT; app `Active`, payment row €2.49 + €0.50, access until period end + 3 days.
    - 8: `trial_will_end` (trial end moved to +2 days) → 200 and the reminder e-mail sent.
    - 9: card 4000 0000 0000 0341: trial starts; at trial end `invoice.payment_failed` (logged only), Stripe `past_due` with retries; when Stripe cancels, the app sets `Ended` and removes Pro.
    - 10: cancel during the trial: Stripe `cancel_at_period_end`, nothing charged; app "Ends at period end".
    - 13: withdrawal of the paid FI year: full €89.99 refund in Stripe, app `Withdrawn`, role back to User, `TrialUsedAt` kept. The POST took 13.9 s.
  - **Business (same day, test company "Sandbox Kitchens GmbH", DE, its own company admin):**
    - 11: SuperAdmin sent the link (3 kitchens, yearly, 7-day trial); Stripe showed "7 days free, then €2,997.00 per year". With a German address and VAT ID `DE123456789` (Stripe `eu_vat`, pending) the trial started and the org became Business, 3 kitchens. After "end trial now": invoice paid €2,997.00 = 3 × €999, VAT 0, `reverse_charge`.
    - 12: kitchens 3 → 4 in Admin: Stripe quantity 4; proration −€2,997.00 + €3,995.99 = +€998.99 (VAT 0) on the **next** invoice, i.e. at the yearly renewal; org 4 kitchens, company-admin user limit 4.
  - **Defects:**
    - A (frontend, high): the checkout billing country defaults from the UI language/browser region (US), not the profile country; the quote then fails with 502 "The payment provider did not answer" for every new user until the country is changed.
    - B (application-api): Stripe Checkout pre-selects Finland for a BG account; the customer's address country is not passed, so a BG customer who does not change it is taxed as FI.
    - C (frontend): "Pro is active until …" is shown on Premium.
    - D (frontend): plan cards still say "Try it free for 7 days" after the trial was used.
    - E (application-api, product): after a failed renewal the app row stays `Trialing`/`Active` while Stripe is `past_due`; no "update your card" prompt.
    - F (frontend): the Plan tab's "Request a plan … payments are not available yet" copy shows while checkout is enabled.
    - G (frontend): an ended subscription shows "Access until <old period end>".
    - H (application-api): a cancelled trial keeps `ProExpiresAt` = trial end + 3-day grace ("active until Dec 19" for a trial ending Dec 16); grace should apply only to renewing subscriptions.
    - I (application-api): `checkout-quote` maps a Stripe `invalid_request_error` (e.g. US without a postcode) to 502 "provider did not answer"; it should be a clear 400.
    - B also hits Business: Stripe Checkout pre-selected Finland for the German company.
    - J (low): the Admin Business panel still shows "Trial ends …" after the trial ended, and "Next charge … incl. VAT" for a reverse-charge customer.
    - K (decision): a kitchen added mid-year on a yearly Business plan is billed only at the next renewal. Charging it now needs `proration_behavior=always_invoice`.
    - L (decision): prices are VAT-inclusive, so an EU business with a VAT ID (reverse charge) pays €999 net per kitchen, while a business in Finland pays €999 incl. €202.97 VAT (€796.03 net).
    - Note: cancelled requests are logged as unhandled 500 `SqlException … Operation cancelled by user` (`/me/fridges`, `/me/subscription`).
  - **Fixed (2026-12-14, after the test):**
    - A: the checkout country defaults to the profile `countryCode`; the quote waits for the profile; a hand-picked country wins.
    - B: the Stripe customer gets `address.country` from the profile (Business: the org country, else the company admin's profile country) when it has none yet; an address the customer entered is never overwritten. Re-test with fresh accounts: the test customers above already saved FI.
    - C, F, G: Plan tab "Your plan is active until …", checkout-aware "Choose a plan" copy, ended subscriptions show "Ended on …".
    - D: `GET /me` sends `trialUsedAt`; the "Try it free" notes key off it.
    - H: grace only for renewing subscriptions (`BillingOptions.AccessUntil`); cancel/cancelled trial/prepaid end exactly at the period or trial end, resume restores the grace; same for Business `BusinessExpiresAt`. Audit `billing.access-end-changed`. Rows cancelled before the fix keep their old expiry until their next webhook.
    - I: a Stripe tax-location rejection gives 400 `billing-country-unsupported` (bg/en/fi) on checkout-quote and checkout, shown next to the country field; 502 only for provider failures.
    - J: `trialEndsAt` only while the trial runs; new `reverseCharge` flag (latest paid invoice had VAT 0) drops "incl. VAT" in the Admin and Company panels.
    - Open: the cancelled-request 500 logging.
  - **User decisions 2026-12-15, built the same day:**
    - E: a failed renewal (or first charge after a trial) shows a message and sends an e-mail. `Subscription.PaymentFailedAt` / `PaymentFailedInvoiceId` (migration `20261215_SubscriptionPaymentFailed`); one e-mail and one `billing.payment-failed` audit row per failed invoice (Business: the company admin), linking Stripe's hosted invoice page; `paymentFailedAt` on `GET /me`, `paymentFailedAt` + `payInvoiceUrl` on the subscription and Business reads; app-wide banner plus a message and "Pay the open invoice" link on the Plan tab, company and admin panels. Access is not cut while Stripe retries, and an unpaid period never extends access (Business expiry held at the paid-through point, whatever the webhook order). Only the failed invoice, or a renewal covering the period, clears the failure; a kitchen proration paid meanwhile does not. Known edge: if a proration also fails during an open renewal failure, the pay link points at the proration.
    - K: adding kitchens charges the prorated difference at once (`always_invoice`); removing kitchens credits the next invoice (`create_prorations`).
    - L: Business prices are VAT-exclusive (€999 / €599 per kitchen per year net; FI business +25.5 % VAT, EU business with a VAT ID reverse charge). A Finnish business can't get 0 % from a Finnish seller (domestic sale). Pro/Premium stay VAT-inclusive. `PlanPriceDto.taxInclusive`, `BusinessCheckoutLinkDto.unitNet`, `BusinessSubscriptionDto.nextAmountNet`/`nextVatAmount` (from Stripe's invoice preview); plans-page note "Pro and Premium prices include VAT. Business prices exclude VAT". Sandbox: `stripe-setup.ps1` replaced the four `business_*` prices with exclusive ones (old archived); "Sandbox Kitchens GmbH" moved to the new yearly price without proration. Live mode needs the same script run with `-Live` at launch.
    - Tests: `PaymentFailedTests`, `BusinessPaymentFailedTests`, `PaymentFailedAndVatEmailTests`, `PaymentFailedBanner.cy.ts` and updated billing/plans specs, all green in touched runs. Not run: full suites, E2E (`signup`, `account-plans-and-2fa-copy`, `billing-checkout-withdraw`, `company-admin`), plans-page visual baselines (Business card copy changed; refresh in the container).
    - Tests: new `AccessEndTests`, `BusinessBillingDetailsTests`, `StripeCountryRejectionTests`; touched component specs green. Visual specs and the billing E2E specs were not re-run.

## 13. Fixes after the stage purchases (2027-01-01)

Found with Stripe test purchases on stage, before live checkout (T3.4 in `docs/deployment-plan.md`).

- **Webhooks can be repeated.** A delivery that stops half way is finished by Stripe's retry: each step compares the wanted state with the stored one, access is given before the "done" marker, and a repeat adds no payment, e-mail or audit row.
- **One at a time per customer.** Parallel webhooks of one Stripe customer wait for each other (a database application lock); account changes lock the account's row first.
- **Our own changes wait for the webhooks too** (2027-01-02). Cancel, resume, plan change, kitchens, cancel Business, withdrawal, a refund that ends the access, the billing jobs and the checkout clean-up save a subscription only through `SubscriptionWrites`: customer lock, read the row again, change only what the action decides. The provider is called before the lock. A prepaid trial has no provider customer until its pay page is opened; until then a lock on the row itself protects it, and the pay link and its webhook store the customer under that lock. One exception: a refund with `endAccess` holds the lock for the whole work, so a refused lock never leads to a second refund.
- **Lock not granted within 20 s:** 503 `billing-busy` with `Retry-After` (Owner change, checkout, withdrawal, refund with `endAccess`, deleting or restoring an Owner; webhooks get it too and come again). When the provider has already accepted a change, the action answers normally and the provider's event saves the row.
- **Connection to Stripe lost:** 502 `payment-provider-error`.
- **A repeated refund never pays twice.** The form sends a `requestId` and keeps it while the same refund is repeated; it is the refund's id and the idempotency key. A refund with an unknown outcome stays `Pending` (lost connection, 409 from Stripe; after a 5xx Stripe's own list of refunds decides). Without the id, for example after the dialog was closed, a refund without its `billing.refund-issued` audit row (the last step) counts as not finished: the same payment, kind and amount finishes it, also when Stripe's event has confirmed it meanwhile.
- **One confirmation e-mail** per contract: `ImmediateStartConsent.ConfirmationClaimedAt` is claimed before the send and released when it fails.
- **E-mail links:** a plan change no longer breaks confirmation or password-reset links. Confirmation links depend on the e-mail address and the password (3 days). A refused link logs its reason. Links that open an API address use `App:PublicApiBaseUrl`.
- **Pay once for a year:** the pay link is in the confirmation e-mail (§4.2). A second payment, or one for a contract that is over, is recorded, gives nothing, and is audited as `billing.duplicate-payment`, so an Admin can refund it.
- **Resuming** a subscription sends an e-mail with the next charge date.
- **Trial state by the clock:** after the trial's end the API answers `active` (auto-renew) or `ended` (prepaid, unpaid), whatever the stored row says.
- **After "Cancel Business"** a new checkout link is refused until the period ends: 409 `business-subscription-ending` with `endsAt`.
- **A deleted account is not charged again** (user decision, 2027-01-02). Every deletion (own, Admin, company Owner, permanent erase) first stops a renewing personal plan through `AccountRenewals`: it ends at Stripe at the period end, or at once when a payment has failed or the first one has not gone through, so that Stripe stops trying the card. If Stripe fails, the answer is 502 and the account stays.
  - **No refund** by the deletion. The 14-day right to withdraw stays: the delete dialog links to it, and the public form works for a deleted account. One e-mail names the contract reference and, while it is possible, the form.
  - **A restored account** keeps the plan until the end of the paid period, without renewal; the customer can turn the renewal back on.
  - The hourly billing job (`deleted-account-renewals`) finds what a deletion could not see: accounts deleted before this rule, and a payment page that was open during the deletion and is paid after it.
- **Kitchens and the user limit are separate**, **Owner** replaces "company admin", and companies have a **VAT number** (§5.2 and `docs/implementation-plan.md`).
- **Migration:** `20270101_BillingStageFixes` (two nullable columns).
