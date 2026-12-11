# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# arena-deepinfer: DeepSeek's DeepInfer (github.com/deepseek-ai/DeepInfer, Apache-2.0) built from source at a pinned
# commit, with deepseek-recipe (MIT) from PyPI. Arena's server around it is mounted from services/deepinfer. DeepInfer
# runs DeepSeek-V4.1-Flash alone, on NVIDIA SM100 GPUs.
#
# NEVER BUILT OR RUN by this project: no such GPU was at hand. Expect to fix things.
#
#   docker compose -f docker-compose.yml -f deepinfer-build.yml --profile deepinfer build deepinfer
#
# The build fetches several GB (CUDA's development image, PyTorch for CUDA 13.2, DeepInfer's own libraries) and
# compiles them.
#
# Build arguments:
#   BASE_IMAGE     CUDA 13.2 or later with nvcc (DeepInfer asks it), on Ubuntu 24.04 (Python 3.12, GCC 13)
#   DEEPINFER_REF  DeepInfer's commit (it has no releases)
#   PIP_INDEX_URL  a PyPI mirror the admin names in place of pypi.org: empty keeps pypi.org
ARG BASE_IMAGE=nvidia/cuda:13.2.0-devel-ubuntu24.04
FROM ${BASE_IMAGE}
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="(AGPL-3.0-only OR LicenseRef-Farzan-Commercial) AND Apache-2.0 AND MIT" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"

ARG DEEPINFER_REF=f894829c56c72ac9cfc5ecae95fbe3583c9b0e60
ARG PIP_INDEX_URL=

RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates git g++ cmake python3-dev python3-venv \
 && rm -rf /var/lib/apt/lists/*

RUN python3 -m venv /opt/deepinfer
ENV PATH=/opt/deepinfer/bin:$PATH

RUN git init -q /src/deepinfer \
 && git -C /src/deepinfer fetch -q --depth 1 https://github.com/deepseek-ai/DeepInfer.git "${DEEPINFER_REF}" \
 && git -C /src/deepinfer checkout -q FETCH_HEAD

# DeepInfer's own build: its requirements (TileKernels pinned by it), its libraries (submodules), then its extension.
RUN --mount=type=cache,target=/root/.cache/pip \
    cd /src/deepinfer \
 && { [ -n "$PIP_INDEX_URL" ] || unset PIP_INDEX_URL; } \
 && DEEPINFER_ACCELERATOR=nvidia ./build.sh \
 && pip install --timeout 60 --retries 5 "deepseek-recipe==0.2.0"

ENV PYTHONPATH=/src/deepinfer \
    HF_HUB_OFFLINE=1

ENTRYPOINT []
