#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# Back up everything that cannot be rebuilt: people, keys and conversations
# (app.db), the code index and installed packs, the gateway's database (keys,
# budgets, spend) and .env (its LITELLM_SALT_KEY decrypts that database).
# Mirrors and worktrees are left out: they are fetched again from GitLab.
source "$(dirname "$0")/lib.sh"

dir=$(envget BACKUP_DIR ./backups)
keep=$(envget BACKUP_KEEP 14)
stamp=$(date +%Y%m%d-%H%M%S)
out="$dir/core-intel-$stamp"
mkdir -p "$out"
chmod 700 "$out"

echo "backing up to $out"
docker exec core-intel core-intel backup --config /etc/core-intel/config.yaml --out "/var/lib/core-intel/backups/$stamp" >/dev/null \
  && docker cp "core-intel:/var/lib/core-intel/backups/$stamp" "$out/core-intel" >/dev/null \
  && docker exec core-intel rm -rf "/var/lib/core-intel/backups/$stamp" \
  && ok "app database, index and packs" || bad "core-intel backup failed"
docker exec postgres pg_dump -U "$(envget LLM_PG_USER llmservice)" -d litellm -Fc > "$out/litellm.dump" \
  && ok "gateway database ($(du -h "$out/litellm.dump" | cut -f1))" || bad "pg_dump failed"
install -m 600 .env "$out/env" && ok ".env (holds the secrets: keep this backup private)"
(cd "$out" && find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS)

if [ "$FAILED" -eq 0 ]; then
  ls -1dt "$dir"/core-intel-* 2>/dev/null | tail -n +"$((keep + 1))" | xargs -r rm -rf
  echo "done: $out (keeping the newest $keep)"
else
  echo "$FAILED part(s) failed; nothing older was removed"
fi
exit "$FAILED"
