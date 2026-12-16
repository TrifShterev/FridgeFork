# FridgeFork — Deployment plan (web, Google Play, App Store)

Written 2026-12-16 against `main` at `8b6aac0` (PR #19 merged). Revision 2, after the user's review:
- a **stage** environment before production;
- the mobile apps are built in **React Native**, as planned (S5);
- a section on **Business** subscriptions;
- moderation stays as built for the web MVP (recipe photos are Admin-only);
- the background workers are reduced to one start-up warm-up.

Related plans: `docs/implementation-plan.md` (Wave 2.4, Phase 4), `docs/billing-withdrawal-plan.md`, `docs/plans-pricing-update-plan.md`, `docs/billing/store-prices.md`, `docs/billing/stripe-sandbox-test.md`, `docs/snapmyfridge-gdpr-review.md`.

## 0. Where things stand

| Area | State | Left |
|---|---|---|
| Phase 1 Foundation | Done | – |
| Phase 2 Guest MVP + pre-launch | Code done, **nothing deployed** | Wave 2.4: deploy workflow, Azure + Cloudflare, catalogue in Azure; CodeQL, Dependabot, package audits |
| Plans + billing | Done: Stripe checkout, webhooks, withdrawal, refunds, trials, regional prices, Business | Live Stripe set-up; `Billing:CheckoutEnabled` is still `false` |
| Phase 3 Accounts | Done for the web MVP | Report/block for the app stores (§4). Breached-password check after launch. User recipe photos stay Admin-only (user decision) |
| Phase 4 Launch | Not started | Production smoke spec, ZAP / Observatory / ASVS, OpenRouter spend alert, the launch switch |
| SnapMyFridge | S0–S4 done | Beta in production (`SnapFridge:MinLevel=Admin`), real home-fridge photos, GDPR items (OpenRouter DPA, DPIA screening, breach runbook) |
| Allergens | P1 done | P2 waits for the lawyer check (D5); BG/FI cereal and nut names |
| Smart Basket | Phase 1 done, Admin switch ships OFF | Decide the switch at launch (§3) |
| Mobile (S5) | No app yet | §6–§8 |

**Code gaps that block the first deploy** (all in Phase B, §5):
1. The ASP.NET Data Protection keys are not persisted (`AuthServiceCollectionExtensions.cs` only sets the application name). Every restart breaks reset links, 2FA challenge tokens, Business checkout links and external sign-in.
2. Forwarded headers are not configured (see the note in `RateLimits.cs`). Behind Cloudflare every visitor shares one IP for rate limits and the login throttle.
3. The background workers poll the database (§2).
4. No production smoke spec (only `guest-smoke.cy.ts`).

## 1. Environments: local → stage → production

Use **stage**, not demo. Sales demos run as a "Demo Kitchens" organization on stage, not as a third environment.

Use flat hostnames (`stage-api.`, not `api.stage.`): Cloudflare's free Universal SSL covers `*.fridgefork.com`, not second-level names. The refresh cookie still works: every host is under `fridgefork.com`, and the cookie sets no `Domain`.

| | Stage | Production |
|---|---|---|
| Web | `stage.fridgefork.com` (its own Pages project) | `fridgefork.com` |
| API | `stage-api.fridgefork.com` | `api.fridgefork.com` |
| Photos | `stage-img.fridgefork.com` (own R2 bucket) | `img.fridgefork.com` |
| Access | **Cloudflare Access** (free up to 50 users) on both hostnames; Bypass for the Stripe webhook path and `/health`; a service token for CI and mobile test builds | Public after launch |
| Database | Azure SQL **free offer** (serverless, sleeps when idle) | **S0** (free for 12 months on an eligible Azure free account), else Basic or S0 — see §1.1 |
| Replicas | min 0 / max 1 | min 1 / max 1 |
| `Launch:Public` | `true` (Access keeps strangers out) | `false` until launch day |
| Stripe | Test mode, in a **separate sandbox** from local development | Live |
| AI | Real OpenRouter, separate key with a credit cap | Real, with a spend alert |
| Email, Turnstile, OAuth, GA4 | Own stage sender, widget and redirect URIs; GA off; `VITE_SEO_INDEXABLE=false` | Production values |
| Data | Catalogue via the importer + test accounts (SuperAdmin, Admin, Pro, Premium, a Business org). **Never copy production personal data to stage (GDPR)** | Real data |

**Release flow.** A PR runs CI and is merged to `main` → `deploy.yml` deploys to stage and runs the smoke spec → a manual approval (GitHub Environment `production`, required reviewer) promotes the **same API image digest** to production. The web app is built once per environment from the same commit, because `VITE_*` values are baked in at build time.

**Migrations** run on stage first. Keep them backward compatible (expand, then contract): there is one replica, and a deploy restarts it.

### 1.1 Why production does not use the free Azure SQL offer

The free offer allows up to 10 free databases per subscription. Each gets 32 GB of data (the local `FridgeFork` database is **566 MB**) and **100,000 vCore-seconds of compute a month**: about 28 hours at 1 vCore, or about 55 hours at the 0.5-vCore minimum. Billing counts every second the database is awake, and it only sleeps after a quiet period with no queries.

A public site — visitors, Googlebot crawling about 27,000 recipe pages, Stripe webhooks, scheduled jobs — keeps it awake almost all the time and uses the allowance within days. Then the database either **pauses until next month** (the site is down) or **continues with charges** at serverless rates (about €150–190 a month always-on at 0.5 vCore). A sleeping database also takes up to about a minute to wake.

Stage is used by a few testers behind Cloudflare Access, so it sleeps most of the day and stays within the allowance.

| Production option | Monthly cost (approx.; check the Azure pricing calculator) | Notes |
|---|---|---|
| **Azure free account: S0 free for 12 months** | €0 for 12 months, then about €13–15 | Always on, no hour limit, no cold starts. Check whether the subscription qualifies. **Recommended** |
| Basic (5 DTU, 2 GB) | about €5 | 566 MB fits; catalogue warm-up and importer runs are slower |
| S0 (10 DTU, 250 GB) | about €13–15 | Comfortable start, easy to scale up |
| Free offer + continue with charges | about €150–190 when always awake | Avoid for production |

The catalogue index lives in the API's memory, so database load is small. Start small and scale only when monitoring shows the need.

## 2. Background workers → one start-up warm-up

The API registers 8 hosted services (`Program.cs`); `AuthStartupCheck` only validates configuration once at start-up.

| # | Service | What it does | When | Verdict |
|---|---|---|---|---|
| 1 | `CatalogueIndexWarmup` | Loads ~27,000 recipes into memory; `/health/ready` is 503 until done | Once at start-up | **Keep** (search needs it) |
| 2 | `RecipeRatingCacheWorker` | Fork-o-meter totals in memory | Start-up, then every 10 min | Reload is only for other replicas and deleted accounts → **load once** |
| 3 | `RecipeCommentCountWorker` | Comment counts in memory | Start-up, then every 10 min | Same as #2 |
| 4 | `BillingJobsWorker` | Prepaid (MobilePay / bank transfer) only: start due years, end expired years, re-send missed confirmations, trial pay links on days 4 and 6, end unpaid trials (+ renewal reminders, off) | Every 15 min | **Move to a scheduled job**. Card, Klarna, SEPA and Business run on Stripe webhooks |
| 5 | `FridgeScanRetentionWorker` | Deletes scan history older than 90 days | Daily | **Move to a scheduled job** |
| 6 | `AiCallLogRetentionWorker` | Deletes AI call logs older than 400 days | Daily | **Move to a scheduled job** |
| 7 | `RecipeImageBackfillWorker` | Stock-photo backfill | Already off outside Development | **Remove from production**; a dev-PC task, photos copied to R2 |

**Target: one start-up warm-up, no recurring loops in the API.**
1. **Merge #1–#3 into one `StartupWarmup`.** Votes and comments already update the caches in place; the account soft-delete and erase handlers clear that account's cache entries directly. Safe because production stays at one replica (required anyway by the in-memory catalogue). If more replicas are ever needed, reintroduce a reload or move the caches to Redis.
2. **Run #4–#6 from outside.** Add `POST /api/v1/ops/jobs/{billing|scan-retention|ai-log-retention}`, protected by the existing **ops key** (ops key only, not the admin policy). Each call runs the existing handlers once and returns their counts; the handlers already claim rows and retry failures. Trigger them with a **Cloudflare Worker Cron Trigger**: billing hourly (or every 15 min), retention daily at 03:00 UTC. Alternative: an Azure Container Apps Job. Alert when a job misses two runs.
   - With hourly billing, a prepaid renewal year could start up to an hour late. Either run billing every 15 minutes, or let the access check accept a paid year whose start has passed.
3. **Remove #7** from the production host.

**Effect:** no feature changes, as long as account deletions clear the caches and the cron runs. Without polling, the stage database can sleep and stage can scale to zero.

## 3. Business subscriptions

**Built (on `main`):**
- Business is a plan on the **organization**, sold per kitchen: one Stripe subscription, quantity = kitchens.
- Prices **excluding VAT**: €99.99 a month / €999 a year per kitchen (Bulgaria €59.99 / €599). A Finnish business pays 25.5 % VAT on top; an EU business with a valid VAT ID gets the reverse charge (0 %).
- 7-day trial.
- Sales-led: SuperAdmin presses **"Send Business checkout"**; the CompanyAdmin gets a signed link that opens Stripe Checkout with VAT ID and billing address collection.
- An added kitchen is charged at once, prorated. `CompanyUserLimit` follows the paid quantity.
- Payment-failed notice and e-mails, cancellation, the Business card on `/company`.
- No consumer withdrawal for B2B. The onboarding fee is invoiced outside the app.

**Deployment needs:**
1. Persisted Data Protection keys (B1): the checkout link is signed with them.
2. Live Stripe: the 4 Business prices (Europe and Bulgaria, monthly and yearly, tax-exclusive) through `stripe-setup.ps1 -Live`; Stripe Tax with the FI `standard` + `oss_union` registrations; invoice settings (company name, Business ID 2757634-1, VAT number, invoice numbering, the reverse-charge note).
3. The B2B section of the Terms is live; the CompanyAdmin's e-mail is delivered (SPF/DKIM on `fridgefork.com`).
4. Decide the **Shop the Fork** switch at launch; grant the restricted wholesalers (Meira Nova, Valio Aimo) per organization at onboarding.
5. Choose the tool for the onboarding-fee invoice: Stripe one-off invoices (one ledger) or the accountant's system.

**Rehearse on stage:**
1. SuperAdmin creates the organization and its CompanyAdmin.
2. SuperAdmin sends the checkout link (kitchens, monthly/yearly, region).
3. The CompanyAdmin pays with a VAT ID.
4. The CompanyAdmin creates the kitchen accounts.
5. Add a kitchen; let a payment fail (Stripe test card `4000 0000 0000 0341`).
6. Cancel.

Run it for a Finnish business (25.5 %), a German one with a VAT ID (0 %) and a Bulgarian one.

**Advice:**
- **Business is web-only.** Kitchen staff sign in to the mobile app; their access comes from `/me` capabilities. The apps never show a Business price or checkout link (Apple 3.1.3(c), services sold to organizations for their staff; Business is not sold in Google Play either).
- Businesses often want **pay by invoice** (e.g. 14-day terms) or SEPA. Check the Business checkout's payment methods before the first sales calls.
- CompanyAdmin screens stay on the web for app v1.

## 4. Moderation (user decision, 2026-12-16)

- **Web MVP:** user recipes are approved by an admin before others see them (Submissions). Comments are published at once and moderated afterwards in **Admin → Comments** (hide, delete, restore, audited). Recipe photos are **Admin-only**.
- "Photo upload for user recipes" and "reports" are **not** web launch blockers. The breached-password check comes after launch.
- **Before the app-store submission:** Apple (guideline 1.2) and Google (user-generated content policy) require users to report content and block abusive users from inside the app; admin-only moderation is usually rejected. Minimal addition:
  - a **Report** button on comments, feeding a "Reported" filter on the existing Admin → Comments page;
  - **Hide this user's comments** for the reader;
  - a stated response time in the Terms (e.g. within 24 hours).

## 5. Web deployment, step by step

### Phase A — the user (start now; some steps take weeks)
- Cloudflare DNS for `fridgefork.com`; SPF, DKIM and DMARC for Purelymail.
- Azure subscription with budget alerts; check whether it has the 12-month free services (S0, §1.1).
- GitHub Environments `stage` and `production`, with a required reviewer on production.
- **D-U-N-S number for Shterev TD** (needed by Apple and Google for organization accounts).
- Accountant: VAT OSS, B2B invoices, app-store payouts.

### Phase B — code before the first deploy

| # | Item | Owner |
|---|---|---|
| B1 | Persist Data Protection keys (database, encrypted with a Key Vault key, one key ring per environment) | application-api (+ domain-data for a table) |
| B2 | `UseForwardedHeaders` / `CF-Connecting-IP`, trusting Cloudflare's ranges | application-api |
| B3 | Worker changes (§2) | application-api, domain-data |
| B4 | Per-environment settings: `Launch`, `SnapFridge:MinLevel`, `Billing:*`, `Storage:Provider=R2`, `RecipeImages:Enabled=false`, `Cors`, `App:PublicWebBaseUrl` | application-api |
| B5 | `prod-smoke.cy.ts`: `baseUrl`-driven, runs on stage and production, writes only through one smoke account | qa-test |
| B6 | CodeQL, `dependabot.yml`, vulnerable-package and `npm audit` checks | orchestrator |
| B7 | `deploy.yml`: build → stage automatically → production after approval; migrations bundle; OIDC to Azure | orchestrator |

### Phase C — stage
1. Infrastructure per §1; migrations through the pipeline.
2. Importer: catalogue, shop hints, allergens; photos to R2; test accounts; Cloudflare Access; smoke spec.
3. On stage: the checklist in `docs/billing/stripe-sandbox-test.md` on a real URL; the Business rehearsal (§3); SnapMyFridge with real AI; the **OWASP ZAP baseline scan** (against stage, never production).

### Phase D — production
1. **Infrastructure:** Azure SQL S0 or Basic (§1.1); Container App min 1 / max 1; Key Vault; Log Analytics with alerts; backup retention including weekly long-term backups.
2. **Data:** migrate; importer (catalogue, shop hints, allergens); photos to R2; `create-admin --role SuperAdmin`, then the admins; `/admin/go-live-status` at 100 % for EN and FI.
3. **Closed check:** `Launch:Public=false`, smoke spec, `SnapFridge:MinLevel=Admin`.
4. **Live Stripe:** `stripe-setup.ps1 -Live` (consumer and Business prices), tax registrations, webhook; one real €2.99 purchase and refund; then `Billing:CheckoutEnabled=true`.
5. **Launch:** `Launch:Public=true`, `VITE_SEO_INDEXABLE=true`, GA4 ID, sitemap to Search Console, Mozilla Observatory, ASVS level 1, close monitoring in the first week.
6. **GDPR before launch:** OpenRouter DPA, DPIA screening, breach runbook.

## 6. React Native

### R0 — set-up decisions
- **Expo** with development builds and EAS Build, Submit and Update (over-the-air fixes without a store review), New Architecture.
- **Layout:** `mobile/` for the app and `packages/shared` for the bg/en/fi JSON (react-i18next works in RN; extend the key-parity check), the design tokens as a TS theme generated from `docs/design/kitchen/system/tokens.json`, and DOM-free helpers (`planLimits`, `spinRounds`, `nextCharge`, …).
- **API client:** a second Orval target for RN with its own mutator (token in SecureStore). TanStack Query works the same.
- **Designs:** the 34 Kitchen screens at 390 px are the mobile mockups.
- **`AGENTS.md` changes:** an owner for `mobile/**` and `packages/**` (e.g. a new `mobile` agent); an exception to "Cypress only", because Cypress cannot drive native apps — **Maestro** for mobile E2E, owned by qa-test.

### R1 — backend work
1. **Native sign-in:** the refresh token comes back in the response body and is kept in SecureStore (Keychain / Keystore), with the same rotation and reuse rules. The cookie flow stays for the web.
2. **Sign in with Apple** (required when Google sign-in is offered) and **native Google sign-in**, through an ID-token verification endpoint.
3. **In-app purchases:** **RevenueCat** (recommended: receipt validation, one webhook format mapped onto `Subscription` with `PaymentProvider.AppStore` / `GooglePlay`; free up to a revenue threshold; one more GDPR processor) or our own App Store Server API and Play Developer API checks. One subscription per account: a web subscriber sees "managed on the web".
4. **App Attest / Play Integrity** instead of Turnstile in the apps.
5. **Deep links:** `apple-app-site-association` and `assetlinks.json` served from Pages (e-mail confirmation, password reset, checkout returns).
6. **Push notifications** (Expo push → APNs/FCM), e.g. expiry reminders; they also answer Apple's "just a website" concern (4.2).
7. **Report / hide** for comments (§4).
8. **`minAppVersion`** in `GET /site-status` for forced updates.
9. **No breaking changes to `/api/v1`** once an app ships: add a breaking-change check (e.g. `oasdiff`) to CI.

### R2 — app v1 scope
- **In:** guest fridge → suggestions → recipe; sign-in by e-mail, Google or Apple; My Kitchen (saved recipes and menus, cookbooks, planner, shopping list, extra fridges); SnapMyFridge with the native camera; Shop the Fork links (`Linking.openURL`); plans with in-app purchase; account (profile, export, **deletion**, legal re-acceptance); bg/en/fi.
- **Out (web only):** Admin, CompanyAdmin, buying Business, recipe submission (later).

### R3 — testing
EAS build profiles `development` and `preview` → stage (Access service token), `production` → production. Maestro flows run against stage.

## 7. Google Play

1. **Organization** developer account ($25, D-U-N-S). Organization accounts are exempt from the "12 testers for 14 days" rule for new personal accounts.
2. Payments profile, tax details, the **EU trader (DSA)** declaration (public address, e-mail, phone).
3. Create the app with Play App Signing; upload an AAB targeting the API level Play requires that year.
4. Subscriptions: Pro and Premium, monthly and yearly base plans, each with a 7-day free-trial offer; prices from `docs/billing/store-prices.md`. **No Business.**
5. Policy forms: **Data safety** (account data, photos sent to OpenRouter, purchases, crash data), IARC rating, target audience (adults), camera permission, the **account-deletion web page**.
6. Store listing in bg, en and fi, with screenshots.
7. Internal testing (license testers for purchases) → closed testing → production with a staged rollout (10 % → 50 % → 100 %).

## 8. Apple App Store

1. Apple Developer Program as an **organization** (€99 a year, D-U-N-S).
2. **App Store Small Business Program** (15 % commission instead of 30 %).
3. Paid Apps agreement, bank and tax details, DSA trader declaration.
4. Bundle ID with Sign in with Apple, Push and Associated Domains; a subscription group for Pro and Premium (monthly and yearly, 7-day introductory offer); check every price point in `store-prices.md` exists.
5. Build: `PrivacyInfo.xcprivacy`; camera and photo-library permission texts in bg, en and fi; `ITSAppUsesNonExemptEncryption=false`; the Xcode SDK Apple currently requires.
6. App Privacy labels, age rating; keep the content-rights evidence ready (gotvach.bg terms, CC BY-SA attribution for Epicurious).
7. TestFlight: internal testers, then external (short beta review); sandbox purchases.
8. Review: a **demo account** on production with Premium (not an admin, no 2FA prompt); notes on the AI photo feature, reporting and blocking, account deletion, and Business being sold only to organizations.
9. Phased release.

## 9. Order of work

```
Now:     D-U-N-S, Apple + Google accounts, accountant  (long lead times)
Step 1:  B1–B7 code changes                               (S–M)
Step 2:  Stage live → Stripe, Business, SnapMyFridge, ZAP  (M)
Step 3:  Production closed → live Stripe → public web launch (M)
Step 4:  R0 + R1 mobile backend (can start in parallel with step 3) (L)
Step 5:  RN app v1 against stage                          (L)
Step 6:  TestFlight + Play testing → store review → release (M)
```

The apps go live only after the public web launch: guest endpoints answer 403 while `Launch:Public` is `false`.

## 10. Open decisions

1. Stage hostnames: `stage-api.` / `stage-img.` (free certificate, recommended) or `api.stage.` (paid certificate).
2. AI on stage: real with a capped key (recommended) or the Fake provider.
3. Job trigger: Cloudflare Cron + ops endpoint (recommended) or an Azure Container Apps Job.
4. Billing job interval: hourly + the access-check tweak, or every 15 minutes.
5. Production database: S0 free for 12 months if eligible, else Basic or S0 (§1.1).
6. In-app purchases: RevenueCat (recommended) or our own receipt checks.
7. Mobile E2E: allow Maestro as an exception to "Cypress only" in `AGENTS.md`.
8. Shop the Fork switch on at launch, or not.
9. Business payment methods: card only, or also SEPA / pay by invoice.
