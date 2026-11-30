#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# Claude Code -> core-intel.  NOT EXECUTED on this machine (claude is not installed);
# transcribed from Anthropic's documented `claude mcp add` interface. Treat it
# as a starting point and verify against your own version.
#
# Two forms, and the choice is the deployment shape, not features: HTTP talks
# to the platform's core-intel with your Arena API key (Your account -> API key,
# sk-...; core-intel answers as your GitLab account), stdio runs core-intel locally for
# one person with your own GitLab token.
set -euo pipefail

CONFIG="${CORE_INTEL_CONFIG:-/etc/core-intel/config.yaml}"
URL="${CORE_INTEL_URL:-https://core-intel.llm.localhost/mcp}"

if [ "${1:-http}" = "stdio" ]; then
  PAT="${CORE_INTEL_TOKEN:?export CORE_INTEL_TOKEN=<your-gitlab-pat> first (a local core-intel reads GitLab as you)}"
  # core-intel resolves the credential BEFORE serving, so a bad token fails on
  # stderr where you are configuring the client -- not as a tool error inside
  # a transcript, which is where a missing credential is hardest to recognise.
  claude mcp add core-intel \
    --env "CORE_INTEL_TOKEN=$PAT" \
    -- core-intel serve --config "$CONFIG" --stdio
else
  KEY="${LLM_SERVICE_API_KEY:?export LLM_SERVICE_API_KEY=<your API key, sk-...> first}"
  # --allowed-host must name the hostname your reverse proxy forwards, or the
  # DNS-rebinding guard rejects every /mcp call with 421 while /healthz is 200.
  claude mcp add --transport http core-intel "$URL" \
    --header "Authorization: Bearer $KEY"
fi

echo "Added. Check with:  claude mcp list"
