# FridgeFork — Implementation Plan

## Context

The repo holds the spec (`FridgeFork — App Architecture & Tech Stack.docx`), the 12-screen design (`FridgeFork — Recipe Web App-PDF.pdf` / `.html`, since replaced by the Kitchen design system in `docs/design/kitchen/`), the agent-team rules (`AGENTS.md`, `CLAUDE.md`, five agents in `.claude/agents/`) and the Bulgarian source backup `DataInit/MyRecepies.bak`. This plan turns the spec into an orchestrated build of three apps (a React SPA, an ASP.NET Core REST API and an importer console), delivered phase by phase by the owning agents.

## Progress snapshot (23 Dec 2026)

Checked against `main` at `a7553b7` (PR #21): the merged pull requests, `openapi/v1.json`, the migrations, `appsettings.json` and the local `FridgeFork` database. **Nothing is deployed yet.** Deployment, the mobile apps and the store releases follow `docs/deployment-plan.md`, which replaces Wave 2.4 and the launch steps of Phase 4 below.

| Phase | State | What is left |
|---|---|---|
| 1 Foundation | **Done.** Gate met. | – |
| 2 Guest MVP + pre-launch | **Code done; deploy not started.** Guest flow, auth core, admin review and CI are built and tested. | The deploy itself, `deploy.yml`, CodeQL, package audits and `dependabot.yml`: `docs/deployment-plan.md`, Tracks 1–3. |
| Roles, plans & billing | **Done:** Premium, CompanyAdmin, Business, Stripe checkout and webhooks, 7-day trials, regional prices, withdrawal and refunds. | Live Stripe set-up; `Billing:CheckoutEnabled` stays `false` until then. A few test-backlog items (see Roles & Pro). |
| 3 Accounts | **Done for the web MVP.** | Comment report and hide before the app stores; the breached-password check after launch. Public-recipe revisions are not built. User-recipe photos stay Admin-only (user decision, 16 Dec 2026). |
| 4 Launch (AI web engine dropped) | **Not started.** The web engine was dropped on 13 Dec 2026 (`docs/plans-pricing-update-plan.md` §6). | Production smoke spec, security scan, spend alert, the launch switch. Launch-gate data is ready locally: every EN and FI catalogue translation is `Reviewed` in the dev database. |
| S SnapMyFridge | **S0–S4 done** (`docs/snapmyfridge-plan.md` §17). | Beta in production (needs the deploy), a real home-fridge photo set, GDPR items in `docs/snapmyfridge-gdpr-review.md`. |
| Kitchen redesign + SEO + blog | **Done**, merged in PR #9 (`docs/redesign-seo-plan.md`). | Blog content review (`docs/blog-drafts/REVIEW.md`). |
| Smart Shopping Basket ("Shop the Fork") | **Phase 1 done** (PRs #14 and #18, `docs/smart-shopping-basket-plan.md`): S-kaupat (FI) and eBag (BG). Ships **off** behind an Admin switch. | Check the shops in each new database; decide the switch at launch. Phase 2 needs a partner contract and does not block the deploy. |
| AI Model Management | **Done**, PR #15 (`docs/ai-model-management-plan.md`). | Seed and check the models in each new database. |
| Allergen labelling | **Phase 1 done**, PR #17 (`docs/allergen-labelling-plan.md`): 8,214 products reviewed, `db/catalogue/allergens.json` committed. | Phase 2 (public recipe-page block, menu sheet) waits for the lawyer check (D5). Native review of the BG/FI cereal and nut names. |
| Nutrition | **Done**, PRs #20 and #21 (`docs/nutrition-plan.md`, `docs/nutrition-final-weight-plan.md`): kcal and macros per serving, estimated values per 100 g. Off by default (`Nutrition:Enabled=false`). | The review list for flagged recipes, **in progress** on `feature/nutrition-recipe-review` (`docs/nutrition-recipe-review-plan.md`), then the admin's review. Data steps in each new database (`docs/deployment-plan.md` §5.1). |

**Built beyond this plan** (each has its own plan or commit history):
- **My Kitchen:** custom menus, cookbooks, a meal planner and kitchen search (`/me/menus`, `/me/cookbooks`, `/me/meal-plan`, `/me/kitchen/search`).
- **Shopping list** with servings, fridge-aware quantities and pantry staples (`/me/shopping-list/*`). It and **extra fridges** (`/me/fridges`) replace the planned product lists (migration `DropProductLists`).
- **SnapMyFridge** (server fridge, scans, quotas, admin stats).
- **Comments** with moderation, **recipe ratings** (Fork-o-meter), **organizations and CompanyAdmin**.
- **Auth extras:** external sign-in (`/auth/external/*`), SMS 2FA (hidden), user 2FA with recovery codes, avatars, legal re-acceptance (`/me/legal-acceptance`), self-service plan changes, account deletion and export.
- **Catalogue extras:** a second source (Kaggle / Epicurious, CC BY-SA 3.0, via `import-csv`), diet classification, cooking times, stock recipe photos (FoodiesFeed, Pixabay, Wikimedia Commons) and admin recipe photos, admin recipe create/edit/delete/restore.
- **Public site:** About, Contact (SMTP via Purelymail), legal pages, SEO (sitemap feed, browse, facets, hubs), blog, GA4 behind consent.
- **Billing:** Stripe checkout for Pro and Premium (card, SEPA, Klarna, and prepaid years by MobilePay or bank transfer), statutory withdrawal, refunds, and failed-payment notices (`docs/billing-withdrawal-plan.md`).
- **Plans and pricing:** VAT-inclusive prices for Europe and Bulgaria, 7-day trials, and **Business** per kitchen, sold by the SuperAdmin through a checkout link (`docs/plans-pricing-update-plan.md`).
- **Shop the Fork:** hands the shopping list to a supermarket's own site; Admin-managed shops, reviewed search terms and pack sizes (`/me/shopping-basket`, `/admin/retailers`, `/admin/shop-hints`).
- **Admin → Feature switches** (`/admin/features/{key}`): `smart-basket` (global and per company) and `nutrition` (global).
- **SuperAdmin → AI Management** (`/admin/ai/*`): the model per feature lives in the database, with tests, usage and cost.
- **Allergens:** AI drafts and an admin review page (`/admin/allergens`); the diet pages carry an allergy note.
- **Nutrition:** per-serving kcal, protein, carbohydrate and fat, calculated from Fineli, USDA and НЦОЗА food tables and never by AI; an estimated cooked weight gives the per-100 g values. Admin page `/admin/nutrition`.
- **Recipe page:** Plan it and Add to cookbook; meal times in the planner; a user limit per CompanyAdmin.
- **Test infrastructure:** disposable Docker environments for every suite (`tests/env/run.ps1`, `docs/testing/docker-disposable-testing.md`).

Your constraints:
- **Cypress is the only UI/UX test tool.** It covers component tests, E2E and the production smoke test. No Vitest, Jest or Playwright.
- **Local databases run on MSSQL Server**, using the native instance on this PC.
- **The backend is a REST application:** resource-oriented JSON over HTTP under `/api/v1`, described by OpenAPI.

Decisions made on 25 Oct 2026:
- Native SQL Server 2025 for local development.
- .NET 10 LTS.
- A hosted pre-launch environment from the end of Phase 2, so admins review translations directly in the production database.

## What planning established

- **SQL Server on this PC:**
  - Default instance `MSSQLSERVER`: SQL Server 2025 Developer 17.0.1000.7, Windows authentication only, server collation `Latin1_General_CI_AS`.
  - No TCP listener, which is fine for local use over shared memory. `sqlcmd` (ODBC 18) is installed.
  - Docker Desktop (Docker 29.9) is installed, but its engine is stopped. It is needed only for Testcontainers.
- **Source backup:**
  - Database `MoiteRecepti`, made with SQL Server 2017 (compat level 140) on 20 Nov 2020, collation `SQL_Latin1_General_CP1_CI_AS`.
  - Logical files `MoiteRecepti` / `MoiteRecepti_log`. Their original paths are under `MSSQL14`, so the restore needs `WITH MOVE`.
  - The service account can already read the file in `DataInit\` (`RESTORE HEADERONLY` succeeded).
  - It was made by `DESKTOP-MD4VHUK\Nikolay.IT`. The name matches NikolayIT's public MoiteRecepti teaching project, so expect free-text Bulgarian quantities, one `Instructions` text per recipe, categories, free-text ingredient names and remote image URLs. The inventory step confirms this.
- **Toolchain:** .NET SDK 10.0.402 with runtimes 10.0.13 and 8.0.21 (no .NET 9). Node 24.21, npm 11.19, gh 2.102 and winget. The remote is `github.com/TrifShterev/FridgeFork`.
- **Design:**
  - The PDF has 12 image-only pages. The HTML has 11 boards:
    - Desktop: Landing, My fridge, Recipes & menus, Guest tries to save, Log in / Sign up, Recipe detail, Dashboard.
    - Mobile: Landing (BG), My fridge (BG), Recipes & menus (FI), Dashboard (EN).
  - The design has no CSS variables. Fonts are Fraunces (display) and DM Sans (body).
  - Palette: `#3a1f14` text, `#75594a` muted text, `#c63d1f` accent with `#a8321a` for hover, `#fbf4ea` / `#faf9f5` surfaces, `#f0dcc8` / `#e3c7ae` borders. Category tints: `#f2a93b`, `#e9f0dc` / `#2f4a18`, `#fde3d0`.
  - Corner radii run from 8 to 28 px, with 999 px for pills.
  - There are no mock-ups for the admin pages, add/edit recipe, settings or password reset.
- **Agents can't view the PDFs yet:** the Read tool needs Poppler's `pdftoppm`.

## Overrides to the architecture doc

| Doc | Plan | Why |
|---|---|---|
| .NET 9 / C# 13 / EF Core 9 | .NET 10 LTS / C# 14 / EF Core 10 | .NET 9 support ends 10 Nov 2026; only .NET 10 is installed |
| Vitest + Playwright (incl. production smoke) | Cypress component + E2E (incl. production smoke) | your requirement |
| Local `docker compose` SQL Server 2022 | Native SQL Server 2025 (`MSSQLSERVER`, Windows auth); no `docker-compose.yml` | your decision |
| Testcontainers SQL Server 2022 | `mcr.microsoft.com/mssql/server:2025-latest` in Testcontainers and in CI | same engine as local; close to Azure SQL |
| Deploy in Phase 4 | A stage environment, then a closed production, then the public launch (`docs/deployment-plan.md` §1). First planned as a pre-launch deploy at the end of Phase 2 | the user's decision of 16 Dec 2026; the review itself was finished in the dev database |
| Phase 3 gate "100% EN + FI approved" | Becomes the **launch gate**: the pipeline checks `/admin/go-live-status`. The Phase 3 gate is "account flows pass Cypress E2E" | review doesn't stall engineering |
| Identity + admin 2FA in Phase 3 | Identity core + admin 2FA move to Phase 2; registration stays in Phase 3 | the hosted admin UI needs it |

## Step 0 — Orchestrator prep

1. **Update the rules** (these files have no owner, so the orchestrator edits them):
   - `AGENTS.md`: Stack table, the "Overrides" line, the phase table (the four phases below) and Commands.
     - New Commands rows: restore the source with `powershell -File db/restore-source.ps1`; migrate with `dotnet ef database update --project src/FridgeFork.Infrastructure --startup-project src/FridgeFork.Api`; run the importer with `dotnet run --project src/FridgeFork.Importer -- <verb>`.
     - Drop `docker compose up -d sqlserver`, and note that `dotnet test` needs Docker Desktop running.
   - `.claude/agents/domain-data.md`: the native-instance rules replace the Docker rule; EF Core 10.
   - `.claude/agents/qa-test.md`: the 2025 image.
2. **Commit this plan** as `docs/implementation-plan.md`, so agents can read it.
3. **Add a root `.gitignore`:** `bin/`, `obj/`, `node_modules/`, `web/dist/`, Cypress videos and screenshots, `*.user`, `.env*`. Keep the `.bak` rule.
4. **What you do:**
   - Install Poppler (e.g. `winget install oschwartz10612.Poppler`) so agents can read the design PDFs.
   - Set Docker Desktop to start at login.
   - Turn on GitHub secret scanning, push protection and Dependabot alerts.
   - Create an OpenRouter API key for the Phase 1 translation run.

**How each wave runs:**
1. Dispatch the owners in parallel with `isolation: "worktree"`.
2. Merge their worktrees.
3. Relay the `## Handoff` blocks in contract order: domain-data → application-api / ai-integration → frontend → qa-test.
4. Run the wave's checks.

Commits, pushes and PRs happen only with your go-ahead.

## Cross-cutting conventions

### REST API (application-api enforces)

- **Resources:** everything lives under `/api/v1`, with plural kebab-case nouns. JSON is camelCase, enums are strings, times are UTC ISO-8601 and ids are GUIDs. Recipes also have a unique slug. The richness level is 2: no hypermedia links.
- **Verbs:**
  - GET returns 200, or 304 on an `ETag` match.
  - POST that creates returns 201 with a `Location` header.
  - PUT is an idempotent upsert: saving the same recipe twice leaves one save.
  - DELETE returns 204 and is idempotent.
  - PATCH `/me/settings` makes a partial update.
- **Commands:** state changes the doc models as action sub-resources (`/submit`, `/publish`, `/reject`, `/translations/approve`, `/translations/unapprove`) stay as POST commands and return the updated state.
- **Searches:** `POST /suggestions` and `POST /suggestions/web` are searches whose input, the fridge, travels in the body. Responses are sent with `Cache-Control: no-store`.
- **Errors:** RFC 7807 Problem Details with stable `type` URIs (`validation`, `web-search-limit`, `monthly-cap`, `prelaunch`), a `traceId`, and no stack traces. `title` and `detail` are localized from `IStringLocalizer` `.resx` files in bg, en and fi. Status codes:

  | Code | When |
  |---|---|
  | 400 | validation failed |
  | 401 | no token, or an expired one |
  | 403 | wrong role |
  | **404** | another user's resource (never reveal that it exists) |
  | 409 | state conflict |
  | 412 | `If-Match` failed |
  | 413 | payload too large |
  | 415 | bad image type |
  | 429 | limit hit; sent with `Retry-After` |

- **Language:** taken from `?lang=`, then `Accept-Language`, then `bg`. Responses carry `Content-Language` and `Vary: Accept-Language`.
- **Lists:** `?page=&pageSize=` returns `{ items, page, pageSize, totalCount }`. Admin queues also return counts per status.
- **Concurrency:**
  - `RecipeTranslation.RowVersion` is exposed as an `ETag`. The admin `PUT …/translations/{lang}` requires `If-Match`, so two reviewers can't overwrite each other.
  - Bulk approve sends the `expectedCount` the admin confirmed. A different server-side count returns 409.
- **OpenAPI:**
  - Built-in `Microsoft.AspNetCore.OpenApi`, written to `openapi/v1.json` at build time by `Microsoft.Extensions.ApiDescription.Server`.
  - Every endpoint gets a stable `.WithName()`, because Orval names its hooks from these.
  - Scalar UI in Development only.

### Testing (Cypress only for UI)

| Layer | Tool | Runs against |
|---|---|---|
| Domain and Application logic | xUnit v3 (`Application.Tests`, `Importer.Tests`) | memory only |
| API + database | xUnit + `WebApplicationFactory` + Testcontainers MsSql 2025 + Respawn | a throwaway container; migrations run as `sa`, the API as a DML-only user |
| Dependency rule | `ArchitectureTests` (NetArchTest) | the compiled assemblies |
| UI components and frontend logic | Cypress component tests (React + Vite); pure TS helpers are tested in component specs without `mount` | the browser, with `cy.intercept` fixtures typed from the Orval models |
| User flows | Cypress E2E + `cypress-axe` accessibility checks + 390 px viewport runs | the real API in the `Testing` environment + the `FridgeFork_E2E` database |
| Production smoke | a Cypress E2E spec with `baseUrl` set to production | the live site |

No Vitest, Jest, Testing Library or Playwright packages go into `web/package.json`. That file belongs to frontend, so frontend adds qa-test's Cypress devDependencies on request: `cypress`, `cypress-axe`, `otplib`, `start-server-and-test`.

### Local environment

- **Databases on `MSSQLSERVER`:**
  - `MoiteRecepti`: the restored source, set to READ_ONLY.
  - `FridgeFork`: the development database.
  - `FridgeFork_E2E`: used by Cypress.
- **Connection string:** `Server=.;Database=…;Integrated Security=true;TrustServerCertificate=true`. It holds no secret, so it can sit in `appsettings.Development.json`. If SqlClient needs TCP, enable TCP/IP for the instance in SQL Server Configuration Manager.
- **Database settings:** the FridgeFork databases use collation `Latin1_General_100_CI_AI` (accent-insensitive admin search) and `nvarchar` text.
- **Least privilege:** proven in Azure (a runtime user with `db_datareader` + `db_datawriter`, and a separate migrator user) and in the integration tests. Locally, your Windows login does both jobs.
- **Fakes by default in Development and Testing:** `FakeGeminiClient`, a pickup-folder email sender, file-system photo storage, Cloudflare's Turnstile test keys and a fake breached-password checker. Real providers run only when explicitly configured (user-secrets locally, Container Apps secrets in Azure).
- **Dev servers:** the API with `dotnet run --project src/FridgeFork.Api`. The web app with `npm --prefix web run dev`, where a Vite proxy for `/api` keeps cookies same-origin in development.

## REST endpoints by phase

All routes are under `/api/v1`, except `/health`, which stays at the root as in the doc. "New" means the route isn't in the doc's API table but follows from its text. Updated 23 Dec 2026 to the routes as built; `openapi/v1.json` is the full list (201 paths, 253 operations, most from the "built beyond this plan" features).

| Phase | Endpoints | State |
|---|---|---|
| 1 | `GET /health` | built |
| 2 guest | `GET /products?search=&category=` · `POST /suggestions` · `GET /recipes/{slug}?servings=` · `GET /site-status` (new: is the site launched) | built |
| 2 auth core | `POST /auth/login` · `/auth/login/2fa` · `/auth/2fa/enrol/start` · `/auth/2fa/enrol/confirm` · `/auth/refresh` · `/auth/logout` | built |
| 2 admin | `GET /admin/review-queue` · `GET`/`PATCH /admin/recipes/{id}` · `PUT /admin/recipes/{id}/translations/{lang}` · `POST /admin/translations/approve` · `/unapprove` · `/preview` · `POST /admin/approval-batches/{batchId}/undo` · `GET /admin/go-live-status` (Admin role or the pipeline's ops key) · `POST /admin/catalogue/reload` | built |
| 3 auth | `POST /auth/register` · `/auth/email/confirm` · `/auth/password/forgot` · `/auth/password/reset` · `POST /me/email/confirm/resend` | built |
| 3 me | `GET`/`DELETE /me/fridge` + `POST`/`PATCH`/`DELETE /me/fridge/items/…` · `GET /me/dashboard` · `PUT`/`DELETE /me/saved-recipes/{recipeId}` · `PUT`/`PATCH`/`DELETE /me/saved-menus/{menuId}` · `PUT /me/preferences` and `GET`/`PUT /me/profile` (replace `PATCH /me/settings`) · `GET /me/export` · `DELETE /me` | built. `/me/product-lists` was **dropped**: the shopping list and extra fridges replace it. |
| 3 user recipes | `GET`/`POST /me/recipes` (create = submit) · `GET`/`PUT`/`DELETE /me/recipes/{id}` · `POST /me/recipes/{id}/visibility-request` · `/retry-translation` | built. **Not built:** `POST /me/recipes/{id}/photo`, `POST /recipes/{id}/report`. |
| 3 moderation | `GET /admin/submissions` · `POST /admin/submissions/{id}/approve` · `/reject` · `/decline-visibility` · `/retry-translation` · `PUT`/`DELETE /admin/recipes/{id}/photo` | built (replace `moderation-queue` / `publish` / `reject`). **Not built:** `GET /admin/reports`. |
| 4 | `POST /suggestions/web` | dropped 2026-12-13 |
| Billing | `POST /me/billing/checkout-quote` · `/me/billing/checkout` · `GET /me/subscription/withdraw/preview` · `POST /me/subscription/withdraw` · `POST /withdrawals` · `GET /admin/users/{id}/billing` · `GET`/`POST /admin/withdrawals` | built |
| Business | `GET /admin/organizations/{id}/business` · `POST …/business-checkout` · `PUT …/business-kitchens` · `POST …/business-cancel` · `GET /company/business` | built |
| Shop the Fork | `GET /me/shopping-basket` · `/me/shopping-basket/retailers` · `PUT /me/shopping-basket/preference` · `/admin/retailers/*` · `/admin/shop-hints` | built, switched off |
| Feature switches | `GET`/`PUT /admin/features/{key}` · `PUT /admin/features/{key}/organizations/{organizationId}` | built |
| AI management | `/admin/ai/*` (SuperAdmin) | built |
| Allergens | `GET /admin/allergens` · `PUT /admin/products/{id}/allergens` · `POST /admin/allergens/confirm` | built |
| Nutrition | `/admin/nutrition/*`; public values are the `nutrition` field of `GET /recipes/{slug}` | built. The flagged-recipe list is in progress. |

## Phase 1 — Foundation · gate: catalogue imported locally

**Agents:** application-api (scaffold only), domain-data, ai-integration, frontend, qa-test (architecture and importer tests).

### Wave 1.1 — scaffold (application-api, alone)

- **Root files** (the orchestrator assigns these to application-api):
  - `global.json` (SDK 10.0.4xx, `rollForward: latestFeature`).
  - `FridgeFork.sln`, created with `dotnet new sln --format sln`, because the .NET 10 SDK defaults to `.slnx`.
  - `Directory.Build.props`: `net10.0`, nullable on, warnings as errors, analyzers.
  - `Directory.Packages.props` (central package versions), `.editorconfig`, and `.config/dotnet-tools.json` with dotnet-ef 10.
- **Projects:** Domain, Application, Infrastructure, Api and Importer, with project references that follow the dependency rule.
- **`src/FridgeFork.Api/Program.cs`:** Serilog to the console, Problem Details plus an exception handler, `/health`, OpenAPI + Scalar, build-time `openapi/v1.json`, CORS from configuration, security headers (HSTS, `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy`), a 1 MB request limit (5 MB on photo uploads), the `/api/v1` route group, and calls to `AddPersistence()` / `AddAi()`.
  - Start-up makes no database calls outside hosted services, so build-time OpenAPI generation works without a database.
- **Test projects:** once qa-test creates them, application-api adds them to the solution.

### Wave 1.2 — parallel worktrees

**domain-data**
1. Restore and inventory first, then **pause for a checkpoint with you** (see Wave 1.3).
   - `db/restore-source.sql` and `db/restore-source.ps1` (Windows PowerShell 5.1-compatible, idempotent) run `RESTORE DATABASE MoiteRecepti … WITH MOVE` into `SERVERPROPERTY('InstanceDefaultDataPath')` / `InstanceDefaultLogPath`, then `SET READ_ONLY`.
   - Importer verb `inventory` writes `db/inventory/report.md`: tables, row counts, column types (`varchar` vs `nvarchar` matters for Cyrillic), binary or image columns, recipe count, sample quantity strings and the category list.
2. **Domain model:** the doc's entities, value objects (`Quantity`, and `Unit` including `ToTaste`, `Piece` and `Pinch`) and enums. Additions known now:
   - `Product.Status`: Active / PendingReview.
   - `Recipe.ClassificationStatus`: Source / Suggested / Confirmed.
   - `RecipeTranslation.RowVersion`.
   - `RefreshToken`: family id, token hash, expiry, last use, revoked, replaced-by.
   - Token counts and a cache-hit flag on `WebSearchLog`.
3. **Identity stays out of Domain.** `ApplicationUser : IdentityUser<Guid>` (plus `DisplayName` and `PreferredLanguage`) lives in `Infrastructure/Persistence`. Domain entities hold only a `UserId`. The User and Admin roles are Identity roles.
4. **Persistence:**
   - `FridgeForkDbContext`, an `IdentityDbContext`, with its entity configurations.
   - The three required indexes, plus unique `Slug` and unique `(Origin, ExternalId)`.
   - `AddPersistence()`.
   - Migration `YYYYMMDD_InitialSchema`.
5. **Importer verbs:**
   - `map`: Dapper reads of the source.
     - A Bulgarian quantity parser for strings like "200 г", "2 с.л.", "1 ч.ч." and "на вкус", including ranges and fractions.
     - Instructions split into numbered steps.
     - An ingredient-name normaliser that produces Products with synonyms.
     - A map from source category to Course.
   - `load`: upsert by `ExternalId` into any target connection string.
   - Later verbs: `seed --profile e2e` and `create-admin`.
   - Source image links are not imported (third-party hotlinks clash with the CSP and with image rights). Recipes use the no-photo card. Binary images, if the source has any, are decided at the checkpoint.

**ai-integration**
- **`Application/Translation/`:**
  - `ITranslationService`: batches of 20–50 recipes, JSON in and out, and a BG → EN/FI glossary of units, cooking verbs and common ingredients, with length checks.
  - `ICatalogueClassifier`: course, cuisine and difficulty for recipes; category and pantry-staple flag for products.
  - These are the importer's two AI ports, with signatures handed off early.
- **`Infrastructure/Ai/`:**
  - The Gemini REST client: model id from config (`Ai:Model`), structured JSON output, retry with back-off on 429, and token logging.
  - `AiOptions` (`Provider = Fake | Gemini`) and `AddAi()`.
  - A deterministic `FakeGeminiClient` as the default.

**frontend**
- **`web/` scaffold:**
  - Vite + React 19 + strict TypeScript.
  - React Router 7: routes under `/:lang(bg|en|fi)/*`, a redirect from `/` based on browser language, and lazy-loaded routes.
  - react-i18next with `bg.json`, `en.json` and `fi.json`. A key-parity check runs as part of `npm run lint`.
- **API client:** TanStack Query + Orval (`web/orval.config.ts`). The custom mutator `web/src/api/http.ts` is the only place that calls `fetch`. It handles:
  - the base URL and `Accept-Language`;
  - the in-memory bearer token and `credentials: "include"`;
  - one refresh-and-retry on a 401;
  - Problem Details parsing;
  - a silent refresh on app start.
- **Lint rules:** ESLint `react/no-danger` as an error, and `react/forbid-dom-props` for `style`. Stylelint `color-no-hex` everywhere except `web/src/ui/tokens.css`.
- **`web/src/ui/tokens.css`:** CSS variables taken from the design inventory: palette, category tints, type scale (12–32 px), radii, spacing and shadows.
  - Fonts are self-hosted with `@fontsource`, which keeps the CSP at `'self'`.
  - DM Sans and Fraunces don't appear to ship Cyrillic, so frontend proposes Cyrillic-capable fallbacks for Bulgarian and confirms them with you.
- **UI kit in `web/src/ui/`:** Button, Chip, Input / Autocomplete, Stepper, RecipeCard (with the no-photo variant: tinted by category, showing the course label), Tag, Modal, Tabs, ProgressBar, Toast, Skeleton, Header and BottomTabBar.
- **App shell:** desktop header plus a mobile bottom tab bar at 768 px and below, a skeleton during API cold starts, and a 404 page.

**qa-test**
- **Test projects:** `Application.Tests`, `Importer.Tests`, `Api.IntegrationTests` (with a shared Testcontainers fixture) and `ArchitectureTests`. The architecture tests enforce the dependency rule and check there is no EF Core in Application.
- **Importer tests:** `[Theory]` tables for the quantity parser, the instruction splitter, the name normaliser, and an idempotent `load` against Testcontainers.
- **Cypress setup:** `web/cypress.config.ts` with E2E and component (React + Vite) configs, support commands such as `cy.getBySel`, cypress-axe, and component specs for the UI kit.

### Wave 1.3 — the import run (domain-data, with ai-integration available)

**Checkpoint result (25 Oct 2026).** The source has 45,190 recipes, and 44,956 pass the `Quality` filter. Full review would be about 90,000 reviews (~1,400 hours), so you decided:
- **Scope:** a curated launch set of about **2,000** recipes. The other recipes stay out of the `FridgeFork` database: they remain only in the local read-only `MoiteRecepti` source, and can be added later in batches, each with its own review.
- **Rights:** ~~the stored recipe text is rewritten in our own words~~ (superseded 26 Oct 2026). The gotvach.bg terms of use ([gotvach.bg/agb](https://gotvach.bg/agb), §2(4)) allow use of its materials when the source is named with a **direct link**, so the original BG text is loaded **as it is**, with no rewrite. Every catalogue recipe keeps `SourceUrl`/`ExternalId`, and the recipe page shows a followed (no `nofollow`) link to the original. Photos are still not imported: §2(2) requires gotvach.bg's explicit consent for photos.
- **Fonts:** Lora and Manrope as Cyrillic fallbacks, standard Cyrillic letterforms.

**Pipeline:** `map` → `classify` the candidate pool → `select` ~2,000 → `translate` → `load`.

1. **ai-integration** aligns its classification DTOs with the Domain enums. (The `IRecipeRewriter` port it added earlier is removed, 26 Oct 2026.)
2. **domain-data** wires the importer verbs:
   - `classify` reads title and ingredient names only (no method text) for the candidate pool, i.e. the `Quality` set. Course and cuisine are stored as `Suggested`.
   - `select` picks ~2,000, balanced across course × cuisine and weighted toward common products, so the menu engine has variety.
   - `translate` makes EN and FI from the original BG text, stored as `Draft`.
   - `load` stores the original BG title, description and steps as the BG `Source` text.
   - Every stage is resumable and persists after each batch.
3. **Run** with the real OpenRouter key (`Ai:Provider=OpenRouter`, `Ai:OpenRouter:ApiKey`), explicitly configured in user-secrets. Bulk translation uses `google/gemma-4-31b-it` through OpenRouter's batch API (resumable, 24h window; the first catalogue run used `openai/gpt-4o-mini`), as do instant translations; `openai/gpt-6-luna-pro` is the one-retry fallback when Gemma fails. Then `load` into the local `FridgeFork` database, and run `load` a second time to prove it adds nothing.
   *Update 2026-12-06:* since 7434477, bulk jobs use `openai/gpt-6-luna-pro:batch`, because Gemma has no batch variant. Since the AI Model Management round (`docs/ai-model-management-plan.md`), the model for each feature is chosen in **SuperAdmin → AI Management** and stored in the database. The importer reads those models and never writes them.
4. **Review burden:** the BG `Source` text is the original and needs no review. The admin review page shows it beside the EN/FI drafts.

**Status (25 Oct 2026).** The pipeline is built and tested on the fake client (50-recipe smoke run, second `load` adds 0 rows). You decided:
- The real OpenRouter run (step 3) is **deferred**. Phase 2 proceeds on the fake data and the `seed --profile e2e` data. The real run, with its 50-recipe translation trial, must happen before the Phase 2.4 Azure `load`.

**Change (26 Oct 2026).** The `rewrite` stage is dropped (see **Rights** above). The original BG text is loaded as it is.

**Status (28 Nov 2026).** The real OpenRouter run happened, and the catalogue grew well past the ~2,000 launch set. The local `FridgeFork` database holds 27,036 catalogue recipes:
- 13,685 from gotvach.bg (BG `Source`);
- 13,351 from the Kaggle / Epicurious CSV (`import-csv`, EN `Source`, BG and FI translated; CC BY-SA 3.0 attribution and share-alike apply);
- every EN and FI translation of both sets is `Reviewed`, as is every BG translation of the Kaggle set.

Photos come from free stock sources (FoodiesFeed, Pixabay, Wikimedia Commons) through the recipe-photo worker, not from gotvach.bg. The `MoiteRecepti` rows left out can still be added in later batches.

**Gate 1:**
- The inventory report is committed.
- `FridgeFork` holds the ~2,000 selected recipes, each with the original BG `Source` text and `SourceUrl`, EN/FI `Draft`, and a course and cuisine; no photos.
- The count of unmapped ingredients is reported.
- The second `load` adds 0 rows.
- `dotnet build` and `dotnet test` are green.
- Web lint and `tsc` are green.
- The Cypress component specs are green.

## Phase 2 — Guest MVP, admin review, pre-launch deploy

**Gate:** the guest flow passes Cypress E2E, and reviewers are working in production.

**Agents:** domain-data, application-api, frontend, qa-test. The orchestrator writes the CI/CD workflows, or assigns them.

### Wave 2.1 — contracts

**application-api**
- **Language resolution.**
- **`Suggestions/Local/CatalogueIndex`:** a singleton loaded at start-up by a hosted service through the `ICatalogueReader` port.
  - It holds only the fields that matching and recipe cards need.
  - It is updated in-process after approvals, which relies on the maximum of one replica that the cost cap already requires.
  - It fully reloads through `POST /admin/catalogue/reload` after an importer run.
- **Product search:** accent- and case-insensitive prefix search over names and synonyms, per language.
- **Engines:** `MatchingEngine`, `MenuBuilder` and `ISuggestionEngine`, following the rules in `application-api.md`.
- **Recipes:** `ScaleServings` and `GetRecipe`. Each ingredient carries `productId` and `isPantryStaple`, so the SPA marks "In fridge" or "Pantry" from the local fridge and the GET stays cacheable.
- **Visibility:** ~~a catalogue recipe is visible only when both its EN and FI translations are Reviewed~~. As built, visibility is per language (AGENTS.md rule 7, `RecipeVisibility.IsShown`): a recipe shows in a language when that translation is `Source` or `Reviewed`, or `Machine` on a Web/User recipe.
- **Launch switch:** while `Launch:Public=false`, guest and registration endpoints answer non-admins with a 403 `prelaunch` Problem Details, and `GET /site-status` reports the state. The `Testing` environment runs as launched.
- **Contract:** regenerate `openapi/v1.json` and hand it off to frontend.

**domain-data**
- **Port implementations:** `ICatalogueReader`, the recipe-detail query, the review queue (paged, filtered and counted), approval batches (one transaction each) and the audit-log writer.
- **`seed --profile e2e`:** about 40 recipes across 4+ cuisines and every course, with EN/FI Reviewed; some Drafts for the review queue; pantry staples; an admin with a known TOTP key; and a normal user. qa-test supplies the credentials.
- **`create-admin`.**

### Wave 2.2 — parallel

**application-api: auth core**
- Identity with a 15-minute JWT.
- A 14-day rotating refresh cookie:
  - HttpOnly, Secure, SameSite=Strict, `Path=/api/v1/auth/refresh`;
  - reuse of an old token revokes the whole token family, except within 30 seconds of its replacement while no newer token was used (`Auth:RefreshReuseGrace`, 0 = off, never for admins), so an interrupted page load does not sign the user out;
  - an Origin check on refresh.
- Progressive login throttling (passwords and TOTP codes share the count, in a 24-hour window from the first failure): failures 1–4 are free, then 30 s per failure for 5–9, 1 min for 10–14, 2 min for 15–19, doubling every 5 failures up to 24 h. A successful sign-in or a password reset resets the count.
- Admin accounts must use TOTP and enrol at first login; admin sessions expire after 30 minutes idle.
- Turnstile on login, and rate limits on `/auth/*`.
- `AuditLog` rows for logins and for every admin action.

**application-api: admin review endpoints** (from the table above)
- Approving a translation also approves the Draft product names it introduces and confirms the recipe's course and cuisine.
- `go-live-status` returns reviewed vs total per language, approvals per week and an estimated finish date.

**frontend: guest screens** (numbers are the design's screen numbers)
- **Screen 1 — Landing.**
- **Screen 2 — My fridge:**
  - autocomplete and quick-add chips, with amounts;
  - gate hints for fewer than 3 products, 3–5, and 6+;
  - the guest fridge and client id kept in schema-versioned `localStorage`.
- **Screen 3 — Recipes & menus:**
  - 3 recipe cards showing "Uses N of your products" and the missing items;
  - 3 menu cards with total time and missing items;
  - the web-search button stays hidden until Phase 4.
- **Screen 6 — Recipe detail:**
  - the servings stepper re-queries with `?servings=`;
  - each ingredient marked "In fridge" or "Pantry";
  - a numbered method and a print stylesheet.
- **Screen 4 — the "Log in to save" modal** when a guest taps Save.
- Mobile layouts that follow the mobile boards.
- A "Coming soon" page whenever `site-status` says the site isn't launched.

**qa-test: unit tests**
- **Matching:** the 2/3/5/6-product gates, pantry staples, optional ingredients and diversity.
- **Menus:** borrowing a missing course, no repeated dishes, total minutes, and the union of missing items.
- **Scaling:** whole eggs, 50 g steps and "to taste".
- **Index search:** accents and synonyms.
- **Validators.**

### Wave 2.3 — parallel

**frontend: login, admin screens and CSP**
- **Log in** (screen 5): the Turnstile widget, the TOTP code step and an enrolment QR code.
- **`web/public/_headers`** for the pre-launch deploy: security headers and the CSP.
  - `default-src 'self'`;
  - `connect-src` limited to the API;
  - `img-src` limited to the app and `img.`;
  - `frame-ancestors 'none'`;
  - `challenges.cloudflare.com` in `script-src` and `frame-src`, which Turnstile needs. This is a deliberate exception to "scripts only from the app's own files".
- **Admin screens**, built from the UI kit:
  - **Review queue:** filters and counts; multi-select; approving the selection or everything matching the filter after a count confirmation; approving everything after a typed confirmation; undo of a batch.
  - **Recipe review:** the BG source beside the EN/FI drafts; editing; approve EN, FI or both; course and cuisine.
  - **Go-live progress:** a bar per language, the weekly pace and the estimated finish date.

**qa-test: integration tests**
- Login and refresh-token rotation, including reuse detection.
- Admin 2FA is required; lockout works.
- 401 on `/me` for guests; 403 for non-admins on `/admin`.
- Bulk approve and undo of the batch.
- 412 on a failed `If-Match`; 409 on an `expectedCount` mismatch.
- The launch switch.
- The Problem Details shape.
- The runtime database user has no DDL rights.

**qa-test: Cypress E2E**
- **Guest smoke test** in `/bg`, `/en` and `/fi`: add products → see results → open a recipe.
- Gate hints, the servings stepper, and a guest tapping Save to get the modal.
- **Admin flow:** TOTP login → approve one → bulk approve → undo → the go-live bar moves.
- Accessibility checks, and 390 px viewport runs.
- **`web/cypress/scripts/e2e-local.ps1`:**
  1. Reset `FridgeFork_E2E`.
  2. Migrate and seed it.
  3. Start the API in `Testing` and the web app with `vite preview`.
  4. Run `cypress run`.

### Wave 2.4 — CI/CD and the pre-launch environment

> **Superseded by `docs/deployment-plan.md`** (16 Dec 2026). The steps below are kept as history. What changed: there is a stage environment; production uses an Azure SQL **Basic** database instead of the free offer; production runs **min 1 / max 1** replica; the budgets are €50 / €30 / €5 instead of €1; everything runs in Sweden Central.

**Status (28 Nov 2026).**
- **Built:** `ci.yml` runs on pull requests and manual dispatch (`688e57e`). It has 17 jobs: unit + architecture with the OpenAPI drift check, importer, 5 integration shards, web, component, 4 E2E shards, the analytics and edge legs, and an API image pushed to GHCR. Every suite runs in a disposable Docker environment through `tests/env/run.ps1`, not in GHA service containers. Runs 3 and 5 on PR #9 passed 17 of 17. `web/public/_headers` holds the CSP.
- **Not built:** CodeQL, `dotnet list package --vulnerable`, `npm audit`, `.github/dependabot.yml`, `deploy.yml`, and everything under "What you set up" and the domain-data steps below. The pre-launch environment does not exist yet, so Gate 2 is still open.

**Orchestrator: `.github/workflows/ci.yml` on pull requests**
- Backend build and tests (Testcontainers on ubuntu runners).
- Web lint, `tsc` and i18n key parity.
- **Contract drift check:**
  1. `dotnet build` regenerates `openapi/v1.json`.
  2. `npm run generate:api` regenerates the client.
  3. `git diff --exit-code openapi web/src/api/generated` fails the job on any difference.
- Cypress component tests.
- Cypress E2E: a SQL Server 2025 service container, then migrations and seed, then the API and `vite preview`.
  - **GA4 consent spec gets its own job.** `cypress/e2e/analytics-consent.cy.ts` needs a build with a dummy measurement ID. Run it in a separate job with `web/cypress/scripts/e2e-local.ps1 -Analytics` (or the same steps with `VITE_GA_MEASUREMENT_ID=G-TEST000000`). The normal E2E job must **leave that spec out**: its build has no measurement ID, so the spec fails there on purpose. That default build stays analytics-free; `consent-banner.cy.ts` checks this.
- CodeQL for C# and JS/TS, `dotnet list package --vulnerable` and `npm audit`.
- `.github/dependabot.yml` covering NuGet, npm and Actions.

**Orchestrator: `.github/workflows/deploy.yml` on main**
- Build the API image and push it to GHCR.
- Run the EF migrations bundle with the migrator account. The Azure SQL firewall opens for the runner's IP for that step only.
- Update the Container App: minimum 0 and maximum 1 replica, 0.25 vCPU / 0.5 GiB, Azure login through OIDC.
- Build on Cloudflare Pages.
- Run the pre-launch Cypress smoke test: `/health`, `site-status` and the "Coming soon" page.

**What you set up** (with a guided checklist)
- **A custom domain on Cloudflare:** web at the apex, the API at `api.` and photos at `img.`. The SameSite=Strict refresh cookie only works when the web app and the API share one registrable domain.
- **Azure:** a subscription with a €1 budget alert, and an Azure SQL free-offer database set to auto-pause with collation `Latin1_General_100_CI_AI`. Plus the runtime and migrator users, and a Container Apps environment.
- **Cloudflare:** a Pages project, and DNS proxied through Cloudflare with the managed WAF rules on. Container Apps ingress is limited to Cloudflare's IP ranges.

**domain-data**
- Run `load` from this PC to put the agreed catalogue into Azure SQL.
- Run `create-admin` for each reviewer; each one enrols TOTP at first login.

**Gate 2:**
- CI is green, including the Cypress guest smoke test in all three languages and the admin review E2E.
- The pre-launch environment is live with the catalogue.
- Reviewers can log in with 2FA and approve.

From here on, the review runs alongside Phases 3 and 4.

## Roles & Pro (pulled forward from Phase 3)

**Role ladder.** SuperAdmin ⊃ Admin ⊃ Premium ⊃ Pro ⊃ User (Premium added in SnapMyFridge S1). Each level inherits everything below it, and every check is "at least level X" (`Roles.AtLeast`, `RoleLevel`). An account stores these Identity roles:
- SuperAdmin: `SuperAdmin` + `Admin`;
- Admin: `Admin`;
- Premium: the Premium roles (see `Roles.StoredRolesFor`);
- Pro: `Pro` + `User`;
- User: `User`.

**Updated 2026-12-23** to the limits of the plans and pricing round (PR #19). Limits come from the `Limits` options (`PlanLimitsOptions`); spins and SnapMyFridge photos count in a rolling 24-hour window. Guests who click a gated button are sent to the plans page with a "log in first" message.

| Capability | Guest | User (Free) | Pro | Premium | Admin | SuperAdmin |
|---|---|---|---|---|---|---|
| Fridge suggestions (first set) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| "Spin the fork!" on recipes, per 24h | – | 1 | 9 | ∞ | ∞ | ∞ |
| "Spin the fork!" on menus, per 24h | – | 1 | 9 | ∞ | ∞ | ∞ |
| Saved recipes / saved menus | – | 1 / 1 | 49 / 49 | 99 / 99 | ∞ | ∞ |
| Own menus / cookbooks | – | – | 19 / 19 | 99 / 99 | ∞ | ∞ |
| Meal planner, days ahead | – | – | 14 | 366 | ∞ | ∞ |
| Extra fridges | – | – | 1 | 3 | ∞ | ∞ |
| Print recipes | – | – | saved only | any | any | any |
| Shopping list (use, print) | – | ✓ | ✓ | ✓ | ✓ | ✓ |
| Catalogue search (`GET /recipes/search`) | – | ✓ | ✓ | ✓ | ✓ | ✓ |
| SnapMyFridge photos, per 24h | – | – | 9 | ∞ | ∞ | ∞ |
| Shop the Fork (when switched on) | – | – | ✓ | ✓ | ✓ | ✓ |
| Nutrition values (when switched on) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| ~~AI web search~~ (dropped 2026-12-13) | – | – | – | – | – | – |
| Recipe CRUD; translation, allergen, nutrition and shop-hint review | – | – | – | – | ✓ | ✓ |
| Users below Admin: create, change plan, soft-delete (`/admin/users`) | – | – | – | – | ✓ | ✓ |
| Admin accounts, restore, permanent erase | – | – | – | – | – | ✓ |

- **Downgrade, cancel or expiry:** all saved recipes and menus are hidden from My Kitchen but kept; they come back when the account is again on at least the plan it had. Users can cancel or downgrade themselves (`PUT /me/plan`), effective immediately.
- **Deleted users** are listed in Admin → Users with a "deleted" label and a status filter. Permanent erase is allowed only on a soft-deleted account.
- **Business** (per kitchen) is a plan on the organization: Premium features, no limits on spins, saves, menus, cookbooks, extra fridges or photos, and a 366-day planner.
- **Prices** (from the `Plans` options): Europe Pro €4.99 / €49.99 and Premium €8.99 / €89.99 a month / year; Bulgaria €2.99 / €29.99 and €5.99 / €59.99. All include VAT. Business is €99.99 / €999 per kitchen (Bulgaria €59.99 / €599), **excluding** VAT. Every paid plan has a 7-day trial.

**Companies and CompanyAdmin (added 2026-11-19).** An `Organization` has a name, which may repeat, and a legal registry ID (EIK, VAT or Y-tunnus), which is unique after normalization. A user belongs to at most one organization through `ApplicationUser.OrganizationId`.

**Shown as "Owner" since 2027-01-01** (bg „Собственик“, fi "Omistaja") in the web app, e-mails and API messages. The role name `CompanyAdmin`, routes, JSON fields and audit actions stay.

`CompanyAdmin` is an Identity role **outside the ladder**. It is never in `RoleLevel`, `LevelOfRole` or `StoredRolesFor`, so it never satisfies a `>= Admin` check. A CompanyAdmin (CA) stores the Premium roles plus `CompanyAdmin`, has no plan expiry, and has normal user security: no forced 2FA and no admin idle timeout.

| Who | Can do |
|---|---|
| SuperAdmin (`/admin/organizations`) | Create, edit, deactivate and delete (only when empty) an organization; create and revoke its CAs, make an existing member a CA (also a former one), and set each CA's user limit. Only SuperAdmin manages CA accounts. |
| CompanyAdmin (`/company/*`, policy `companyadmin`) | Every action is scoped to its own organization; the org is re-read from the database on each request. Create members, up to its user limit, and set their plan (User, Pro or Premium, no expiry). Soft-delete members. View and edit members' fridge items. View members' menus and meal plans (read-only). Build a member's shopping list from chosen menus against one chosen fridge. Approve, reject or decline **private** recipe requests of members, its own included. |
| Admin and SuperAdmin | Keep their global powers over company members and their private submissions. |
| Company member | Can't change their own plan (403 `plan-managed-by-company`). Sees colleagues' approved private recipes (`/me/company-recipes`, recipe page). |

Capabilities: `canManageCompanyUsers`, `canModerateCompanyRecipes`, `canManageOrganizations`. `GET /me` has `company`.

Migration: `20261119104807_CompanyAdmin_Organizations`.

Every CompanyAdmin write is audited (`company.*`, plus `user-recipes.*` with `scope: company`).

**Company user limit (added 2026-11-28).** Each CA has its own limit (`ApplicationUser.CompanyUserLimit`, 0–10,000) on how many users it may create.
- **Who sets it:** the SuperAdmin, at CA creation, where `userLimit` is required on `POST /admin/organizations/{id}/company-admins`. Only the SuperAdmin changes it later, with `PUT /admin/organizations/{id}/company-admins/{userId}/user-limit`.
- **What counts:** the **live** accounts the CA created (`ApplicationUser.CreatedBy` = CA, `DeletedAt` null). Soft-deleting a member frees a seat.
- **Lowering or exceeding:** a value below the used count is allowed and only blocks new creations; a SuperAdmin restore can also push a CA over its limit.
- **Missing limit:** a null limit counts as 0 (fail closed).
- **Enforcement:** the check runs atomically with the insert (UPDLOCK on the CA row). At the limit, `POST /company/users` answers 409 `company-user-limit-reached` with `limit` and `used`.
- **Reads:** `CompanyAdminDto` and `GET /company` return `userLimit` / `usersCreated`; `GET /company` also returns `canCreateUsers`.
- **Audit:** limit changes are audited as `company-admins.user-limit-changed`.
- **Migration:** `20261128150346_CompanyAdmin_UserLimit` backfills `CreatedBy` from the audit log and gives existing CAs a limit equal to their current live count.

**Changing the Owner (added 2027-01-01).** `PUT /admin/organizations/{id}/company-admins/{userId}` with `{ userLimit, replaceUserId? }` makes a live member an Owner; with `replaceUserId` that Owner loses the role in the same transaction. A company may have several Owners.
- **New Owner:** Premium without expiry, the user limit from the request, and nobody's user (`CreatedBy` = the SuperAdmin).
- **Former Owner:** an ordinary member with the plan they had; SuperAdmin can then give them Free, Pro or Premium. Their users and their own seat go to the new Owner, else to the longest-serving one.
- **Business subscription:** all rows of the organization move to a live Owner when their holder is not one any more, and the Stripe customer gets the new Owner's e-mail. Every Business webhook repairs this too. Open checkout links work for a live Owner.
- **Last Owner:** revoking, deleting or erasing the last live Owner while a Business subscription runs answers 409 `last-owner-with-subscription`.
- **Lock order:** the webhooks' customer lock → the organization row → account rows by ascending id → the rest.
- **Audit:** `company-admins.assign`; `company-admins.revoke` names the successor.

Legal documents: version `2027-01-02` (Privacy: sign-in cookies, and the AI service named by category). The Terms last changed in `2026-12-13` (plans and prices). The operator is Shterev TD (Business ID 2757634-1, Finland), the terms are under Finnish law, and both documents have a company-accounts section.

- **SuperAdmin** is created only with the importer, never through the API: `create-admin --role SuperAdmin [--rename-from <oldEmail>]`, with the password read from stdin. SuperAdmin creates Admin, Pro and User accounts and changes roles. A role change revokes the target's refresh tokens and writes an `AuditLog` row.
- **Pro** is chosen at sign-up and stored as `RequestedPlan`; it is bought through Stripe checkout. An Admin can still change a plan by hand. `ApplicationUser.ProExpiresAt`: null means no expiry. The `Pro` role claim is put in the token only while it has not expired.
- **Iteration ("rounds").** `SuggestionsRequest.RecipeRound` and `MenuRound` (0–20). Round *k* excludes every recipe shown in earlier rounds; it is deterministic and in memory. The response says `HasMoreRecipes` / `HasMoreMenus`. "Spin the fork!" sends round+1, and "Rewind" sends round−1, which comes from the query cache.
- ~~**Follow-up:** Stripe Checkout and its webhook~~: done in PR #13, with prices and trials updated in PR #19.

**Test backlog.** *Status 28 Nov 2026:* most of it is now covered: `CapabilitiesMatrixTests`, `PremiumRoleTests`, `RolesCompanyAdminTests`, `SpinApiTests` / `SpinRulesTests` (rounds), `SavedLimitsApiTests`, `SearchCatalogueTests`, `UserManagementTests`, `PasswordRecoveryTests`, `MimeMessageWriterTests`, `OpenApiContractTests` plus the CI drift check. Still without tests: the `20261101_AddRoleHierarchy` migration and `EnsureRolesAsync` idempotence, and the importer `create-admin` verb (`--role`, `--rename-from`). The save caps below are the old numbers; the current ones are in the capability table above.
- **Roles (unit tests):**
  - `LevelOf`: empty, unknown, mixed-case and multi-role input.
  - `AtLeast`: boundaries.
  - `StoredRolesFor`: every level, including None.
  - Round trip: `LevelOf(StoredRolesFor(x)) == x`.
  - `Capabilities.For` for every level: Admin has every Pro capability, and SuperAdmin has everything.
  - `UserAccess.Level` / `IsAtLeast`.
- **Migration `20261101_AddRoleHierarchy`:**
  - Applies on a clean database and on one that already has User/Admin.
  - Inserting the roles again creates no duplicates.
  - Down removes the column, the roles and their assignments.
  - `EnsureRolesAsync` is idempotent.
- **`create-admin`:**
  - `--role SuperAdmin` grants SuperAdmin and Admin; the default grants Admin; an invalid role exits 1.
  - `--rename-from` keeps the password hash, TOTP key, 2FA flag and id.
  - `--rename-from` fails on an email taken by another account, and when the old account is missing.
- **Policies and tokens:**
  - `pro` passes for Pro, Admin and SuperAdmin.
  - `superadmin` rejects Admin and a SuperAdmin without mfa.
  - `admin` behaves as before.
  - An expired Pro loses the `Pro` claim and gets `canSpinRecipes = false` in `/me`.
  - `/me` returns `roleLevel`, `proExpiresAt` and `capabilities`.
- **Rounds:**
  - Round 0 is identical to before.
  - Round k contains no recipe from earlier rounds, with recipes and menus tracked separately.
  - Results are deterministic.
  - `hasMore*` is true exactly when round k+1 is non-empty.
  - 3–5 products give no menus and `hasMoreMenus = false`.
  - The validator enforces 0–20.
  - `menuRound > 0`: a guest gets 401.
  - `recipeRound > 0`: guest 401, User 403, Pro/Admin/SuperAdmin 200, expired Pro 403.
- **Saves:**
  - The 11th save for a User returns 409 `saved-limit-reached`; re-PUT at the cap returns 204; Pro has no cap.
  - The cap is atomic under concurrent saves.
  - An unlisted recipe returns 404.
  - DELETE is idempotent.
  - Menu PUT returns 403 for a User, 400 for a mismatched `menuId` or duplicate ids, and 404 for an unlisted course.
  - A downgraded user can DELETE a menu.
  - Dashboard `unavailableRecipeIds` and `isComplete`.
  - IDOR across users.
- **Catalogue search:**
  - Guest 401, User 403.
  - Rule 7 visibility.
  - Matching is accent- and case-insensitive over titles and ingredients.
  - Filters, paging, and title matches first.
  - Unknown course or diet returns 400.
- **User management:**
  - Admin and SuperAdmin-without-mfa get 403.
  - Create User/Pro/Admin works; the `superAdmin` role returns 400; `email-taken` returns 409; a weak password returns 400.
  - `proExpiresAt` with a non-Pro role or in the past returns 400.
  - Changing your own role or a SuperAdmin target returns 403.
  - A role change revokes refresh tokens, and the old access token gets 401 at once.
  - Audit rows contain no email or password.
- **Contract:** no drift between the API, `openapi/v1.json` and `web/src/api/generated`.
- **Forgot password** (`POST /auth/password/forgot`):
  - Unknown and known emails get the same 202.
  - No email for an unknown or disabled account; a failed-login lockout still gets one.
  - At most 1 email per account per 2 minutes.
  - The 6th request in 15 minutes from one IP gets 429 with `Retry-After`.
  - Language order: `?lang`, then `Accept-Language`, then `PreferredLanguage`, then `bg`.
  - A throwing `IEmailSender` still gives 202.
  - No address or token in the logs.
- **Reset password** (`POST /auth/password/reset`):
  - Success gives 204 and the old password fails at login.
  - Invalid tokens give `invalid-token`: reused, expired after 1 hour (fake `TimeProvider`), malformed, or for the wrong user.
  - A weak password gives 400 on `newPassword`, and the link still works afterwards.
  - Lockout is cleared and all sessions are revoked.
  - The audit row contains no secrets.
  - 2FA is still required for admins.
- **Email and startup:**
  - `MimeMessageWriter`: CRLF line endings, base64 line length, RFC 2047 subjects, header injection rejected, multipart output.
  - The pickup sender creates its folder.
  - Startup fails on an invalid `App:PublicWebBaseUrl`.
- **Frontend:** the forgot and reset pages (neutral message, invalid link, password rules, token removed from the URL), reachable before launch.

**Deployment notes (forgot password)**
- Set `App__PublicWebBaseUrl`.
- Persist ASP.NET Core Data Protection keys. Without that, reset links and 2FA challenge tokens stop working after a container restart.
- The production email provider (Phase 3) should send from a background queue, so response time can't reveal whether an account exists.
- Backlog: the breached-password `IPasswordValidator` from the security rules does not exist yet (still true on 28 Nov 2026).

## Phase 3 — Accounts · gate: account flows pass Cypress E2E and integration tests

**Agents:** application-api, domain-data, frontend, qa-test, plus ai-integration for translating user recipes.

**Status (28 Nov 2026).** Most of the phase is built and covered by integration tests and E2E specs (`signup`, `guest-merge`, `account*`, `user-recipes`, `user-recipe-visibility`, `admin-review`, `privacy-notice`, `account-delete`). How it differs from the plan below:
- **Product lists were dropped** (migration `20261118094101_DropProductLists`). The shopping list and extra fridges cover that need.
- **Settings** are `PUT /me/preferences` and `GET`/`PUT /me/profile`, not `PATCH /me/settings`.
- **User recipes are translated on submit**, not on publish (`IUserRecipeTranslator`; `Machine` status). Moderation runs through `/admin/submissions` (approve, reject with a note, decline visibility, retry translation). Recipes can be private, company-shared or public (`visibility-request`).
- **Approved recipes can't be edited by their author** (409 `recipe-not-editable`); only Pending or Rejected ones can. The `RecipeRevision` table exists but nothing uses it.
- **Transactional email** is chosen: SMTP through MailKit, with Purelymail in production; the pickup folder stays for development and CI.
- **Image processing** uses SkiaSharp (MIT), not ImageSharp (see `Directory.Packages.props`).

**Not built yet:** recipe reports (`POST /recipes/{id}/report`, `GET /admin/reports`, the Report button); public-recipe revisions; the user-recipe photo upload (`POST /me/recipes/{id}/photo`; admins can already set photos); the breached-password check; Turnstile on recipe submit; the glossary-feedback re-draft run. Gate 3's "deployed to pre-launch" waits on Wave 2.4.

**domain-data**
- **Persistence ports:** fridge, product lists (with a `ProductListItem` table), saves, user recipes, revisions, reports, the moderation queue, and GDPR delete/anonymise and export.
- Schema requests become additive migrations.

**application-api: accounts**
- **Registration:**
  - passwords of at least 10 characters;
  - a breached-password k-anonymity check behind a port;
  - email confirmation before a user can add recipes.
- **Turnstile** on sign-up, password reset and recipe submit.
- **Password reset:** forgot/reset through Identity's tokens.
- **Email:** `IEmailSender`, which writes to a pickup folder in development and CI. The production provider is chosen at the Phase 3 checkpoint.
- **`/me` endpoints:** the ones in the table, with an ownership check in every handler.
  - **Saved menus:** `menuId` is a deterministic key built from the three recipe ids that `/suggestions` already returns, so saving a menu is an idempotent PUT.
  - **Fridge:** on login, the guest fridge merges into `/me/fridge` as a union by product.
- `AuditLog` rows for password and role changes.

**application-api: user recipes**
- **Limits:** 10 a day, title 120 characters, description 500, step 1,000, 40 ingredients, 30 steps.
- **Photo upload:**
  - at most 5 MB;
  - JPEG, PNG or WebP, checked by file signature;
  - re-encoded with ImageSharp, which strips metadata;
  - stored under a random key: R2 through its S3 API in production, the file system in development.
- **Private recipes** appear in the author's own suggestions. Their index entries are tagged by author and filtered per caller.
- **Edits to public recipes** wait as a `RecipeRevision` until approved.
- **Moderation:**
  - publish one at a time, in a batch, or all at once;
  - reject with a note to the author;
  - reports;
  - publishing calls `ITranslationService` for `Machine` translations, and the recipe goes live in all three languages.

**ai-integration**
- A single-recipe `Machine` translation path for publishing.
- Glossary fixes from reviewer feedback, then an importer re-draft run for recipes still in Draft. Reviewed translations are never touched.

**frontend: account screens**
- **Sign up** (screen 5), plus the password-reset and email-confirmation pages.
- **The "Log in to save" modal** (screen 4), which replays the pending save after login.
- **Recipe detail when signed in** (screen 6): Save, Report and "by <name>".

**frontend: dashboard and forms**
- **Dashboard** (screen 7): saved recipes, saved menus, product lists, My recipes, and settings. Settings cover a remembered language, data export and account deletion.
- **Add/edit recipe form:** product autocomplete, "Suggest a product", a steps editor and a photo.
- **After login:** upload the guest fridge and offer to save it as a list.

**frontend: admin and other pages**
- **Admin:** the moderation queue, reports, and photo upload on the review page.
- **Privacy notice**, listing OpenRouter (and the model providers it routes to) and Cloudflare as processors.

**qa-test: integration tests**
- Register, confirm the email, log in; the breached-password check through its fake.
- **IDOR:** using another user's recipe, list or save id returns 404.
- The guest fridge upload on login.
- The daily recipe limit and the text caps.
- **Photo validation:** a spoofed signature returns 415, over 5 MB returns 413, and EXIF data is stripped.
- Publishing produces `Machine` translations through the fake.
- Revisions, reports, and GDPR delete and export.

**qa-test: Cypress E2E**
- Sign up → confirm through a pickup-folder task → save a recipe → see it on the dashboard.
- The modal replaying a pending save.
- Saving and reusing a product list; the guest-fridge merge.
- User recipe → submit → admin publishes → it shows in EN and FI with "Automatically translated".
- The remembered language; reporting a recipe.

**Gate 3:** CI is green, and the build is deployed to the pre-launch environment.

## Phase 4 — AI web engine and launch · launch gate: 100% of EN + FI reviewed

> **2026-12-13: the AI web engine is dropped from the product** (user decision, `docs/plans-pricing-update-plan.md` §6). The web-engine items below are historical; only the launch items (mobile audit, security scan, caps, launch gate) remain. Plan prices, limits, trials and the Business plan now follow `docs/plans-pricing-update-plan.md`.

**Agents:** ai-integration, application-api, frontend, qa-test.

**Status (23 Dec 2026): not started.** The launch steps now live in `docs/deployment-plan.md` (Phases B–D, Tracks 1–3). The web engine's leftovers (`WebSearchLogs`, the capability and the copy) were removed in PR #19. The 390 px mobile audit was largely done in the Kitchen redesign (`redesign-mobile-layout`, `guest-a11y-mobile` specs). The launch-gate data is ready locally (EN and FI 100% `Reviewed`) but must be loaded into production first. The production smoke spec does not exist yet.

**ai-integration: the web engine**
- `AiRecipeEngine` implements `ISuggestionEngine`; its handler follows `ai-integration.md`.
- **Reuse:** a `WebSearchLog` answer under 30 days old for the same product-set hash and language means no AI call.
- **Who can use it:** Pro and above only (see Roles & Pro).
- **Limits:** a daily limit per Pro user, to be set in Phase 4, and a monthly cap below 5,000, both in config.
- **The call:** `google/gemma-4-31b-it` through OpenRouter with the web search plugin (`Ai:OpenRouter:WebSearchModel`), at most 3 recipes, and a strict JSON schema; one retry on `openai/gpt-6-luna-pro` if it fails.
- **Diets:** the selected diets (`SuggestionQuery.Diets`) go into the prompt and into the `WebSearchLog` reuse key.
- **Validation:** unknown ingredients become PendingReview products.
- **Storage:** results are stored with `Origin = Web`, machine-translated, published, and added to the index.

**application-api**
- `POST /suggestions/web` behind the `pro` policy, with a rate-limit policy per user.
- A 429 with `Retry-After` when a limit is hit.
- The real AI provider in production config only.

**frontend: web search**
- "Search the web for more" appears when the API sets `offerWebSearch` and the user is Pro or above (everyone else sees the Pro upsell), with a loading state and a friendly message on 429.
- Web recipe cards carry the "Found on the web" and "Automatically translated" tags, and an https source link with `rel="noopener noreferrer nofollow ugc"`.
- A mobile audit of every screen at 390 px.

**qa-test**
- **Validator cases:** missing fields, an http link, over-length fields, ingredients that can't be mapped.
- **Cache reuse:** an answer 29 days old is reused; one 31 days old triggers a new call.
- **Limit boundaries:** the 5th guest search passes and the 6th fails; the same at 20/21 for users; the monthly cap.
- Prompt-injection fixtures through the fake.
- Cypress E2E for web search and the 429 message.
- The production smoke spec.

**Hardening** (orchestrator and you)
- An OWASP ZAP baseline scan against the pre-launch site.
- A Mozilla Observatory check.
- A walk through the ASVS level 1 checklist.
- An OpenRouter spend alert.

**Launch**
1. The deploy pipeline calls `GET /admin/go-live-status` with the ops key.
2. Once EN and FI both reach 100%, it sets `Launch:Public=true` and deploys.
3. It runs the Cypress production smoke test: a guest adds products → gets recipes → opens one.

## Risks and checkpoints

- **Catalogue size:** decided at the Phase 1 checkpoint as ~2,000 curated recipes; as built it is ~27,000 (see Wave 1.3 status). Check memory use and start-up time of `CatalogueIndex` on the 0.5 GiB Container App before the pre-launch deploy. Adding more means another `select` → `translate` → `load` (or `import-csv`) run and its own review.
- **Source content rights:** the backup is a 2020 scrape of recepti.gotvach.bg. Its terms ([gotvach.bg/agb](https://gotvach.bg/agb), checked 26 Oct 2026) allow use of materials with the source named by a direct link (§2(4)), so the text is loaded as it is and every recipe page links to its original. Open points for the launch rights sign-off: §2(1) also speaks of use "for personal information", the "GOTVACH" name is a registered trademark (§2(3)), photos need explicit consent (§2(2), none are imported), and the terms can change. Written confirmation from Град.бг ООД would close these. This is not legal advice.
- **The reviewed catalogue exists only in the dev database:** a rebuild from the import files puts every translation back in Draft and misses corrections made with direct SQL or in the admin pages. The reviewed catalogue must be copied, not re-imported, to stage and production (`docs/deployment-plan.md` §5.1, T1.7).
- **App-store accounts:** the first version of the apps is published by the user as a private person, not as a company (`docs/deployment-plan.md` §9.1).
- ~~**OpenRouter web search with structured output**~~ (the web engine was dropped on 13 Dec 2026; only the fallback-model note still matters):
  - Verify that `google/gemma-4-31b-it` (and the `openai/gpt-6-luna-pro` fallback) accepts a JSON response schema together with the web plugin. If it doesn't, use two calls: a web-search call, then a conversion into the schema.
  - Accept a recipe's `sourceUrl` only if it matches one of the plugin's returned citations.
  - OpenRouter lists `gpt-6-luna-pro` only with EU in-region (Azure) pricing behind a Business/Enterprise plan. If our key can't use it, failed tasks have no fallback and simply fail.
- **OpenAPI 3.1:** .NET 10 emits OpenAPI 3.1 by default. If Orval generates the client wrongly, emit 3.0 instead.
- ~~**ImageSharp licence**~~: resolved by switching to SkiaSharp (MIT).
- **Docker:** integration tests use Testcontainers, and `tests/env/run.ps1` runs every suite in Docker. Without Docker, `FRIDGEFORK_TESTS_SQLSERVER` and `e2e-local.ps1` use the native instance.
- ~~**Phase 3 checkpoint:** choose the transactional email provider~~: SMTP via Purelymail.

## Verification

**Phase 1**
- Restore the source: `powershell -File db/restore-source.ps1`.
- Check it: `sqlcmd -S . -E -C -Q "SELECT name FROM MoiteRecepti.sys.tables"`.
- Run `dotnet ef database update …` (full command in the AGENTS.md Commands table).
- Run the importer verbs `inventory`, `map`, `classify`, `translate` and `load`. Run `load` twice and compare the row counts.
- `dotnet build FridgeFork.sln` and `dotnet test FridgeFork.sln`.
- `npm --prefix web run lint` and `npm --prefix web exec tsc -- --noEmit`.
- `npm --prefix web run cy:run:component`.

**Phase 2**
- Start the API and the web app, walk the guest flow at `http://localhost:5173/bg`, and look over `/scalar`.
- Run `web/cypress/scripts/e2e-local.ps1`; confirm CI is green on a PR.
- On the pre-launch URL: log in as admin with TOTP, approve a translation, and watch the go-live status move. An anonymous visitor gets "Coming soon", and the guest endpoints return the `prelaunch` Problem Details.

**Phase 3**
- The E2E and integration suites.
- A manual sign-up using the email pickup folder.

**Phase 4**
- E2E with the fake AI.
- The ZAP report.
- The production smoke test after launch.
