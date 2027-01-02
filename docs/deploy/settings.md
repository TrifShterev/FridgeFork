# Settings for stage and production

Every configuration value the API, the web build and the deploy pipeline need. Checked against the code on 2026-12-24 (task T1.4 of `docs/deployment-plan.md`). This file is public: it holds **no secret, account id or personal detail**; `<...>` marks a value to fill in where it lives.

**How to read it**
- API keys are written as environment variables: `Section__Key` sets `Section:Key`. Lists use an index: `Cors__AllowedOrigins__0`.
- **Lists merge by index.** An environment variable replaces or adds single entries, never the whole list. `ShoppingBasket__AllowedHostSuffixes` without an index is ignored when `appsettings.json` has the list.
- **"default"** means: do not set it. **"secret"** means: the value is only in the store named under "Where".
- A changed API setting works after the container restarts. A changed `VITE_*` value needs a new web build.

| Where | Meaning |
|---|---|
| Env | Plain environment variable of the Container App |
| Key Vault | Key Vault secret, given to the Container App as a secret reference and read as an environment variable |
| GitHub | GitHub Environment `stage` or `production` (used while building or deploying) |
| Pages | Variable of that environment's Cloudflare Pages project (read at run time) |

**Not settings: these live in each database**
- **AI models**, fallbacks, timeouts, daily request cap and kill switch: SuperAdmin → AI Management. The API copies `Ai__OpenRouter__*` into an empty database once; later changes to those settings have no effect. Only `Ai__Provider`, the API key and the base URL stay settings.
- **Feature switches** `smart-basket` and `nutrition`: Admin → Feature switches. The settings are only the fallback until an Admin saves the switch.
- **Shops**: Admin → Shops.

## The environment name: `Production` on both

Set `ASPNETCORE_ENVIRONMENT=Production` on stage **and** production.

The code knows only two special names, `Development` and `Testing`. Every other name behaves exactly like `Production`, and there is no `appsettings.Staging.json` or `appsettings.Production.json`.

| What the name switches | Development | Testing | Production (or any other name) |
|---|---|---|---|
| `appsettings.{name}.json` | local database, site open, e-mail to files | test profile | none |
| User secrets are read; service registration is checked at start | yes | no | no |
| OpenAPI document `/openapi/v1.json` | served | served | **404** |
| Scalar page `/scalar` | served | 404 | **404** |
| HSTS header | off | on | on |
| Turnstile when no provider is set | Fake: every token passes | Fake | Cloudflare |
| JWT signing key missing | random key per start | random key per start | **start-up fails** |
| Key ring without a Key Vault key | stored unencrypted | stored unencrypted | **start-up fails** |
| `Launch:Public` when unset | `true` (its appsettings file) | `true` | `false` |
| Rate limits when unset | normal | 1,000 | normal |
| Fake checkout endpoint `/billing/fake/...` | 404 | **open** | 404 |
| Photo backfill worker | runs | off | off |

Why one name: stage must test what production runs, and the differences between the two belong in visible settings. `Staging` would change nothing today, but a later `IsProduction()` check would then skip stage. **Never use `Development` or `Testing` on a public host.**

## 1. Must be set before the first start

**The API stops at start-up without these** (outside Development and Testing). They are checked in two steps.

Step 1, all together: one message lists every setting to correct, never its value (`src/FridgeFork.Api/Hosting/DeploymentSettingsCheck.cs`).

| Setting | Start-up stops when |
|---|---|
| `ConnectionStrings__FridgeFork` | It is missing. Only its presence is checked; `/health/ready` tells whether the database answers |
| `Cors__AllowedOrigins__0` | The list is empty |
| `Billing__Provider` | It is `Fake`, the default. Set `Stripe`; its keys may follow later while checkout is off |
| `Billing__Stripe__SecretKey`, `Billing__Stripe__WebhookSecret`, `Billing__Stripe__LookupKeys__*` | One is missing while `Billing__CheckoutEnabled=true`. The lookup keys have defaults, so only a blanked one counts as missing |
| `Ai__Provider` | It is `Fake`, the default |
| `Ai__OpenRouter__ApiKey` | It is missing while `Ai__Provider=OpenRouter` |
| `Storage__Provider` | It is `FileSystem`, the default |
| `Storage__R2__*` (bucket, both keys, and account id or service URL) | One is missing while `Storage__Provider=R2` |
| `Email__Mode` | It is `None`, the default, or `Pickup` |
| `Email__Smtp__UserName`, `Email__Smtp__Password` | One is missing while `Email__Mode=Smtp` |
| `Turnstile__Provider` | It is `Fake`. Leave it unset |
| `Auth__OpsKey` | It is set but shorter than 32 characters. Unset only logs a warning, and the four scheduled jobs cannot run |

Step 2, only after step 1 passes, and **one message at a time**:

| Setting | Start-up stops when |
|---|---|
| `App__PublicWebBaseUrl` | It is missing (e-mail needs it) or not an http(s) URL |
| `Auth__Jwt__SigningKey` | It is missing or not Base64 of at least 32 random bytes |
| `Turnstile__SecretKey` | It is missing |
| `DataProtection__KeyVaultKeyId` | It is missing or not a Key Vault **key** URL; Key Vault itself is not called |

**The API starts without these, but is broken or unsafe:**

| Setting | Without it |
|---|---|
| `ForwardedHeaders__Enabled=true` | All visitors share one IP address and one set of rate limits; Google and Facebook sign-in send an `http` return address. A warning is logged |
| `App__PublicApiBaseUrl` | The Business checkout link and the "Pay once" payment links in e-mails open the web host and answer 404. A warning is logged |
| `SnapFridge__MinLevel=Admin` (production) | SnapMyFridge is open to every Pro and Premium user |

Before the first start also: run the migrations, and give the app's managed identity the key permissions **get, wrapKey, unwrapKey** plus read access to the Key Vault secrets.

## 2. API settings by area

### Host, launch and logging

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Production` | `Production` | Env | See above. Set it anyway, so it is visible |
| `ASPNETCORE_HTTP_PORTS` | `8080` (image) | default | default | Image | Listening port; the ingress target port must be 8080 |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | unset | **leave unset** | **leave unset** | – | The framework's own switch trusts every caller |
| `AllowedHosts` | `*` | `stage-api.fridgefork.com` | `api.fridgefork.com` | Env | Any other host name gets 400. The health probes must then send this `Host` header (a custom header in the probe settings), or the app never becomes healthy: try it on stage first |
| `Launch__Public` | `false` | `true` | `false` until launch day | Env | `false`: guests get "Coming soon" (403) and only admins get in |
| `Serilog__MinimumLevel__Default` | `Information` | default | default | Env | Log level; logs go to the console only |
| `Serilog__MinimumLevel__Override__*` | `Warning` for ASP.NET Core, EF Core and HttpClient | default | default | Env | Log level per source |

### Database

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `ConnectionStrings__FridgeFork` | none | see below | see below | Env (Key Vault if it has a password) | The application database |

Recommended, without a password: `Server=tcp:<server>.database.windows.net,1433;Database=<database>;Authentication=Active Directory Managed Identity;Encrypt=True;Connect Timeout=60`. Add `User Id=<identity client id>` for a user-assigned identity. The app's database user needs only `db_datareader` and `db_datawriter` (the test stack runs with the same two). Failed connections are retried up to 6 times, which helps while the stage database wakes up.

### Sign-in and accounts

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Auth__Jwt__SigningKey` | none | secret | secret | Key Vault | Signs the 15-minute access tokens. **A different key per environment**, so a stage token can never work in production. A new key only makes browsers refresh once |
| `Auth__Jwt__Issuer` | `fridgefork-api` | default | default | Env | Token issuer |
| `Auth__Jwt__Audience` | `fridgefork-web` | default | default | Env | Token audience |
| `Auth__OpsKey` | none | secret | secret | Key Vault | Header `X-Ops-Key` for `/api/v1/ops/jobs/*` and the go-live status. **At least 32 characters**; a shorter key stops start-up |
| `Auth__AuthenticatorIssuer` | `FridgeFork` | `FridgeFork Stage` | default | Env | Name shown in authenticator apps |
| `Auth__External__Google__ClientId` | none | from T3.7 | from T3.7 | Env | Google sign-in; the button appears only when both values are set |
| `Auth__External__Google__ClientSecret` | none | secret | secret | Key Vault | Google sign-in |
| `Auth__External__Facebook__ClientId` | none | from T3.7 | from T3.7 | Env | Facebook app id, same rule |
| `Auth__External__Facebook__ClientSecret` | none | secret | secret | Key Vault | Facebook app secret |
| `Auth__External__Apple__ClientId` | none | from T4.1 | from T4.1 | Env | Apple Services ID (not the App ID); the button appears only when all four Apple values are set |
| `Auth__External__Apple__TeamId` | none | from T4.1 | from T4.1 | Env | Apple team ID (10 characters) |
| `Auth__External__Apple__KeyId` | none | from T4.1 | from T4.1 | Env | ID of the Sign in with Apple key |
| `Auth__External__Apple__PrivateKey` | none | secret | secret | Key Vault | The whole text of the key's `.p8` file, with real line breaks or `\n`. Signs the client secret, so there is nothing to renew every 6 months. A key that cannot be read stops start-up (the message does not show it) |
| `Auth__External__Fake` | `false` | never set | never set | Env | Tests only: replaces all providers with fakes that let anyone sign in as anyone. Start-up stops when it is on outside the `Testing` environment |
| `Auth__{AccessTokenLifetime,RefreshTokenLifetime,AdminIdleTimeout,ChallengeLifetime,ReauthenticationWindow}` | 15 min, 14 days, 30 min, 5 min, 10 min | default | default | Env | Session lifetimes (product rules) |
| `Auth__{FreeFailedAttempts,FailuresPerStep,FirstThrottleDelay,FailureWindow,MaxLockoutDuration}` | 5, 5, 30 s, 24 h, 24 h | default | default | Env | Login throttle (product rules) |

Return addresses to register with the providers: `https://<api host>/api/v1/auth/external/google/callback`, `.../facebook/callback` and `.../apple/callback` (Apple accepts only `https` and no `localhost`).

### Key ring (Data Protection)

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `DataProtection__KeyVaultKeyId` | none | `https://<stage vault>.vault.azure.net/keys/<key>` | `https://<production vault>.vault.azure.net/keys/<key>` | Env | Encrypts the keys behind reset links, 2FA steps and Business checkout links. Leave the version out of the URL. One key per environment |
| `DataProtection__ManagedIdentityClientId` | none | only for a user-assigned identity | same | Env | Unset = the app's system-assigned identity |

### Forwarded headers

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `ForwardedHeaders__Enabled` | `false` | `true` | `true` | Env | Real visitor address and `https` behind Cloudflare and the ingress |
| `ForwardedHeaders__ForwardLimit` | `2` | default | default | Env | Number of proxies. Use `3` only if the stage audit rows show a Cloudflare address |
| `ForwardedHeaders__KnownNetworks__{Ingress,Cloudflare}__<n>` | private ranges; Cloudflare's list of 2026-12-24 | default | default | Env | Trusted proxies. Compare with cloudflare.com/ips before launch. A blank value switches one entry off |

### CORS and public URLs

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Cors__AllowedOrigins__0` | empty list | `https://stage.fridgefork.com` | `https://fridgefork.com` | Env | The web origin, no trailing slash. Also the origin check of the session refresh. One entry only |
| `App__PublicWebBaseUrl` | none | `https://stage.fridgefork.com` | `https://fridgefork.com` | Env | Base of e-mail links, checkout return pages, provider sign-in and error type links |
| `App__PublicApiBaseUrl` | the web address above | `https://stage-api.fridgefork.com` | `https://api.fridgefork.com` | Env | Base of the e-mail links that open an API address: the Business checkout link and the "Pay once" payment links. The web and the API have separate hosts when deployed, so without it these links answer 404 |

### E-mail and SMS

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Email__Mode` | `None` | `Smtp` | `Smtp` | Env | `None` sends nothing, `Pickup` writes files (local only) |
| `Email__From` | `FridgeFork <info@fridgefork.com>` | `FridgeFork Stage <<stage sender address>>` | default | Env | Sender; the SMTP account must be allowed to use it |
| `Email__Smtp__UserName` | none | secret | secret | Key Vault | SMTP login; stage has its own |
| `Email__Smtp__Password` | none | secret | secret | Key Vault | SMTP password |
| `Email__Smtp__{Host,Port,Security,TimeoutSeconds}` | `smtp.purelymail.com`, 465, `SslOnConnect`, 15 | default | default | Env | SMTP server |
| `Email__PickupDirectory` | `.local/mail` | – | – | – | Local and tests only |
| `Contact__GeneralInbox` | `info@fridgefork.com` | a test inbox | default | Env | Receives contact-form messages |
| `Contact__PartnersInbox` | `partners@fridgefork.com` | a test inbox | default | Env | Receives partner messages |
| `TwoFactor__Sms__Enabled` | `false` | default | default | Env | Hidden SMS codes. **Keep off: there is no SMS provider** |
| `Sms__Mode` | `None` | default | default | Env | `File` writes text files (local only) |
| `Sms__Directory` | `.local/sms` | – | – | – | Local only |

### Turnstile

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Turnstile__SecretKey` | none | secret (stage widget) | secret | Key Vault | Must belong to the same widget as `VITE_TURNSTILE_SITE_KEY` |
| `Turnstile__Provider` | `Cloudflare` outside Development and Testing | default | default | Env | `Fake` lets every token pass, so it stops start-up here |
| `Turnstile__SiteVerifyUrl` | Cloudflare's address | default | default | Env | Verification address |

### Storage and recipe images

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Storage__Provider` | `FileSystem` | `R2` | `R2` | Env | Where avatars and recipe photos are stored |
| `Storage__R2__Bucket` | none | the stage bucket | the production bucket | Env | One private bucket per environment |
| `Storage__R2__AccountId` | none | `<Cloudflare account id>` | `<Cloudflare account id>` | Key Vault | Builds the R2 address. Not a password, but keep it out of the repository |
| `Storage__R2__ServiceUrl` | from the account id | only for an EU-jurisdiction bucket | same | Key Vault | Full R2 address; wins over the account id. An EU-jurisdiction bucket has its own address, so it needs this |
| `Storage__R2__AccessKeyId` | none | secret | secret | Key Vault | R2 token with read and write on that one bucket |
| `Storage__R2__SecretAccessKey` | none | secret | secret | Key Vault | R2 token secret |
| `Storage__RootDirectory` | `.local/storage` | – | – | – | `FileSystem` only |
| `RecipeImages__Enabled` | `false` | default | default | Env | Stock-photo search. The worker exists in Development only, so this does nothing here |
| `RecipeImages__*` | see `appsettings.json` | default | default | Env | Tuning of that search. Do not set `RecipeImages__Search__Pixabay__ApiKey` here |

The API itself serves the photos (`/api/v1/media/...`) from the private bucket. **No code uses `stage-img.` or `img.fridgefork.com` yet**, so no API setting exists for them and the bucket must not be public. The R2 store has not been tried against a real bucket: test one upload and one photo page on stage first.

### AI

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Ai__Provider` | `Fake` | `OpenRouter` | `OpenRouter` | Env | Which AI service answers |
| `Ai__OpenRouter__ApiKey` | none | secret: own key, credit limit about €5 a month | secret: own key with a spend alert | Key Vault | The limit is set at OpenRouter, not here |
| `Ai__OpenRouter__BaseUrl` | OpenRouter's address | default | default | Env | Service address |
| `Ai__OpenRouter__*` (all others) | see `AiOptions.cs` | **do not set** | **do not set** | – | First-time values for the database only |
| `Ai__Routing__*` | see `AiRoutingOptions.cs` | default | default | – | The API sets the seeding itself; settings are re-read every 30 s |
| `Ai__Model`, `Ai__Gemini__*`, `Ai__Fake__*` | – | do not set | do not set | – | Old Gemini client and the test fake |

### Billing and prices

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `Billing__Provider` | `Fake` | `Stripe` | `Stripe` **from the first start** | Env | Payment gateway. Without its keys, Stripe safely refuses webhooks (400) and is not called |
| `Billing__CheckoutEnabled` | `false` | `true` once the stage webhook works | `false` until T3.4 | Env | Opens consumer and Business checkout |
| `Billing__Stripe__SecretKey` | none | secret: test key of the stage sandbox | secret: from T3.4, restricted live key | Key Vault | Stripe API key. Nothing checks at start-up that it is live or test |
| `Billing__Stripe__WebhookSecret` | none | secret | secret: from T3.4 | Key Vault | Of the endpoint `https://<api host>/api/v1/billing/webhooks/stripe` |
| `Billing__Stripe__LookupKeys__{Europe,Bulgaria}__*` | as made by `stripe-setup.ps1` | default | default | Env | Finds the Stripe prices |
| `Billing__Stripe__{AutomaticTax,BankTransferCountry,TaxCode,BusinessTaxCode,CheckoutSessionMinutes,WebhookToleranceSeconds}` | `true`, `NL`, SaaS codes, 60, 300 | default | default | Env | Stripe details. Automatic tax needs Stripe Tax set up in that account |
| `Billing__Jobs__Enabled` | `true` | default | default | Env | The billing job does its work when called |
| `Billing__RenewalReminders__Enabled` | `false` | `true` only while testing it | `false` at first | Env | Mails a pay link 14 and 3 days before a prepaid year ends. Decide before the first prepaid year ends (a year after T3.4) |
| `Billing__Withdrawal__*` | 14 days, `Europe/Helsinki`, no deduction | default | default | Env | Legal withdrawal rules; change only after legal advice |
| `Billing__{AccessGraceDays,BusinessCheckoutLinkDays,Jobs__BatchSize,PrepaidTrial__PayLinkDays,RenewalReminders__DaysBefore,RenewalReminders__LinkValidDaysAfterEnd}` | 3, 14, 100, days 4 and 6, 14 and 3, 30 | default | default | Env | Billing details |
| `Billing__Fake__WebhookSecret` | a fixed public value | – | – | – | Fake gateway only |
| `Plans__*` | the price list, EUR, 7-day trial | default | default | Env | Prices and regions shown on the site. They must equal the Stripe prices, so change both in the repository |

### SnapMyFridge, nutrition and shopping basket

| Key | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `SnapFridge__MinLevel` | `Pro` | `Pro` | `Admin` at first, `Pro` when the beta ends | Env | Lowest plan that may scan |
| `SnapFridge__Enabled` | `true` | default | default | Env | Emergency switch for scanning |
| `SnapFridge__MonthlyCap` | `20000` | default (the key's credit limit stops first) | default | Env | Scans of all users together per month |
| `SnapFridge__{ProDailyLimit,PoorPhotoAllowance,MaxImageEdge,HistoryRetentionDays}` | 9, 3, 1280, 90 | default | default | Env | Quota, photo size, and how long scans are kept (the retention is a privacy promise) |
| `Nutrition__Enabled` | `false` | default | default | Env | Fallback of the `nutrition` switch: use the Admin page |
| `Nutrition__RecalcEnabled` | `true` | default | default | Env | Recalculation after a change, and the daily job. It no longer polls, so stage can keep it on |
| `Nutrition__{RecalcBatchSize,RecalcMaxBackoffMinutes}` | 500, 60 | default | default | Env | Tuning |
| `ShoppingBasket__Enabled` | `false` | default | default | Env | Fallback of the `smart-basket` switch: use the Admin page |
| `ShoppingBasket__AllowedHostSuffixes__<n>` | the 5 shops of `appsettings.json` | default | default | Env | Shop hosts an Admin may link. Add a sixth with index 5. To remove one, change `appsettings.json` |

### Limits that keep their defaults

| Section | Default | What it does |
|---|---|---|
| `Limits__{Free,Pro,Premium,Business}__*` | `appsettings.json` | Plan limits: spins, saves, menus, cookbooks, planner days, fridges |
| `RateLimits__*` | `RateLimits.cs` | Requests per visitor or user, one `RateLimits__<policy>__PermitLimit` per policy; raise one only when real users hit it |
| `UserRecipes__DailyLimit` | 10 | Submitted recipes in 24 hours |
| `Comments__{MaxPerWindow,WindowMinutes}` | 10 in 10 minutes | Comments per user |
| `Fridge__MaxItems` | 100 | Items per fridge |
| `ShoppingList__MaxItems` | 200 | Items per shopping list |

The scheduled jobs have no interval settings: their times are set in the Cloudflare Worker (T2.3).

## 3. Web build and Pages Functions

`VITE_*` values are public: they end up in the browser files. All of them must be present for the whole `npm run build`, which also builds the static pages and the Functions.

| Name | Default | Stage | Production | Where | What it does |
|---|---|---|---|---|---|
| `VITE_API_BASE_URL` | empty: same host | `https://stage-api.fridgefork.com` | `https://api.fridgefork.com` | GitHub | API address in the app and in the security header (`_headers`). Must be `https` |
| `VITE_SITE_ORIGIN` | `https://fridgefork.com` | `https://stage.fridgefork.com` | `https://fridgefork.com` | GitHub | Canonical links and sitemaps, and the key of the page cache: stage must not use production's |
| `VITE_TURNSTILE_SITE_KEY` | empty: no widget | stage widget's site key | production widget's site key | GitHub | When empty, every login fails against a real API |
| `VITE_IMG_ORIGIN` | empty | `https://stage-img.fridgefork.com`, or empty | `https://img.fridgefork.com`, or empty | GitHub | Only adds the host to the security header; nothing loads from it yet |
| `VITE_SEO_INDEXABLE` | off | leave unset | unset until launch day, then `true` | GitHub | Anything but `true` hides the site from search engines |
| `VITE_GA_MEASUREMENT_ID` | off | leave unset | unset until launch day | GitHub | Google Analytics, loaded only after consent |
| `FRIDGEFORK_API_URL` | unset | leave unset (Access blocks it) | unset until launch day, then `https://api.fridgefork.com` | GitHub | The build reads recipe links from the API |
| `BLOG_REQUIRE_API` | unset | leave unset | unset until launch day, then `1` | GitHub | Fails the build if those links cannot be checked. Fails too while the site is closed |
| `API_ORIGIN` | unset | leave unset (the Functions cannot pass Cloudflare Access) | `https://api.fridgefork.com` | Pages | API address for the Functions (recipe pages, hubs, sitemaps). When unset, visitors get the app without the prepared page |
| `ASSETS` | set by Pages | – | – | Pages | Built-in access to the site's files; nothing to do |

- The Pages project also needs a **compatibility date**: use `2026-11-01`, the date the local edge tests run with. There is no `wrangler` file in the repository.
- `LHCI_*` values (`LHCI_BASE_URL`, `LHCI_BLOG_PATH`, `LHCI_HUB_PATH`, `LHCI_RECIPE_SLUG`, `LHCI_RUNS`, `LHCI_STATIC_ONLY`) are optional, for a manual Lighthouse run only.

**Cloudflare Access on stage needs care (T2.2):**
- The Functions call the API without an Access token, so on stage they get the login page and fall back to the plain app. Recipe pages prepared for search engines, hubs and sitemaps cannot be tested there until the Functions send a service token.
- The browser calls `stage-api.` from `stage.`: one Access application should cover both hosts, and `OPTIONS` requests must reach the API.

## 4. Pipeline and helper values

Stage: `.github/workflows/deploy.yml` (T2.1, `docs/deployment-plan.md` §1.4) reads the values below from the GitHub **environment** `stage`, never from the repository's own secrets. Production gets its own workflow and environment. Names marked * are proposals.

| Name | Value | Where | What it does |
|---|---|---|---|
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` | one deploy identity per environment | GitHub secret | Azure login by OIDC, no password. Not secret, but as secrets they stay out of the public logs |
| `MIGRATION_CONNECTION` | same database as the API, **different user** that may change the schema | GitHub secret | Used by the migration bundle: `Authentication=Active Directory Default`, no password |
| `CLOUDFLARE_API_TOKEN` | token limited to Pages: edit | GitHub secret | Read by `wrangler pages deploy`. It covers every Pages project of the account, so production gets its own token |
| `CLOUDFLARE_ACCOUNT_ID` | `<Cloudflare account id>` | GitHub secret | Read by `wrangler` |
| `CLOUDFLARE_JOBS_TOKEN` | account API token, scope **Specified Workers** → `fridgefork-jobs-stage`, **Editor** | GitHub secret | Deploys the job Worker (`web/workers/scheduled-jobs`) and nothing else |
| `CF_ACCESS_CLIENT_ID`, `CF_ACCESS_CLIENT_SECRET` | stage only; expires, renew it in time | GitHub secret; Worker secret | Access service token. GitHub (readiness check, smoke test) and the job Worker each have **their own**, so one can be blocked without the other |
| `VITE_TURNSTILE_SITE_KEY` | the environment's site key (public) | GitHub variable | Built into the web app |
| Addresses, resource group, app and Pages project names | – | in `deploy.yml` | Not secret |
| `SMOKE`, `SMOKE_TARGET`, `SMOKE_MODE`, `SMOKE_WEB_URL`, `SMOKE_API_URL` | `1`, `stage`, `launched`, the two addresses | in `deploy.yml` | Smoke test (`web/cypress/e2e/prod-smoke.cy.ts`): signed-out and read-only, so it needs no account |
| `OPS_KEY` | the same value as `Auth__OpsKey` | Worker secret | Lets the job Worker call the four `/api/v1/ops/jobs/*` endpoints (T2.3) |
| `HEALTHCHECK_WEEKLY` | ping URL of the Healthchecks.io check | Worker secret | Reports success or failure; Healthchecks.io also sends an alert when no report arrives |
| `API_ORIGIN`, `SCHEDULES` | the API address; which jobs run when | in `web/workers/scheduled-jobs/wrangler.jsonc` | Not secret |

- The image is `ghcr.io/<owner>/fridgefork-api`, target `runtime`. If that package is private, the Container App also needs registry credentials.
- **Smoke sign-in and Turnstile:** a real widget blocks an automated login. The smoke test therefore stays signed-out; check sign-in by hand after a deployment.
- **Loading data from the dev PC** (T2.4, T3.2) uses the importer's own names with the prefix `FRIDGEFORK_`: `FRIDGEFORK_ConnectionStrings__Target`, `FRIDGEFORK_Ai__Provider=Fake`, `FRIDGEFORK_Storage__Provider`, `FRIDGEFORK_Storage__R2__*`. Set them for one session only.
- **Never run the migration tools with `ConnectionStrings__FridgeFork` unset** on the dev PC: they then change the local dev database.

## 5. What changes later

**Live Stripe (T3.4), in this order**
1. Add `Billing__Stripe__SecretKey` (live, restricted) and `Billing__Stripe__WebhookSecret` to the production Key Vault and link them.
2. Make sure the live prices, Stripe Tax and the webhook endpoint exist.
3. Set `Billing__CheckoutEnabled=true` last. `Billing__Provider` is already `Stripe`.

**Launch day (T3.5), in this order**
1. API: `Launch__Public=true`. The one replica restarts; wait for `/health/ready` to answer 200.
2. Web build: `VITE_SEO_INDEXABLE=true`, `VITE_GA_MEASUREMENT_ID=<id>`, `FRIDGEFORK_API_URL=https://api.fridgefork.com`, `BLOG_REQUIRE_API=1`. Build **after** step 1: the closed API refuses the build's requests.
3. Google and Facebook keys, if they are not set yet.
4. In the database, not in settings: the `nutrition` and `smart-basket` switches as decided.

**When the SnapMyFridge beta ends:** `SnapFridge__MinLevel=Pro`.

## 6. Defaults that are unsafe or wrong in production

Paths are relative to `src/` unless they start with `web/`. **Enforced** means: outside Development and Testing the API refuses to start (section 1, step 1). The other rows still rely on this document.

| Default | Where | Problem | Now |
|---|---|---|---|
| `Billing:Provider=Fake` | `FridgeFork.Application/Billing/BillingOptions.cs:23`, `FridgeFork.Api/appsettings.json:98` | The webhook accepts events signed with a secret that is public in `BillingOptions.cs:236`. Nobody gets a paid plan that way, but a stranger can write rows to the database without a limit. With checkout on, trials start that nobody ever pays | **Enforced**. As a second barrier the fake gateway itself rejects every webhook outside Development and Testing |
| `Billing:CheckoutEnabled=true` without Stripe keys | `FridgeFork.Infrastructure/Payments/StripePaymentGateway.cs:804` | Found only when the first customer pays | **Enforced** while checkout is on. Nothing checks that a key is valid, live or test |
| `Ai:Provider=Fake` | `FridgeFork.Infrastructure/Ai/AiOptions.cs:31`, `FridgeFork.Api/appsettings.json:30` | Made-up translations are saved and made-up scans shown as real | **Enforced** |
| `Storage:Provider=FileSystem` | `FridgeFork.Infrastructure/Storage/StorageOptions.cs:12`, `FridgeFork.Api/appsettings.json:138` | The app folder is read-only in the image: uploads fail and photos are missing | **Enforced** |
| `Email:Mode=None` or `Pickup` | `FridgeFork.Infrastructure/Email/EmailOptions.cs:22`, `FridgeFork.Api/appsettings.json:65` | Reset and billing e-mails are dropped with a warning, or written to files | **Enforced** |
| No connection string | `FridgeFork.Infrastructure/Persistence/PersistenceServiceCollectionExtensions.cs:34` | The process runs and `/health` answers 200 | **Enforced** when it is missing. A wrong one still starts, so use `/health/ready` for the deploy check |
| `Cors:AllowedOrigins` empty | `FridgeFork.Api/appsettings.json:33`, `FridgeFork.Api/Program.cs:94` | The web app is blocked, without any message in the log | **Enforced** |
| `ForwardedHeaders:Enabled=false` | `FridgeFork.Api/appsettings.json:14`, `FridgeFork.Api/Http/TrustedProxies.cs:65` | All visitors share the rate limits; only a warning is logged | Keep the warning; check on stage |
| `Auth:OpsKey` unset or too short | `FridgeFork.Infrastructure/Auth/AuthOptions.cs:18`, `FridgeFork.Infrastructure/Auth/Sessions/HttpCurrentUser.cs:36` | The jobs answer 401 and the reason is not logged | **Enforced** when set but shorter than 32 characters; a warning when unset |
| `Turnstile:Provider=Fake` is accepted anywhere | `FridgeFork.Infrastructure/Auth/AuthServiceCollectionExtensions.cs:91` | One wrong setting removes the bot check | **Enforced** |
| `SnapFridge:MinLevel=Pro` | `FridgeFork.Application/MyFridge/Scans/SnapFridgeOptions.cs:24`, `FridgeFork.Api/appsettings.json:37` | Opens the beta to paying users | Set `Admin`; valid later, so no check |
| `AllowedHosts=*` | `FridgeFork.Api/appsettings.json:12` | The API answers on the direct Azure address, past Cloudflare | Set it, with the probe header |
| Error type links use `fridgefork.app` | `FridgeFork.Api/Http/Problems.cs:20` | Wrong domain while `App:PublicWebBaseUrl` is unset | Set the URL; correct the constant some day |
| `VITE_API_BASE_URL` empty | `web/src/api/http.ts:8` | The build succeeds, and the site cannot reach the API | Fail in `deploy.yml` when it is empty |
| `VITE_TURNSTILE_SITE_KEY` empty | `web/src/features/auth/TurnstileWidget.tsx:9` | The build succeeds, and nobody can sign in | Fail in `deploy.yml` when it is empty |
| Migration tools fall back to the local database | `FridgeFork.Infrastructure/Persistence/DesignTimeDbContextFactory.cs:14` | A forgotten variable changes the dev database | Always set the variable |
