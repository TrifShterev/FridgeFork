# syntax=docker/dockerfile:1
# The web app of the test stack (service `web`, and `edge` in the edge variant). Owner: qa-test.
# Build context = the repository root (see /.dockerignore):
#   docker build -f tests/env/web.Dockerfile -t fridgefork-web:e2e-local .
#   docker build -f tests/env/web.Dockerfile --build-arg GA_ID=G-TEST000000 -t fridgefork-web:e2e-analytics .
#
# The production build of the web app (`npm run build`, the launch configuration: VITE_SEO_INDEXABLE=true) served by
# `vite preview`, which proxies /api and /health to the API at FRIDGEFORK_API_URL. The edge variant runs the same image with
# `wrangler pages dev` (the Cloudflare Pages Functions) instead.
#
# Debian (glibc), not Alpine: workerd (wrangler) is a native glibc binary. Node 24 is the version `engines` asks for.
# CYPRESS_INSTALL_BINARY=0: the Cypress binary is not needed here; the cypress image brings its own.

ARG NODE_IMAGE=node:24.22.3-bookworm-slim

FROM ${NODE_IMAGE} AS web
ENV CI=1 \
    CYPRESS_INSTALL_BINARY=0 \
    NPM_CONFIG_UPDATE_NOTIFIER=false \
    NPM_CONFIG_FUND=false \
    NPM_CONFIG_AUDIT=false \
    WRANGLER_SEND_METRICS=false
WORKDIR /app

# 1. Dependencies (this layer survives source-only changes).
COPY web/package.json web/package-lock.json ./
RUN --mount=type=cache,id=fridgefork-npm,sharing=locked,target=/root/.npm \
    npm ci

# 2. Sources the build reads (not web/cypress: a spec edit must not rebuild the app).
COPY web/index.html web/vite.config.ts web/vite.functions.config.ts web/tsconfig.json web/tsconfig.node.json web/orval.config.ts ./
COPY web/types/     types/
COPY web/scripts/   scripts/
COPY web/functions/ functions/
COPY web/public/    public/
COPY web/content/   content/
COPY web/src/       src/
# `tsc --noEmit` (the first step of `npm run build`) type-checks src/**/*.cy.tsx, which import the Cypress support code.
COPY web/cypress/support/ cypress/support/

# 3. Build. GA_ID empty = no analytics (the default E2E build); the analytics variant passes G-TEST000000.
ARG GA_ID=
ENV VITE_SEO_INDEXABLE=true
RUN if [ -n "$GA_ID" ]; then export VITE_GA_MEASUREMENT_ID="$GA_ID"; fi \
 && npm run build --silent

# 4a. workerd (wrangler, the edge variant) refuses to start without the system CA certificates, which the slim image lacks.
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates \
 && rm -rf /var/lib/apt/lists/*

# 4. Run as the unprivileged `node` user. wrangler writes its state under .wrangler, vite under node_modules/.vite.
RUN mkdir -p /app/.wrangler /app/node_modules/.vite /app/node_modules/.vite-temp /app/node_modules/.cache \
 && chown -R node:node /app/.wrangler /app/node_modules/.vite /app/node_modules/.vite-temp /app/node_modules/.cache /app/dist
USER node
ENV HOME=/home/node \
    FRIDGEFORK_API_URL=http://api:8080
EXPOSE 4173 8788
CMD ["node", "node_modules/vite/bin/vite.js", "preview", "--port", "4173", "--strictPort", "--host", "127.0.0.1"]
