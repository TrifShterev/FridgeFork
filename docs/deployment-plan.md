# FridgeFork — Deployment plan (web, Google Play, App Store)

Written 2026-12-16. Last checked 2026-12-23 against `main` at `a7553b7` (PR #21 merged).

Revision 4 (2026-12-23):
- **the first version of the apps is published by the user as a private person**, not as a company account, §9.1;
- the features merged since revision 3 are added: **nutrition** (PRs #20 and #21), with its data steps (§5.1), its background worker (§2) and its store declarations (§9);
- how to fill a new database, and a new blocker: the reviewed catalogue exists only in the dev database (§5.1);
- new tasks T0.10 and T1.7, §13.

Revision 3, after the user's review:
- a **stage** environment before production;
- the mobile apps are built in **React Native**, as planned (S5);
- the mobile app **follows the web design** (the Kitchen design system), §7;
- **Google, Facebook and Apple sign-in** on the web and in the apps, §6;
- a section on **Business** subscriptions;
- moderation stays as built for the web MVP (recipe photos are Admin-only);
- the background workers are reduced to one start-up warm-up;
- the work is broken into tasks, §13.

Related plans: `docs/implementation-plan.md` (Wave 2.4, Phase 4), `docs/billing-withdrawal-plan.md`, `docs/plans-pricing-update-plan.md`, `docs/billing/store-prices.md`, `docs/billing/stripe-sandbox-test.md`, `docs/snapmyfridge-gdpr-review.md`, `docs/smart-shopping-basket-plan.md` (§11), `docs/ai-model-management-plan.md`, `docs/allergen-labelling-plan.md`, `docs/nutrition-plan.md`, `docs/nutrition-final-weight-plan.md`, `docs/nutrition-recipe-review-plan.md`, `docs/design/kitchen/system/README.md`.

## 0. Where things stand

| Area | State | Left |
|---|---|---|
| Phase 1 Foundation | Done | – |
| Phase 2 Guest MVP + pre-launch | Code done; **stage is live and tested since 2026-12-29** (§1.3) and updated by every merge to `main` that changes the app (§1.4) | The first run of the weekly jobs (T2.3, 4 January 2027), Stripe test mode and test accounts on stage, then production |
| Plans + billing | Done: Stripe checkout, webhooks, withdrawal, refunds, trials, regional prices, Business | Live Stripe set-up; `Billing:CheckoutEnabled` is still `false` |
| Phase 3 Accounts | Done for the web MVP | Report/block for the app stores (§4). Breached-password check after launch. User recipe photos stay Admin-only (user decision) |
| Sign-in providers | Google, Facebook and Apple built on the web, with connect and disconnect in Account (§6.6). **Google and Facebook work on stage with real accounts (2027-01-02).** Each button stays hidden until its keys are set | Production keys for Google and Facebook (T3.7). Apple waits for the iPhone app (§6.5): its keys (T4.1) and privacy wording (T4.7); native sign-in for the apps (T4.6) |
| Phase 4 Launch | Not started | Production smoke spec, ZAP / Observatory / ASVS, OpenRouter spend alert, the launch switch |
| SnapMyFridge | S0–S4 done | Beta in production (`SnapFridge:MinLevel=Admin`), real home-fridge photos, GDPR items (OpenRouter DPA, DPIA screening, breach runbook) |
| Allergens | P1 done; 8,214 products reviewed, `db/catalogue/allergens.json` committed | P2 waits for the lawyer check (D5); BG/FI cereal and nut names |
| Nutrition | Done (PRs #20 and #21): kcal and macros per serving, estimated per 100 g; off by default | The review list for flagged recipes (in progress on `feature/nutrition-recipe-review`) and the admin's review; the data steps in §5.1; the launch switch (§12 #16) |
| AI Management | Done (PR #15): the model per feature lives in each database | Seed and check it in each environment (§5.1) |
| Smart Basket (Shop the Fork) | Phase 1 done with S-kaupat and eBag, Admin switch ships OFF | Check the shops in each environment (§5.1); decide the switch at launch (§3) |
| Mobile design | The Kitchen system already covers the phone app (floating tab bar); 17 screens have a 390 px mockup | Native adaptation, missing screens, RN component kit (§7) |
| Mobile (S5) | No app yet | §8–§10 |

**Code gaps that blocked the first deploy: all closed on `feature/deploy-prep`, 2026-12-24** (Track 1, §13). What they were:
1. The ASP.NET Data Protection keys are not persisted (`AuthServiceCollectionExtensions.cs` only sets the application name). Every restart breaks reset links, 2FA challenge tokens, Business checkout links and external sign-in.
2. Forwarded headers are not configured (see the note in `RateLimits.cs`). Behind Cloudflare every visitor shares one IP for rate limits and the login throttle.
3. The background workers poll the database (§2).
4. No production smoke spec (only `guest-smoke.cy.ts`).
5. The reviewed catalogue exists only in the dev database (§5.1). A stage or production rebuilt from the import files would have every translation back in Draft and miss some fixes.

## 1. Environments: local → stage → production

Use **stage**, not demo. Sales demos run as a "Demo Kitchens" organization on stage, not as a third environment.

Use flat hostnames (`stage-api.`, not `api.stage.`): Cloudflare's free Universal SSL covers `*.fridgefork.com`, not second-level names. The refresh cookie still works: every host is under `fridgefork.com`, and the cookie sets no `Domain`.

| | Stage | Production |
|---|---|---|
| Web | `stage.fridgefork.com` (its own Pages project) | `fridgefork.com` |
| API | `stage-api.fridgefork.com` | `api.fridgefork.com` |
| Photos | `stage-img.fridgefork.com` (own R2 bucket) | `img.fridgefork.com` |
| Access | **Cloudflare Access** (free up to 50 users) on both hostnames; Bypass for the Stripe webhook path, the sign-in provider callbacks and `/health`; a service token for CI and mobile test builds | Public after launch |
| Database | Azure SQL **free offer** (serverless, sleeps when idle) | **Basic** DTU (about €5 a month), moving to S0 when monitoring shows the need — see §1.1 |
| Replicas | min 0 / max 1 | min 1 / max 1 |
| API size | **0.5 vCPU / 1 GB**: 613 MB used at most in the first real session (2026-12-28), so 0.5 GB is too small | The same to start; watch the memory |
| `Launch:Public` | `true` (Access keeps strangers out) | `false` until launch day |
| Stripe | Test mode, in a **separate sandbox** from local development | Live |
| AI | Real OpenRouter, separate key with a credit cap | Real, with a spend alert |
| Sign-in providers | The same Google, Meta and Apple apps, with the stage redirect URIs added | Production redirect URIs |
| Email, Turnstile, GA4 | Own stage sender and widget; GA off; `VITE_SEO_INDEXABLE=false` | Production values |
| Data | Catalogue via the importer + test accounts (SuperAdmin, Admin, Pro, Premium, a Business org). **Never copy production personal data to stage (GDPR)** | Real data |

**Release flow.** A PR runs CI and is merged to `main` → `deploy.yml` deploys to stage and runs the smoke spec → a workflow the owner starts by hand (§12 #20) promotes the **same API image digest** to production. The web app is built once per environment from the same commit, because `VITE_*` values are baked in at build time.

**Key Vault key for sign-in and reset links** (T1.1). The API refuses to start outside Development and Testing without `DataProtection:KeyVaultKeyId`. Create one key per environment and give the app's managed identity the key permissions **get, wrapKey and unwrapKey**; without unwrapKey the stored keys cannot be read after a restart.

**Only our own Cloudflare may reach the API** (T1.2). Set `ForwardedHeaders:Enabled=true` on stage and production, and leave `ASPNETCORE_FORWARDEDHEADERS_ENABLED` unset (it trusts every caller). Allowing only Cloudflare's IP ranges at the ingress is not enough: somebody else's Cloudflare Worker calls from the same ranges and could invent a visitor address. Close that with an authenticated Cloudflare connection (client certificate), or by accepting only our own host name (`AllowedHosts`) if the health probes still pass. On stage, check that the audit rows show your own public IP; if they show a Cloudflare address, `ForwardedHeaders:ForwardLimit` must be 3.

**Notes from the settings list** (T1.4, `docs/deploy/settings.md`):
- Run stage and production both as `ASPNETCORE_ENVIRONMENT=Production`.
- Deploy checks must call `/health/ready`. `/health` answers 200 even without a database.
- The photo buckets stay **private**: the API serves the photos, and no code uses `stage-img.` or `img.`. Those two addresses can wait.
- On stage, Cloudflare Access also blocks the Pages Functions, so recipe pages, hubs and sitemaps fall back to the plain app there until the Functions send the Access service token.
- The web app and the API must share the domain `fridgefork.com`: on a `*.pages.dev` address the browser blocks the photos.
- Cloudflare Access on `stage-api.` must let `OPTIONS` requests through.
- `deploy.yml` sets `SMOKE=1`, `SMOKE_TARGET`, `SMOKE_MODE`, `SMOKE_WEB_URL`, `SMOKE_API_URL` and, on stage, `CF_ACCESS_CLIENT_ID` and `CF_ACCESS_CLIENT_SECRET` for the smoke test.
- On launch day, set `Launch:Public=true` before building the web app; the blog build fails while the API is closed.

**Migrations** run on stage first. Keep them backward compatible (expand, then contract): there is one replica, a deploy restarts it, and the old version keeps running on the new schema until the new one is ready.

### 1.1 Why production does not use the free Azure SQL offer

The free offer allows up to 10 free databases per subscription. Each gets 32 GB of data (the local `FridgeFork` database uses about **720 MB**, measured 2026-12-23; it was 566 MB before nutrition) and **100,000 vCore-seconds of compute a month**: about 28 hours at 1 vCore, or about 55 hours at the 0.5-vCore minimum. Billing counts every second the database is awake, and it only sleeps after a quiet period with no queries.

A public site — visitors, Googlebot crawling about 27,000 recipe pages, Stripe webhooks, scheduled jobs — keeps it awake almost all the time and uses the allowance within days. Then the database either **pauses until next month** (the site is down) or **continues with charges** at serverless rates (about €150–190 a month always-on at 0.5 vCore). A sleeping database also takes up to about a minute to wake.

Stage is used by a few testers behind Cloudflare Access, so it sleeps most of the day and stays within the allowance.

**No free always-on option (checked 2026-12-17).** The Azure free account's "250 GB S0 free for 12 months" was replaced by the free offer above in September 2023; Microsoft's docs now call it the "old offer", kept only for databases created before the change. Some Azure pages still list it, so do not rely on it.

| Production option | Monthly cost (approx.; check the Azure pricing calculator) | Notes |
|---|---|---|
| **Basic (5 DTU, 2 GB)** | about €5 | Always on, no cold starts. About 720 MB fits, with room to grow. **Recommended to start** |
| S0 (10 DTU, 250 GB) | about €13–15 | The next step up when monitoring shows Basic is too slow |
| Free offer + continue with charges | about €150–190 when always awake | Avoid for production |

The catalogue index lives in the API's memory, so database load is small. Advice:
- DTU tiers can be scaled up or down at any time and are billed by the hour. Scale up (e.g. to S2) for the initial importer load into production, then back down to Basic.
- The catalogue warm-up at start-up is slower on Basic; with one always-on replica it runs only after a deploy or restart. Measure it during T3.1.
- Watch the size: `RecipeNutritionHistory` and `AuditLogs` grow with every recalculation and edit, and the dev database grew by about 150 MB in one week of nutrition work.
- Move to S0 when DTU usage stays high (alert at 80 %) or the 2 GB limit comes within reach.

### 1.2 Azure subscription set-up (task T0.3)

**Support plan:** Basic (free; user decision 2026-12-17). It includes billing and subscription help, docs, Azure Advisor and Service Health, but no technical support engineers. Developer ($29 a month: business-hours e-mail, lowest severity only) can be switched on for a single month if a set-up problem needs Microsoft's help; Standard ($100 a month: 24/7, critical issues answered within an hour) only once paying customers depend on uptime. The plan can be changed at any time in the portal.

**Layout: one subscription, one resource group per environment.**

| Resource group | Holds |
|---|---|
| `rg-fridgefork-stage` | Stage database (free offer), Container App + environment, Key Vault, Log Analytics |
| `rg-fridgefork-prod` | Production database (Basic), Container App + environment, Key Vault, Log Analytics |

- One subscription is enough: budgets, permissions and locks are set per resource group.
- **One region for everything: Sweden Central** (`swedencentral`, decided 2026-12-28; it replaces West Europe). Azure blocks this subscription from creating SQL databases in West Europe, North Europe and Germany West Central ("Provisioning is restricted in this region"). Checked 2026-12-28: Sweden Central allows Basic, S0, S2 and serverless SQL, and offers Container Apps, Key Vault, Log Analytics and managed identities. The stage database uses the SQL **free offer** there (created 2026-12-28); its region now applies to all free databases in the subscription.
- **Tags** on every resource: `app=fridgefork`, `env=stage|prod`.

**Housekeeping (portal → Subscriptions):**
1. Rename the subscription to `FridgeFork`.
2. Register the resource providers `Microsoft.App`, `Microsoft.Sql`, `Microsoft.KeyVault`, `Microsoft.OperationalInsights`, `Microsoft.ManagedIdentity`.
3. Azure Policy **"Allowed locations"**: Sweden Central only (the built-in policy already exempts global resources), so no data lands outside the EU by accident (GDPR).

**Costs (portal → Cost Management).** Pay-as-you-go has **no spending cap**; budgets only warn.
- Subscription budget **€50 a month** (set 2026-12-28), alerts at 50 %, 80 % and 100 % actual and 100 % forecast.
- Resource-group budgets: **stage €5**, **production €30**. Stage costing money means something keeps the free database awake.
- **Cost anomaly alerts** on.
- Weekly look at Cost analysis by resource group during the first month.

**Billing (portal → Cost Management + Billing).**
- Billing profile in the name of **Shterev TD**, with address and **VAT number**, so Microsoft's invoices are usable B2B invoices (ask the accountant about reverse charge).
- A company card as the payment method; monthly invoices downloaded or e-mailed to the accounting inbox.

**Access and safety.**
- The owner account uses MFA with current recovery options (it is the only Owner).
- GitHub deploys use one identity per environment with **federated credentials (OIDC)** and no passwords (T2.1). Its role is **Container Apps Contributor on that environment's resource group**, not Contributor: a Contributor could also change the database server's administrators and the Key Vault. In the database it is a normal user that may change the schema and the data, not an administrator (§1.4).
- A **CanNotDelete lock** on `rg-fridgefork-prod` once production exists (T3.1).
- **Service Health alerts** for the chosen region and services: with the Basic plan this is how Azure-side outages are reported.

**CLI (optional):**

```powershell
az login
az account set --subscription "FridgeFork"
az group create --name rg-fridgefork-stage --location swedencentral --tags app=fridgefork env=stage
az group create --name rg-fridgefork-prod --location swedencentral --tags app=fridgefork env=prod
```

### 1.3 Stage as built (2026-12-29)

Everything on stage works: the app, sign-in with two-step login, e-mail, AI, photo recognition and the photos. What differs from the first design, and what production must copy or avoid:

| Part | As built |
|---|---|
| Certificate for `stage-api.` | A Cloudflare **Origin certificate** bound to the Container App, with encryption mode **Full (strict)**. Azure's managed certificates cannot be renewed behind the Cloudflare proxy |
| Who reaches the API directly | Only Cloudflare's 15 published address ranges. `AllowedHosts` holds only `stage-api.fridgefork.com`, and the health probes send that host name |
| Cloudflare Access | Application 1 covers `stage.` and `stage-api.` (testers by e-mail code). **Eager redirect cookie** and **Bypass options requests to origin** must be on, or the web app cannot call the API. The service tokens of the smoke test and of the job Worker, one each, enter here through a Service Auth policy. Application 2 covers only the upload addresses `*.fridgefork-stage.pages.dev` |
| The main `pages.dev` address | A Bulk Redirect sends `fridgefork-stage.pages.dev` to `stage.` (subdomains not included). **Never put an Access application on it:** `stage.` is served from that address, so every visitor would have to pass a second login wall, which refuses testers and the service token. Check after a change: an `OPTIONS` request with `Origin` and `Access-Control-Request-Method` to `stage.` must answer 405, not 403 |
| Cloudflare's visitor statistics | Off for all of `fridgefork.com` by a Configuration Rule (**Disable Real User Monitoring**). On the free plan Cloudflare adds its own script by itself for visitors outside the EU, the UK and Switzerland; our security policy does not allow it and the privacy text does not mention it |
| Paths open to everyone | The Stripe webhook and the three sign-in callbacks (`/api/v1/auth/external/{google,facebook,apple}/callback`), as public path overrides of application 1 (edit the application → **Manage public paths**), on `stage-api.` only. Everything else still needs the login |
| Pages Functions | `API_ORIGIN` stays **unset** on stage, because the Functions cannot pass Access. Recipe pages for search engines, hubs and sitemaps are checked locally and on production |
| Database access | Entra sign-in only. The firewall allows only Azure services. GitHub runs a part of its Linux machines at Amazon, so the migration job uses a **Windows** machine, which is always at Azure |
| Free allowance | About 6,000 of 100,000 vCore-seconds used, including the catalogue copy |

**Close before production (T3.1):**
1. **Another Cloudflare customer could call the API** from Cloudflare's address ranges and pass by Access. Use an authenticated Cloudflare connection (client certificate).
2. **"Allow Azure services" opens the database port to every Azure customer**; only the sign-in protects it then. Consider a private network connection; the production migrations then have to run inside Azure, for example as a Container Apps job.
3. **Source maps:** the web build publishes 278 of them, so everybody could read the original code, also after the repository turns private. Leave them out of the production build.
4. **The production `pages.dev` address** would show the site next to the real domain. Redirect it to `fridgefork.com` as on stage (§1.3), and put no Access application on it.
5. **Write the rollback commands for production** from the ones tested on stage (§1.4), with the production names.

### 1.4 The stage deployment workflow

`.github/workflows/deploy.yml` runs after every merge to `main` that changes the app (not for documentation or tests), or by hand:

1. **Build:** the API image (once per commit; a rerun uses the same image), the migration bundle and the web app. Nothing is changed on stage if one of them fails.
2. **Migrate** the stage database.
3. **Deploy the API** by image digest and wait until `/health/ready` answers 200. If the new version does not start, the old one keeps serving.
4. **Deploy the web app** to Cloudflare Pages, and the Worker that starts the scheduled jobs (§2).
5. **Smoke test** (`prod-smoke.cy.ts`, read-only).

The tests do not run again here, so `main` must require the check **`tests`** of `ci.yml` before a merge. It fails when any test job fails or is skipped.

**Who may deploy.** Azure trusts only jobs that run in the GitHub environment `stage`, and that environment accepts only the branch `main`. Trusting `main` alone is not enough: `claude.yml` starts on comments, also runs on `main` and may request sign-in tokens, so it could have signed in to Azure.

**When the repository turns private** (§12 #20), GitHub offers environments only from the Pro plan. Work through the checklist in §1.5 before the switch.

**Rollback** (practised on stage on 2026-12-30, back and forward again; both versions had the same app code). Take the web app back first and then the API, and go forward in the opposite order: a new web app may need API functions that the old API does not have.

1. **Web app:** Cloudflare → Workers & Pages → `fridgefork-stage` → Deployments → All deployments → the three dots next to the wanted production deployment (find it by its commit) → **Rollback to this deployment**. Going forward works the same way, with the newer deployment.
2. **API:** deploy the previous image again. Its digest is in the summary of the last deploy run ("Before (for a rollback)"), or in the version list:

   ```powershell
   az containerapp revision list --name ca-fridgefork-api-stage --resource-group rg-fridgefork-stage --all --query "[].{name:name,created:properties.createdTime,image:properties.template.containers[0].image}" --output table
   ```

   ```powershell
   az containerapp update --name ca-fridgefork-api-stage --resource-group rg-fridgefork-stage --container-name api --image "ghcr.io/trifshterev/fridgefork-api@sha256:<digest>" --revision-suffix <new-name>
   ```

   Each `--revision-suffix` can be used only once. The settings, secrets and access rules stay. The version was ready about 2 minutes after the command; until then the other one serves.
3. **Check:** `latestReadyRevisionName` is the new version, `/health/ready` answers 200, and a product search and a recipe page work.

The database is **not** rolled back, which is why migrations must stay backward compatible. The next merge to `main` that changes the app deploys the newest version again, so fix or revert the cause before it.

**Production** gets its own workflow and its own identity (T3.1), started by hand with the digest that runs on stage.

### 1.5 Checklist: turning the repository private

Decided 2026-12-30: nothing changes while the repository is public, because GitHub's standard machines cost nothing there. The switch comes once the app is live (§12 #20).

**Why it matters.** A private repository includes $12 of machine time a month (Free) or $18 (Pro). A Linux minute costs $0.006, a Windows minute $0.010, and every job is rounded up to a full minute. Measured in December 2026:

| What | Runs | Cost if private |
|---|---|---|
| One full test run (about 254 minutes) | 1 | $1.52 |
| Tests on our own branches | 55 | $63.55 |
| Tests on Dependabot's pull requests, 28–30 December | 15 | $14.50 |
| Deployments to stage | 5 | $0.51 |

Private repositories also get machines with 2 processors instead of 4, so the tests probably take longer than measured. Without a payment method GitHub stops all runs when the amount is used up, deployments included.

**Before the switch**

- [ ] **Take GitHub Pro.** On Free, a private repository has no environments with secrets and no protection of `main`. `deploy.yml` needs the first, and the rule "merge only with green `tests`" needs the second. With Pro the Azure sign-in stays as it is.
- [ ] **Set a monthly budget** for GitHub Actions with e-mail alerts, and decide on a payment method. Check the current prices first.
- [ ] **Dependabot only for security** (user decision 2026-12-30): set `open-pull-requests-limit: 0` for every entry in `.github/dependabot.yml`, which stops the regular update pull requests. Dependabot **alerts** stay on and are free. Automatic security pull requests stay **off** (as today), because Dependabot opens them as soon as a problem is published and cannot collect them for a monthly date.
- [ ] **Run the long tests only when a pull request is ready:** quick checks on every push, the browser and database tests once before the merge. `main` still requires the full `tests` check. This saves the most.
- [ ] **CodeQL stops working** on a private repository without a paid licence. Remove `codeql.yml`, and any rule that requires it, or decide to pay.
- [ ] **Search the Git history for secrets.** Everything in it has been public; a secret found there must be replaced, not only hidden. This is worth doing long before the switch.
- [ ] **Look at the forks:** public forks stay public after the switch.

**After the switch**

- [ ] One small pull request runs its tests, and its merge deploys to stage with a green smoke test.
- [ ] `main` still refuses a merge without a green `tests` check, and the environment `stage` still accepts only `main`.
- [ ] After a week, compare the used amount with the budget.

**Once a month from then on** (put it in the calendar)

- [ ] Open GitHub → Security → Dependabot and fix all alerts in **one** pull request, so the full tests run once.
- [ ] In the same pull request, take the newest .NET 10 patch and rebuild the API image. The image scan in `ci.yml` reports problems in the image itself, which Dependabot's alerts do not cover.
- [ ] **Do not wait for the monthly date** when an alert is critical or high and concerns something the live app uses.

## 2. Background workers → one start-up warm-up

**Built 2026-12-24 (T1.3).** The API no longer polls the database. The table further down describes the state before.
- One `StartupWarmup` loads the catalogue index, ratings and comment counts once. The nutrition worker waits in memory and wakes only after a change. The photo backfill runs in Development only.
- Four endpoints, ops key only (header `X-Ops-Key`): `POST /api/v1/ops/jobs/billing`, `/scan-retention`, `/ai-log-retention` and `/nutrition-recalc`. **200** = done, call again when `moreRemains` is true; **409** = still running; **500** = a step failed, so alert.
- After an importer run against a live database, call `POST /api/v1/admin/catalogue/reload`: it refreshes the caches and wakes the nutrition worker.

**Schedule (production):** billing hourly; the other three daily from 03:00 UTC.

**Schedule (stage), changed 2026-12-28:** all four jobs **once a week, together**, plus by hand during billing tests. A free database that pauses when the allowance runs out only accepts the default auto-pause delay of **60 minutes** (Azure refused 15). Each wake-up therefore uses at least 1,800 of the 100,000 free vCore-seconds a month: once a day would take about 54,000, once a week takes about 8,000. The Worker also needs a Cloudflare Access service token for `stage-api.`, its own one.

**The job Worker (T2.3, live on stage since 2026-12-30, first run on 4 January 2027):** `web/workers/scheduled-jobs`, on stage `fridgefork-jobs-stage`, every Monday at 05:00 UTC.
- It wakes the API (up to 4 minutes), then runs the four jobs one after another: up to 3 calls while `moreRemains` is true, a wait on 409, one more try after a temporary error, none after 401, 403 or the Access login page. It stops before Cloudflare's limit of 15 minutes.
- It has no address, so only the schedule can start it. The compatibility flag `global_fetch_strictly_public` must stay on: without it, a Worker's request to its own zone skips Access and goes straight to the API.
- **Healthchecks.io** (free up to 20 checks) sends the alert for a failed **and** for a missing run. The Worker cannot report that it never started, and Azure log alerts look back 2 days at most. Reports contain only job names, counts and statuses.
- Production adds an environment to `wrangler.jsonc` with two schedules and two checks. The free plan allows 5 schedules per account.

The API registers 9 hosted services (8 in `Program.cs`, 1 in the auth set-up); `AuthStartupCheck` only validates configuration once at start-up.

| # | Service | What it does | When | Verdict |
|---|---|---|---|---|
| 1 | `CatalogueIndexWarmup` | Loads ~27,000 recipes into memory; `/health/ready` is 503 until done | Once at start-up | **Keep** (search needs it) |
| 2 | `RecipeRatingCacheWorker` | Fork-o-meter totals in memory | Start-up, then every 10 min | Reload is only for other replicas and deleted accounts → **load once** |
| 3 | `RecipeCommentCountWorker` | Comment counts in memory | Start-up, then every 10 min | Same as #2 |
| 4 | `BillingJobsWorker` | Prepaid (MobilePay / bank transfer) only: start due years, end expired years, re-send missed confirmations, trial payment reminders on days 4 and 6, end unpaid trials (+ renewal reminders, off) | Every 15 min | **Move to a scheduled job**. Card, Klarna, SEPA and Business run on Stripe webhooks |
| 5 | `FridgeScanRetentionWorker` | Deletes scan history older than 90 days | Daily | **Move to a scheduled job** |
| 6 | `AiCallLogRetentionWorker` | Deletes AI call logs older than 400 days | Daily | **Move to a scheduled job** |
| 7 | `RecipeImageBackfillWorker` | Stock-photo backfill | Already off outside Development | **Remove from production**; a dev-PC task, photos copied to R2 |
| 8 | `NutritionRecalcWorker` (new, PR #20) | Recalculates recipes whose lines, servings or product data changed, and rows of an older calculator version | **Every 30 s** | **Stop the polling**: it would keep the stage database awake around the clock and use up the free offer. Run it when something changed, plus a daily job |

**Target: one start-up warm-up, no polling loops in the API.**
1. **Merge #1–#3 into one `StartupWarmup`.** Votes and comments already update the caches in place; the account soft-delete and erase handlers clear that account's cache entries directly. Safe because production stays at one replica (required anyway by the in-memory catalogue). If more replicas are ever needed, reintroduce a reload or move the caches to Redis.
2. **Run #4–#6 from outside.** Add `POST /api/v1/ops/jobs/{billing|scan-retention|ai-log-retention|nutrition-recalc}`, protected by the existing **ops key** (ops key only, not the admin policy). Each call runs the existing handlers once and returns their counts; the handlers already claim rows and retry failures. Trigger them with a **Cloudflare Worker Cron Trigger** (decided 2026-12-17): billing hourly, retention daily at 03:00 UTC. Alert when a job misses two runs.
   - Hourly billing could start a prepaid renewal year up to an hour late, so the access check also accepts a paid year whose start time has passed (decided 2026-12-17).
3. **Remove #7** from the production host.
4. **#8 runs on demand** (decided 2026-12-24, §12 #17). Saving a recipe, a product mapping or a dish type already marks the affected rows stale; the same save now also wakes the worker in-process, which drains the queue and goes back to sleep. It also drains once after start-up. `POST /api/v1/ops/jobs/nutrition-recalc` runs daily as a safety net. This is safe because there is one replica. Until it is built, set `Nutrition:RecalcEnabled=false` on stage and run `calc-nutrition --stale` from the importer after edits.
   - A new calculator version makes every recipe stale (27,000 rows). Run `calc-nutrition --all` from the importer during the deploy instead of letting the API work through them on the Basic database.

**Effect:** no feature changes, as long as account deletions clear the caches and the cron runs. Without polling, the stage database can sleep and stage can scale to zero.

## 3. Business subscriptions

**Built (on `main`):**
- Business is a plan on the **organization**, sold per kitchen: one Stripe subscription, quantity = kitchens.
- Prices **excluding VAT**: €99.99 a month / €999 a year per kitchen (Bulgaria €59.99 / €599). A Finnish business pays 25.5 % VAT on top; an EU business with a valid VAT ID gets the reverse charge (0 %).
- 7-day trial.
- Sales-led: SuperAdmin presses **"Send Business checkout"**; the CompanyAdmin gets a signed link that opens Stripe Checkout with VAT ID and billing address collection.
- An added kitchen is charged at once, prorated. The user limit (`CompanyUserLimit`) is separate: only SuperAdmin changes it (decided 2027-01-01).
- Payment-failed notice and e-mails, cancellation, the Business card on `/company`.
- No consumer withdrawal for B2B. The onboarding fee is invoiced outside the app.

**Deployment needs:**
1. Persisted Data Protection keys (B1): the checkout link is signed with them.
2. Live Stripe: the 4 Business prices (Europe and Bulgaria, monthly and yearly, tax-exclusive) through `stripe-setup.ps1 -Live`; Stripe Tax with the FI `standard` + `oss_union` registrations; invoice settings (company name, Business ID 2757634-1, VAT number, invoice numbering, the reverse-charge note).
3. The B2B section of the Terms is live; the CompanyAdmin's e-mail is delivered (SPF/DKIM on `fridgefork.com`).
4. **Shop the Fork** is on at launch if the supplier links pass the stage checks, otherwise switched on later (decided 2026-12-17); grant the restricted wholesalers (Meira Nova, Valio Aimo) per organization at onboarding.
5. Choose the tool for the onboarding-fee invoice: Stripe one-off invoices (one ledger) or the accountant's system.
6. Payment methods: **card + SEPA Direct Debit** (already built; decided 2026-12-17). Verify a SEPA payment on stage with Stripe's test IBAN. Pay by invoice only when a customer asks.

**Rehearse on stage:**
1. SuperAdmin creates the organization, with its VAT number, and its Owner (the CompanyAdmin role).
2. SuperAdmin sends the checkout link (kitchens, monthly/yearly, region).
3. The Owner pays. Stripe asks for a VAT ID only when none was entered in step 1.
4. The CompanyAdmin creates the kitchen accounts.
5. Add a kitchen; let a payment fail (Stripe test card `4000 0000 0000 0341`).
6. Cancel.

Run it for a Finnish business (25.5 %), a German one with a VAT ID (0 %) and a Bulgarian one.

**Advice:**
- **Business is web-only.** Kitchen staff sign in to the mobile app; their access comes from `/me` capabilities. The apps never show a Business price or checkout link (Apple 3.1.3(c), services sold to organizations for their staff; Business is not sold in Google Play either).
- Business checkout already offers card and SEPA Direct Debit; add pay by invoice (e.g. 14-day terms) only when a customer asks.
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
- Azure subscription set up as in §1.2 (Basic support plan, resource groups, region policy, budgets, billing profile, MFA).
- GitHub Environments `stage` and `production`, with a required reviewer on production.
- **App-store accounts as a private person** (§9.1). First ask Google Play support whether a personal account is right for this app; no D-U-N-S number is needed unless they say no.
- Accountant: VAT OSS, B2B invoices, app-store payouts to a personal store account.
- Google Cloud and Meta developer accounts for sign-in (§6.2).

### Phase B — code before the first deploy

| # | Item | Owner |
|---|---|---|
| B1 | Persist Data Protection keys (database, encrypted with a Key Vault key, one key ring per environment) | domain-data (table + migration) → application-api |
| B2 | `UseForwardedHeaders` / `CF-Connecting-IP`, trusting Cloudflare's ranges | application-api |
| B3 | Worker changes (§2) | application-api, domain-data |
| B4 | Per-environment settings: `Launch`, `SnapFridge:MinLevel`, `Billing:*`, `Storage:Provider=R2`, `RecipeImages:Enabled=false`, `Nutrition:*`, `ShoppingBasket:*`, `Cors`, `App:PublicWebBaseUrl`, `Auth:External:*` | application-api |
| B5 | `prod-smoke.cy.ts`: runs on stage and production, **read-only**. It cannot sign in, because the real Turnstile check blocks automation, so sign-in is checked by hand after a deploy | qa-test |
| B6 | CodeQL, `dependabot.yml`, vulnerable-package and `npm audit` checks | orchestrator |
| B7 | `deploy.yml`: build → stage automatically → production after approval; migrations bundle; OIDC to Azure | orchestrator |
| B8 | `copy-catalogue`: carry the reviewed catalogue to a new database (§5.1) | domain-data |

### Phase C — stage
1. Infrastructure per §1; migrations through the pipeline.
2. Data as in §5.1; photos to R2; test accounts; Cloudflare Access; smoke spec.
3. On stage: the checklist in `docs/billing/stripe-sandbox-test.md` on a real URL; the Business rehearsal (§3); SnapMyFridge with real AI; Google and Facebook sign-in (§6); the **OWASP ZAP baseline scan** (against stage, never production).

### Phase D — production
1. **Infrastructure:** Azure SQL Basic, scaled up for the import and back down (§1.1); Container App min 1 / max 1; Key Vault; Log Analytics with alerts; backup retention including weekly long-term backups.
2. **Data:** migrate; copy the catalogue as in §5.1; photos to R2; `create-admin --role SuperAdmin`, then the admins; `/admin/go-live-status` at 100 % for EN and FI; the nutrition counts match dev.
3. **Closed check:** `Launch:Public=false`, smoke spec, `SnapFridge:MinLevel=Admin`.
4. **Live Stripe:** `stripe-setup.ps1 -Live` (consumer and Business prices), tax registrations, webhook; one real €2.99 purchase and refund; then `Billing:CheckoutEnabled=true`.
5. **Launch:** `Launch:Public=true`, `VITE_SEO_INDEXABLE=true`, GA4 ID, Google and Facebook sign-in keys, sitemap to Search Console, Mozilla Observatory, ASVS level 1, close monitoring in the first week.
6. **GDPR before launch:** OpenRouter DPA, DPIA screening, breach runbook; Privacy lists Google, Meta and Apple as sign-in providers.

### 5.1 Data for a new database (stage and production)

**A rebuild from the import files does not reproduce the reviewed catalogue** (checked 2026-12-23):
- `load` and `import-csv` write the translations as **Draft**. A fresh database would start at 0 % reviewed in `go-live-status`, not the 100 % of the dev database, and hide the recipes in those languages.
- 470 Kaggle recipe lines were moved to the right product (rice → corn, greens → chard, and so on) by a script that uses the dev database's own row ids, so it does nothing elsewhere.
- About 100 gotvach.bg lines with a wrong unit (g or ml stored as kg, litres or pieces) were fixed with direct SQL, plus a few single products. These scripts are only in the git-ignored `.local/nutrition-review/`.
- Recipes edited by hand in the dev app are not exported either.

**Decided (§12 #18): copy the catalogue from the dev database.** The importer verb `copy-catalogue [--dry-run] [--resume]` (T1.7, built 2026-12-24) copies only the catalogue tables into an **empty, migrated** database of the same schema version. The target connection string comes from the environment variable `FRIDGEFORK_CopyCatalogue__Target`, never from the command line. A local test copy took 108 seconds and produced a 401 MB database. On Azure, scale the target up to S2 first (estimated 15–30 minutes); on Basic it would take hours:
- **The table list was approved by the user on 2026-12-24.** A new table must be put on one of the lists, or the command refuses to run.
- **Copied (16 tables):** `Products`, `ProductTranslations`, `ProductUnitWeights`, `ProductNutritionProfiles`, `NutritionSources`, `FoodNutrition`, `FoodNutritionNames`, `FoodPortions`, `Recipes` (catalogue only, no author), `RecipeTranslations`, `RecipeIngredients`, `RecipeIngredientTranslations`, `RecipeSteps`, `RecipeStepTranslations`, `RecipeNutrition`, `Retailers`.
- **Emptied in the copy:** who reviewed, edited, hid or deleted a row, and the link to an approval batch. Review statuses and dates stay.
- **Never copied, personal data (GDPR):** users, roles, organizations, subscriptions and payments, fridges, scans, saved items, menus, cookbooks, meal plans, shopping lists, comments, ratings, reports, submissions, and recipes written by users.
- **Never copied, logs and history:** `AuditLogs`, `AiCallLogs`, `ApprovalBatches`, `RecipeRevisions`, `RecipeNutritionHistory`.
- **Never copied, per environment:** AI models, routes and settings, `FeatureSwitches`, `DataProtectionKeys`.
- It refuses a target that already has recipes, and prints row counts per table for both sides.

Steps for each new database:

| # | Step |
|---|---|
| 1 | Migrations, through the pipeline |
| 2 | `calc-nutrition --stale` on dev, then `copy-catalogue` with a dry run first |
| 3 | Copy the recipe photos to the environment's R2 bucket |
| 4 | **Required in every environment (user decision 2026-12-28):** the owner's SuperAdmin account, with `create-admin --role SuperAdmin`. The owner types the password; it differs per environment, and the address stays out of this public repository. Check that the account exists before the environment counts as ready. Then the other accounts |
| 5 | Start or restart the API; compare `go-live-status` and `nutrition-report` with dev |
| 6 | **AI Management:** the API seeds the models on first use; as SuperAdmin, check that they equal the intended ones (`docs/ai-model-management-plan.md`, Deployment instructions) |
| 7 | **Admin → Feature switches:** `smart-basket` and `nutrition` start **off** in a new database |
| 8 | **Admin → Shops:** check S-kaupat and eBag (values in `docs/smart-shopping-basket-plan.md` §11) |

**Alternative: rebuild from files.** Keep this as the disaster-recovery path. Set `$env:FRIDGEFORK_Ai__Provider = "Fake"` first, then: `load` → `import-shop-hints` → `import-csv` → `rematch-csv-lines --apply` → `import-allergens` → `import-nutrition-source` (Fineli, НЦОЗА, USDA) → `import-nutrition-mappings` → `import-servings` → `import-dish-types` → `classify-yield-groups` → `classify-dish-types` (rules only) → `calc-nutrition --all` → reload the catalogue. Afterwards every EN/FI translation must be approved again and the fixes above redone.

**After the first load**, stage and production have their own data: later corrections go through the admin pages there, or through the `import-*` verbs with the committed files in `db/catalogue/`.

**Back up now**, outside this PC: the dev `FridgeFork` database, `.local/importer/`, `.local/nutrition-sources/` and the photo storage. The dev database is the only copy of the reviewed catalogue.

## 6. Sign-in with Google, Facebook and Apple (web and mobile)

### 6.1 What existed before the web round (§6.6)

- **Google and Facebook on the web** (`src/FridgeFork.Infrastructure/Auth/External/ExternalLogins.cs`): a server redirect flow. The browser goes to `/api/v1/auth/external/{google|facebook}`, the provider calls back, and `/auth/external/complete` redirects to the web app. A provider is switched on only when its ClientId and ClientSecret are set; `GET /auth/providers` lists the switched-on ones, and the web buttons stay hidden otherwise (`web/src/features/auth/externalProviders.ts`).
- **Rules already enforced** (`ExternalSignIn.cs`): a linked login signs in (2FA respected); a new identity finishes the sign-up wizard with a short-lived ticket; an e-mail that belongs to an existing account is **never auto-linked** (`external-email-exists`, account-takeover protection); Admin and SuperAdmin accounts never sign in with a provider; no token ever goes in a URL.
- **Missing:**
  - **Apple**, on the web and in the apps;
  - a way for a signed-in user to **connect** a provider to their account (today an existing password user who taps "Continue with Google" hits a dead end);
  - **native** sign-in for the apps (the redirect flow and the refresh cookie are web-only);
  - Facebook and Apple buttons in the design: the Auth mockups show only Google.

### 6.2 Provider set-up (the user, with a guided checklist)

**Google (Google Cloud console)**
- OAuth consent screen: app name, logo, `fridgefork.com` as authorised domain, Privacy and Terms URLs; scopes `openid email profile` only (no sensitive scopes, so no security review; brand verification is needed to show the logo). Publishing status **In production**.
- OAuth clients:
  - **Web**: redirect URIs for production, stage and localhost (`{api}/api/v1/auth/external/google/callback`);
  - **iOS**: the bundle ID;
  - **Android**: the package name with the SHA-1 of the **Play App Signing key** and of the upload/debug keys.

**Facebook (Meta for Developers)**
- A Consumer app with Facebook Login; permissions `public_profile` and `email` (standard access).
- Privacy Policy URL, **data-deletion instructions URL** (or a deletion callback), app icon, category; switch to **Live** mode. Meta may ask for business verification.
- Valid OAuth redirect URIs for production and stage; iOS bundle ID; Android package and key hashes.
- On iOS, Facebook's SDK uses **Limited Login** when the user declines tracking: the app gets an OpenID token (a JWT) instead of an access token, and the server must verify that JWT.

**Apple (Apple Developer, with the individual membership of §9.1)**
- Apple's help pages mention no organization-only limit for Sign in with Apple, but do not confirm it for individuals either. Check that the capability, the Services ID and the e-mail relay are offered right after enrolment (T4.1).
- App ID with the Sign in with Apple capability (the iOS app).
- A **Services ID** for the web, with the domains and return URLs (`{api}/api/v1/auth/external/apple/callback`, production and stage).
- A **Sign in with Apple key** (`.p8`). The client secret is a JWT signed with it (at most 6 months valid), so the server generates it from the key, never stores a fixed one.
- **Private Email Relay**: register the sending domain `fridgefork.com` (SPF/DKIM), or e-mails to `@privaterelay.appleid.com` addresses bounce.
- Optional: the server-to-server notification endpoint (account deleted, e-mail forwarding changed).

### 6.3 Backend work

1. **Apple on the web** as the third provider (OpenID Connect handler or the `AspNet.Security.OAuth.Apple` package): `ExternalProvider.Apple`, listed by `GET /auth/providers`, same outcomes as Google and Facebook.
   - Apple returns with **`response_mode=form_post`** (a cross-site POST), so the correlation and nonce cookies need `SameSite=None; Secure`.
   - Apple sends the user's **name only on the first sign-in**: keep it then.
   - Keep Apple's refresh token (encrypted) so the account can be revoked later.
2. **Account deletion revokes Apple tokens** (Apple's `/auth/revoke`, required by Apple when an account is deleted); export and erase cover the linked logins.
3. **Connected sign-in methods**: `GET /me/logins`, link a provider while signed in (a fresh provider round-trip), unlink only when a password or another method remains. Audited. The no-auto-link rule stays.
4. **Native sign-in endpoint** for the apps: `POST /auth/external/{provider}/native` with the provider's token — Google ID token (audience = the iOS, Android or web client ID), Apple identity token (audience = the bundle ID; the authorization code is exchanged server-side for the refresh token), Facebook access token (checked with `debug_token`) or Limited Login JWT (checked against Facebook's JWKS). The same outcomes as the web flow (signed in, 2FA challenge, sign-up ticket, e-mail exists, refused), with the tokens in the response body (native sign-in, §8 R1).
5. **A fake external provider** in the `Testing` environment, so integration and E2E tests cover the flows without real accounts.

### 6.4 UI

- **Web:** three buttons on Login and on the sign-up wizard, in a fixed order, with equal size and prominence; a **Connected sign-in methods** panel in Account. Brand marks are used exactly as each provider's guidelines say (Apple HIG button styles and texts, the Google "G" mark, the Facebook "f"); the Kitchen look applies only to the layout around them. Labels in bg, en and fi.
- **Mobile:** the native buttons — `expo-apple-authentication` on iOS, `@react-native-google-signin/google-signin` (Credential Manager on Android), `react-native-fbsdk-next` for Facebook.
- **Apple on Android:** someone who signed up with Apple on an iPhone needs a way in on Android and on the web. Apple is offered on Android through the web flow in an in-app browser (decided 2026-12-16, §12).

### 6.5 Order

1. **Web launch: Google and Facebook only** (decided 2027-01-02). Apple's yearly fee would start long before the iPhone app needs it. The Apple code is on stage, and its button stays hidden without keys.
2. **Before the iOS app:** the Apple membership and keys, Apple on the web and in the apps, and the native endpoint. Launch Apple on the web first, so iPhone users can also sign in on the web.

### 6.6 Design of the web round (T4.2–T4.5, 2026-12-30)

Decided from the code, so there is **no migration**: Identity's `AspNetUserLogins` holds the links and `AspNetUserTokens` holds Apple's refresh token. The native endpoint (T4.6) is not part of this round.

**Apple**
- Package `AspNet.Security.OAuth.Apple` 10.x. Settings `Auth:External:Apple:{ClientId,TeamId,KeyId,PrivateKey}`: the Services ID, the team, the key ID and the text of the `.p8` file (real line breaks or `\n`). Apple is on only when all four are set; a key that cannot be read stops start-up with a clear message that never prints the key.
- Order everywhere: Google, Facebook, Apple.
- An e-mail counts only when the provider says it is verified (`email_verified`, Google and Apple). Otherwise the outcome is `external-email-missing`, because sign-up marks the address as confirmed.
- Apple's refresh token is encrypted with Data Protection (its own purpose) and stored as a user token (`Apple` / `refresh_token`). During sign-up it travels inside the encrypted 15-minute ticket. A later Apple sign-in replaces it. It never appears in a log, a response, the data export or the audit log.
- Apple's `/auth/revoke` is called after the commit when the user deletes the account, when a SuperAdmin erases it and when Apple is disconnected. A failed call never blocks the action: it is logged, and after a self-deletion the token stays stored so that the erase tries again. After a success the token is deleted.

**Connected sign-in methods**
- `GET /me/logins` → `{ hasPassword, methods: [{ provider, linked, canLink, canUnlink }] }`: the switched-on providers and every linked one.
- `POST /me/logins/{provider}/link` with `{ password?, lang }` → `{ startUrl }`, a path on the API that the browser then opens. It asks for the password again (or a sign-in within the last 10 minutes when the account has none), because a new sign-in method gives lasting access.
- **The round-trip is bound to the browser that asked.** The POST sets a short-lived HttpOnly cookie, and the start address only works with it. Without this, an attacker could send a victim a link that silently connects the victim's Google account to the attacker's FridgeFork account.
- The account and its session are checked again at the end. The browser lands on `/{lang}/account?tab=security` with `linked={provider}` or `linkError={code}`: `external-login-taken`, `external-provider-linked` (another account of the same provider is already connected), `external-refused`, `external-failed`.
- `DELETE /me/logins/{provider}` with `{ password? }`: 409 `last-sign-in-method` unless a password or another **switched-on** provider remains.
- **Connecting needs a confirmed e-mail** (403 `email-not-confirmed`). Otherwise someone could register with another person's e-mail, connect their own Google account and still get in after the real owner takes the account over with "Forgot password".
- Admin and SuperAdmin accounts cannot connect a provider. Linking and unlinking are audited. A sign-in never links by e-mail.

**Fake provider (tests)**
- `Auth:External:Fake=true` registers all three providers without a network. It is allowed only in the `Testing` environment; anywhere else start-up fails. It is off by default and on in the E2E environments.
- It uses the real remote-authentication base class, so state, correlation cookie, callback, `/complete` and the failure path are the production ones. The identity comes from a test cookie that Cypress sets.

**Buttons:** same size and prominence, white with a thin outline and the original brand mark, texts "Continue with …" in the three languages. The Auth mockups show only Google, so the look is reviewed from screenshots instead of waiting for T5.2.

**Before Apple goes live**
- The Apple logo in `web/src/features/auth/ProviderMark.tsx` is a redrawn copy: replace it with Apple's official file.
- The buttons are pill-shaped like the rest of the app; Apple describes rectangular ones, and "Продължи с Apple" is our own wording. Settle both against Apple's guidelines, and check Meta's brand page.

**Open points**
- Proposed, not decided: an e-mail to the account owner whenever a provider is connected or disconnected.
- Disconnecting changes the account's security stamp, so an open password-reset link stops working. Confirmation links keep working (since #48 they no longer depend on the stamp).

**Privacy wording (T4.7)**

Google and Facebook are covered. The `data` and `processors` sections have named them since legal version `2026-11-06`, and version `2027-01-02` adds their sign-in cookies to `storage`.

**For Apple, drafted and not published.** These sentences replace the ones about Google and Facebook. They need a new legal version, which asks every user to accept again, so publish them with the other changes of that time, but before the Apple button appears.

| Section | en | bg | fi |
|---|---|---|---|
| `data` | If you sign in with Google, Facebook or Apple, we receive your name, email address and an account identifier from them. We do not receive your password. With Apple you can hide your email address; we then receive a relay address from Apple. Apple also gives us an access key (token). We store it encrypted and use it only to end the connection when you disconnect Apple or delete your account. | Ако влезеш с Google, Facebook или Apple, получаваме от тях името ти, имейл адреса и идентификатор на профила. Не получаваме паролата ти. При Apple можеш да скриеш имейл адреса си; тогава получаваме от Apple адрес за препращане. Apple ни дава и ключ за достъп (token). Пазим го криптиран и го използваме само за да прекратим връзката, когато прекъснеш връзката с Apple или изтриеш профила си. | Jos kirjaudut Googlella, Facebookilla tai Applella, saamme niiltä nimesi, sähköpostiosoitteesi ja tilitunnisteen. Emme saa salasanaasi. Applella voit piilottaa sähköpostiosoitteesi, jolloin saamme Applen välitysosoitteen. Apple antaa meille myös käyttöavaimen (token). Säilytämme sen salattuna ja käytämme sitä vain yhteyden katkaisemiseen, kun poistat Applen liitoksen tai tilisi. |
| `processors` | Google, Facebook (Meta) and Apple, only if you choose to sign in with them. | Google, Facebook (Meta) и Apple – само ако избереш да влезеш чрез тях; | Google, Facebook (Meta) ja Apple, vain jos valitset kirjautumisen niillä; |
| `storage`, after the first sentence | While you sign in with Google, Facebook or Apple, or connect one of them, we set a few more strictly necessary cookies. They work for at most 15 minutes. | Докато влизаш с Google, Facebook или Apple или свързваш някой от тях, поставяме още няколко строго необходими бисквитки. Те важат най-много 15 минути. | Kun kirjaudut Googlella, Facebookilla tai Applella tai liität jonkin niistä, asetamme lisäksi muutaman ehdottoman välttämättömän evästeen. Ne ovat voimassa enintään 15 minuuttia. |

## 7. Mobile design: the app follows the web

The Kitchen design system (`docs/design/kitchen/system/`) is written for both the web (desktop with a sidebar) and the phone app (floating tab bar). Its components are Button, Chip, Cover, Field, ForkLoader, HandBell, MenuTicket, ProductRow, RecipeTicket, SidebarNav, SnapCard, SummaryCard, TabBar and TicketPrinter. There are 17 mobile screen mockups (`*Mobile.dc.html`, 390 px): Account, Auth, Cookbooks, Diets, Editor, Fridge, Kitchen home, Landing, Planner, Plans, Recipe, Saved, Scan history, Search, Shopping, Snap, Suggestions.

### 7.1 One source of truth
- `tokens.json` generates **both** the web CSS variables and the RN theme object (one script, run in CI), so the two never drift.
- The same fonts: Nunito, Nunito Sans, Caveat and IBM Plex Mono (all with Cyrillic, all OFL), bundled with `expo-font`.
- The same texts: the bg/en/fi JSON files in `packages/shared`.
- The same test hooks: `testID="<feature>-<element>"` in RN mirrors `data-cy` on the web, so Maestro and Cypress use the same names.

### 7.2 Native adaptation (keep the look, follow the platform)
- **Layout:** safe areas, the floating tab bar above the home indicator, the Android back button and iOS swipe-back, keyboard avoidance, pull-to-refresh.
- **Patterns:** bottom sheets instead of modals, the native share sheet, native date pickers (planner, expiry dates), the native camera for SnapMyFridge.
- **Tickets:** the zigzag edge and perforation with `react-native-svg` (no `clip-path`); the tilt with transforms; berry-tinted shadows with an SVG or shadow library (Android elevation cannot tint).
- **Motion:** Reanimated for the bell, fork loader and ticket printer; everything stops when the system's Reduce Motion is on. Haptics on the bell spin.
- **Text:** follow the system text size up to a sensible limit; Finnish and Bulgarian run 20–40 % longer, so titles wrap.
- **Theme:** light only in v1 (decided 2026-12-16; the design has no dark mode; set `userInterfaceStyle: light`).

### 7.3 Screens that need new mockups
1. App icon (iOS, Android adaptive and monochrome icons) and the splash screen.
2. First-run onboarding: what the app does, language, and a camera pre-prompt before the system permission dialog.
3. Sign-in and sign-up with **Google, Facebook and Apple** (web and mobile).
4. Account → Connected sign-in methods.
5. Plans with in-app purchase: the store's price on the button, "managed on the web" for web subscribers, and **Restore purchases** (Apple requires it).
6. Push-notification pre-prompt.
7. Comment Report / Hide sheet.
8. "Update required" screen (`minAppVersion`).
9. Offline and error states.
10. Store screenshots and the Play feature graphic, in bg, en and fi.

New mockups go on the same canvas, in `docs/design/kitchen/screens/`, as `*Mobile.dc.html` (and `*Desktop.dc.html` for the web sign-in and account changes).

**Who designs (decided 2026-12-16):** an agent with the design skill makes the mockups from the Kitchen system (tokens, components, brand book) and each provider's button guidelines; the user reviews and approves every screen before it is built. No screen is built from an unapproved mockup.

### 7.4 RN component kit
`mobile/src/ui` mirrors the web kit by name and props (Button, Chip, Field, Cover, ProductRow, RecipeTicket, MenuTicket, SummaryCard, SnapCard, TabBar, ForkLoader, HandBell, TicketPrinter, plus the provider buttons). A development-only **design gallery** screen shows every component in every state, for a side-by-side review against `preview.html` on real phones before screens are built.

## 8. React Native

### R0 — set-up decisions
- **Expo** with development builds and EAS Build, Submit and Update (over-the-air fixes without a store review), New Architecture.
- **Layout:** `mobile/` for the app and `packages/shared` for the bg/en/fi JSON (extend the key-parity check), the generated design theme (§7.1) and DOM-free helpers (`planLimits`, `spinRounds`, `nextCharge`, …).
- **API client:** a second Orval target for RN with its own mutator (token in SecureStore). TanStack Query works the same.
- **`AGENTS.md` changes:** an owner for `mobile/**` and `packages/**` (e.g. a new `mobile` agent); an exception to "Cypress only", because Cypress cannot drive native apps — **Maestro** for mobile E2E, owned by qa-test.

### R1 — backend work
1. **Native sign-in:** the refresh token comes back in the response body and is kept in SecureStore (Keychain / Keystore), with the same rotation and reuse rules. The cookie flow stays for the web.
2. **Google, Facebook and Apple native sign-in** (§6.3, item 4).
3. **In-app purchases:** **RevenueCat** (decided 2026-12-17: receipt validation, one webhook format mapped onto `Subscription` with `PaymentProvider.AppStore` / `GooglePlay`; free up to a revenue threshold; listed in Privacy as a processor, with a DPA). One subscription per account: a web subscriber sees "managed on the web".
4. **App Attest / Play Integrity** instead of Turnstile in the apps.
5. **Deep links:** `apple-app-site-association` and `assetlinks.json` served from Pages (e-mail confirmation, password reset, checkout returns).
6. **Push notifications** (Expo push → APNs/FCM), e.g. expiry reminders; they also answer Apple's "just a website" concern (4.2).
7. **Report / hide** for comments (§4).
8. **`minAppVersion`** in `GET /site-status` for forced updates.
9. **No breaking changes to `/api/v1`** once an app ships: add a breaking-change check (e.g. `oasdiff`) to CI.

### R2 — app v1 scope
- **In:** guest fridge → suggestions → recipe, with the diet and allergy note and the nutrition panel (when switched on); sign-in by e-mail, Google, Facebook or Apple; My Kitchen (saved recipes and menus, cookbooks, planner, shopping list, extra fridges); SnapMyFridge with the native camera; Shop the Fork links (`Linking.openURL`); plans with in-app purchase; account (profile, connected sign-in methods, export, **deletion**, legal re-acceptance); bg/en/fi.
- **Out (web only):** Admin, CompanyAdmin, buying Business, recipe submission (later).

### R3 — testing
EAS build profiles `development` and `preview` → stage (Access service token), `production` → production. Maestro flows run against stage, with the fake external provider for sign-in; real Google, Facebook and Apple sign-in are checked by hand on stage with a checklist.

## 9. Google Play

1. **Personal** developer account ($25), see §9.1. New personal accounts must run a **closed test with at least 12 testers for 14 days in a row** before they may ask for production access.
2. Payments profile in the user's own legal name, tax details, the **EU trader (DSA)** declaration. Google shows the legal name, country and developer e-mail, and the **full address** because the app earns money.
3. Create the app with Play App Signing; upload an AAB targeting the API level Play requires that year. Add the Play App Signing SHA-1 to the Google Android OAuth client and the Facebook key hashes.
4. Subscriptions: Pro and Premium, monthly and yearly base plans, each with a 7-day free-trial offer; prices from `docs/billing/store-prices.md`. **No Business.**
5. Policy forms: the **Health apps declaration** (every app fills it in; calories, diets and meal planning point to "Nutrition and Weight Management"), **Data safety** (account data, sign-in providers, photos sent to OpenRouter, purchases, crash data), IARC rating, target audience (adults), camera permission, the **account-deletion web page**.
6. Store listing in bg, en and fi, with the screenshots from §7.3.
7. Internal testing (license testers for purchases) → closed testing (12+ testers opted in for 14 days without a break) → apply for production access → production with a staged rollout (10 % → 50 % → 100 %).

### 9.1 Who publishes the apps (decided 2026-12-23)

**The first version is published by the user as a private person**, in both stores. No company account and no D-U-N-S number.

| | Apple | Google Play |
|---|---|---|
| Is a toiminimi treated as a person? | **Yes, officially.** A sole proprietor or single-person business enrols as an **individual** | **Not stated.** Google offers *personal* and *organization* accounts and asks businesses to choose organization. Its help pages do not mention sole traders |
| D-U-N-S | Not needed | Not needed for a personal account; required for an organization account |
| Name shown in the store | The user's **personal legal name** as the seller; a trade name such as Shterev TD or FridgeFork is not accepted there | The legal name |
| Shown publicly in the EU | Trader contact details: address or P.O. box, phone, e-mail | Legal name, country, e-mail and full address |
| Extra work | None | 12 testers for 14 days (§9 step 7) |
| Commission | The Small Business Program (15 %) is open to individual developers | No difference between the account types found in Google's help pages |

**Risk to clear before opening the Google account (T0.9).** Google requires an **organization** account for health apps. Its examples are medical and human-subjects research apps, but its definition of health apps includes nutrition trackers, and FridgeFork now shows calories and plans meals. Ask Play Console support in writing: *"I am a Finnish sole trader. May a recipe app with meal planning and calories per serving be published from a personal account?"*
- **Yes:** go on with the personal account.
- **No:** open an organization account for Google only, with a D-U-N-S number for the toiminimi (free; Google says up to 30 days). Apple stays individual.

**What this means for the rest of the plan:**
- **The business does not change.** The web, Stripe, Business invoices, Azure and the Terms stay in the name of Shterev TD. Shterev TD is the user's **toiminimi** (confirmed 2026-12-23), so it and the user are the same legal person and the store income belongs to the same business; the accountant confirms the bookkeeping (T0.2).
- **The Terms and Privacy stay as they are** (user decision, 2026-12-23): Shterev TD remains described as a company registered in Finland. A toiminimi counts as a company here, so no text changes.
- **Privacy at home:** the published address is the one given to the stores. Decide before enrolling whether to use a business address. Apple's enrolment does not accept a P.O. box, although its public trader details may show one.
- **Moving to a company later:** Apple converts an individual membership on request. Prefer that to transferring the app to a new account, because a transfer needs extra steps for Sign in with Apple users and subscriptions. For Google, confirm the current steps with support first.

Sources, read 2026-12-23: [Apple D-U-N-S](https://developer.apple.com/help/account/membership/D-U-N-S/), [Apple enrolment](https://developer.apple.com/support/enrollment/), [Apple Small Business Program](https://developer.apple.com/app-store/small-business-program/), [Google account types](https://support.google.com/googleplay/android-developer/answer/13634885), [Google account information](https://support.google.com/googleplay/android-developer/answer/13628312), [Google testing rule](https://support.google.com/googleplay/android-developer/answer/14151465), [Google health apps](https://support.google.com/googleplay/android-developer/answer/13996367), [Health apps declaration](https://support.google.com/googleplay/android-developer/answer/14738291).

## 10. Apple App Store

1. Apple Developer Program as an **individual** (€99 a year, no D-U-N-S), see §9.1. The seller name is the user's personal legal name.
2. **App Store Small Business Program** (15 % commission instead of 30 %; open to individual developers).
3. Paid Apps agreement, bank and tax details in the same legal name, DSA trader declaration (address, phone and e-mail are shown publicly in the EU).
4. Bundle ID with Sign in with Apple, Push and Associated Domains; a subscription group for Pro and Premium (monthly and yearly, 7-day introductory offer); check every price point in `store-prices.md` exists.
5. Build: `PrivacyInfo.xcprivacy`; camera and photo-library permission texts in bg, en and fi; `ITSAppUsesNonExemptEncryption=false`; the Xcode SDK Apple currently requires.
6. App Privacy labels, age rating; keep the content-rights evidence ready (gotvach.bg terms, CC BY-SA attribution for Epicurious, food-data credits for Fineli CC BY 4.0, USDA and НЦОЗА).
7. TestFlight: internal testers, then external (short beta review); sandbox purchases; all three sign-in providers.
8. Review: a **demo account** on production with Premium (not an admin, no 2FA prompt); notes on the AI photo feature, nutrition values (estimates from public food tables, not medical advice), reporting and blocking, account deletion (with Apple token revocation), Restore purchases, and Business being sold only to organizations.
9. Phased release.

## 11. Order of work

```
Now:     Ask Google Play support (§9.1), Apple + Google + Meta accounts, accountant
Step 1:  Pre-deploy code changes (Track 1)                         (S–M)
Step 2:  Stage live → Stripe, Business, SnapMyFridge, Google/Facebook sign-in, ZAP (M)
Step 3:  Production closed → live Stripe → public web launch       (M)
Step 4:  Mobile design (Track 5) + Apple / linking / native sign-in (Track 4) — alongside step 3 (M–L)
Step 5:  Mobile backend (Track 6) → RN app v1 against stage (Track 7) (L)
Step 6:  TestFlight + Play closed test (12 testers, 14 days) → store review → release (Track 8) (M)
```

The apps go live only after the public web launch: guest endpoints answer 403 while `Launch:Public` is `false`.

## 12. Decisions

All decided except **#16** (nutrition at launch), which waits for the stage checks (T2.5). The user took every recommendation on 2026-12-17 for #1–#9.

1. ~~Stage hostnames~~ — **decided: `stage.`, `stage-api.`, `stage-img.fridgefork.com`** (covered by Cloudflare's free certificate).
2. ~~AI on stage~~ — **decided: real OpenRouter** with its own key and a monthly credit cap (about €5).
3. ~~Job trigger~~ — **decided: a Cloudflare Worker Cron Trigger** calling the ops-key job endpoints.
4. ~~Billing job interval~~ — **decided: hourly**, plus the access-check fix: a paid prepaid year whose start time has passed grants access even before the job marks it Active, so renewals never show a gap.
5. ~~Production database~~ — **decided: Basic** to start; S0 when DTU stays above 80 % or the 2 GB limit comes near (§1.1).
6. ~~In-app purchases~~ — **decided: RevenueCat.** Add it to the Privacy policy as a processor and sign its DPA.
7. ~~Mobile E2E~~ — **decided: Maestro**, as an exception to "Cypress only" in `AGENTS.md`, owned by qa-test.
8. ~~Shop the Fork at launch~~ — **decided: on at launch if the supplier links pass the stage checks (T2.5); otherwise off at launch and switched on later by an Admin.**
9. ~~Business payment methods~~ — **decided: card + SEPA Direct Debit.** Already built (`StripePaymentGateway.cs`: Business checkout allows `card` and `sepa_debit`); verify SEPA on stage. Pay by invoice only when a customer asks.
10. ~~Apple sign-in on Android~~ — **decided 2026-12-16: yes**, through the web flow in an in-app browser.
11. ~~Who makes the missing mockups (§7.3)~~ — **decided 2026-12-16: an agent with the design skill makes them; the user reviews and approves each screen.**
12. ~~Dark mode in app v1~~ — **decided 2026-12-16: no.** Light only (`userInterfaceStyle: light`); revisit after v1.
13. ~~Azure region~~ — **decided 2026-12-28: Sweden Central** (`swedencentral`) for all resources (§1.2). Replaces West Europe (2026-12-17), where Azure does not let this subscription create SQL databases.
14. ~~Azure support plan~~ — **decided 2026-12-17: Basic** (free) (§1.2).
15. ~~Who publishes the apps~~ — **decided 2026-12-23: the user as a private person** for the first version, in both stores (§9.1). Replaces the organization accounts and the D-U-N-S number. Google may still require an organization account; ask support first.
16. **Nutrition at launch** — open. Recommendation: switch it on for the public launch if the stage counts match dev and the flagged-recipe review is finished; otherwise launch with it off.
17. ~~Nutrition recalculation without polling~~ — **decided 2026-12-24: on demand plus a daily job** (§2 item 4).
18. ~~How the catalogue reaches stage and production~~ — **decided 2026-12-24: copy the catalogue tables from the dev database** (§5.1), not a rebuild from the import files.
19. ~~Operator wording in the Terms and Privacy~~ — **decided 2026-12-23: keep "Shterev TD" and its description unchanged** (§9.1).
20. ~~Private image and repository~~ — **decided 2026-12-28: the API image stays private, and the GitHub repository becomes private once the app is live.** Consequences: Azure pulls the image with a read-only GitHub token (classic, `read:packages` only) from the Key Vault, one entry per environment, to renew before it expires. On a private repository GitHub offers "required reviewers" only with Enterprise, and environments with their secrets only from Pro, so `deploy.yml` must not depend on required reviewers: **production is deployed by a separate workflow that the owner starts by hand**, with the image digest already running on stage. Before the switch: the checklist in §1.5.

## 13. Tasks

The same tasks, each with a description and a Claude Code prompt, are in `docs/deploy/clickup-tasks.csv` (ClickUp import) and `docs/deploy/clickup-tasks.md` (readable copy).

Owners follow the ownership map in `AGENTS.md`. Size: **S** ≈ a day or less, **M** a few days, **L** a week or more. Only one .NET agent works at a time; qa-test runs alone at the end of each wave.

### Track 0 — Accounts, business and decisions (the user; start now)

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T0.1 | *Fallback only:* D-U-N-S number for the toiminimi, if Google Play support asks for an organization account (§9.1) | You | T0.10 | S (up to 30 days) | Number issued, or not needed |
| T0.2 | Accountant: VAT OSS, B2B invoices with reverse charge, store payouts to a personal store account booked in the toiminimi | You | – | S | Written answers on file |
| T0.3 | Azure subscription set-up (§1.2): rename, resource providers, Sweden Central + "Allowed locations" policy, `rg-fridgefork-stage` and `rg-fridgefork-prod` with tags, budgets (subscription €50, stage €5, prod €30) + anomaly alerts, billing profile for Shterev TD with VAT number, MFA, Service Health alerts | You | – | S | Every item in §1.2 done; a test budget alert e-mail received |
| T0.4 | Cloudflare: DNS, SPF/DKIM/DMARC for Purelymail, Access team | You | – | S | DNS live, test mail passes |
| T0.5 | GitHub Environments `stage` and `production`, each limited to `main` (§1.4) | You + orchestrator | – | S | Both exist with secret placeholders |
| T0.6 | The decisions in §12 | You | – | S | All done except #16 (decided at T2.5) |
| T0.7 | GDPR: OpenRouter DPA, DPIA screening, breach runbook | You + orchestrator | – | M | Documents filed |
| T0.8 | Apple Developer Program as an **individual** (§9.1) + Small Business Program. **Waits for the iPhone app** (decided 2027-01-02, §6.5) | You | – | S (wait days) | Membership active |
| T0.9 | Google Play Console **personal** account (§9.1), payments, DSA declaration; recruit 12+ Android testers | You | T0.10 | S (wait days) | Account verified; tester list ready |
| T0.10 | Ask Google Play support whether a personal account fits a recipe app with calories and meal planning; choose the public address. (Shterev TD is a toiminimi: confirmed 2026-12-23) | You | – | S | Google's written answer on file; address chosen |

### Track 1 — Code before the first deploy

**Status 2026-12-24: T1.1–T1.7 are built on `feature/deploy-prep`.** Added beyond the list: outside Development and Testing the API refuses to start while a setting is missing or still a test value (`DeploymentSettingsCheck`). Provable only later: the GitHub workflows (first pull request), the visual and Docker edge runs (Docker was off), and Key Vault, the real proxy addresses and R2 (stage).

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T1.1 | Persist Data Protection keys (Key Vault-encrypted, per environment) | domain-data → application-api | – | M | Reset links, 2FA challenges, Business checkout links and external sign-in survive a restart (test) |
| T1.2 | Real client IP behind Cloudflare (forwarded headers) | application-api | – | S | Rate limits and the throttle count per visitor (test) |
| T1.3 | Workers: one start-up warm-up, cache clean-up on account deletion, ops job endpoints, backfill out of production, **nutrition recalculation on demand instead of every 30 s**; the access check accepts a paid prepaid year whose start has passed | application-api, domain-data | §12 #17 | M | No worker polls the database; each job endpoint runs once and reports counts; an edited recipe is recalculated without polling; a renewal has no access gap (test) |
| T1.4 | Settings list per environment (incl. `Auth:External:*`) | application-api | T1.1–T1.3 | S | Documented for stage and production; no secrets in the repo |
| T1.5 | `prod-smoke.cy.ts` | qa-test | – | S | Passes against Testing |
| T1.6 | CodeQL, Dependabot, package audits | orchestrator | – | S | Green on a pull request |
| T1.7 | `copy-catalogue` importer verb (§5.1): catalogue tables only, no personal data, empty target only, dry run; back up the dev database and the `.local` sources | domain-data; qa-test | §12 #18 | M | A copy into an empty test database has the same row counts, 100 % EN + FI and the same `nutrition-report` as dev, and no user data |

### Track 2 — Pipeline and stage

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T2.1 | `deploy.yml` (image once, migrations, stage auto, production started by hand, §12 #20, Pages per environment, smoke, §1.4); one GitHub OIDC identity per environment, limited to its container app and database | orchestrator | T0.3, T0.5, T1.5 | M | A merge to `main` updates stage |
| T2.2 | Stage infrastructure (§1) in Sweden Central: SQL free offer, Container App, Key Vault, logs, Pages, R2, DNS (`stage.`, `stage-api.`, `stage-img.`), Access, Stripe sandbox + webhook, OpenRouter key capped at about €5 a month, Turnstile, e-mail | You (guided) + orchestrator | T0.3, T0.4 | M | `stage-api/health/ready` 200 behind Access |
| T2.3 | **Deployed 2026-12-30; open: the first real run.** Cloudflare Worker Cron Trigger for the job endpoints (production: billing hourly, retention daily 03:00 UTC; stage: all once a week, §2) + missed-run alert | orchestrator | T1.3, T2.2 | S | Jobs run on schedule; a missed run alerts |
| T2.4 | Stage data as in §5.1, photos to R2, shops, AI model check, test accounts, Demo Kitchens org | domain-data + you | T1.7, T2.1, T2.2 | M | `go-live-status` and `nutrition-report` match dev; test logins work |
| T2.5 | Stage verification: smoke, Stripe checklist, Business rehearsal incl. a SEPA payment, SnapMyFridge, Google/Facebook sign-in, Shop the Fork supplier links (decides the launch switch), nutrition panel and cards (decides §12 #16), ZAP; fix findings | orchestrator + qa-test + you; fixes by owners | T2.4, T3.7 | M | All green; no high ZAP findings |

### Track 3 — Production and the public web launch

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T3.1 | Production infrastructure: Basic database (DTU alert at 80 %; measure the warm-up), min 1 / max 1, Key Vault, logs, alerts, backups, DNS, R2, WAF, ingress only via Cloudflare; CanNotDelete lock on `rg-fridgefork-prod` | You (guided) + orchestrator | T2.5 | M | `/health/ready` 200, site closed |
| T3.2 | Production data as in §5.1 (database scaled up for the copy, then back to Basic), shops, AI model check, SuperAdmin and admins | domain-data + you | T3.1 | S | EN + FI 100 %; `nutrition-report` matches stage; admins log in with 2FA |
| T3.3 | Closed check: smoke, "Coming soon", Snap for admins only | qa-test + orchestrator | T3.2 | S | Smoke green on production |
| T3.4 | Live Stripe: `-Live`, tax registrations, webhook, invoice details, real purchase + refund, checkout on | You + orchestrator | T3.3, T0.2 | S | `Billing:CheckoutEnabled=true` |
| T3.5 | Launch day: public, indexable, the `nutrition` and `smart-basket` switches as decided, GA4, Search Console, Observatory, ASVS, spend alerts, first-week watch | orchestrator + you | T3.4, T0.7, T3.7 | S | Public; smoke green; alerts work |
| T3.6 | Business sales ops: Shop the Fork switch per the T2.5 result, wholesaler grants, onboarding-fee invoicing tool | You + orchestrator | T3.4, T2.5 | S | First Business customer onboarded end to end |
| T3.7 | Google and Facebook provider apps (§6.2): consent screen, web clients, redirect URIs for stage and production, Meta app Live with data-deletion URL; keys into stage and production. **Stage done 2027-01-02.** Production: its own Google client and secret, the Google app published; the Meta app gets the production return address, an icon and the data-deletion page, then goes Live (check first what the dashboard says about `email`) | You (guided) + orchestrator | T0.4 | S | Both buttons appear and sign in on stage, then production |

### Track 4 — Sign-in: Apple, linking, native

**Status 2027-01-02: T4.2, T4.4, T4.5 and the web part of T4.8 are done and live on stage** (#47, design in §6.6). With real accounts on stage: Google sign-up, sign-in, connect and disconnect work; Facebook sign-in, connect and disconnect work, and an e-mail that already has an account is refused. **Not tested yet: a new sign-up through Facebook**, which needs a second person as a Tester of the Meta app; do it before launch. T4.1 and the rest of T4.3 (Apple on stage) wait for the iPhone app. T4.7 is done for Google and Facebook. T4.6 is not started.

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T4.1 | Apple set-up (§6.2): App ID, Services ID, `.p8` key, domains and return URLs, Private Email Relay domain | You (guided) | T0.8 | S | Apple's test sign-in reaches our callback on stage |
| T4.2 | Fake external provider in Testing | application-api | – | S | Tests can drive every outcome without real accounts |
| T4.3 | Apple on the web: form_post with `SameSite=None` cookies, name on first sign-in, encrypted refresh token, revoke on account deletion | domain-data → application-api | T4.1, T4.2 | M | Apple sign-in, sign-up and deletion work on stage (tests + manual) |
| T4.4 | Connected sign-in methods: `GET /me/logins`, link, unlink (never the last method), audited | domain-data → application-api | T4.2 | M | Link/unlink covered by integration tests |
| T4.5 | Web UI: three provider buttons (Login, sign-up) + Connected methods panel in Account, bg/en/fi | frontend | T5.2 (designs), T4.3, T4.4 | M | Lint, typecheck, component specs green |
| T4.6 | Native sign-in endpoint for Google, Apple, Facebook (incl. Limited Login JWT), tokens in the body | application-api | T6.1, T4.3 | M | Token checks covered by tests with fake validators |
| T4.7 | Privacy: sign-in providers and their cookies; legal version bump. **Google and Facebook done** (version `2027-01-02`); Apple's wording is drafted in §6.6 | You + frontend | Apple part: T4.1 | S | New legal version live; re-acceptance works |
| T4.8 | Tests for Track 4 (integration, component, E2E with the fake provider) + a manual real-provider checklist for stage | qa-test | T4.3–T4.6 | M | All green; checklist in `docs/` |

### Track 5 — Mobile design

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T5.1 | One token pipeline: `tokens.json` → web CSS variables + RN theme (script in CI) | frontend | – | S | Web unchanged; RN theme generated |
| T5.2 | Missing mockups (§7.3), incl. Google/Facebook/Apple buttons per brand guidelines | Agent with the design skill; the user reviews | – | M–L | Every screen on the canvas and approved by the user |
| T5.3 | Native adaptation guide (§7.2) added to the design-system README | Agent with the design skill; the user reviews | – | S | Guide approved by the user |
| T5.4 | RN component kit + design gallery screen | mobile | T5.1, T5.3, T7.1 | L | Gallery matches `preview.html` on iPhone and Android |
| T5.5 | Design review on real phones (kit + first screens) | You + mobile | T5.4 | S | Sign-off, or a short fix list |
| T5.6 | Store assets: icons, screenshots, feature graphic (bg/en/fi) | Agent with the design skill (the user reviews) + mobile | T7.7 | M | Approved by the user and uploaded to both consoles |

### Track 6 — Mobile backend

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T6.0 | `AGENTS.md` + agent files: `mobile` owner, `packages/**`, Maestro exception (decided) | orchestrator | – | S | Rules updated |
| T6.1 | Native sign-in: refresh token in the body, same rotation/reuse rules | application-api | – | M | Both flows covered by tests |
| T6.2 | Store billing: RevenueCat webhook → `Subscription`, one subscription per account; RevenueCat DPA + Privacy entry | domain-data → application-api (+ you for the DPA) | – | L | Store states map correctly (tests with a fake) |
| T6.3 | App Attest / Play Integrity for mobile clients | application-api | T6.1 | M | Mobile sign-up/login pass; web keeps Turnstile |
| T6.4 | Deep-link files on Pages | frontend | T0.8, T0.9 | S | E-mail links open the app |
| T6.5 | Push notifications: device tokens, sender, expiry-reminder job | domain-data → application-api | T1.3 | M | Test device gets a reminder |
| T6.6 | Comment Report + Hide user's comments; "Reported" filter in Admin → Comments | domain-data → application-api → frontend | T5.2 | M | Report → admin sees → hides; tested |
| T6.7 | `minAppVersion` + API breaking-change check in CI | application-api + orchestrator | – | S | CI fails on a breaking change |

### Track 7 — React Native app v1

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T7.0 | `packages/shared` (i18n, theme, helpers) + Orval RN target | frontend + mobile | T6.0, T5.1 | M | Web still builds; shared package compiles |
| T7.1 | Expo scaffold: EAS profiles (dev/preview → stage, production → prod), navigation, floating tab bar, fonts, i18n, SecureStore | mobile | T7.0, T6.1 | M | Runs on both platforms against stage |
| T7.2 | Guest flow: fridge, suggestions, recipe | mobile | T5.4 | M | Same results as the web |
| T7.3 | Sign-in: e-mail, Google, Facebook, Apple, 2FA, sign-up ticket, legal re-acceptance | mobile | T4.6, T5.2 | M | Every path works on stage |
| T7.4 | My Kitchen: saved, menus, cookbooks, planner, shopping list, extra fridges | mobile | T7.3 | L | Matches the web |
| T7.5 | SnapMyFridge with the native camera | mobile | T7.3 | M | Scan → review → added to My Fridge |
| T7.6 | Plans + in-app purchase + Restore purchases + "managed on the web" | mobile | T6.2, T8.1, T8.2 | M | Sandbox purchases unlock the plan on both stores |
| T7.7 | Account (profile, connected methods, export, deletion), Shop the Fork links, comments with Report/Hide, update-required screen | mobile | T4.4, T6.6, T6.7 | M | Deletion works in the app |
| T7.8 | Push notifications | mobile | T6.5 | S | Reminder on both platforms |
| T7.9 | Maestro flows for the main paths | qa-test | T7.2–T7.7 | M | Green against stage |

### Track 8 — Store release

| ID | Task | Owner | Depends on | Size | Done when |
|---|---|---|---|---|---|
| T8.1 | Google Play app record: subscriptions, Health apps declaration, Data safety, rating, deletion page, listing; signing SHA-1 into the Google and Facebook clients | You (guided) | T0.9 | M | Record complete |
| T8.2 | App Store Connect record: subscription group, privacy labels, age rating | You (guided) | T0.8 | M | Ready for TestFlight |
| T8.3 | Play internal → closed testing (**12+ testers for 14 days in a row**), then apply for production access; TestFlight internal → external | You + qa-test | T7.9, T8.1, T8.2, T5.6 | M (at least 2 weeks) | Testers sign off; Google grants production access |
| T8.4 | Review submission (demo account, notes) → staged rollout / phased release | You + orchestrator | T8.3, T3.5 | M | Live on both stores |

### Dependencies at a glance

```
T0.* (now) ───────────────────────────────────────────────────────────────┐
T1.1 → T1.2 → T1.3 → T1.4 → T1.7  (one .NET agent); T1.5, T1.6 alongside  │
   └→ T2.1 → T2.2 → T2.3/T2.4 → T2.5 → T3.1 … T3.6   (T3.7 before T2.5)     │
                                  └→ Track 5 design (T5.1–T5.3)             │
                                  └→ Track 4 sign-in (T4.1–T4.8)            │
                                  └→ Track 6 mobile backend                 │
                                          └→ Track 7 app → T8.3 → T8.4      │
T0.8 → T4.1, T8.2;  T0.10 → T0.9 → T8.1  ─────────────────────────────────┘
```

**Critical path:** the Track 1 code changes and T1.7 (no stage data without it) for the web; for the apps, Google's answer (T0.10) and the 14-day closed test (T8.3). Start T0.2–T0.5, T0.8, T0.10, Track 1 and the design work (T5.1–T5.3) now.
