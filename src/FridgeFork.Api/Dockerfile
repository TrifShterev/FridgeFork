# FridgeFork API image. Build context = the repository root (see /.dockerignore):
#   docker build -f src/FridgeFork.Api/Dockerfile --target runtime -t fridgefork-api:local .     (production)
#   docker build -f src/FridgeFork.Api/Dockerfile --target e2e     -t fridgefork-api:e2e-local .  (test stacks)
#
# Targets
#   build    SDK, restore + publish (Release, framework-dependent, linux-<arch>). openapi/v1.json is a committed
#            artifact: the image never regenerates it (OpenApiGenerateDocuments=false).
#   runtime  The production image: ASP.NET Core runtime on Ubuntu 24.04 (ICU included, globalization not invariant),
#            non-root (the image's `app` user, UID 1654), HTTP on 8080. No secrets, no configuration overrides, no curl.
#   e2e      runtime + curl (for the Compose healthcheck) + a writable /data for the pickup folders. Nothing else
#            differs: both share runtime-base and the same app layer; curl sits below the app so it stays cached.
#
# Base images are pinned to exact patch tags: the SDK tag ships the same runtime patch as the aspnet tag (SDK 10.0.405 =
# runtime 10.0.16). They may run ahead of global.json (10.0.402 is the minimum, rollForward latestFeature) and of the
# ASP.NET Core packages in Directory.Packages.props, but never behind them. 10.0.16 fixes CVE-2026-128145 (.NET DoS) and
# CVE-2026-133289 / CVE-2026-136581 (ASP.NET Core DoS); 10.0.15 and older are vulnerable.

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405-noble
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble

# ---------------------------------------------------------------------------------------------------------------- build
FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS build
ARG TARGETARCH
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
WORKDIR /src

# 1. Restore: only what affects the package graph, so this layer survives source-only changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/FridgeFork.Domain/FridgeFork.Domain.csproj                 src/FridgeFork.Domain/
COPY src/FridgeFork.Application/FridgeFork.Application.csproj       src/FridgeFork.Application/
COPY src/FridgeFork.Infrastructure/FridgeFork.Infrastructure.csproj src/FridgeFork.Infrastructure/
COPY src/FridgeFork.Api/FridgeFork.Api.csproj                       src/FridgeFork.Api/
RUN --mount=type=cache,id=fridgefork-nuget,sharing=locked,target=/root/.nuget/packages \
    dotnet restore src/FridgeFork.Api/FridgeFork.Api.csproj -a $TARGETARCH

# 2. Publish: the four projects the API needs (not the Importer, tests or web).
COPY src/FridgeFork.Domain/         src/FridgeFork.Domain/
COPY src/FridgeFork.Application/    src/FridgeFork.Application/
COPY src/FridgeFork.Infrastructure/ src/FridgeFork.Infrastructure/
COPY src/FridgeFork.Api/            src/FridgeFork.Api/
# FridgeFork.Infrastructure embeds the final-weight yield factors from db/ (the rest of db/ stays out of the image).
COPY db/catalogue/cooking-yields.json db/catalogue/
# The packages live in the cache mount, not in a layer. The restore here is a no-op when the mount still holds them
# (NuGet checks every expected package file) and refills it when it does not (a CI runner whose layer cache came back
# without the mount), so `publish --no-restore` never meets a missing package.
RUN --mount=type=cache,id=fridgefork-nuget,sharing=locked,target=/root/.nuget/packages \
    dotnet restore src/FridgeFork.Api/FridgeFork.Api.csproj -a $TARGETARCH \
 && dotnet publish src/FridgeFork.Api/FridgeFork.Api.csproj -c Release -a $TARGETARCH --no-restore -o /app \
      -p:OpenApiGenerateDocuments=false \
      -p:UseAppHost=false \
      -p:ContinuousIntegrationBuild=true

# --------------------------------------------------------------------------------------------------------- runtime-base
# Everything the two final images share, below the app layer.
FROM ${RUNTIME_IMAGE} AS runtime-base
# Already the image defaults; stated so the contract is visible here. DOTNET_SYSTEM_GLOBALIZATION_INVARIANT stays unset
# (bg/fi cultures, collation-aware sorting): the Ubuntu image ships libicu.
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1
WORKDIR /app
EXPOSE 8080

# ------------------------------------------------------------------------------------------------------------- e2e-base
# curl only, for the Compose healthcheck `curl -fsS http://localhost:8080/health/ready`. /data is where the test stack
# points the pickup folders (Email__PickupDirectory=/data/mail, Sms__Directory=/data/sms, Storage__RootDirectory=
# /data/storage). It exists in the image and belongs to the app user so that a named volume mounted on or below it starts
# out writable for UID 1654 (Docker creates a missing mount point as root). Installed below the app layer, so an app
# change does not re-run apt.
FROM runtime-base AS e2e-base
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl \
 && rm -rf /var/lib/apt/lists/* \
 && mkdir -p /data/mail /data/sms /data/storage \
 && chown -R $APP_UID:$APP_UID /data

# ------------------------------------------------------------------------------------------------------------------ e2e
# The test image: runtime-base + e2e-base + the same app layer, user and entry point as `runtime`.
FROM e2e-base AS e2e
COPY --from=build --chown=root:root /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "FridgeFork.Api.dll"]

# -------------------------------------------------------------------------------------------------------------- runtime
# The production image. Last, so a plain `docker build` (no --target) builds it. The app files belong to root and are
# read-only for the app user (UID 1654), which runs the process.
FROM runtime-base AS runtime
COPY --from=build --chown=root:root /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "FridgeFork.Api.dll"]
