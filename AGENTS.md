# FridgeFork — Agent Team Rules

Every AI agent working in this repo follows this file. When it conflicts with an agent's own file, this file wins.
Product and architecture source of truth: `FridgeFork — App Architecture & Tech Stack.docx` (same content as the `.pdf`; screens: `FridgeFork — Recipe Web App-PDF.pdf`, also packed in `FridgeFork — Recipe Web App.html`), with the overrides below. The phase-by-phase build plan is `docs/implementation-plan.md`. The SnapMyFridge feature (fridge photo → AI detections → user review → My Fridge) follows `docs/snapmyfridge-plan.md`. Subscription billing (Stripe), cancellation, statutory withdrawal and refunds follow `docs/billing-withdrawal-plan.md`. The Smart Shopping Basket (country-filtered, Admin-managed retailers; Shopping List handoff to supermarkets) follows `docs/smart-shopping-basket-plan.md`.

**Visual design source of truth (replaces the older screens above):**
- The "FridgeFork Kitchen" design system lives in `docs/design/kitchen/system/`: the brand book `README.md`, `tokens.json`, and a `README.md` and `preview.html` per component.
- The 34 template screens live in `docs/design/kitchen/screens/` as `*.dc.html`, each at desktop and 390px mobile.
- These are static mockups: copy their look, never their inline styles.

The current redesign + SEO + blog round follows `docs/redesign-seo-plan.md`. The detailed SEO spec is `docs/seo-plan.md`.

## Stack

| Area | Choice |
|---|---|
| Frontend | React 19, TypeScript (strict), Vite, React Router, CSS Modules + FridgeFork tokens as CSS variables, TanStack Query via an Orval-generated client, react-i18next (`bg`, `en`, `fi`) |
| Backend | .NET 10 LTS / C# 14, ASP.NET Core Minimal APIs (a REST API under `/api/v1`), OpenAPI + Scalar, FluentValidation, EF Core 10 (SQL Server), ASP.NET Core Identity + JWT |
| Database | SQL Server 2025 Developer on the native default instance `MSSQLSERVER` (Windows auth) for development; the `mcr.microsoft.com/mssql/server:2025-latest` container for Testcontainers and CI; Azure SQL free offer in production |
| AI | OpenRouter. Primary model `google/gemma-4-31b-it` for synchronous tasks: web recipe search (OpenRouter web search plugin), instant translation and catalogue classification. On failure, a task is retried once on `openai/gpt-6-luna-pro`. Bulk jobs on the batch API (BG → EN/FI translation, shop hints) use `openai/gpt-6-luna-pro:batch`, falling back to `google/gemma-4-31b-it`; Gemma has no batch variant on OpenRouter. SnapMyFridge vision uses `google/gemini-3.5-flash-lite`, falling back to `google/gemma-4-31b-it`. These slugs are the **seed defaults**. The live model for each feature is kept in the database and managed in **SuperAdmin → AI Management** (`docs/ai-model-management-plan.md`). The API copies the effective `Ai:OpenRouter:*` settings into the database once; after that, changing those settings has no effect |
| Tests | xUnit (unit + integration with Testcontainers SQL Server), Cypress (component tests, E2E **and** the production smoke test). Cypress is the only UI test tool: no Vitest, Jest, Testing Library or Playwright |

**Overrides to the architecture doc:**
- .NET 10 LTS replaces .NET 9.
- Cypress replaces both Playwright and Vitest.
- Local development runs on the native SQL Server 2025 instance, not Docker.
- A pre-launch environment, with public endpoints closed, is deployed at the end of Phase 2. "100% EN + FI reviewed" is the launch gate.

## Solution layout

```
FridgeFork.sln
├─ src/
│  ├─ FridgeFork.Domain/            entities, value objects (Quantity, Unit), Language enum
│  ├─ FridgeFork.Application/       use cases per feature, DTOs, validators, ports
│  │  ├─ Abstractions/              ports the application needs (persistence, storage, clock, ...)
│  │  ├─ Fridge/ Recipes/ Saved/ Users/ Admin/ UserRecipes/
│  │  ├─ Suggestions/Local/         CatalogueIndex, MatchingEngine, MenuBuilder
│  │  ├─ Suggestions/Web/           AiRecipeEngine, prompt, JSON schema, result validator, limits
│  │  └─ Translation/               ITranslationService, glossary
│  ├─ FridgeFork.Infrastructure/
│  │  ├─ Persistence/               DbContext, entity configs, migrations, repositories
│  │  ├─ Auth/  Storage/  Email/    JWT + refresh tokens, R2 + ImageSharp, transactional email
│  │  └─ Ai/                        OpenRouter client (and the legacy Gemini client)
│  ├─ FridgeFork.Api/               Minimal API endpoints, auth, rate limits, OpenAPI (composition root)
│  └─ FridgeFork.Importer/          console tool: restore → map → classify → translate → load
├─ tests/
│  ├─ FridgeFork.Application.Tests/
│  ├─ FridgeFork.Importer.Tests/
│  ├─ FridgeFork.Api.IntegrationTests/   WebApplicationFactory + Testcontainers
│  └─ FridgeFork.ArchitectureTests/      enforces the dependency rule
├─ openapi/v1.json                  committed API contract
├─ db/                              source restore scripts, inventory report
├─ docs/implementation-plan.md      phase-by-phase build plan
└─ web/                             React app (src/features, src/ui, src/i18n, src/api/generated, cypress/)
```

## Ownership map

Each path has exactly one owner, and only that owner may write to it. Every agent may read everything.

| Agent | Owns (write) |
|---|---|
| `domain-data` | `src/FridgeFork.Domain/**`, `src/FridgeFork.Infrastructure/Persistence/**`, `src/FridgeFork.Importer/**`, `db/**` |
| `application-api` | `src/FridgeFork.Application/**` **except** `Suggestions/Web/**`, `Translation/**` and `Vision/**`; `src/FridgeFork.Api/**`; `src/FridgeFork.Infrastructure/{Auth,Storage,Email,Payments}/**` and `src/FridgeFork.Infrastructure/FridgeFork.Infrastructure.csproj`; `openapi/v1.json`; `FridgeFork.sln`, `Directory.*.props`, `global.json`, `.editorconfig`, `.config/dotnet-tools.json` |
| `ai-integration` | `src/FridgeFork.Application/Suggestions/Web/**`, `src/FridgeFork.Application/Translation/**`, `src/FridgeFork.Application/Vision/**`, `src/FridgeFork.Infrastructure/Ai/**` |
| `frontend` | `web/**` **except** `web/cypress/**`, `web/cypress.config.ts` and `web/src/api/generated/**` (Orval output: regenerate, never hand-edit) |
| `qa-test` | `tests/**`, `web/cypress/**`, `web/cypress.config.ts` |

Files nobody owns (CI workflows, root README, `.gitignore`) are changed only by the orchestrator, or by an agent the orchestrator explicitly assigns.

**Scaffold exception.** In Phase 1, Wave 1.1, `application-api` creates the empty project files (`*.csproj`, no code) for every `src/` project. From then on, each folder's owner takes over.

**Packages.** Versions live in `Directory.Packages.props` (central package management). Other agents add `PackageReference` items, without versions, to the projects they own, and ask `application-api` for new versions in their handoff.

**Local runtime files** (dev email pickup folder, dev photo storage, logs) go under the git-ignored `.local/` folder.

### Seams

- **DI registration.** Each owner exposes its own extension inside its folder: `AddPersistence()` (domain-data), `AddAi()` (ai-integration), `AddAuth()` / `AddStorage()` / `AddEmail()` / `AddPayments()` (application-api). Only `application-api` edits `Api/Program.cs`, which calls them.
- **Ports.** The consumer defines the interface. `application-api` owns `Application/Abstractions/**`, and `domain-data` implements the persistence ports. `ai-integration` owns the ports inside `Suggestions/Web`, `Translation` and `Vision`, and implements them in `Infrastructure/Ai`.
- **SnapMyFridge.** `ai-integration` owns `IFridgeVisionService` (prompt, strict JSON schema, result validator, model choice). `application-api` owns the scan endpoints, handlers, quotas, image processing and the label → catalogue product resolver. `domain-data` owns the scan tables and the fridge store. The AI never supplies product IDs, brands, exact quantities or expiry dates, nothing reaches the fridge without user confirmation, and a scan never removes fridge items.
- **Web search endpoint.** `POST /api/v1/suggestions/web` and its `Microsoft.AspNetCore.RateLimiting` policy belong to `application-api`. The endpoint uses the `pro` policy: web search is for Pro and above only. The handler behind it and the business limits (a daily limit per Pro user, monthly cap < 5,000, 30-day `WebSearchLog` reuse) belong to `ai-integration`.
- **Both suggestion engines** implement `ISuggestionEngine`. Local: `application-api`. Web: `ai-integration`.
- **AI model router.** `ai-integration` owns the router, the seeder, model discovery, the compatibility checker and the model tester, together with their ports (`Application/Translation/Ai/Routing`, `Infrastructure/Ai/Routing`, `Infrastructure/Ai/Discovery`). `domain-data` owns the `Ai*` tables and the stores that implement those ports. `application-api` owns the SuperAdmin-only `/admin/ai` endpoints. Every AI call gets its model from `IAiRouteProvider`; no feature chooses a model itself.
- **Importer translation.** The importer (`domain-data`) calls `ITranslationService` only. Prompts, batching (20–50 recipes), glossary and JSON schema belong to `ai-integration`.
- **Schema.** Only `domain-data` changes entities or adds migrations. Other agents request changes in a handoff.
- **Tests.** Only `qa-test` writes test code. Feature agents run tests and list *test asks* in their handoff.
- **Selectors.** `frontend` puts `data-cy="<feature>-<element>"` (kebab-case, e.g. `data-cy="fridge-add-product"`) on every interactive element and every asserted region. `qa-test` asks for missing ones and never adds them itself.

## Architecture rules

1. **Dependency rule:** Domain → nothing. Application → Domain. Infrastructure → Application + Domain. Api → Application + Infrastructure (composition root only). `FridgeFork.ArchitectureTests` enforces it.
2. **One handler per use case** in Application, with a FluentValidation validator for every command or query that takes input.
3. **Thin endpoints:** bind → validate → call one handler → map to a response DTO. No EF Core, business rules or AI calls in `Api`.
4. **API conventions:** everything under `/api/v1`. Errors are RFC 7807 Problem Details with no stack traces. Language comes from `?lang=bg|en|fi`, then `Accept-Language`. A guest calling `/me/*` gets 401. A web-search limit hit returns 429.
5. **Authorization on the server:** every `/me` and `/admin` handler checks ownership or role. IDs in URLs are never trusted. Every admin action writes an `AuditLog` row.
   - Roles form a ladder: **SuperAdmin ⊃ Admin ⊃ Premium ⊃ Pro ⊃ User** (`RoleLevel`). Check with `Roles.AtLeast(...)`, never with hand-written role lists.
   - Admin manages accounts below Admin (`/admin/users`: create, change plan, soft-delete). Only SuperAdmin manages Admin accounts, restores deleted users and permanently erases them. SuperAdmin is created only by the importer.
   - Plan limits (spins, saves, SnapMyFridge photos) live in `PlanLimitsOptions` and are exposed through the capability matrix and `GET /plans`; the frontend never hard-codes a number.
   - The capability matrix lives in `Application/Users/Capabilities.cs` and is exposed on `GET /me`. The frontend reads it from there and never re-derives the rules.
6. **Matching is in memory.** `CatalogueIndex` loads the catalogue once at start-up and reloads after import or web-engine inserts. No database query runs per search.
7. **Content visibility:** a translation is shown only if its status is `Source` (BG), `Reviewed`, or `Machine` on a Web/User recipe.
8. **Untrusted text:** recipe, user and AI text is stored and rendered as plain text. `dangerouslySetInnerHTML` is banned by a lint rule. AI source links must be `https` and use `rel="noopener noreferrer nofollow ugc"`.
9. **AI isolation:** only the `Infrastructure/Ai` clients call AI providers. User text never goes into the system prompt. Responses must match a strict JSON schema and are length-checked. Tests and CI use a fake client and make zero real calls.
10. **Secrets:** none in the repo. Use `dotnet user-secrets` locally and environment variables or Container Apps secrets in deployed environments. Local Windows-auth connection strings hold no secret and may live in `appsettings.Development.json`.
11. **SQL:** EF Core or parameterized Dapper only, never SQL built from strings.
12. **Frontend data:** all API calls go through the Orval client and TanStack Query, with no hand-written `fetch`. The access token lives in memory and the refresh token in an HttpOnly cookie. The guest fridge and client id live in `localStorage`.
13. **Frontend style:** CSS Modules with design tokens as CSS variables, no inline colors. Every user-visible string goes in `bg.json`, `en.json` and `fi.json`. Routes are prefixed `/bg`, `/en`, `/fi`. Desktop layout plus a mobile bottom tab bar.

## Contract flow

```
domain-data ──entity/migration──▶ application-api ──openapi/v1.json──▶ frontend (runs Orval)
                                        ▲                                   │
ai-integration ──ports + handlers───────┘                                   ▼
                           every agent ──test asks──▶ qa-test ──defects──▶ owning agent
```

- When `application-api` changes a request or response, it regenerates `openapi/v1.json` in the same change. CI fails on drift between the API, `openapi/v1.json` and `web/src/api/generated`.
- `qa-test` never fixes production code. It reports each defect as a handoff to the owning agent.

## Handoff format

Every agent ends its run with this block. The orchestrator relays it to the receivers.

```
## Handoff
From: <agent> → To: <agent(s)>
Changed: <files / contracts>
Contract: <DTO, endpoint, port signature, migration name — or none>
Needs: <what each receiver must do>
Test asks (→ qa-test): <behaviours to cover>
Blocked by: <none | item and owner>
```

If a task needs a change outside the agent's owned paths, the agent stops at the boundary, finishes what it owns, and puts the outside change under `Needs:`.

## Build phases and gates

| Phase | Active agents | Work | Gate |
|---|---|---|---|
| 1 Foundation | application-api (scaffold), domain-data, ai-integration, frontend, qa-test | Solution scaffold; restore `DataInit/MyRecepies.bak` on the native instance; importer (inventory → map → classify → translate → load); EN/FI drafts by AI; design tokens, UI kit and app shell; test projects | Catalogue imported locally |
| 2 Guest MVP + pre-launch | domain-data, application-api, frontend, qa-test | Fridge + quick add, local matching engine, results, recipe page; Identity core + admin 2FA; admin review queue; CI/CD; pre-launch deploy with public endpoints closed | Guest flow passes in Cypress E2E, and reviewers are working in production |
| 3 Accounts | application-api, domain-data, ai-integration, frontend, qa-test | Registration, saves, menus, user recipes, lists, dashboard, guest merge, moderation, GDPR | Account flows pass in Cypress E2E and integration tests |
| 4 AI + launch | ai-integration, application-api, frontend, qa-test | AI web engine, mobile audit, security scan, caps | Launch gate: 100% EN + FI reviewed |
| S SnapMyFridge (`docs/snapmyfridge-plan.md`) | all | S0 vision benchmark → S1 Premium role + server fridge → S2 scan backend → S3 web UI → S4 beta | S0: models pinned by benchmark gates; S1: server fridge works; S2: integration tests green with the fake; S3: Cypress E2E green |

## Commands

| Purpose | Command |
|---|---|
| Database | Native instance `MSSQLSERVER`, always on (check with `Get-Service MSSQLSERVER`) |
| Restore the source database | `powershell -File db/restore-source.ps1` (ad-hoc `sqlcmd` writes need `-I`, because of the filtered indexes) |
| Restore .NET tools | `dotnet tool restore` |
| Apply migrations | `dotnet ef database update --project src/FridgeFork.Infrastructure --startup-project src/FridgeFork.Api` |
| Importer | `dotnet run --project src/FridgeFork.Importer -- <verb>` |
| Build backend | `dotnet build FridgeFork.sln` |
| Backend tests | `dotnet test FridgeFork.sln` (Docker Desktop must be running for Testcontainers) |
| Run API | `dotnet run --project src/FridgeFork.Api` |
| Frontend dev | `npm --prefix web run dev` |
| Frontend checks | `npm --prefix web run lint` and `npm --prefix web run typecheck` |
| Regenerate client | `npm --prefix web run generate:api` |
| Cypress | `npm --prefix web exec cypress -- run --e2e` / `--component` |
| Disposable Docker test environments (the same runs CI does; guide: `docs/testing/docker-disposable-testing.md`) | `powershell -File tests/env/run.ps1 -Suite unit \| integration \| api [-DbGroup A] \| e2e [-Shard k/N \| -Spec x \| -Variant analytics\|edge] \| component \| backend \| all` |
| Remove a run's Docker leftovers (labelled `ff-test-*` only, never a prune) | `powershell -File tests/env/run.ps1 -Suite clean -RunId <id>` |
