# syntax=docker/dockerfile:1
# The Cypress runner of the test stack (service `cypress`): E2E, the edge/analytics legs and the component specs. Owner: qa-test.
# Build context = the repository root (see /.dockerignore):
#   docker build -f tests/env/cypress.Dockerfile --build-context webbuild=docker-image://fridgefork/test-web:default -t fridgefork/test-cypress:default .
#
# cypress/included brings the Cypress binary, Electron, Chrome, Firefox and their system libraries; its version is the one
# web/package-lock.json installs (15.21.1), so the npm `cypress` package and the binary always match.
# The specs, the support code and the web sources (the component specs bundle the app) are baked in; the output folders are
# bind-mounted by compose so diffs, screenshots and refreshed baselines come back to the host.
#
# Layout inside the image: /repo/web is the project root (Cypress must run from the folder with cypress.config.ts), so the
# config's `..` (the repo root, for .local/redesign/b2-screenshots) resolves to /repo.

ARG CYPRESS_IMAGE=cypress/included:15.21.1

FROM ${CYPRESS_IMAGE}
# CYPRESS_INSTALL_BINARY=0: the binary of the base image is used (CYPRESS_CACHE_FOLDER is already set there).
# ELECTRON_RUN_AS_NODE must never be set: it turns Electron into plain Node. It is not set here and compose does not pass it.
ENV CI=1 \
    CYPRESS_INSTALL_BINARY=0 \
    NPM_CONFIG_UPDATE_NOTIFIER=false \
    NPM_CONFIG_FUND=false \
    NPM_CONFIG_AUDIT=false \
    TERM=dumb
WORKDIR /repo/web

COPY web/package.json web/package-lock.json ./
RUN --mount=type=cache,id=fridgefork-npm,sharing=locked,target=/root/.npm \
    npm ci

# Everything else of web/ except what .dockerignore leaves out (node_modules, dist, functions-dist, screenshots, actual/diff images).
COPY web/ ./

# Cuisine.cy.ts checks the app's cuisine list against the backend's classification contract (../src/... from web/).
COPY src/FridgeFork.Application/Translation/ClassificationContracts.cs /repo/src/FridgeFork.Application/Translation/ClassificationContracts.cs

# The web build's dist/ (seo-edge.cy.ts reads dist/*.html and dist/_headers): taken from the web image, so both come from one build.
COPY --from=webbuild /app/dist/ ./dist/

# The base image's entrypoint is `cypress run`; compose sets the real one (`node` + the runner script).
ENTRYPOINT []
CMD ["node", "--version"]
