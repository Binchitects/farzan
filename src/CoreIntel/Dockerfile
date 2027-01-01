# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# core-intel: the .NET code index service (index, knowledge packs, MCP, its admin
# API) with its own React app (src/core-intel-web), on one port.
#
# Built from the repository root:
#   docker build -f src/CoreIntel/Dockerfile --target server -t core-intel .
#
# The image exists only if the xUnit suite passed inside it (the test stage's
# receipt is copied into the runtime image, which keeps that stage in the
# build graph). The browser suite (src/core-intel-web/e2e) needs Chromium and runs in CI.
#
# Ubuntu 24.04 (noble) bases: its universal-ctags decides which symbols exist,
# so the base is pinned and the test stage turns any drift into a failed build.

ARG DOTNET_TAG=10.0-noble
# The web builds on the same Node image as the platform's (src/web).
ARG NODE_TAG=26.15.1-trixie-slim

# ------------------------------------------------------------- frontend -----
FROM node:${NODE_TAG} AS frontend
WORKDIR /src/core-intel-web
COPY src/core-intel-web/package.json src/core-intel-web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/core-intel-web/ ./
# The service's name people see: ../../branding.env from here, unless CORE_INTEL_NAME is given.
COPY branding.env /branding.env
ARG CORE_INTEL_NAME=
ENV CORE_INTEL_NAME=$CORE_INTEL_NAME
RUN npm run build

# ---------------------------------------------------------------- build -----
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_TAG} AS build
RUN apt-get update \
 && apt-get install -y --no-install-recommends git universal-ctags ca-certificates curl unzip \
 && rm -rf /var/lib/apt/lists/* \
 && ctags --version | grep -q "Universal Ctags"
WORKDIR /src
COPY tools/fetch-sqlite-vec.sh tools/
# The sqlite-vec release, from its PyPI wheel, checked against a pinned SHA-256: before
# VERSION and the sources, so a release does not fetch it again. arenactl build fetches it on the
# host first (native/runtimes): the script finds it there and reads nothing from PyPI.
COPY native/runtimes/ native/runtimes/
RUN case "$(dpkg --print-architecture)" in \
      amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) echo "unsupported arch" >&2; exit 1 ;; \
    esac \
 && tools/fetch-sqlite-vec.sh "$rid"
COPY global.json Directory.Build.props VERSION branding.env ./
COPY src/Shared/ src/Shared/
# The names people see (branding.env's unless given): PRODUCT_NAME and CORE_INTEL_NAME, read by Directory.Build.props.
ARG PRODUCT_NAME=
ARG CORE_INTEL_NAME=
ENV PRODUCT_NAME=$PRODUCT_NAME CORE_INTEL_NAME=$CORE_INTEL_NAME
COPY src/CoreIntel/CoreIntel.csproj src/CoreIntel/
COPY tests/CoreIntel.Tests/CoreIntel.Tests.csproj tests/CoreIntel.Tests/
RUN dotnet restore tests/CoreIntel.Tests/CoreIntel.Tests.csproj
COPY src/CoreIntel/ src/CoreIntel/
COPY tests/CoreIntel.Tests/ tests/CoreIntel.Tests/
COPY tests/fixtures/core-intel/ tests/fixtures/core-intel/
COPY tests/fixtures/change-report/ tests/fixtures/change-report/

# ----------------------------------------------------------------- test -----
FROM build AS test
RUN git config --global user.email build@core-intel.invalid && git config --global user.name build \
 && dotnet test tests/CoreIntel.Tests/CoreIntel.Tests.csproj -c Release --no-restore \
 && { echo "suite: passed"; \
      echo "ctags: $(ctags --version | head -1)"; \
      echo "dotnet: $(dotnet --version)"; \
      echo "built: $(date -u +%Y-%m-%dT%H:%M:%SZ)"; } > /src/.build-verified

FROM build AS publish
# Framework-dependent and RID-specific: only this platform's native SQLite.
RUN case "$(dpkg --print-architecture)" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; esac \
 && dotnet publish src/CoreIntel/CoreIntel.csproj -c Release -r "$rid" --self-contained false -o /out \
 && rm -f /out/*.pdb

# -------------------------------------------------------------- runtime -----
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_TAG} AS runtime

# Empty: the assembly's, from VERSION at the repository's root.
ARG CORE_INTEL_VERSION=
ARG CORE_INTEL_REVISION=unknown
LABEL org.opencontainers.image.title="core-intel" \
      org.opencontainers.image.description="Chat, code index and documentation for a team, on local models" \
      org.opencontainers.image.version="${CORE_INTEL_VERSION}" \
      org.opencontainers.image.revision="${CORE_INTEL_REVISION}" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"
ENV CORE_INTEL_VERSION="${CORE_INTEL_VERSION}" \
    CORE_INTEL_REVISION="${CORE_INTEL_REVISION}" \
    DOTNET_gcServer=0 \
    DOTNET_TieredPGO=1

RUN apt-get update \
 && apt-get upgrade -y \
 && apt-get install -y --no-install-recommends git universal-ctags ca-certificates \
 && rm -rf /var/lib/apt/lists/* \
 && ctags --version | grep -q "Universal Ctags"

# UID/GID 10001, so an existing core-intel-data volume is readable without a chown.
ARG CORE_INTEL_UID=10001
ARG CORE_INTEL_GID=10001
RUN groupadd --gid "${CORE_INTEL_GID}" core-intel \
 && useradd --uid "${CORE_INTEL_UID}" --gid "${CORE_INTEL_GID}" --create-home --shell /usr/sbin/nologin core-intel

COPY --from=publish /out /app
COPY --from=frontend /src/core-intel-web/dist /app/wwwroot
RUN ln -s /app/core-intel /usr/local/bin/core-intel
COPY --from=test /src/.build-verified /usr/share/core-intel/build-verified

RUN mkdir -p /var/lib/core-intel \
 && chown -R core-intel:core-intel /var/lib/core-intel \
 && git config --system --add safe.directory '*'

USER core-intel
VOLUME ["/var/lib/core-intel"]
ENTRYPOINT ["core-intel"]
CMD ["status", "--config", "/etc/core-intel/config.yaml"]

# --------------------------------------------------------------- server -----
FROM runtime AS server
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="AGPL-3.0-only OR LicenseRef-Farzan-Commercial" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"
EXPOSE 7700
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 CMD ["core-intel", "healthcheck"]
CMD ["serve", "--config", "/etc/core-intel/config.yaml", "--host", "0.0.0.0", "--port", "7700"]
