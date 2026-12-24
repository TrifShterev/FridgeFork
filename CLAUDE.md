# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

@AGENTS.md

## Orchestration

The main session is the orchestrator. It does not write feature code itself. Instead it:

1. Splits each request along the ownership map in `AGENTS.md` and dispatches each part to the owning subagent in `.claude/agents/` (`domain-data`, `application-api`, `ai-integration`, `frontend`, `qa-test`).
2. Runs independent agents in parallel with `isolation: "worktree"`, then merges their worktrees.
3. Relays every `## Handoff` block to its receivers, in contract order: domain-data → application-api / ai-integration → frontend → qa-test.
4. Advances to the next build phase only when the current phase's gate in `AGENTS.md` is met.

## Running a subset of tests

The full command table is in `AGENTS.md`. To narrow it down:

```powershell
# One .NET test project / class / method
dotnet test tests\FridgeFork.Application.Tests\FridgeFork.Application.Tests.csproj
dotnet test tests\FridgeFork.Application.Tests\FridgeFork.Application.Tests.csproj --filter "FullyQualifiedName~GuestValidatorTests"

# Integration + importer tests without Docker: point the fixtures at the native instance (connection string to master)
$env:FRIDGEFORK_TESTS_SQLSERVER = "Server=.;Integrated Security=true;TrustServerCertificate=true"
#   creates and drops a throwaway FridgeFork_Tests* database; the suite is slow (minutes per group), not hung

# Local E2E: drops and reseeds FridgeFork_E2E, builds, starts API (Testing env) + vite preview, runs Cypress, stops everything
powershell -File web/cypress/scripts/e2e-local.ps1 -Spec cypress/e2e/guest-smoke.cy.ts
#   -SkipBuild reuses builds; -Configuration QA -ApiPort 5190 avoids a running API that locks bin/Debug; -NoRun leaves servers up
# Per-spec results: .local/e2e/summary.log; build output: .local/e2e/<step>.log

# Component specs (they live in web/cypress/component/*.cy.ts, not next to the components)
powershell -File web/cypress/scripts/component.ps1 -Spec <pattern>

# Disposable Docker environments (what CI runs; docs/testing/docker-disposable-testing.md). Results: .local/test-results/<runid>/
powershell -File tests/env/run.ps1 -Suite api -DbGroup A -Configuration QA      # one integration group: A|B|C|D|Serial|NonDb
powershell -File tests/env/run.ps1 -Suite e2e -Spec guest-smoke,signup           # own SQL Server + API + web + Cypress, torn down after
powershell -File tests/env/run.ps1 -Suite e2e -Shards 4 -MaxParallelShards 1     # full E2E, one environment at a time
powershell -File tests/env/run.ps1 -Suite component -Spec 'Snap*'
powershell -File tests/env/run.ps1 -Suite clean -RunId <id>                      # after a crash: removes only that run's ff-test-* resources
#   FF_TEST_NO_RETRIES=1 turns Cypress retries off (surfaces flakes); -UpdateImages rewrites baselines (container-made = canonical)
```

Visual baselines are made in the Linux Cypress container. Native component/E2E runs show about 1 % font diffs against them; refresh baselines only through `tests/env/run.ps1 ... -UpdateImages`.

Electron-based terminals (VS Code) export `ELECTRON_RUN_AS_NODE=1`, which breaks Cypress. The scripts above clear it; clear it yourself before calling `cypress` directly.

## Cross-cutting mechanics

- **OpenAPI is a build artifact.** `dotnet build` of `FridgeFork.Api` writes `openapi/v1.json` (see `FridgeFork.Api.csproj`). After an endpoint/DTO change: build, then `npm --prefix web run generate:api`. Because the build runs `Program.cs` without a database, start-up code must make **no** database or AI calls.
- **Options are read lazily** from configuration in `Program.cs` (`Limits:*`, `SnapFridge:*`, `Fridge:*`, `ShoppingList:*`, ...), so integration-test hosts override them per test. Keep that pattern for new limits.
- **Environments.** `appsettings.Testing.json` is the E2E/integration profile (fake AI, fake Turnstile, high rate limits). `Ai:Provider` defaults to `Fake`; a real provider needs user-secrets.
- **Frontend HTTP.** `web/src/api/http.ts` is the Orval mutator and the only hand-written `fetch`; it handles the in-memory access token (`authToken.ts`) and Problem Details (`problem.ts`). Routing lives in `web/src/app/router.ts` + `paths.ts`; features in `web/src/features/<feature>`, shared kit in `web/src/ui`.
- **Lint includes i18n.** `npm --prefix web run lint` runs ESLint, Stylelint and `scripts/check-i18n.mjs` (bg/en/fi key parity).
- **Importer** (`System.CommandLine` verbs in `src/FridgeFork.Importer/Program.cs`): `inventory`, `map`, `classify`, `select`, `translate [--instant]`, `load`, `import-ids`, `import-csv`, `classify-diets`, `draft-shop-hints [--lang fi] [--top 500] [--only-missing]`, `export-shop-hints [--out db/catalogue/shop-hints.json]`, `import-shop-hints [--in <path>] [--dry-run]` (carry admin-reviewed shop terms, packs and corrected product names between databases, keyed by `ExternalId`; the file is committed), `rematch-csv-lines [--apply] [--only <productExternalId,...>]` (dry run by default: moves `epi:*` recipe lines whose product was matched by an English name an admin later renamed (AuditLogs `products.names-updated`) onto the product today's matcher picks; report in `.local/importer/rematch-csv-lines-report.csv`), `classify-yield-groups [--ai] [--dry-run]` and `classify-dish-types [--ai] [--dry-run]` (final-weight labels: rules first, AI only for the rest with `--ai`; they write labels only, never mark nutrition stale; run yield groups first), `export-dish-types` / `import-dish-types [--in] [--dry-run]` (AI and Admin dish types, `db/catalogue/dish-types.json`), `export-nutrition-reviews` / `import-nutrition-reviews [--in] [--dry-run]` (flagged recipes whose nutrition an Admin accepted, `db/catalogue/nutrition-reviews.json`; run `calc-nutrition --all` before the import), `classify-dish-types --ai-scope all|high-medium`, `compare-labels --model <slug> [--out <dir>]` (paid: re-labels the AI-labelled items with one pinned model and writes a comparison report to `.local/importer/compare`, never the database; stops above USD 5), `apply-label-consensus [--in .local/importer/compare] [--dry-run]` (from that report: AI dish types kept High only where both models agree, else Low; product groups take the pinned model's High answers; labels only; rerun only against a report made from the current AI labels), `copy-catalogue [--dry-run] [--resume]` (copies the catalogue tables, no personal data, from the dev database into an empty, migrated database given in the env var `FRIDGEFORK_CopyCatalogue__Target`, then verifies counts and content; photos are copied separately), `status`, `seed --profile e2e`, `create-admin`, `parse-quantity`. Rebuilding the catalogue: run `import-shop-hints` **before** `import-csv` (it carries the corrected product names the CSV matcher resolves against), then `rematch-csv-lines`, then `calc-nutrition --all`. AI stages are resumable with staged state under `.local/importer/`; loads are idempotent by `ExternalId`. The importer's user-secrets select `Ai:Provider=OpenRouter` (real, paid calls): for smoke runs set `$env:FRIDGEFORK_Ai__Provider = "Fake"` first.
- **New migrations** must also be applied to the `FridgeFork_E2E` database (or `e2e-local.ps1` reseeds it), or the E2E seed fails.
