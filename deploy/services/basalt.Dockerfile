# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# arena-basalt: Basalt (github.com/jesdga95/basalt, MIT) from its pinned GitHub release (the linux-x64 archive, checked against
# its pinned SHA-256, which the release's own release.json states), with the server's Python environment made from the
# archive's uv.lock by uv (pinned), on NVIDIA's CUDA 13 runtime image. Arena's launcher around it is mounted from services/basalt.
# Basalt runs `.basalt` packs on NVIDIA Blackwell GPUs of compute capability 12.x, driver R580 or newer.
#
# Built since 8.13.0, NEVER RUN by this project: no Blackwell GPU was at hand. Expect to fix things.
#
#   docker compose -f docker-compose.yml -f basalt-build.yml --profile basalt build basalt
#
# The build fetches the release archive (about 111 MB, from github.com) and the Python packages its uv.lock pins (from PyPI).
#
# Build arguments:
#   BASE_IMAGE        NVIDIA's CUDA 13 runtime on Ubuntu 24.04 (glibc 2.38 and GCC 13's libstdc++, which Basalt's archive needs; the
#                     runtime image carries cuBLAS, the one CUDA library Basalt loads). The tag is the one Basalt's own Dockerfile uses.
#   BASALT_VERSION    Basalt's release, pinned (0.11.0), with the SHA-256 of its linux-x64 archive (BASALT_SHA256_AMD64) and its linux-arm64 one
#                     (BASALT_SHA256_ARM64, the DGX Spark's), both from the release's release.json
#   UV_VERSION        uv's, on PyPI
#   PIP_INDEX_URL     a PyPI mirror the admin names in place of pypi.org: empty keeps pypi.org
ARG BASE_IMAGE=nvcr.io/nvidia/cuda:13.4.3-runtime-ubuntu24.04
ARG BASALT_VERSION=0.11.0
ARG BASALT_SHA256_AMD64=393250d0c20e77e64867fb1edc11b9703d5d31d4ea129343b500070515854fdc
ARG BASALT_SHA256_ARM64=bb0a8b880d118b54238ae6a092bdcb74f05839545360c92849776731c3321bdb
ARG UV_VERSION=0.14.0

# Basalt's archive and its Python environment, made in a stage of its own: the final image has no curl, pip or uv. The tree is
# at the same path in both stages, since the venv's own scripts name it absolutely.
FROM ${BASE_IMAGE} AS basalt
ARG BASALT_VERSION
ARG BASALT_SHA256_AMD64
ARG BASALT_SHA256_ARM64
ARG UV_VERSION
ARG TARGETARCH
ARG PIP_INDEX_URL=
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl python3 python3-venv \
 && rm -rf /var/lib/apt/lists/* \
 && arch="${TARGETARCH:-$(dpkg --print-architecture)}" \
 && case "$arch" in amd64) sha="$BASALT_SHA256_AMD64"; plat=x64;; arm64) sha="$BASALT_SHA256_ARM64"; plat=arm64;; *) echo "no Basalt archive for $arch" >&2; exit 1;; esac \
 && curl -fsSL --retry 5 -o /tmp/basalt.tar.gz "https://github.com/jesdga95/basalt/releases/download/v${BASALT_VERSION}/basalt-v${BASALT_VERSION}-linux-${plat}.tar.gz" \
 && echo "${sha}  /tmp/basalt.tar.gz" | sha256sum -c - \
 && mkdir /opt/basalt && tar -xzf /tmp/basalt.tar.gz -C /opt/basalt --strip-components=1 \
 && rm /tmp/basalt.tar.gz
# uv makes the venv from the archive's uv.lock (the packages it pins), on the image's own python3: never one uv would download.
RUN { [ -n "$PIP_INDEX_URL" ] || unset PIP_INDEX_URL; } \
 && python3 -m venv /opt/uv && /opt/uv/bin/pip install --timeout 60 --retries 5 "uv==${UV_VERSION}" \
 && cd /opt/basalt \
 && { [ -z "$PIP_INDEX_URL" ] || export UV_DEFAULT_INDEX="$PIP_INDEX_URL"; } \
 && UV_PYTHON=/usr/bin/python3 UV_PYTHON_PREFERENCE=only-system UV_PYTHON_DOWNLOADS=never /opt/uv/bin/uv sync --frozen \
 && test -x /opt/basalt/bin/basalt && test -x /opt/basalt/.venv/bin/python

FROM ${BASE_IMAGE}
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="(AGPL-3.0-only OR LicenseRef-Farzan-Commercial) AND MIT AND Apache-2.0" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"

# python3: the launcher, and the venv's own interpreter, which points at it.
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates python3 \
 && rm -rf /var/lib/apt/lists/*
COPY --from=basalt /opt/basalt /opt/basalt

ENV HOME=/data \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    NVIDIA_VISIBLE_DEVICES=all \
    NVIDIA_DRIVER_CAPABILITIES=compute,utility \
    PATH=/opt/basalt/bin:$PATH

RUN mkdir -p /data

ENTRYPOINT []
