# syntax=docker/dockerfile:1
# One-shot database initialiser of the test stack (tests/env/compose.e2e.yml, service `db-init`). Owner: qa-test.
# Build context = the repository root (see /.dockerignore):
#   docker build -f tests/env/db-init.Dockerfile -t fridgefork-db-init:local .
#
# What the image holds
#   /opt/db-init/efbundle    the EF Core migrations bundle (self-contained, built from the real migrations)
#   /opt/db-init/importer    the published Importer (`seed --profile e2e`)
#   /usr/local/bin/sqlcmd    go-sqlcmd, pinned and checksum-verified (the mssql-tools of the SQL Server 2025 image are not relied on)
#   /opt/db-init/db-init.sh  the script that creates the database, migrates, creates the runtime login and seeds
#
# Base images are pinned to exact patch tags, in step with src/FridgeFork.Api/Dockerfile (SDK 10.0.405, aspnet 10.0.16: the Importer references Microsoft.AspNetCore.App).

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405-noble
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble

# ------------------------------------------------------------------------------------------------------------- sqlcmd
FROM ${RUNTIME_IMAGE} AS sqlcmd
ARG TARGETARCH
ARG SQLCMD_VERSION=1.11.0
ARG SQLCMD_SHA256_AMD64=2e41111d2e00782d50b9f8887bf603890af1e85e308708703e4ce27dc3c410e7
ARG SQLCMD_SHA256_ARM64=9e8540e7d8e6d9941a73846b7cf9bbbe20d20b2abb9b0f0fa43fdc35ea9f157f
USER root
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl bzip2 \
 && rm -rf /var/lib/apt/lists/*
RUN set -eu; \
    case "${TARGETARCH:-amd64}" in \
      amd64) arch=amd64; sha="$SQLCMD_SHA256_AMD64" ;; \
      arm64) arch=arm64; sha="$SQLCMD_SHA256_ARM64" ;; \
      *) echo "unsupported architecture ${TARGETARCH}" >&2; exit 1 ;; \
    esac; \
    curl -fsSL -o /tmp/sqlcmd.tar.bz2 "https://github.com/microsoft/go-sqlcmd/releases/download/v${SQLCMD_VERSION}/sqlcmd-linux-${arch}.tar.bz2"; \
    echo "${sha}  /tmp/sqlcmd.tar.bz2" | sha256sum -c -; \
    mkdir /tmp/sqlcmd && tar -xjf /tmp/sqlcmd.tar.bz2 -C /tmp/sqlcmd sqlcmd; \
    install -m 0755 /tmp/sqlcmd/sqlcmd /usr/local/bin/sqlcmd

# --------------------------------------------------------------------------------------------------------------- build
FROM ${SDK_IMAGE} AS build
ARG TARGETARCH
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
WORKDIR /src

# 1. Restore: only what affects the package graph (this layer survives source-only changes).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY .config/dotnet-tools.json .config/
COPY src/FridgeFork.Domain/FridgeFork.Domain.csproj                 src/FridgeFork.Domain/
COPY src/FridgeFork.Application/FridgeFork.Application.csproj       src/FridgeFork.Application/
COPY src/FridgeFork.Infrastructure/FridgeFork.Infrastructure.csproj src/FridgeFork.Infrastructure/
COPY src/FridgeFork.Api/FridgeFork.Api.csproj                       src/FridgeFork.Api/
COPY src/FridgeFork.Importer/FridgeFork.Importer.csproj             src/FridgeFork.Importer/
RUN --mount=type=cache,id=fridgefork-nuget,sharing=locked,target=/root/.nuget/packages \
    dotnet tool restore \
 && dotnet restore src/FridgeFork.Api/FridgeFork.Api.csproj \
 && dotnet restore src/FridgeFork.Importer/FridgeFork.Importer.csproj

# 2. Build the API (the migrations bundle needs its design-time factory; OpenApiGenerateDocuments=false keeps the build from
#    rewriting openapi/v1.json), bundle the migrations, publish the Importer.
COPY src/ src/
# FridgeFork.Infrastructure embeds the final-weight yield factors from db/ (the rest of db/ stays out of the image).
COPY db/catalogue/cooking-yields.json db/catalogue/
RUN --mount=type=cache,id=fridgefork-nuget,sharing=locked,target=/root/.nuget/packages \
    set -eu; \
    case "${TARGETARCH:-amd64}" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) echo "unsupported architecture" >&2; exit 1 ;; esac; \
    dotnet tool restore \
 && dotnet restore src/FridgeFork.Api/FridgeFork.Api.csproj -p:OpenApiGenerateDocuments=false \
 && dotnet restore src/FridgeFork.Importer/FridgeFork.Importer.csproj \
 && dotnet build src/FridgeFork.Api/FridgeFork.Api.csproj -c Release --no-restore -p:OpenApiGenerateDocuments=false -p:ContinuousIntegrationBuild=true \
 && dotnet ef migrations bundle \
      --project src/FridgeFork.Infrastructure --startup-project src/FridgeFork.Api \
      --configuration Release --no-build \
      -r "$rid" --self-contained --force -o /out/efbundle \
 && dotnet publish src/FridgeFork.Importer/FridgeFork.Importer.csproj -c Release --no-restore -o /out/importer \
      -p:UseAppHost=false -p:ContinuousIntegrationBuild=true

# ------------------------------------------------------------------------------------------------------------- runtime
FROM ${RUNTIME_IMAGE} AS runtime
ENV DOTNET_NOLOGO=1 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/dotnet-bundle
WORKDIR /opt/db-init
COPY --from=sqlcmd /usr/local/bin/sqlcmd /usr/local/bin/sqlcmd
COPY --from=build  /out/efbundle  /opt/db-init/efbundle
COPY --from=build  /out/importer  /opt/db-init/importer
COPY tests/env/db-init.sh /opt/db-init/db-init.sh
# A Windows checkout may have turned the script's line endings into CRLF.
RUN sed -i 's/\r$//' /opt/db-init/db-init.sh
# The base image ships the non-root `app` user (UID 1654). The script writes only to /tmp.
USER $APP_UID
ENTRYPOINT ["/bin/bash", "/opt/db-init/db-init.sh"]
