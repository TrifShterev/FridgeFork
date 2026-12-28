# FridgeFork Copilot instructions

Use `AGENTS.md` as the repository-wide source of truth for ownership, handoffs, architecture rules, and phase gates. `CLAUDE.md` points to the same rules. Make surgical changes within the owning area; do not silently cross ownership boundaries.

## Stack and architecture

- Backend: .NET 10 / C# latest, ASP.NET Core Minimal APIs, EF Core 10, SQL Server, Identity/JWT, FluentValidation, OpenAPI and Scalar.
- Frontend: React 19, TypeScript strict mode, Vite, React Router, TanStack Query, Orval, react-i18next, CSS Modules.
- UI testing: Cypress only. Do not add Vitest, Jest, Testing Library, or Playwright.
- Local SQL Server is the native `MSSQLSERVER` instance using Windows authentication. Testcontainers integration tests use SQL Server 2025 and require Docker Desktop.
- The solution is layered: Domain has no dependencies; Application depends on Domain and owns use cases, DTOs, validators, and ports; Infrastructure implements persistence/auth/AI/storage ports; Api is the composition root and exposes `/api/v1`; Importer transforms the restored source catalogue into staged translations and loads it.

Important seams:

- `Api/Program.cs` composes `AddPersistence()`, `AddAi()`, `AddApplication()`, and authentication/authorization services. Keep endpoints thin: bind, validate, call one handler, map the response.
- Domain entities and EF persistence/migrations are owned by `src/FridgeFork.Domain` and `src/FridgeFork.Infrastructure/Persistence`. Schema changes require the domain-data owner.
- AI provider calls are isolated in `src/FridgeFork.Infrastructure/Ai`. Development and tests use fakes unless OpenRouter is explicitly configured. Primary model `google/gemma-4-31b-it`, with a one-retry fallback to `openai/gpt-6-luna-pro`. Never put secrets in tracked files.
- The importer uses staged JSONL state under `.local/importer`; translation and classification are resumable. `translate --instant` uses synchronous OpenRouter chat completions; plain `translate` uses the provider batch flow.
- Frontend API calls go through the Orval-generated client and `web/src/api/http.ts`; that mutator is the only handwritten `fetch` location. Generated files under `web/src/api/generated` must be regenerated, not hand-edited.
- API changes must keep the implementation, `openapi/v1.json`, and generated frontend client synchronized.

## Frontend conventions

- Routes are language-prefixed: `/bg`, `/en`, and `/fi`.
- Every user-visible string belongs in all three locale files: `web/src/i18n/bg.json`, `en.json`, and `fi.json`.
- Use CSS Modules and design-token variables. Do not add inline colors or `style` props.
- Render untrusted recipe, user, and AI text as plain text. `dangerouslySetInnerHTML` is forbidden.
- Add `data-cy="<feature>-<element>"` to interactive and asserted regions. Use kebab-case selectors.
- Use Orval/TanStack Query for server data, not handwritten endpoint calls or ad-hoc `fetch`.

## Backend conventions

- Keep all API routes under `/api/v1`; `/health` is the liveness endpoint.
- Return RFC 7807 Problem Details for errors, with localized messages and no stack traces.
- Use server-side ownership and role checks for `/me` and `/admin` operations; never trust an ID from a URL.
- Use EF Core or parameterized Dapper only. Do not construct SQL by string concatenation.
- Use validators for commands and queries that accept input. Keep business logic out of endpoint definitions.
- Preserve language negotiation (`?lang=bg|en|fi`, then `Accept-Language`, then Bulgarian) and response `Content-Language`.

## Build, test, and development commands

Run from the repository root unless noted:

```powershell
# Restore local .NET tools
dotnet tool restore

# Build all backend projects and tests
dotnet build FridgeFork.sln

# Run the complete .NET test suite
dotnet test FridgeFork.sln

# Run one test project
dotnet test tests\FridgeFork.Application.Tests\FridgeFork.Application.Tests.csproj

# Run one test class or method
dotnet test tests\FridgeFork.Application.Tests\FridgeFork.Application.Tests.csproj `
  --filter "FullyQualifiedName~FridgeFork.Application.Tests.Validation.GuestValidatorTests"
dotnet test tests\FridgeFork.Application.Tests\FridgeFork.Application.Tests.csproj `
  --filter "FullyQualifiedName~GuestValidatorTests.Some_test_method"

# Integration tests require Docker Desktop for Testcontainers SQL Server
dotnet test tests\FridgeFork.Api.IntegrationTests\FridgeFork.Api.IntegrationTests.csproj

# Apply EF migrations to the local development database
dotnet ef database update `
  --project src\FridgeFork.Infrastructure `
  --startup-project src\FridgeFork.Api

# Run the API
dotnet run --project src\FridgeFork.Api

# Importer verbs
dotnet run --project src\FridgeFork.Importer -- status
dotnet run --project src\FridgeFork.Importer -- <verb>
```

For the frontend:

```powershell
npm --prefix web install
npm --prefix web run dev
npm --prefix web run build
npm --prefix web run typecheck
npm --prefix web run lint
npm --prefix web run lint:ts
npm --prefix web run lint:css
npm --prefix web run lint:i18n
npm --prefix web run generate:api

# One Cypress E2E spec (drops and reseeds FridgeFork_E2E, starts and stops the servers)
powershell -File web/cypress/scripts/e2e-local.ps1 -Spec cypress/e2e/guest-fridge.cy.ts

# One Cypress component spec
powershell -File web/cypress/scripts/component.ps1 -Spec MyRecipeCard.cy.ts
```

The Cypress local E2E setup runs against the Vite preview/API testing environment as configured in `web/cypress.config.ts`; use the project scripts and support utilities rather than introducing another browser test runner.

## Data and secrets

- Check the native database service with `Get-Service MSSQLSERVER`.
- Restore the source database with `powershell -File db/restore-source.ps1`.
- Local connection strings may use Windows authentication and contain no secret.
- Configure real AI providers through user-secrets or environment variables. The default provider is Fake; tests and CI must make zero real AI calls.
- Keep runtime logs, importer staging, email pickup, and local photos under `.local/`, which is git-ignored.
