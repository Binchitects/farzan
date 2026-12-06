# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# arena-ollama: Ollama (github.com/ollama/ollama, MIT) pinned, with the stack's supervisor (services/vllm/supervisor.sh with
# ENGINE_SERVER=ollama), its launcher and its front (services/ollama/serve.py), which need Python: Ollama's own program
# and libraries (its CUDA backends) from its GitHub release (the archive checked against its pinned SHA-256: Ollama's Docker Hub
# image is not needed, which a host that cannot reach Docker Hub could not pull), on the python image the stack already has.
#
#   docker compose --profile ollama build ollama
#
# Build arguments:
#   OLLAMA_VERSION   Ollama's release, pinned (0.40.21), with the SHA-256 of its two archives (OLLAMA_SHA256_AMD64, _ARM64)
#   BASE_IMAGE     the base: python:3.13-slim
#
# Ollama runs nothing from ollama.com (OLLAMA_NO_CLOUD, set by the launcher) and pulls no model: the launcher makes a GGUF
# file of the library its model.
ARG BASE_IMAGE=python:3.13-slim
ARG OLLAMA_VERSION=0.40.21
ARG OLLAMA_SHA256_AMD64=cd138f8e33433ad7d5c227859e7dc04f6333e69fb1ad1729da5d972602064d7b
ARG OLLAMA_SHA256_ARM64=3c1ea88ea926ff2996ded5d2062a4fca3cccde198b2b3997603b10d121a8be67

# Ollama's release archive (bin/ollama, lib/ollama), fetched, checked and unpacked in a stage of its own: the final image
# has neither curl nor zstd.
FROM ${BASE_IMAGE} AS ollama
ARG OLLAMA_VERSION
ARG OLLAMA_SHA256_AMD64
ARG OLLAMA_SHA256_ARM64
ARG TARGETARCH
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl zstd \
 && rm -rf /var/lib/apt/lists/* \
 && arch="${TARGETARCH:-$(dpkg --print-architecture)}" \
 && case "$arch" in amd64) sha="$OLLAMA_SHA256_AMD64";; arm64) sha="$OLLAMA_SHA256_ARM64";; *) echo "no Ollama archive for $arch" >&2; exit 1;; esac \
 && curl -fsSL --retry 5 -o /tmp/ollama.tar.zst "https://github.com/ollama/ollama/releases/download/v${OLLAMA_VERSION}/ollama-linux-${arch}.tar.zst" \
 && echo "${sha}  /tmp/ollama.tar.zst" | sha256sum -c - \
 && mkdir /out && zstd -dc /tmp/ollama.tar.zst | tar -x -C /out \
 && /out/bin/ollama --version 2>&1 | grep -q "0\."

FROM ${BASE_IMAGE}
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="(AGPL-3.0-only OR LicenseRef-Farzan-Commercial) AND MIT" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"

COPY --from=ollama /out/bin/ollama /usr/bin/ollama
COPY --from=ollama /out/lib/ollama /usr/lib/ollama

ENV OLLAMA_MODELS=/data/models \
    NVIDIA_VISIBLE_DEVICES=all \
    NVIDIA_DRIVER_CAPABILITIES=compute,utility

RUN ollama --version 2>&1 | grep -q "0\." && mkdir -p /data/models

ENTRYPOINT []
