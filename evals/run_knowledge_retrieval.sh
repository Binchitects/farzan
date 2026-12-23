#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# The company-knowledge retrieval eval (docs/measurements/knowledge-retrieval.md): tests/Llm.Tests/KnowledgeRetrievalEval.cs
# against a pgvector Postgres of its own (a throwaway container) and the stack's embed module.
#   KNOWLEDGE_EVAL_EVERY=10 asks every 10th question only; KNOWLEDGE_EVAL_EMBED_IP an embedder of your own;
#   KNOWLEDGE_EVAL_RERANK_IP a reranker (llama-server --reranking) for the ways ending in +rerank.
#   evals/run_knowledge_retrieval.sh [ways, comma separated: vector,hybrid,...] [output json]
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
ways="${1:-vector}"
out="${2:-$here/evals/knowledge-retrieval-results.json}"
embed_ip="${KNOWLEDGE_EVAL_EMBED_IP:-$(docker inspect embed --format '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}')}"
pg="knowledge-eval-pg-$$"
trap 'docker rm -f "$pg" >/dev/null 2>&1 || true' EXIT
docker run -d --name "$pg" -e POSTGRES_PASSWORD=eval -p 127.0.0.1::5432 pgvector/pgvector:0.8.7-pg16-bookworm >/dev/null
port="$(docker port "$pg" 5432/tcp | head -1 | sed 's/.*://')"
for _ in $(seq 60); do docker exec "$pg" pg_isready -U postgres >/dev/null 2>&1 && break; sleep 1; done
sleep 2
envfile="$(mktemp)"
trap 'docker rm -f "$pg" >/dev/null 2>&1 || true; rm -f "$envfile"' EXIT
cat >"$envfile" <<ENV
KNOWLEDGE_EVAL_EMBED_URL=http://$embed_ip:8080
KNOWLEDGE_EVAL_POSTGRES=Host=127.0.0.1;Port=$port;Username=postgres;Password=eval
KNOWLEDGE_EVAL_WAYS=$ways
KNOWLEDGE_EVAL_EVERY=${KNOWLEDGE_EVAL_EVERY:-1}
${KNOWLEDGE_EVAL_RERANK_IP:+KNOWLEDGE_EVAL_RERANK_URL=http://$KNOWLEDGE_EVAL_RERANK_IP:8080}
KNOWLEDGE_EVAL_OUT=/repo/${out#"$here"/}
ENV
DN_ENV_FILE="$envfile" "$here/tools/dn" test tests/Llm.Tests --filter "FullyQualifiedName~KnowledgeRetrievalEval" --logger "console;verbosity=detailed"
