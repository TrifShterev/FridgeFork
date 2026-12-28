# AI Model Management (SuperAdmin) — plan

## Context

Today every AI model is a C# default in `src/FridgeFork.Infrastructure/Ai/AiOptions.cs` (`OpenRouterOptions.ModelFor/FallbackFor`), optionally overridden by user-secrets or environment variables. Changing a model needs a redeploy. Nobody can see which model serves which feature. Token and cost data is logged as text only; `FridgeScan` is the one exception, which stores cost per scan. The goal is a database-backed, SuperAdmin-managed router. It must keep **today's effective assignments byte-for-byte** and show them in a new **SuperAdmin → AI Management** area. From there SuperAdmin can discover and add OpenRouter models, test them, assign them, and monitor usage and cost, all without a redeploy.

Good news from the audit: centralisation largely exists. Only `OpenRouterClient` and `OpenRouterBatchClient` call OpenRouter, and every feature goes through `IStructuredAiClient` / `IAiBatchClient` with an `AiTask`. The router therefore replaces the *configuration source*, not the call path.

### Decisions (owner, 2026-12-06)
- **No new AI "recipe validation".** Validation stays deterministic: FluentValidation, `AiInputRules`, and the schema and `*OutputValidator` checks on every AI answer.
- **The API key stays in user-secrets / env / Container Apps secrets.** The UI shows only "configured yes/no" and can test the key.
- **Bulk jobs stay in the importer CLI.** They read the central config and record usage and cost into the shared table.
- **A model must pass a test before it is assigned.** The test must be for that feature and within the last 7 days. Today's assignments are kept and marked *existing, not re-tested*.

### Audit: what exists (all preserved)

| Feature key (new) | AiTask / path | Mode | Primary → fallback today | Special settings today |
|---|---|---|---|---|
| `translate-recipes` | TranslateRecipes (importer `translate --instant`, CSV) | Sync | `InstantModel` gemma-4-31b-it → `FallbackModel` gpt-6-luna-pro | global 3 min attempt / 10 min total, 4 retries |
| `translate-products` | TranslateProducts | Sync | same | same |
| `translate-user-recipe` | TranslateUserRecipe (POST/PUT `/me/recipes`, retries) | Sync, user-facing | same | `UserRecipe` 45 s / 100 s budget |
| `classify-recipes`, `classify-products`, `classify-product-diets`, `classify-recipe-diets` | Classify* (importer `classify`, `classify-diets`) | Sync | `ClassificationModel` gemma → luna-pro | global |
| `pick-recipe-photo` | PickRecipePhoto (`RecipeImageBackfillWorker`) | Sync | Classification → Fallback | 4,096 output tokens |
| `structure-recipes` | StructureRecipes (`import-csv`) | Sync | Classification → Fallback | global |
| `draft-shop-hints` | DraftShopHints, sync path | Sync | Classification → Fallback | global |
| `detect-fridge-products` | DetectFridgeProducts (SnapMyFridge) | Sync, user-facing, image | `VisionModel` gemini-3.5-flash-lite → `VisionFallbackModel` gemma | `Vision` 20 s / 45 s, 1 transient retry, temperature 0, reasoning off for `qwen/`, `openai/gpt-6`, `data_collection: deny`, `VisionImageFirst` |
| `bulk-translate` | `IBatchTranslationService` (importer `translate`) | Batch | `BulkModel` gpt-6-luna-pro:batch → `BulkFallbackModel` gemma | `BulkMaxOutputTokens` 16,384 |
| `bulk-shop-hints` | `IShopHintDrafter` (importer `draft-shop-hints`) | Batch | same | same |
| `web-recipe-search` | not built (Phase 4); `WebSearchModel` gemma | Sync | reserved, **disabled**, shown as "not built" | — |

Per-model flags today: temperature is left out for `openai/gpt-6*` and `google/gemini-3.5*`. Global settings: 20 requests/min, 2,000 requests/day (in memory), temperature 0.2, `MaxOutputTokens` 32,768, `StructuredOutputs` true. Prompts, schemas and validators stay in code; nothing about them changes.

## Architecture

**The source of truth moves to the database, which is seeded from the effective config.** New tables are added; no existing data changes.
- **First seeding.** On the first time the **API** reads the AI config and finds the tables empty, `AiConfigSeeder` writes rows from the *effective* `OpenRouterOptions`. The effective options are defaults plus whatever user-secrets or env overrides that environment has. The seeder writes an audit row `ai.config.seeded` with actor `system`. That way production keeps exactly what it runs today, overrides included.
- **No overwrites after that.** Once rows exist, config never overwrites them. The API logs a warning when `Ai:OpenRouter:*Model` settings differ from the managed config. AGENTS.md is updated: those settings are now seed values only.
- **The importer never seeds.** On an empty database it uses its options in memory and prints a warning. This stops importer-only user-secrets from deciding production's seed.
- **Start-up makes no database calls**, so the OpenAPI build stays safe. Loading is lazy.

**The router** (`IAiRouteProvider`, ai-integration, `Application/Translation/Ai/Routing/`):
- It holds an in-memory snapshot: per feature an `AiRoute`, plus per-model flags and the global settings. There is no database query per AI call.
- Each instance reloads the snapshot after its own save, and every 30 s it checks a single `AiSettings.ConfigVersion` value, so multiple replicas pick up changes.
- If the database is down, it keeps the last good snapshot; with no snapshot at all it falls back to the options.
- `AiRoute` holds:
  - feature key, mode (Sync/Batch), enabled, primary and fallback slugs;
  - attempt and total timeout, max retries;
  - temperature (null = global), max output tokens, structured outputs;
  - vision only: image first, data-collection deny.
- Per model it keeps `SendsTemperature` and `DisableReasoning` flags. These are seeded from today's prefix lists, so each request is decided by the model actually used, exactly as today.

**Clients:**
- `OpenRouterClient`, `OpenRouterBatchClient` and `FakeGeminiClient` resolve the model through the router instead of `ModelFor/FallbackFor`. Those two methods stay only as the seed source.
- Per-feature timeouts and retries go through `HttpRequestMessage.Options`, which the existing Polly pipeline reads via `TimeoutGenerator` and an attempt-aware `ShouldHandle`. The named clients stay.
- A disabled feature or the global kill switch throws `AiFeatureUnavailableException`, a non-fallback `AiClientException`. Existing handlers already turn that into "saved untranslated" for user recipes and 503 for scans; application-api verifies both.
- `IAiBatchClient` takes the feature key, so `bulk-translate` and `bulk-shop-hints` can differ.
- Fix: batch cost currently gets dropped in `ParseBatch`; it is now carried through.
- The Gemini legacy provider is untouched. `Ai:Provider` (Fake/OpenRouter/Gemini) stays a config setting, and the UI shows it as a banner.

**Usage tracking:**
- Every attempt is recorded through an `IAiUsageRecorder` port. That includes primary, fallback, test runs and batch completions, from both the API and the importer.
- Each row goes into `AiCallLogs`: time, feature, mode, tier (Primary/Fallback/Test), requested slug, served model, outcome (Success / HttpError / Timeout / SchemaInvalid / Truncated / Budget / Disabled), HTTP status, prompt/completion/reasoning/cached tokens, cost USD, latency, batch id, source (Api/Importer).
- The rows hold **no user id and no content**, so they are not personal data. Retention is 400 days.
- Recording is best-effort: a failure is logged and never breaks the AI call.
- When OpenRouter returns no `usage.cost`, the cost is estimated from the stored pricing and flagged `CostEstimated`.

**Discovery, compatibility and tests:**
- `IAiModelDiscovery` (`Infrastructure/Ai`) reads `GET {BaseUrl}models` and caches the list for 1 h. It reports id, name, context length, input modalities, supported parameters, pricing, and whether a `:batch` id exists.
- `AiCompatibilityChecker` is a pure function. It is enforced on every assignment and also offered as a dry-run:
  - A sync route has no `:batch` slug; this is the rule that batch-only models never run real-time work.
  - A batch route's primary is a listed `:batch` id, and its fallback is a sync model.
  - `detect-fridge-products` needs `image` input.
  - With structured outputs on, the model must support `structured_outputs`/`response_format`.
  - The model's context length must meet the feature's minimum.
  - The model must be enabled, and primary ≠ fallback.
  - `web-recipe-search` cannot be enabled.
- For newly added models, the `SendsTemperature` and `DisableReasoning` flags are derived from `supported_parameters`. Seeded models keep their existing flags.
- `IAiModelTester` runs a fixed **canary** per feature through the real request builder, parser and validators. It uses the given model only, with no fallback, and records usage as tier Test.
  - Canaries are small fixtures embedded in Application: a short BG recipe, a product list, and a synthetic fridge image (CC0 or generated, no user photos).
  - The translation canary also reports an **ingredient accuracy** score against known EN/FI product names, as advisory information.
  - Results go into `AiModelTestRuns`.
- **Assignment rule:** compatible **and** a passing test run for that (model, feature) in the last 7 days. Seeded assignments are marked `Existing` until they are changed.

**Model lifecycle:**
- Add: only slugs present in the provider list. The capability and pricing snapshot is stored, and a Refresh action updates it.
- Disable and Remove are refused with 409 `ai-model-in-use` while the model is assigned anywhere.
- Usage logs keep the slug as a string, so removing a model loses no history.

## Waves (branch `feature/ai-model-management` from `origin/main`; agents run in the main checkout, one .NET agent at a time, no commits by agents)

### W1 — domain-data
- **Entities** in `src/FridgeFork.Domain/Ai/`:
  - `AiModel`: provider, slug (unique, binary collation), name, enabled, source Seeded/Added, capabilities JSON, pricing, `SendsTemperature`, `DisableReasoning`, `RefreshedAt`;
  - `AiFeatureRoute`: feature key unique, mode, enabled, primary and fallback FKs, parameters, `Existing` flag, RowVersion;
  - `AiSettings`: single row with kill switch, RPM, daily cap, retry defaults, temperature, token caps, structured outputs, ConfigVersion;
  - `AiCallLog`;
  - `AiModelTestRun`;
  - `AiFeatureKeys` constants.
- **Migration:** `yyyyMMddHHmmss_20261206_Ai_ModelManagement`, with configs in `Persistence/Configurations/AiConfigurations.cs`, following `RetailerConfigurations.cs`.
- **Indexes:** `AiCallLogs(CreatedAt)`, `(FeatureKey, CreatedAt)`.
- **Stores** implementing ai-integration's ports:
  - `IAiConfigStore` (load snapshot, seed-if-empty in a transaction with the audit row, update route/model/settings with concurrency and the audit row in the same transaction);
  - `IAiUsageRecorder`, `IAiUsageReader` (aggregates by day/feature/model, p50/p95 latency, error breakdown);
  - `IAiModelTestStore`.
- Make sure the importer host registers persistence before `AddAi`.
- Apply the migration to `FridgeFork_E2E`.

### W2 — ai-integration
- Ports and router under `Application/Translation/Ai/Routing/`: `AiFeatureCatalog` (feature ↔ AiTask, mode, image need, minimum context, canary), `AiRoute`, `AiConfigSeeder`, `AiCompatibilityChecker`, `IAiModelTester` + canaries + ingredient scorer.
- Wire the router into `OpenRouterClient`, `OpenRouterBatchClient`, `OpenRouterRequestBuilder` (temperature and reasoning flags from the model row), `AiCallBudget` (timeouts from the route), and the fakes.
- Wire per-request resilience in `AiServiceCollectionExtensions.cs`, the `AiFeatureUnavailableException`, the batch cost fix, and usage recording.
- Add `OpenRouterModelCatalog` (discovery). Its fake returns a fixed list that includes today's 4 models plus a `:batch` and an image model.
- Keep `AiOptionsValidator`.

### W3 — application-api
- **Handlers:** `Application/Admin/Ai/*` (DTOs, validators, handlers). Each starts with `caller.RequireSuperAdmin()` and writes audit rows with before/after JSON (≤ 4,000 chars). New `AuditActions`: `ai.settings.update`, `ai.feature.update`, `ai.model.add`, `ai.model.update`, `ai.model.remove`, `ai.model.test`.
- **Endpoints:** `Api/Endpoints/AdminAiEndpoints.cs`, group `/admin/ai` with `RequireAuthorization(AuthPolicies.SuperAdmin)` and `NoStore`.

| Endpoint | Purpose |
|---|---|
| `GET /admin/ai/overview` | provider, key configured, kill switch, month-to-date cost/calls |
| `PUT /admin/ai/settings` | global settings |
| `GET /admin/ai/features`, `GET /admin/ai/features/{key}` | list and detail |
| `PUT /admin/ai/features/{key}` | update a route (rowVersion) |
| `POST /admin/ai/features/{key}/check` | compatibility dry-run |
| `GET /admin/ai/models`, `POST /admin/ai/models` {slug} | registry list, add a model |
| `PATCH /admin/ai/models/{id}`, `DELETE /admin/ai/models/{id}`, `POST /admin/ai/models/{id}/refresh` | update, remove, refresh snapshot |
| `GET /admin/ai/catalogue?search=&input=image&batch=` | the provider's model list |
| `POST /admin/ai/models/{id}/tests` {featureKey}, `GET .../tests` | run a test (rate-limited 20/hour), list results |
| `GET /admin/ai/usage?from&to&feature&model&groupBy=day\|feature\|model`, `GET /admin/ai/usage/errors` | usage and errors |

- **Elsewhere:**
  - `Capabilities.CanManageAi` (SuperAdmin), exposed on `GET /me`;
  - log retention (since 2026-12-24 the daily job `POST /ops/jobs/ai-log-retention`, not a worker);
  - the start-up drift warning;
  - verify that `AiFeatureUnavailableException` is handled in user-recipe and scan handlers;
  - rebuild → `openapi/v1.json`.

### W4 — frontend (`web/src/features/admin/ai/`)
- **Placement:** route `admin/ai` (+ `paths.adminAi*`), and a nav link shown only when `capabilities.canManageAi`. The page also guards itself.
- **Tabs:**
  - **Features:** cards with primary/fallback, mode, enabled, "Existing" badge, last-24 h success and fallback rate. The edit form has model pickers that run the compatibility check, timeouts, retries and parameters; the Save button stays disabled until the check and the test requirement pass, with a "Run test" shortcut.
  - **Models:** the registry with capabilities and pricing per 1M tokens, enable/disable/remove, test history. "Add from OpenRouter" opens a searchable dialog with filters for image input and batch.
  - **Usage:** a date range plus feature and model filters, with month-to-date and range totals for calls, tokens, cost, error rate and p95. It shows a cost-per-day chart (the existing chart approach in `web/`, or CSS bars, with no new dependency without asking), tables by feature and by model, and an error breakdown.
  - **Settings:** kill switch, RPM, daily cap, retries, temperature, token caps, provider and key status (read-only).
  - **History:** the audit log filtered to `ai.*`.
- **Conventions:** Orval regenerate; i18n bg/en/fi; `data-cy="admin-ai-*"`; follow `retailers/` and `organizations/` page patterns and the Kitchen design system.

### W5 — qa-test (Sonnet, alone, touched tests only)
- **Unit:**
  - **Parity:** for default options **and** overridden options, seeder + router give the same primary, fallback, timeouts, retries, temperature and reasoning decisions per AiTask as the legacy `ModelFor/FallbackFor` and the request builder.
  - Each rule of the compatibility checker, including "no `:batch` in sync".
  - Router reload and the last-good snapshot.
  - Fallback still fires on HTTP errors and on a schema-invalid answer.
  - Usage recording, including on failure; batch cost carried through; ingredient scorer.
  - Discovery parsing through a stub handler.
- **Translation quality (CI, no real calls):** BG/EN/FI fixture tests on output validators and scorer. They check ingredient count and order kept, numbers and units kept, Finnish characters and compounds intact, and wrong-product names caught.
- **Integration (Testcontainers / native):**
  - **Authorization:** 401 for guests and 403 for User, Pro, Premium and Admin on every `/admin/ai` route; SuperAdmin without MFA gets 403.
  - **Seeding:** seeds once from overridden config; does not re-seed or overwrite after config changes; the audit row is written.
  - Updates write audit rows; concurrency conflict → 409; remove in use → 409.
  - Assigning without a passing test → 422.
  - A test run through Fake.
  - Discovery → add → test → replace → the next AI call uses the new model (Fake reports the model).
  - Disabled feature: user recipe saved untranslated, scan → 503.
  - Usage aggregates.
  - The importer does not seed.
- **Cypress:** component specs `AdminAiFeatures.cy.ts`, `AdminAiModels.cy.ts`, `AdminAiUsage.cy.ts` (+ visual), and the E2E spec `admin-ai.cy.ts` (SuperAdmin view → add model → test → assign; Admin sees no nav link and gets 403).
- **Manual-only benchmark:** `tests/FridgeFork.Translation.Benchmark`, following `FridgeFork.Vision.Benchmark`. It reads Reviewed BG→EN/FI recipes from the dev database at run time (nothing committed), translates them with a chosen model, and reports ingredient-name accuracy against reviewed product names, number and unit preservation, length ratio, and an optional FI-naturalness judge score from a separate judge model. Real paid calls, run by the owner only, never in CI.

### W6 — orchestrator
- `docs/ai-model-management-plan.md` (this plan).
- AGENTS.md: the AI stack row says models are managed in **SuperAdmin → AI Management** and the listed slugs are seed defaults; new seam: router ports owned by ai-integration, stores by domain-data, admin endpoints by application-api.
- Add an `implementation-plan.md` note, update memory, and commit per wave.

## Verification
- **Build and checks:**
  - `dotnet build FridgeFork.sln`
  - `npm --prefix web run lint` and `npm --prefix web run typecheck`
  - `npm --prefix web run generate:api` with no drift
- **Touched tests only:** filtered `dotnet test`, and component specs via `component.ps1 -Spec`.
- **Final run in Docker for CI parity:** `tests/env/run.ps1 -Suite unit`, then `-Suite api` for the touched DbGroups, `-Suite component -Spec 'AdminAi*'`, and `-Suite e2e -Spec admin-ai`, one at a time.
- **Manual:**
  1. Run the API with Fake provider plus the web dev server.
  2. Sign in as SuperAdmin and open `/en/admin/ai`.
  3. Check that the seeded values equal the audit table above.
  4. Add a model from the fake catalogue, test it, assign it, and confirm the next AI call reports the new model.
  5. Confirm that an Admin gets 403.

## Deployment instructions

The repo has no deploy pipeline yet (only `ci.yml`), so these steps apply to any environment: a pre-launch or production Container App, or a local database.

1. **Record what runs today.** List every `Ai__*` environment variable and secret of the API (for a Container App: `az containerapp show -n <app> -g <rg> --query "properties.template.containers[0].env"`). Note the effective models, including the defaults in `AiOptions.cs` for anything that is not set. The `Ai__OpenRouter__ApiKey` secret stays where it is.
2. **Apply the migration** `20261206_Ai_ModelManagement` to the target database, the same way other migrations are applied (`dotnet ef database update` or a migrations bundle). It only creates the five `Ai*` tables and changes no existing data.
3. **Deploy the API and web.** The API must run with `AiRoutingOptions.SeedIfEmpty = true`, which `Program.cs` sets.
4. **Seed.** The first AI call, or opening **Admin → AI Management** as SuperAdmin, writes the config from the effective settings of step 1. One `ai.config.seeded` row appears in the audit log, and its details list every feature as primary / fallback.
5. **Verify.** In AI Management, each feature must show exactly the models of step 1 with the "Existing" badge. The API log must not contain the drift warning ("Ai:OpenRouter model settings differ…"). If anything differs, stop: do not edit the database by hand. Find out why the running config differed.
6. **From now on, change models in the UI only.** Add the model from the catalogue, run the test for the feature, then assign it. `Ai:OpenRouter:*Model` settings are seed values only, and the API logs a warning when they differ from the managed config.
7. **Rollback.** Redeploy the previous version. It ignores the new tables. Drop them only if you do not want to redeploy this version later; otherwise keep them, so the configured models and the usage history survive.
8. **Importer.** The importer reads the same database config and records usage with source `Importer`. It never seeds: on a database with no config it uses its own settings and prints a warning. Seed the database through the API first.
