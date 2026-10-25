# FridgeFork — Agent Team Rules

Every AI agent working in this repo follows this file. When it conflicts with an agent's own file, this file wins.
Product and architecture source of truth: `FridgeFork — App Architecture & Tech Stack.pdf` (screens: `FridgeFork — Recipe Web App.pdf`), with the overrides below.

## Stack

| Area | Choice |
|---|---|
| Frontend | React 19, TypeScript (strict), Vite, React Router, CSS Modules + FridgeFork tokens as CSS variables, TanStack Query via an Orval-generated client, react-i18next (`bg`, `en`, `fi`) |
| Backend | .NET 9 / C# 13, ASP.NET Core Minimal APIs, OpenAPI + Scalar, FluentValidation, EF Core 9 (SQL Server), ASP.NET Core Identity + JWT |
| Database | MSSQL 2022 Developer in Docker (`docker compose`) for development; Azure SQL free offer in production |
| AI | Gemini API, Flash-Lite model: web recipe search (Grounding with Google Search) and bulk BG → EN/FI translation |
| Tests | xUnit (unit + integration with Testcontainers SQL Server), Cypress (E2E **and** component tests) |

**Overrides to the architecture doc:** Cypress replaces both Playwright and Vitest, and local development runs on Dockerized MSSQL.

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
│  │  └─ Ai/                        Gemini client
│  ├─ FridgeFork.Api/               Minimal API endpoints, auth, rate limits, OpenAPI (composition root)
│  └─ FridgeFork.Importer/          console tool: restore → map → classify → translate → load
├─ tests/
│  ├─ FridgeFork.Application.Tests/
│  ├─ FridgeFork.Importer.Tests/
│  ├─ FridgeFork.Api.IntegrationTests/   WebApplicationFactory + Testcontainers
│  └─ FridgeFork.ArchitectureTests/      enforces the dependency rule
├─ openapi/v1.json                  committed API contract
├─ docker-compose.yml
└─ web/                             React app (src/features, src/ui, src/i18n, src/api/generated, cypress/)
```

## Ownership map

Each path has exactly one owner, and only that owner may write to it. Every agent may read everything.

| Agent | Owns (write) |
|---|---|
| `domain-data` | `src/FridgeFork.Domain/**`, `src/FridgeFork.Infrastructure/Persistence/**`, `src/FridgeFork.Importer/**`, `docker-compose.yml`, `db/**` |
| `application-api` | `src/FridgeFork.Application/**` **except** `Suggestions/Web/**` and `Translation/**`; `src/FridgeFork.Api/**`; `src/FridgeFork.Infrastructure/{Auth,Storage,Email}/**`; `openapi/v1.json`; `FridgeFork.sln` and `Directory.*.props` |
| `ai-integration` | `src/FridgeFork.Application/Suggestions/Web/**`, `src/FridgeFork.Application/Translation/**`, `src/FridgeFork.Infrastructure/Ai/**` |
| `frontend` | `web/**` **except** `web/cypress/**`, `web/cypress.config.ts` and `web/src/api/generated/**` (Orval output: regenerate, never hand-edit) |
| `qa-test` | `tests/**`, `web/cypress/**`, `web/cypress.config.ts` |

Files nobody owns (CI workflows, root README) are changed only by the orchestrator, or by an agent the orchestrator explicitly assigns.

### Seams

- **DI registration.** Each owner exposes its own extension inside its folder: `AddPersistence()` (domain-data), `AddAi()` (ai-integration), `AddAuth()` / `AddStorage()` / `AddEmail()` (application-api). Only `application-api` edits `Api/Program.cs`, which calls them.
- **Ports.** The consumer defines the interface. `application-api` owns `Application/Abstractions/**`, and `domain-data` implements the persistence ports. `ai-integration` owns the ports inside `Suggestions/Web` and `Translation`, and implements them in `Infrastructure/Ai`.
- **Web search endpoint.** `POST /api/v1/suggestions/web` and its `Microsoft.AspNetCore.RateLimiting` policy belong to `application-api`. The handler behind it and the business limits (5/day guests, 20/day users, monthly cap < 5,000, 30-day `WebSearchLog` reuse) belong to `ai-integration`.
- **Both suggestion engines** implement `ISuggestionEngine`. Local: `application-api`. Web: `ai-integration`.
- **Importer translation.** The importer (`domain-data`) calls `ITranslationService` only. Prompts, batching (20–50 recipes), glossary and JSON schema belong to `ai-integration`.
- **Schema.** Only `domain-data` changes entities or adds migrations. Other agents request changes in a handoff.
- **Tests.** Only `qa-test` writes test code. Feature agents run tests and list *test asks* in their handoff.
- **Selectors.** `frontend` puts `data-cy="<feature>-<element>"` (kebab-case, e.g. `data-cy="fridge-add-product"`) on every interactive element and every asserted region. `qa-test` asks for missing ones and never adds them itself.

## Architecture rules

1. **Dependency rule:** Domain → nothing. Application → Domain. Infrastructure → Application + Domain. Api → Application + Infrastructure (composition root only). `FridgeFork.ArchitectureTests` enforces it.
2. **One handler per use case** in Application, with a FluentValidation validator for every command or query that takes input.
3. **Thin endpoints:** bind → validate → call one handler → map to a response DTO. No EF Core, business rules or Gemini calls in `Api`.
4. **API conventions:** everything under `/api/v1`. Errors are RFC 7807 Problem Details with no stack traces. Language comes from `?lang=bg|en|fi`, then `Accept-Language`. A guest calling `/me/*` gets 401. A web-search limit hit returns 429.
5. **Authorization on the server:** every `/me` and `/admin` handler checks ownership or role. IDs in URLs are never trusted. Every admin action writes an `AuditLog` row.
6. **Matching is in memory.** `CatalogueIndex` loads the catalogue once at start-up and reloads after import or web-engine inserts. No database query runs per search.
7. **Content visibility:** a translation is shown only if its status is `Source` (BG), `Reviewed`, or `Machine` on a Web/User recipe.
8. **Untrusted text:** recipe, user and AI text is stored and rendered as plain text. `dangerouslySetInnerHTML` is banned by a lint rule. AI source links must be `https` and use `rel="noopener noreferrer nofollow ugc"`.
9. **Gemini isolation:** only the `Infrastructure/Ai` client calls Gemini. User text never goes into the system prompt. Responses must match a strict JSON schema and are length-checked. Tests and CI use a fake client and make zero real calls.
10. **Secrets:** none in the repo. Use `dotnet user-secrets` locally and environment variables or Container Apps secrets in deployed environments.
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
| 1 Foundation | domain-data, ai-integration, frontend | Solution + Docker SQL, restore `DataInit/MyRecepies.bak`, importer, EN/FI drafts by AI, design tokens + app shell | Catalogue imported |
| 2 Guest MVP | application-api, frontend, qa-test | Fridge + quick add, local matching engine, results, recipe page, admin review queue | Guest flow passes in Cypress E2E |
| 3 Accounts | application-api, domain-data, frontend, qa-test | Identity + admin 2FA, saves, menus, user recipes, lists, dashboard, guest merge | 100% EN + FI approved |
| 4 AI + launch | ai-integration, application-api, frontend, qa-test | AI web engine, mobile layout, deploy to free tiers, security scan, caps | — |

## Commands

| Purpose | Command |
|---|---|
| Start database | `docker compose up -d sqlserver` |
| Build backend | `dotnet build FridgeFork.sln` |
| Backend tests | `dotnet test FridgeFork.sln` |
| Run API | `dotnet run --project src/FridgeFork.Api` |
| Frontend dev | `npm --prefix web run dev` |
| Frontend checks | `npm --prefix web run lint` and `npm --prefix web exec tsc -- --noEmit` |
| Regenerate client | `npm --prefix web run generate:api` |
| Cypress | `npm --prefix web exec cypress -- run --e2e` / `--component` |
