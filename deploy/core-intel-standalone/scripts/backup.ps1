# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# Back up everything that cannot be rebuilt: people, keys and conversations
# (app.db), the code index and installed packs, the gateway's database and
# .env (its LITELLM_SALT_KEY decrypts that database).
. "$PSScriptRoot\lib.ps1"
$dir = EnvGet 'BACKUP_DIR' './backups'
$keep = [int](EnvGet 'BACKUP_KEEP' '14')
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $dir "core-intel-$stamp"
New-Item -ItemType Directory -Force -Path $out | Out-Null
Write-Host "backing up to $out"
docker exec core-intel core-intel backup --config /etc/core-intel/config.yaml --out "/var/lib/core-intel/backups/$stamp" | Out-Null
if ($LASTEXITCODE -eq 0) {
    docker cp "core-intel:/var/lib/core-intel/backups/$stamp" (Join-Path $out 'core-intel') | Out-Null
    docker exec core-intel rm -rf "/var/lib/core-intel/backups/$stamp"
    Ok 'app database, index and packs'
} else { Bad 'core-intel backup failed' }
$dump = Join-Path $out 'litellm.dump'
cmd /c "docker exec postgres pg_dump -U $(EnvGet 'LLM_PG_USER' 'llmservice') -d litellm -Fc > `"$dump`""
if ($LASTEXITCODE -eq 0) { Ok 'gateway database' } else { Bad 'pg_dump failed' }
Copy-Item .env (Join-Path $out 'env')
Ok '.env (holds the secrets: keep this backup private)'
Get-ChildItem $out -Recurse -File | Where-Object Name -ne 'SHA256SUMS' | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), (Resolve-Path -Relative $_.FullName)
} | Set-Content (Join-Path $out 'SHA256SUMS')
if ($script:Failed -eq 0) {
    Get-ChildItem $dir -Directory -Filter 'core-intel-*' | Sort-Object Name -Descending | Select-Object -Skip $keep | Remove-Item -Recurse -Force
    Write-Host "done: $out (keeping the newest $keep)"
} else { Write-Host "$($script:Failed) part(s) failed; nothing older was removed" }
exit $script:Failed
