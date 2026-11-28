# Disposable Docker test environments

Every automated test in FridgeFork can run in an isolated environment that is created for one run and removed afterwards. That environment never touches your native `MSSQLSERVER` databases, your running API on port 5180, or any other Docker resource on the machine. The same entry point is used locally and in GitHub Actions.

- Entry point: [`tests/env/run.ps1`](../../tests/env/run.ps1). It works in Windows PowerShell 5.1 and pwsh 7 (Linux CI).
- Stack definition: [`tests/env/compose.e2e.yml`](../../tests/env/compose.e2e.yml), plus the debug-only [`compose.debug.yml`](../../tests/env/compose.debug.yml).
- CI: [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml).
- The native, no-Docker fallback for E2E stays [`web/cypress/scripts/e2e-local.ps1`](../../web/cypress/scripts/e2e-local.ps1).

## Requirements

- Docker Desktop (Linux containers) with Compose v2 and BuildKit. Give it at least 8 GB of memory: SQL Server alone is allowed up to its `MSSQL_MEMORY_LIMIT_MB`.
- The .NET 10 SDK from `global.json`, for `unit`, `integration` and `api`.
- Disk: the Cypress image is about 5.8 GB (about 5 GB of it is the `cypress/included` base), db-init 1.4 GB, web 1.4 GB, api 0.5 GB.

## Quick reference

| What | Command |
|---|---|
| Unit + architecture tests (no Docker) | `powershell -File tests/env/run.ps1 -Suite unit` |
| Importer + API integration tests | `powershell -File tests/env/run.ps1 -Suite integration` |
| API integration tests, one group | `powershell -File tests/env/run.ps1 -Suite api -DbGroup A` (A, B, C, D, Serial, NonDb; comma list = union) |
| Full E2E, all shards | `powershell -File tests/env/run.ps1 -Suite e2e -Shards 4 -MaxParallelShards 1` |
| One E2E shard (what CI runs) | `powershell -File tests/env/run.ps1 -Suite e2e -Shard 2/4` |
| One or more E2E specs | `powershell -File tests/env/run.ps1 -Suite e2e -Spec guest-smoke,signup` |
| Analytics / edge variant | `-Suite e2e -Variant analytics` / `-Suite e2e -Variant edge` |
| Component specs | `powershell -File tests/env/run.ps1 -Suite component` (or `-Spec 'Snap*'`) |
| Everything, one after another | `powershell -File tests/env/run.ps1 -Suite all` |
| Backend only (mssql + db-init + api) | `powershell -File tests/env/run.ps1 -Suite backend -KeepEnv` |
| Debug: keep the environment up | add `-KeepEnv` to an e2e or backend run |
| Remove one run's leftovers | `powershell -File tests/env/run.ps1 -Suite clean -RunId <id>` |
| Remove leftovers older than N hours | `powershell -File tests/env/run.ps1 -Suite clean -OlderThanHours 6` (0 = all labelled) |

Useful switches:
- `-Configuration QA`: build the .NET tests in `bin/QA`. Use it when your running API locks `bin/Debug`.
- `-NoBuild`: reuse the last images and builds.
- `-UpdateImages`: rewrite the visual baselines.
- `-TimeoutMinutes N`: limit of the test step.
- `-MaxThreads N`: `--max-threads` of the .NET runs (default 4).
- `-RunId <id>`: lower-case letters, digits and `-`.

On a weak machine, run one environment at a time (`-MaxParallelShards 1`). Never run several full suites in parallel.

## How it works

### .NET tests (`unit`, `integration`, `api`)
- **Execution:** the test executables are run directly, with xUnit XML and HTML reports, `--long-running 120`, and, for the two integration projects, `--hangdump --hangdump-timeout 15m`. `dotnet test` with the report switches fails with an MTP handshake error.
- **SQL Server (Testcontainers):** each test process starts one shared SQL Server 2025 container (`mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04`, `MSSQL_MEMORY_LIMIT_MB=3072`). The `ff_runtime` login is created once per container. Ryuk removes the container when the process ends, even after a crash.
- **Database groups:** `Api.IntegrationTests` splits its database classes into parallel xUnit collections, each with its own database:
  - `Database.A`–`D` run in parallel;
  - `Database.Serial` runs alone (classes that watch server-wide state, e.g. `ScanHistoryApiTests`);
  - every class carries `[Trait("DbGroup", "<group>")]`, and the classes that need no database are `NonDb`. That is what `-DbGroup` and the CI shards filter on.
- **Native override:** `FRIDGEFORK_TESTS_SQLSERVER` still points the fixtures at a native instance. Each run then creates uniquely named `FridgeFork_Tests_*` databases and drops them at the end.

### E2E and component tests (`e2e`, `component`)
One environment is one Compose project:

```
ff-test-<suite>-s<k>-<runid>
  mssql     SQL Server 2025, random sa password, MSSQL_MEMORY_LIMIT_MB, healthcheck sqlcmd SELECT 1
  db-init   one-shot: create the DB (Latin1_General_100_CI_AI), EF migrations bundle as sa,
            ff_runtime login/user (reader/writer), importer `seed --profile e2e`
  api       the real API image (Dockerfile target e2e), ASPNETCORE_ENVIRONMENT=Testing, fake AI/Turnstile/email/SMS,
            connects as ff_runtime, healthcheck /health/ready (waits for the catalogue index)
  web       vite preview of the production build, /api proxied to api:8080, healthcheck through the proxy
  edge      (variant edge) wrangler pages dev in web's network namespace, http://127.0.0.1:8788
  cypress   cypress/included, network_mode: service:web, so every URL stays http://localhost:4173
            (a secure context for the __Secure-ff-refresh cookie; CORS and App__PublicWebBaseUrl unchanged)
  volumes   mssql-data, mail (pickup folder shared by api and cypress), storage
```

**Lifecycle**
1. Create a run id and random SA and runtime passwords. They are passed as environment variables only, never printed or written.
2. Sweep orphaned `ff-test-*` projects older than 6 h.
3. Build the images, unless `-NoBuild`.
4. `up --wait`. Every service has a healthcheck, and the stack waits on them rather than on fixed sleeps.
5. `compose run cypress` with the shard's spec list.
6. **Always, in `finally`:**
   - collect the logs, health, results, screenshots and diffs;
   - write `timings.json`;
   - `down -v --remove-orphans`.

   This also runs after a failure or Ctrl+C. Only `-KeepEnv` skips the teardown.

**Sharding:** [`tests/env/e2e/shards.mjs`](../../tests/env/e2e/shards.mjs) splits the specs deterministically by the durations in [`spec-weights.json`](../../tests/env/e2e/spec-weights.json).
- Pinned groups keep dependent specs in one shard and in order, e.g. `admin-user-recipe-edit` before `user-recipes`.
- `analytics-consent` and `seo-edge` are not in the shards. They run as the `analytics` and `edge` variant legs, which `-Suite all` and CI always run.

**Component tests:** these run in the same Cypress image, in a container with no network at all (`component` profile), batched like `component.ps1`.

### Results
Everything a run produces lands in `.local/test-results/<runid>/` (git-ignored):
- `summary.log`, with one `RESULT` line per spec or project, plus `FLAKY` lines for tests that passed only on a retry;
- per leg: `timings.json` (start-up, tests and teardown seconds), container logs and health, the Cypress results JSON, screenshots and image diffs;
- .NET: `<Project>.xml`, `<Project>.html`, `console.log`, `slowest-classes.txt`, and a hang dump if one was taken.

Exit code 0 means every leg passed.

## Visual baselines

The baselines in `web/cypress/e2e/__image_snapshots__`, `web/cypress/component/__image_snapshots__` and `web/src/ui/RecipeCard/__image_snapshots__` are made **inside the Linux Cypress container**, which is what CI uses. The component harness loads the real brand fonts (Nunito, Nunito Sans, Caveat) and waits for them before every `matchImage`.

- Refresh after an intended visual change: `run.ps1 -Suite e2e -Spec visual-blog,visual-cooking-time,visual-redesign -UpdateImages` and `run.ps1 -Suite component -Spec '*Visual*' -UpdateImages`. Review the diffs, then commit the baselines in their own commit.
- Native runs (`component.ps1`, `e2e-local.ps1`) are expected to show small (about 1 %) font-rendering diffs against these baselines. Don't refresh baselines from a native run.

## Flakes

- Cypress keeps `retries.runMode: 1`, so a test that passes only on its retry is listed as `FLAKY` in `summary.log` and the CI step summary.
- To surface flakes, set `FF_TEST_NO_RETRIES=1` (forwarded to Cypress as `FRIDGEFORK_NO_RETRIES`). The test then fails instead of retrying.

## Debugging

`-KeepEnv` leaves the environment running and publishes it on the loopback interface only:

| Service | Address |
|---|---|
| web | http://localhost:4173 |
| api | http://localhost:5190 |
| mssql | `localhost,14330` (`sa`; read the password with `docker exec <mssql container> printenv MSSQL_SA_PASSWORD`) |

The run prints its `-Suite clean -RunId <id>` command. Run it when you are done.

## Safety and cleanup rules

- `run.ps1` only ever touches Docker resources that carry the label `com.fridgefork.test=1` and whose names start with `ff-test-`. There is no `docker system prune`, `volume prune` or other global clean-up anywhere.
- Test passwords are random per environment and exist only in the run's process environment and the containers.
- No production connection string, secret or real user data is used. The seed (`seed --profile e2e`) is synthetic, and every external service is faked in the `Testing` environment.
- Nothing is published to the host except with `-KeepEnv`, and then only on `127.0.0.1`.
- The API image runs as a non-root user (uid 1654).
- After a crash or a PC restart: `run.ps1 -Suite clean -RunId <id>`, or `-OlderThanHours 0` for every labelled leftover. Testcontainers' Ryuk removes the integration containers itself.

## CI

`.github/workflows/ci.yml` runs on pull requests to `main` and on manual dispatch (Actions → CI → Run workflow). There is no run on push, to save CI minutes.
- `concurrency` cancels superseded runs.
- The default permission is `contents: read`. Only the image job gets `packages: write`, and it pushes only in a manual run on `main`.

| Job | What it runs |
|---|---|
| `backend-unit` | Release build, OpenAPI drift (`git diff --exit-code -- openapi/`), `run.ps1 -Suite unit` |
| `backend-importer` | Importer.Tests (Testcontainers) |
| `backend-integration (A, B, C, D, Serial+NonDb)` | `run.ps1 -Suite api -DbGroup <group>`, one runner per group |
| `backend` | aggregator: green only when the three backend jobs are green |
| `web` | lint (ESLint, Stylelint, i18n parity), typecheck, build, Orval client drift |
| `component` | `run.ps1 -Suite component` |
| `e2e (1-4 … 4-4, analytics, edge)` | `run.ps1 -Suite e2e -Shard k/4`, `-Variant analytics`, `-Variant edge` |
| `api-image` | builds the production `runtime` target; a manual run on `main` also pushes `ghcr.io/<owner>/fridgefork-api:<sha>` and `:main` |

- **Images:** the composite actions in `.github/actions/` free runner disk and pre-build the test images with `docker buildx bake` straight from `compose.e2e.yml`, using the GitHub Actions layer cache. `run.ps1` then runs with `-NoBuild`.
- **Artifacts:** results are uploaded for every job, also on failure.
- **Clean-up:** a `-Suite clean` step runs at the end of every Docker job.

## Future: React Native tests

`run.ps1 -Suite backend -KeepEnv` starts the same seeded SQL Server, migrations and API, with the same fakes, and publishes the API on `127.0.0.1:5190`. From an Android emulator, use `http://10.0.2.2:5190`. A mobile test runner (Detox, Maestro) on the host can use that backend and clean up with `-Suite clean -RunId <id>`. A CI job would add one more leg that starts `-Suite backend` before the mobile tests.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| Cypress crashes at start in a VS Code terminal | `ELECTRON_RUN_AS_NODE=1` is set by Electron terminals. `run.ps1` clears it; clear it yourself before calling `cypress` directly. |
| `.NET` build fails with locked files in `bin/Debug` | Your API is running on 5180. Use `-Configuration QA`. |
| A run was killed, containers remain | `run.ps1 -Suite clean -RunId <id>` (the id is in the console and in `.local/test-results/`). |
| Visual diffs of about 1 % in a native run | Expected: the baselines are container-made. Use the Docker run. |
| `openapi/v1.json` or another generated file is full of NUL bytes after a crash | `git checkout -- <file>` and rebuild. |
