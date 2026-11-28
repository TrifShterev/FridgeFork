# Report: migrating the tests to disposable Docker environments

Branch `test/docker-disposable`, draft PR #9. Work done on 2026-11-27/28. All numbers below are measured, and the source of each is given. Anything not executed is listed as such in [J](#j-validation-results).

## A. Executive summary

- Every automated suite now runs in an environment created for one run and removed afterwards, locally and in GitHub Actions, through one entry point: `tests/env/run.ps1`.
- **CI run 3 (`46095715132`) passed all 17 jobs in 30 min of wall clock.** That covers unit, importer, 5 integration shards, web, component, 4 E2E shards, the analytics and edge legs, and the production image build.
- **CI run 5 (`46118286948`), after the flake fixes, passed 17 of 17 jobs with 0 `FLAKY` tests,** i.e. no test needed its retry.
- **Run 4 had one failure,** a test racing the account login lockout (fixed in `418a434`, test only).
- **Integration tests: before and after.**
  - Before, the integration suite did not finish locally: it stalled at 14 GB and was killed after 2 h 50 min. The PR #8 CI job hung for 60–150 min.
  - Now all 2,095 tests run in one local process in 22 min 07 s, with an 823 MB peak. In CI each shard takes 3–15 min.
  - Two root causes were found and fixed:
    - a test helper that walked about 38k files (on Linux it also opened FIFOs, which block);
    - a product memory leak: ASP.NET Core's rate-limiting middleware never disposes its limiter, so its timer kept every disposed test host alive.
- No test, assertion or test file was removed or weakened. The test counts are equal or higher (see [N](#n-final-audit)).
- The visual baselines are now made inside the Linux Cypress container, which is the one CI uses, and they pass in CI.

## B. Architecture before

| Suite | How it ran | Problems |
|---|---|---|
| Unit / architecture | `dotnet test` on the host | none |
| Importer / API integration | Testcontainers in theory; in practice usually the native `MSSQLSERVER` via `FRIDGEFORK_TESTS_SQLSERVER` | All 108 database classes ran one at a time against one database. The suite did not finish (stall, 14 GB). |
| E2E | `web/cypress/scripts/e2e-local.ps1`: native SQL Server, the fixed `FridgeFork_E2E` database, `sqlcmd -E`, `taskkill` | Windows only and not isolated. It reused one permanent database and fixed ports. |
| Component | `component.ps1` on the host | Baselines were made on Windows with the OS fallback font. |
| CI | none on this line; PR #8 (closed) used GHA service containers | Hung in the integration job; 112 component specs failed against the Windows-made baselines. |

## C. Architecture after (hybrid)

- **.NET integration tests: Testcontainers.**
  - One shared SQL Server 2025 container per test process.
  - A database per parallel xUnit collection: `Database.A`–`D` in parallel, plus `Database.Serial`.
  - A `DbGroup` trait on every class, so CI can shard by group.
- **E2E and component tests: a dedicated Compose stack** (`tests/env/compose.e2e.yml`) with `mssql`, `db-init`, `api`, `web`, `edge` and `cypress`.
  - One stack is one shard.
  - Cypress shares the web container's network namespace, so every URL stays `http://localhost:4173` and the cookie, CORS and public-URL settings are untouched.
- **One script for local and CI runs.** The details are in the [developer guide](docker-disposable-testing.md).

Alternatives considered:
- Compose for everything was rejected: the .NET fixtures already own the database lifecycle.
- Testcontainers for everything was rejected: a .NET harness would have to drive a Node browser stack.
- GHA service containers (PR #8) were rejected: they can't be reproduced locally.

## D. Inventory (W0)

| Item | Count |
|---|---|
| Application.Tests | 3693 discovered (`--list-tests`), 3740 executed (theory rows expand at run time) |
| ArchitectureTests | 50 |
| Importer.Tests | 225 |
| Api.IntegrationTests | 2091 |
| E2E | 63 specs, 664 `it` |
| Component | 127 specs (124 in `web/cypress/component`, 3 in `web/src/ui`) |
| Visual baselines | 152 (31 E2E, 119 component, 2 under `web/src/ui/RecipeCard`) |
| `.only` / `Skip=` | none |
| `.skip` | 2, both pre-existing and conditional at run time (`seo-edge`, `snap-beta`) |

## E. Comparison (before vs after)

| | Before | After |
|---|---|---|
| Isolation | E2E reused the permanent `FridgeFork_E2E` database and fixed host ports | Own SQL Server, network and volumes per run; nothing published to the host |
| Clean-up | manual | `down -v` in `finally`, Ryuk for Testcontainers, `-Suite clean`, a 6 h orphan sweep; only labelled `ff-test-*` resources are touched |
| Secrets | the E2E database used Windows auth | random SA and runtime passwords per run, never written; no secrets in any test job |
| Parallelism | integration tests strictly serial; E2E one process | integration: 4 parallel databases per process, 5 CI shards; E2E: 4 shards plus 2 variant legs |
| Reproducibility | Windows only | the same images and script on Windows (PS 5.1) and Linux (pwsh 7) |
| Visual baselines | Windows fallback font | Linux container with the real brand fonts; identical in CI |

## F. Files created, modified and removed

The 8 commits of this round on top of `redesign-kitchen`:
- `64153dc`: repair the pre-existing red E2E specs
- `a883ccd`: API: dispose the rate limiters with the host
- `6a20944`: Docker environments W1–W3
- `89075b4`: W4 harness fixes
- `3dd4f27`: baselines
- `279bac4`: CI
- `dc8a596`: CI fixes
- `c91538a`: stale component specs and flakes

**Created (25 files plus the 2 docs):**
- `.dockerignore`
- `.github/workflows/ci.yml`, `.github/actions/{free-disk,test-images}/action.yml`
- `src/FridgeFork.Api/Dockerfile` (targets `runtime` and `e2e`), `src/FridgeFork.Api/Http/EndpointRateLimiter.cs`
- `tests/env/`: `run.ps1`, `lib/{common,stack,dotnet}.ps1`, `compose.e2e.yml`, `compose.debug.yml`, `db-init.Dockerfile`, `db-init.sh`, `web.Dockerfile`, `cypress.Dockerfile`, `e2e/shards.mjs`, `e2e/spec-weights.json`
- `tests/FridgeFork.Api.IntegrationTests/`: `Database/SharedSqlServerContainer.cs`, `Hosting/HostLeakProbe.cs`, `Hosting/RetentionPathFinder.cs`, `RateLimiting/RateLimitingLifecycleTests.cs`
- `web/cypress/scripts/component-run.cjs`, `web/cypress/support/{quickAddStub,typeStable}.ts`
- `docs/testing/docker-disposable-testing.md`, `docs/testing/docker-migration-report.md`

**Modified:**
- **Production code** (`src/FridgeFork.Api`): `Program.cs`, `Http/RateLimits.cs`, `Http/OpenApiTransformers.cs`, `Middleware/LegalAcceptanceMiddleware.cs` (comment only). Plus `openapi/v1.json` (line endings only) and `Directory.Packages.props` (the HangDump package).
- **Api.IntegrationTests:** 136 test classes got a `[Collection]` and `[Trait("DbGroup", …)]` attribute only. The fixture plumbing changed: `SqlServerFixture`, `DatabaseCollection`, `ApiFactory`, `DatabaseTest`, `TestApp`. `ScanHistoryApiTests` now uses a stat-only snapshot.
- **Importer.Tests:** the csproj (HangDump) and the fixture image tag.
- **Cypress:** 6 component specs, 6 E2E specs, `cypress-run.cjs`, `support/{commands,component,visualRetryGuard}.ts`, and 150 baseline PNGs.
- `.gitignore`

**Removed:** none.

**Production change, justified:** the rate-limiter fix (`a883ccd`).
- **Why it was needed:** ASP.NET Core 10's `RateLimitingMiddleware` creates an endpoint limiter it never disposes, and its 100 ms timer roots the whole service provider. With about 1,400 test hosts per run, that leak was what stopped the suite from running in one process.
- **What replaced it:** the API's own DI-singleton limiter and middleware, with the same 11 policies, the same partitioning and the same 429 Problem Details with `Retry-After`. 4 new tests guard it.
- **Production impact:** negligible (one host per process). The framework's rate-limit metrics are no longer emitted; nothing used them.

**Production change, contract only:** an OpenAPI transformer normalises `\r\n` to `\n` in descriptions, so Windows and Linux builds write the same `openapi/v1.json`. Only line endings changed in the file; the generated web client is unchanged.

## G. Commands

The full table is in the [developer guide](docker-disposable-testing.md#quick-reference). In short:

```powershell
powershell -File tests/env/run.ps1 -Suite unit | integration | api [-DbGroup A] | e2e [-Shard k/N | -Shards N | -Spec x | -Variant analytics|edge] | component | backend | all | clean -RunId <id>
```

The native fallback `web/cypress/scripts/e2e-local.ps1` is unchanged.

## H. CI changes

`.github/workflows/ci.yml` is new on this line.
- **Jobs:**
  - `backend-unit`, `backend-importer`, `backend-integration` (A, B, C, D, Serial+NonDb), and the `backend` aggregator;
  - `web`, `component`;
  - `e2e`: 1-4 … 4-4, analytics, edge;
  - `api-image`.
- **Controls:**
  - `concurrency` cancels superseded runs;
  - the default permission is `contents: read`; `packages: write` is granted only to `api-image`, which pushes only on `main` after every test job passed;
  - every job has a timeout;
  - results are uploaded with `if: always()`;
  - each job appends its `RESULT` lines to the step summary;
  - every Docker job ends with a `-Suite clean` step.
- **Caching:** NuGet via `actions/cache`, npm via `setup-node`, and the image layers via `docker buildx bake` from the compose file with the `type=gha` cache.
- **Two CI-only issues found and fixed (`dc8a596`):**
  - The OpenAPI line endings differed by OS.
  - Parallel bake builds raced on a shared NuGet cache mount; fixed with `sharing=locked`.

## I. Measured performance

| Suite | Before (measured) | After, local (one environment at a time) | After, CI (job wall clock, run 3) |
|---|---|---|---|
| Application + Architecture | 18.9 s + 5.1 s | not re-timed | 2.8 min, with the Release build |
| Importer.Tests | 58.4 s | 46 s | 2.4 min, with the build |
| Api.IntegrationTests | did not finish: 1129 passed in about 54 min, then a stall; killed after 2 h 50 min at 14 GB | 22 min 07 s for all 2095 in one process, 823 MB peak | 2.9 / 11.4 / 12.3 / 13.7 / 15.0 min (Serial+NonDb, C, A, D, B) |
| E2E, default build | 45 min 11 s for the whole `e2e-local.ps1` run (Cypress itself 40:47; native, 63 specs incl. analytics/edge, 24 failing) | 40.4 min for build + 4 shards in a row (`2424.5 s`); tests per shard 482–615 s | 18.4 / 18.5 / 19.0 / 20.7 min per shard, incl. image build |
| E2E analytics / edge | inside the native run | 103.5 s / 86.2 s | 8.0 / 7.2 min, incl. image build |
| Component | no full native baseline taken | 1370.7 s | 26.9 min |
| Whole pipeline | – | – | **30 min** (01:58 to 02:28) |

- **Start-up and teardown:** an E2E environment starts in 34.8–36.5 s and tears down in 11.8–11.9 s (W4 `timings.json`).
- **Images:** test-cypress 5.79 GB (about 5 GB is the base), db-init 1.42 GB, web 1.37 GB, api 474 MB.
- **Run 2 vs run 3:** the E2E shards took 20.7–30.6 min in run 2 and 18.4–20.7 min in run 3. Run 3 was the first with a warm layer cache, but runner variance was not separated out.

## J. Validation results

**Passed (executed):**
- **CI run 3, all 17 jobs:**
  - Application 3740 tests, Architecture 50, Importer 225, Api.IntegrationTests 2095 (419 + 455 + 396 + 513 + 312);
  - E2E: 63 specs, 947 passed, 0 failed, 4 pending (snap-beta's own run-time skip);
  - component: 127 specs, 2010 passed, 0 failed;
  - OpenAPI and Orval drift checks;
  - the `runtime` image build.
- **Local Docker:**
  - a full E2E run with 4 shards;
  - the analytics (15/15) and edge (39/39) legs;
  - two concurrent shards;
  - the full component suite;
  - the baseline refresh;
  - the visual specs, twice with 0 retries;
  - the single-process integration run.
- **Failure paths:**
  - stopping the `api` container mid-run gave exit 1 and a full teardown;
  - killing `run.ps1`, then running `-Suite clean`, removed the 8 leftover resources;
  - after 3 PC crashes, `-Suite clean -RunId` removed every leftover.
- **Isolation:** the native `FridgeFork_E2E` and `FridgeFork` databases were unchanged during the runs (`modify_date`). The user's other containers (5 exited `mssql/server` containers) were untouched.
- **Flakes made deterministic, with retries off:**
  - RedesignVisual MenuTicket: failed 6/7 before, 8/8 after;
  - the account recovery code: failed 3/3 before, 3/3 after.

**Flaky in CI runs 2 and 3, now root-caused (W4c):** 4 tests passed only on their retry. Each one is fixed and passes 3 of 3 runs alone with retries off. All the causes were test races, not app defects.
- `pantry-staples` 390 toast: it was measured mid-slide; the test now waits for the animation to finish.
- `pantry-staples` 8 s toast: a refetch arrived between the fake clock ticks; the test now waits for the refetches.
- `account-fridge` expiry: the server was read before the optimistic write had landed; the test now waits on the write.
- `print-rules` upsell: Print was clicked before the saved state loaded; the test now waits for it.

`cy.addProducts` now types with `typeStable` and waits for the field to empty after each add. The other fridge specs were re-run with it.

**Not executed:**
- the push to GHCR (it happens only on `main`; the PR has not been merged);
- the automatic 6 h orphan sweep firing on its own (only explicit `-Suite clean` was exercised);
- `-Suite all` end to end;
- `-Suite backend -KeepEnv` with a real mobile client.

## K. Security review

- **Secrets:** no secrets in the repo or in any test job.
  - The SA and `ff_runtime` passwords come from a CSPRNG per run and are passed as environment variables only.
  - The analytics build uses the fake id `G-TEST000000`.
  - `GITHUB_TOKEN` is used only by `api-image`, only on `main`.
- **Data:** no production data or connection strings. The seed is synthetic (`seed --profile e2e`). The `Testing` environment fakes AI, Turnstile, email, SMS and storage.
- **Exposure:** no ports are published by default. The debug override binds to `127.0.0.1` only. The API image runs as non-root uid 1654 and contains no curl. Only the `e2e` test target adds curl, for its healthcheck.
- **Clean-up:**
  - every command matches the `com.fridgefork.test=1` label and the `ff-test-` name prefix;
  - there is no global `prune` anywhere;
  - the CI runner's disk clean-up deletes only preinstalled SDK folders on the ephemeral runner.
- **Logs:** connection strings and passwords are not printed. The debug hint tells you how to read the password from the container rather than printing it.
- **Supply chain:** base images and the SQL Server image are pinned to version tags (`sdk:10.0.402-noble`, `aspnet:10.0.13-noble`, `mssql/server:2025-CU11-ubuntu-24.04`, `cypress/included:15.21.1`). GitHub actions are pinned to major tags, not SHAs. Pinning by SHA would be the next step.
- **Pull requests from forks:** the test jobs need no secrets, and on a PR the image job only builds.

## L. Risks and follow-ups

- **Flakes:** Cypress keeps one retry, and a test that needs it shows as `FLAKY` in the step summary. Check new ones with `FF_TEST_NO_RETRIES=1` rather than letting them hide.
- **No required checks:** `main` has no required status checks. Make `backend`, `web`, `component` and `e2e` required to enforce the pipeline.
- **GHA cache size:** the cache is capped at 10 GB per repo. The Cypress cache uses `mode=min`; watch its size in `gh cache list`.
- **Shard balance:** CI shards run 18–21 min. `spec-weights.json` uses container measurements where available, so re-balance as specs grow.
- **Native baselines:** native visual runs now show about 1 % font diffs by design. Use the Docker run for visual work.
- **Pre-existing, outside this scope:** a production Data Protection key persistence gap (noted separately), and stale plan docs that say 24 hub cards per page (the code uses 48).
- **Local stability:** the development PC crashed 3 times under heavy load during this work (bugcheck 0xFC, unexpected power-offs). Keep local runs to one environment at a time.

## M. Developer guide

See [docker-disposable-testing.md](docker-disposable-testing.md). It covers requirements, commands, how the environments work, visual baselines, flakes, debugging, safety rules, CI, future React Native use and troubleshooting.

## N. Final audit

| Check | Before | After | Source |
|---|---|---|---|
| Application.Tests | 3693 discovered / 3740 executed | 3740 passed | CI run 3 |
| ArchitectureTests | 50 | 50 passed | CI run 3 |
| Importer.Tests | 225 | 225 passed | CI run 3 |
| Api.IntegrationTests | 2091 | 2095 passed (+4 new rate-limiter guard tests) | CI run 3 |
| E2E specs / `it` | 63 / 664 | 63 / 664 | repo |
| E2E executed tests | 951 (native: 888 passed, 24 failed, 34 pending, 5 skipped) | 951 (947 passed, 4 pending) | native log; CI run 3 |
| Component specs | 127 | 127 | repo |
| Component executed tests | 2003 (W4 full run: 1867 passed, 136 failed) | 2010 passed (+7 new: AppShellNav +1, SeoCore +1, RecipeShoppingList +5) | CI run 3 |
| Visual baselines | 152 | 152 (150 regenerated, 2 identical) | repo |
| Test files deleted | – | 0 | `git diff --name-status` |
| `.only` | 0 | 0 | repo |
| `.skip` / `Skip=` | 2 run-time conditional `this.skip()` | the same 2 | repo |
| Assertions in the 5 component specs repaired in `c91538a` | 308 | 347 | `.should(`/`expect(` count |

- **Why the E2E pending and skipped counts dropped:**
  - Natively, 30 of `seo-edge`'s 39 tests skip themselves because no edge server runs in a default native run. The Docker `edge` leg runs all 39.
  - The 5 skipped tests followed a failure in `visual-redesign`, which now passes.
  - The only pending tests left are `snap-beta`'s 4, which skip by design when the beta flag is off.
