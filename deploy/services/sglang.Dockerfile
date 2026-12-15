# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# arena-sglang: SGLang pinned from PyPI, with the stack's supervisor (services/vllm/supervisor.sh with
# ENGINE_SERVER=sglang), for a host that cannot pull lmsysorg/sglang from Docker Hub.
#
#   docker compose -f docker-compose.yml -f sglang-build.yml --profile sglang build sglang   # about 8-12 GB fetched
#
# Build arguments:
#   BASE_IMAGE      the base: python:3.12-slim (3.12 because the pinned outlines-core has no 3.13 wheel and would need Rust; SGLang's wheels bring PyTorch with its own CUDA libraries, so no CUDA
#                   base is needed: the host's driver, >= R580 for CUDA 13, is all it takes)
#   SGLANG_VERSION  the SGLang release, pinned (1.0.0: CUDA 13 by default)
#
# It runs one SGLang server per model the app wants. Models come from the library (HF_HUB_OFFLINE: SGLang never
# fetches one itself).
ARG BASE_IMAGE=python:3.12-slim
FROM ${BASE_IMAGE}
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="(AGPL-3.0-only OR LicenseRef-Farzan-Commercial) AND Apache-2.0" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"

ARG SGLANG_VERSION=1.0.0
# A PyPI mirror the admin names in place of pypi.org: empty (the default) keeps pypi.org.
ARG PIP_INDEX_URL=

# gcc and the C headers for the kernels compiled as they are first used (Triton, FlashInfer's JIT); procps for the supervisor.
# REFRESHED is bumped when Debian ships fixes (perl-base's three criticals of 2026-12): the layer is cached otherwise.
ARG REFRESHED=2026-12-16
RUN : "refreshed ${REFRESHED}" \
 && apt-get update \
 && apt-get upgrade -y \
 && apt-get install -y --no-install-recommends gcc g++ libc6-dev ca-certificates procps libnuma1 \
 && rm -rf /var/lib/apt/lists/*

# Checked by its metadata: SGLang's server looks for a GPU, which a build has none of. pip's cache is kept between
# builds (a cache mount, not in the image): a build that fails late does not fetch it all again.
RUN --mount=type=cache,target=/root/.cache/pip \
    python3 -m venv /opt/sglang \
 && /opt/sglang/bin/pip install --timeout 60 --retries 5 ${PIP_INDEX_URL:+--index-url "$PIP_INDEX_URL"} "sglang==${SGLANG_VERSION}" \
 && /opt/sglang/bin/python -c "import importlib.metadata as m; print('sglang', m.version('sglang'))"

ENV PATH=/opt/sglang/bin:${PATH} \
    HF_HUB_OFFLINE=1 \
    HF_HOME=/tmp/hf \
    DO_NOT_TRACK=1 \
    CUDA_DEVICE_ORDER=PCI_BUS_ID \
    ENGINE_SERVER=sglang

# The supervisor, its helper, the launcher and the GPU probe, as compose and the chart mount them (the mounts win when present).
COPY vllm/supervisor.sh vllm/vllm-helper.py vllm/gguf_config.py vllm/plain_tokenizer.py /vllm/
COPY sglang/serve.py /sglang/
COPY gpu-probe.py /gpu-probe.py

LABEL org.opencontainers.image.title="arena-sglang" \
      org.opencontainers.image.description="SGLang ${SGLANG_VERSION} with Arena's supervisor"

ENTRYPOINT ["/bin/sh", "/vllm/supervisor.sh"]
