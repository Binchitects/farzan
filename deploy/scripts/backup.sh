#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# Back up everything a restore needs, by itself, into BACKUP_DIR.
#
#   ./scripts/backup.sh                          one complete (full) backup now
#   ./scripts/backup.sh --incremental            only what changed since the last backup (a full one where there
#                                                is nothing sound to build on)
#   ./scripts/backup.sh --scheduled              what the timer runs (BACKUP_SCHEDULED=1): full on BACKUP_FULL_DAY,
#                                                else incremental
#   ./scripts/backup.sh --list                   the backups present
#   ./scripts/backup.sh --verify [DIR]           check a backup (default: latest) against its checksums
#   ./scripts/backup.sh --prune [--keep N]       remove the backups beyond the newest N (default BACKUP_KEEP) now:
#                                                never the latest, nor the newest that ended well
#   sudo ./scripts/backup.sh --install-timer     run it through systemd: daily at BACKUP_TIME, and the week's full
#   sudo ./scripts/backup.sh schedule WHEN [--keep N] [--copy-dir DIR]
#                                                when it runs, through systemd, saved in .env (BACKUP_TIME, BACKUP_KEEP,
#                                                BACKUP_COPY_DIR): WHEN is 03:30 (each day then), hourly, "every 6h",
#                                                "Mon 02:00", "Mon,Thu 02:00", weekly, or any systemd calendar
#                                                ("*-*-01 04:00": the first of each month)
#   ./scripts/backup.sh schedule show            the schedule, the next run, and how the last one ended
#   sudo ./scripts/backup.sh schedule off        no more scheduled backups (those taken stay)
#   ./scripts/backup.sh --restore --from DIR     put volumes and the database back (stack stopped)
#   ./scripts/backup.sh --restore --from DIR --with-config   also .env, overrides and config files
#   ./scripts/backup.sh --restore --from DIR --yes           without asking (restore-test.sh, rollback-test.sh)
#   ./scripts/backup.sh --open DIR --to OUT      an encrypted backup's plain copy in OUT (restore-test.sh reads it)
#   ./scripts/backup.sh --pitr full|diff         a pgBackRest backup (with pitr.yml: WAL archived continuously,
#                                                a restore to any second; scripts/restore-drill.sh checks one)
#
#   --podman        Podman's containers and volumes (podman compose) in place of Docker's
#   --deploy DIR    the deploy folder to back up or restore (default: the one this script is in;
#                   installer.sh runs a newer release's copy against the installed folder)
#
# Settings, all in .env:
#   BACKUP_DIR            where backups go                        default ./backups
#                         (absolute, or relative to deploy/; the app mounts it read only)
#   BACKUP_COPY_DIR       a second copy of each good backup, verified, on ANOTHER disk:
#                         then one failed disk cannot take the data and every backup   default none
#   BACKUP_KEEP           how many backups to keep                default 14
#   BACKUP_INCLUDE_LOGS   1 = also Loki logs, Prometheus metrics  default 1
#   BACKUP_TIME           when the timer runs it (systemd): HH:MM each day, or a systemd calendar  default 03:30
#   BACKUP_INCREMENTAL    1 = incrementals between the full ones; 0 = every scheduled backup full  default 1
#   BACKUP_FULL_DAY       the weekday of the week's full backup (Mon..Sun)  default Sun
#   BACKUP_FULL_TIME      when that day's full backup runs (HH:MM)          default 01:00
#   BACKUP_KEY_FILE       encrypt each backup with the key in this file (AES-256, its key stretched by PBKDF2):
#                         make one with  openssl rand -base64 48 > /root/arena-backup.key && chmod 600 /root/arena-backup.key
#                         and keep a copy where the backups are not: without it, they cannot be opened   default none
#
# One backup is one directory, BACKUP_DIR/<date>_<time>/:
#   postgres.sql.gz        pg_dumpall of every database (the app's: people, chats, API keys,
#                          credit, the ledger of model requests). Taken from the running server, so it is consistent.
#   volumes/<name>.tar.gz  every other named volume. SQLite databases inside them (chats,
#                          the core-intel index and audit) are copied
#                          with SQLite's online backup, so a write in progress cannot tear them.
#   volumes/<name>.files.gz  every file the volume held then, with its size and times
#   volumes/<name>.inc.tar.gz  in an incremental backup: only the files changed since the one before it
#                          (MANIFEST's "base:"), which a restore needs with it, back to the full backup.
#                          The database is dumped whole each time; a SQLite database that changed is taken whole.
#   config/                .env, every compose file named in COMPOSE_FILE, and config/
#                          (Traefik's routes, Prometheus's rules, the other files compose mounts).
#   MANIFEST, SHA256SUMS   what was taken, from which commit, when it started (UTC); a checksum
#                          for every file. The directory's name is the host's local time.
#   With BACKUP_KEY_FILE, each of them but MANIFEST and SHA256SUMS is encrypted (NAME.enc), config/
#   as config.tar.gz.enc; MANIFEST says so, and which key (its SHA-256, never the key).
#
# The backup directory holds every secret of the stack: it is created 0700 and
# its files 0600. Models are not backed up (MODELS_DIR, re-downloadable).
# A copy is a backup like any other: --verify DIR and --restore --from DIR take it.
set -uo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SELF="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/$(basename "${BASH_SOURCE[0]}")"
ENGINE=docker
# Read before anything else: they say which folder and which engine the rest is about.
ARGS=()
while [[ $# -gt 0 ]]; do
  case "$1" in
    --podman) ENGINE=podman; shift ;;
    --deploy) [[ $# -gt 1 && -d "$2" ]] || { printf 'backup: ERROR: --deploy needs a folder\n' >&2; exit 1; }; ROOT="$(cd "$2" && pwd)"; shift 2 ;;
    *) ARGS+=("$1"); shift ;;
  esac
done
set -- ${ARGS[@]+"${ARGS[@]}"}
cd "$ROOT" || exit 1
umask 077
# Podman runs compose through its own command; its banner is noise in a backup log.
export PODMAN_COMPOSE_WARNING_LOGS=false

env_get() { grep -E "^$1=" .env 2>/dev/null | tail -n1 | cut -d= -f2- | sed -e 's/^"//' -e 's/"$//'; }
say() { printf '%s\n' "$*"; }
die() { printf 'backup: ERROR: %s\n' "$*" >&2; exit 1; }
CFG=./config

# The project compose runs: from the environment, else .env (installer.sh writes one other than arena there).
PROJECT="${COMPOSE_PROJECT_NAME:-$(env_get COMPOSE_PROJECT_NAME)}"; PROJECT="${PROJECT:-arena}"
# Podman runs the stack with podman.yml on top (docs/deployment.md, "Podman"): where COMPOSE_FILE names no
# files, the same ones as installer.sh and airgap.sh, so a restore makes the volumes and Postgres as Podman
# runs them, and the backup keeps podman.yml with the compose files.
if [[ $ENGINE == podman && -z "${COMPOSE_FILE:-}" && -z "$(env_get COMPOSE_FILE)" ]]; then
  COMPOSE_FILE="docker-compose.yml:podman.yml"
  [[ -f docker-compose.override.yml ]] && COMPOSE_FILE+=":docker-compose.override.yml"
  export COMPOSE_FILE
fi
BACKUP_DIR="$(env_get BACKUP_DIR)"; BACKUP_DIR="${BACKUP_DIR:-./backups}"
KEEP="$(env_get BACKUP_KEEP)"; KEEP="${KEEP:-14}"
INCLUDE_LOGS="$(env_get BACKUP_INCLUDE_LOGS)"; INCLUDE_LOGS="${INCLUDE_LOGS:-1}"
BACKUP_TIME="$(env_get BACKUP_TIME)"; BACKUP_TIME="${BACKUP_TIME:-03:30}"
INCREMENTAL="$(env_get BACKUP_INCREMENTAL)"; INCREMENTAL="${INCREMENTAL:-1}"
FULL_DAY="$(env_get BACKUP_FULL_DAY)"; FULL_DAY="${FULL_DAY:-Sun}"
FULL_TIME="$(env_get BACKUP_FULL_TIME)"; FULL_TIME="${FULL_TIME:-01:00}"
# A chain of incrementals is not built on a full backup older than this (days): a week's and a day's grace.
CHAIN_DAYS=8
JOBS="$(nproc 2>/dev/null || echo 2)"; (( JOBS > 8 )) && JOBS=8
PG_USER=arena
# The image cpu-temp-exporter already runs: on an air-gapped host a backup must
# not need an image that was never pulled (or was pruned as unused). It is never pulled.
HELPER=python:3.13-slim
HELPER_MISSING="the helper image $HELPER is not on this host, and nothing is pulled: load it from the offline bundle (or $ENGINE pull $HELPER where there is a network)"
case "$BACKUP_DIR" in /*) ;; *) BACKUP_DIR="$ROOT/${BACKUP_DIR#./}" ;; esac
COPY_DIR="$(env_get BACKUP_COPY_DIR)"
KEY_FILE="$(env_get BACKUP_KEY_FILE)"
case "$COPY_DIR" in ""|/*) ;; *) COPY_DIR="$ROOT/${COPY_DIR#./}" ;; esac

# Named volumes that are caches or models, not state; media-status is what the picture and video
# servers say they do now (rewritten every 2 seconds, in memory).
SKIP_VOLUMES=" audio acme sandbox blender lean postgres media-status vllm-status valkey "
LOG_VOLUMES=" loki prometheus alertmanager "

ACTION=backup; KIND=full; FROM=""; WITH_CONFIG=0; VERIFY_DIR=""; YES=0; OPEN_TO=""; WHEN=""; KEEP_SET=""; COPY_SET=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --list) ACTION=list; shift ;;
    --full) KIND=full; shift ;;
    --incremental) KIND=incremental; shift ;;
    --scheduled) KIND=scheduled; shift ;;
    --verify) ACTION=verify; shift; if [[ $# -gt 0 && "${1:0:2}" != "--" ]]; then VERIFY_DIR="$1"; shift; fi ;;
    --install-timer) ACTION=timer; shift ;;
    schedule|--schedule) ACTION=schedule; shift
      [[ $# -gt 0 && "${1:0:2}" != "--" ]] || die "schedule takes WHEN (03:30, hourly, \"every 6h\", \"Mon 02:00\", a systemd calendar), show or off"
      WHEN="$1"; shift ;;
    --copy-dir) [[ $# -ge 2 ]] || die "--copy-dir takes a folder (on another disk)"; COPY_SET="$2"; shift 2 ;;
    --restore) ACTION=restore; shift ;;
    --open) ACTION=open; [[ $# -ge 2 ]] || die "--open takes a backup folder"; FROM="$2"; shift 2 ;;
    --to) [[ $# -ge 2 ]] || die "--to takes a folder"; OPEN_TO="$2"; shift 2 ;;
    --from) FROM="$2"; shift 2 ;;
    --with-config) WITH_CONFIG=1; shift ;;
    --yes) YES=1; shift ;;
    --out) BACKUP_DIR="$2"; shift 2 ;;   # kept for compatibility
    --include-model-cache) SKIP_VOLUMES="${SKIP_VOLUMES/ audio / }"; shift ;;
    --prune) ACTION=prune; shift ;;
    --pitr) ACTION=pitr; PITR_TYPE="${2:-diff}"; [[ $# -ge 2 ]] && shift; shift ;;
    --keep) [[ $# -ge 2 && "$2" =~ ^[1-9][0-9]*$ ]] || die "--keep takes a number (1 or more)"; KEEP="$2"; KEEP_SET="$2"; shift 2 ;;
    -h|--help) awk 'NR > 1 && !/^#/ { exit } NR > 1 { print }' "$SELF"; exit 0 ;;
    *) die "unknown option: $1 (see --help)" ;;
  esac
done

compose_volumes() { "$ENGINE" compose config --volumes 2>/dev/null; }

verify_dir() {   # verify_dir <backup dir>
  local dir=$1
  [[ -f "$dir/SHA256SUMS" ]] || { say "  $dir: no SHA256SUMS"; return 1; }
  (cd "$dir" && xargs -d '\n' -n1 -P "$JOBS" sh -c 'printf "%s\n" "$1" | sha256sum -c --quiet -' sh < SHA256SUMS) \
    || { say "  $dir: CHECKSUM MISMATCH"; return 1; }
  local f
  if is_encrypted "$dir"; then
    # Without its key here, the checksums are what can be checked: the backup is whole, if not readable.
    [[ -n "$KEY_FILE" && -r "$KEY_FILE" ]] || { say "  $dir: encrypted; the checksums match (without BACKUP_KEY_FILE here, nothing is opened)"; return 0; }
    for f in "$dir"/postgres.sql.gz.enc "$dir"/volumes/*.gz.enc "$dir"/config.tar.gz.enc; do
      [[ -f "$f" ]] || continue
      open_stream "$f" 2>/dev/null | gzip -t 2>/dev/null || { say "  $dir: $(basename "$f") does not open with BACKUP_KEY_FILE, or is corrupt"; return 1; }
    done
    if [[ -f "$dir/postgres.sql.gz.enc" ]]; then
      open_stream "$dir/postgres.sql.gz.enc" | zcat | tail -n 5 | grep -q "PostgreSQL database cluster dump complete" \
        || { say "  $dir: postgres dump is incomplete"; return 1; }
    fi
    return 0
  fi
  local -a archives=()
  for f in "$dir"/postgres.sql.gz "$dir"/volumes/*.gz; do [[ -f "$f" ]] && archives+=("$f"); done
  if (( ${#archives[@]} )); then
    printf '%s\0' "${archives[@]}" | xargs -0 -n1 -P "$JOBS" sh -c 'gzip -t "$1" 2>/dev/null || { echo "  corrupt archive $1"; exit 1; }' sh \
      || { say "  $dir: corrupt archive (above)"; return 1; }
  fi
  if [[ -f "$dir/postgres.sql.gz" ]]; then
    zcat "$dir/postgres.sql.gz" | tail -n 5 | grep -q "PostgreSQL database cluster dump complete" \
      || { say "  $dir: postgres dump is incomplete"; return 1; }
  fi
  return 0
}

# Encrypted backups (BACKUP_KEY_FILE): each file AES-256-CBC, its key stretched from the key file by PBKDF2.
CIPHER=(-aes-256-cbc -pbkdf2 -iter 200000 -md sha256)
is_encrypted() { [[ -f "$1/MANIFEST" ]] && grep -q '^encrypted: ' "$1/MANIFEST"; }
need_key() {   # need_key <why>: the key file is there, readable, and openssl to use it
  [[ -n "$KEY_FILE" ]] || die "$1: set BACKUP_KEY_FILE in .env to its key file"
  [[ -r "$KEY_FILE" ]] || die "BACKUP_KEY_FILE ($KEY_FILE) cannot be read"
  command -v openssl >/dev/null || die "openssl is needed for encrypted backups"
}
key_id() { sha256sum "$KEY_FILE" | cut -c1-16; }
seal_file() { openssl enc -e "${CIPHER[@]}" -salt -pass "file:$KEY_FILE" -in "$1" -out "$1.enc" && rm -f "$1"; }
open_stream() { openssl enc -d "${CIPHER[@]}" -pass "file:$KEY_FILE" -in "$1"; }

# A plain copy of an encrypted backup: each file opened, config/ unpacked, its own checksums (so --verify and
# --restore take it). Private (0700), like the backup.
open_backup() {   # open_backup <encrypted dir> <out>
  local from=$1 out=$2 f rel
  need_key "$(basename "$from") is encrypted"
  mkdir -p "$out" && chmod 700 "$out" || die "cannot make $out"
  while IFS= read -r f; do
    rel="${f#"$from/"}"; rel="${rel%.enc}"
    mkdir -p "$out/$(dirname "$rel")"
    open_stream "$f" > "$out/$rel" || die "$rel does not open with BACKUP_KEY_FILE (another key?)"
  done < <(find "$from" -type f -name '*.enc')
  if [[ -f "$out/config.tar.gz" ]]; then
    tar -xzf "$out/config.tar.gz" -C "$out" && rm -f "$out/config.tar.gz" || die "config.tar.gz does not unpack"
  fi
  grep -v '^encrypted: ' "$from/MANIFEST" > "$out/MANIFEST"
  (cd "$out" && find . -type f ! -name SHA256SUMS -printf '%P\n' | sort | xargs -d '\n' sha256sum > SHA256SUMS)
}

latest_backup() { ls -1d "$BACKUP_DIR"/20[0-9][0-9]-*_* 2>/dev/null | grep -v '\.part$' | sort | tail -n1; }

# An incremental backup needs the ones before it, back to a full one: each names the one before ("base:"), beside it.
manifest_get() { sed -n "s/^$2: //p" "$1/MANIFEST" 2>/dev/null | head -n1; }
chain_of() {   # chain_of <backup dir>: that folder, then those it needs, newest first; fails where one is not there
  local d=${1%/} base
  while :; do
    printf '%s\n' "$d"
    base="$(manifest_get "$d" base)"
    [[ -n "$base" ]] || return 0
    [[ "$base" =~ ^20[0-9-]+_[0-9]+$ && "$base" < "$(basename "$d")" && -f "$(dirname "$d")/$base/SHA256SUMS" ]] || return 1
    d="$(dirname "$d")/$base"
  done
}
# The backups a set of backups cannot do without: themselves and all they are built on.
needed_by() { local d; for d in "$@"; do chain_of "$d" || :; done | sort -u; }

# A folder the backups go to: made private when it is ours. The app mounts BACKUP_DIR,
# and Docker makes a missing folder it mounts root's: an empty one we may not write in
# is taken back through Docker (as the backup's own containers run), with no step by
# hand. One with something in it is used if we may write in it, and named otherwise.
own_dir() {   # own_dir <dir>
  local dir=$1
  mkdir -p "$dir" || die "cannot create $dir"
  if [[ ! -O "$dir" && ! -w "$dir" && -r "$dir" && -z "$(ls -A "$dir")" ]] && command -v docker >/dev/null; then
    docker run --rm --network none --label arena.helper=1 -v "$dir:/d" "$HELPER" chown "$(id -u):$(id -g)" /d >/dev/null \
      && [[ -O "$dir" ]] && say "  $dir was root's (Docker made it for the app's mount): now $(id -un)'s"
  fi
  if [[ -O "$dir" ]]; then
    chmod 700 "$dir" || die "cannot make $dir private"
  elif [[ ! -w "$dir" ]]; then
    die "$dir belongs to $(stat -c %U "$dir") and $(id -un) may not write in it (Docker makes a folder it mounts root's when it is missing): sudo chown $(id -un) $dir, or sudo $0 --install-timer"
  fi
}

check_keep() { [[ "$KEEP" =~ ^[1-9][0-9]*$ ]] || die "BACKUP_KEEP and --keep take a whole number, 1 or more (not '$KEEP')"; }

# ============================================================================ list
# A pgBackRest backup of the running Postgres (pitr.yml): the stanza made the first time, then a full or
# differential backup into BACKUP_DIR/pgbackrest. WAL goes there continuously by itself.
if [[ $ACTION == pitr ]]; then
  [[ ${PITR_TYPE:-} == full || ${PITR_TYPE:-} == diff ]] || die "--pitr takes full or diff"
  "$ENGINE" compose exec -T postgres sh -c 'command -v pgbackrest' > /dev/null 2>&1 \
    || die "the postgres container has no pgBackRest: run it with pitr.yml (docker compose -f docker-compose.yml -f pitr.yml up -d postgres)"
  # The repository on the backup disk is Postgres's own (the folder is the host user's): made so, the first time.
  "$ENGINE" compose exec -T -u root postgres chown postgres:postgres /pgbackrest \
    || die "could not make /pgbackrest Postgres's in the container"
  "$ENGINE" compose exec -T -u postgres postgres pgbackrest --stanza=arena stanza-create > /dev/null 2>&1 || true
  say "pitr: a $PITR_TYPE backup"
  "$ENGINE" compose exec -T -u postgres postgres pgbackrest --stanza=arena --type="$PITR_TYPE" backup || die "pgBackRest failed (its log: /var/log/pgbackrest in the container)"
  "$ENGINE" compose exec -T -u postgres postgres pgbackrest --stanza=arena info
  exit 0
fi

if [[ $ACTION == list ]]; then
  for where in "$BACKUP_DIR" ${COPY_DIR:+"$COPY_DIR"}; do
    say "Backups in $where (keeping $KEEP):"
    for d in $(ls -1d "$where"/20[0-9][0-9]-*_* 2>/dev/null | grep -v '\.part$' | sort); do
      kind="$(manifest_get "$d" kind)"; base="$(manifest_get "$d" base)"
      printf '  %s  %6s  %-11s %s%s\n' "$(basename "$d")" "$(du -sh "$d" 2>/dev/null | cut -f1)" "${kind:-full}" "$(cat "$d/RESULT" 2>/dev/null)" \
        "$([[ -n "$base" ]] && echo "  on $base")"
    done
  done
  exit 0
fi

# ========================================================================== verify
if [[ $ACTION == verify ]]; then
  d="${VERIFY_DIR:-$(latest_backup)}"; [[ -n "$d" && -d "$d" ]] || die "no backup to verify"
  if verify_dir "$d"; then say "  $(basename "$d"): OK ($(wc -l < "$d/SHA256SUMS") files)"; exit 0; else exit 1; fi
fi

# =========================================================================== prune
# What Admin -> Storage previews as old backups (the app sees them read only).
if [[ $ACTION == prune ]]; then
  check_keep
  [[ -d "$BACKUP_DIR" ]] || die "no backups in $BACKUP_DIR"
  exec 9>"$BACKUP_DIR/.backup.lock"
  flock -n 9 || die "a backup is running; prune after it"
  for where in "$BACKUP_DIR" ${COPY_DIR:+"$COPY_DIR"}; do
    [[ -d "$where" ]] || continue
    latest="$(readlink "$where/latest" 2>/dev/null)"; latest="${latest%/}"; latest="${latest##*/}"
    mapfile -t all < <(ls -1d "$where"/20[0-9][0-9]-*_* 2>/dev/null | grep -v '\.part$' | sort -r)
    good=""
    for d in "${all[@]}"; do
      if [[ "$(head -n1 "$d/RESULT" 2>/dev/null)" == ok ]]; then good="${d##*/}"; break; fi
    done
    removed=0
    mapfile -t need < <(needed_by "${all[@]:0:KEEP}" ${latest:+"$where/$latest"} ${good:+"$where/$good"})
    for d in "${all[@]:KEEP}"; do
      case "${d##*/}" in "$latest"|"$good") continue ;; esac
      # An incremental that is kept needs it.
      printf '%s\n' "${need[@]}" | grep -qxF "$d" && continue
      rm -rf "$d" && say "  removed old backup $d" && removed=$((removed+1))
    done
    say "$where: kept the newest $KEEP$([[ -n "$good" ]] && echo " and $good (the newest that ended well)"), removed $removed"
  done
  exit 0
fi

# =========================================================================== timer
# When a backup runs, as systemd's OnCalendar has it: HH:MM each day; hourly, daily, weekly; "every Nh"; days and a
# time ("Mon,Thu 02:00"); or a calendar of systemd's own, checked by systemd-analyze where it is there.
calendar_of() {   # calendar_of WHEN -> the OnCalendar expression, or fails
  local w="$1" cal
  case "$w" in
    [0-9]:[0-5][0-9]|[01][0-9]:[0-5][0-9]|2[0-3]:[0-5][0-9]) cal="*-*-* ${w}:00" ;;
    hourly) cal="hourly" ;;
    daily) cal="*-*-* 03:30:00" ;;
    weekly) cal="Sun *-*-* 03:30:00" ;;
    "every "[1-9]h|"every "1[0-9]h|"every "2[0-3]h) local n="${w#every }"; n="${n%h}"; cal="*-*-* 00/${n}:00:00" ;;
    *)
      if [[ "$w" =~ ^((Mon|Tue|Wed|Thu|Fri|Sat|Sun)(,(Mon|Tue|Wed|Thu|Fri|Sat|Sun))*)\ +([01]?[0-9]|2[0-3]):([0-5][0-9])$ ]]; then
        cal="${BASH_REMATCH[1]} *-*-* ${BASH_REMATCH[5]}:${BASH_REMATCH[6]}:00"
      else
        cal="$w"
      fi ;;
  esac
  if command -v systemd-analyze >/dev/null 2>&1; then
    systemd-analyze calendar "$cal" >/dev/null 2>&1 || return 1
  fi
  printf '%s' "$cal"
}
# KEY=VALUE in .env: the line replaced, or added; the file keeps its owner and mode (written over, not replaced).
env_put() {   # env_put KEY VALUE
  local tmp; tmp="$(mktemp)" || die "cannot write a temporary file"
  if grep -qE "^$1=" .env 2>/dev/null; then
    awk -v k="$1" -v v="$2" 'BEGIN { FS = OFS = "=" } $1 == k && !done { print k "=" v; done = 1; next } { print }' .env > "$tmp"
  else
    { cat .env 2>/dev/null; printf '%s=%s\n' "$1" "$2"; } > "$tmp"
  fi
  cat "$tmp" > .env && rm -f -- "${tmp:?}"
}
# BACKUP_UNIT_DIR is for its tests: the unit files in a folder of theirs, with no root.
UNIT_DIR="${BACKUP_UNIT_DIR:-/etc/systemd/system}"
need_root() { [[ $EUID -eq 0 || -n "${BACKUP_UNIT_DIR:-}" ]] || die "a schedule is systemd's: sudo $0 $1"; }
full_calendar() {   # the week's full backup, as systemd has it
  [[ "$FULL_DAY" =~ ^(Mon|Tue|Wed|Thu|Fri|Sat|Sun)$ ]] || die "BACKUP_FULL_DAY is one of Mon Tue Wed Thu Fri Sat Sun (not '$FULL_DAY')"
  [[ "$FULL_TIME" =~ ^([01]?[0-9]|2[0-3]):[0-5][0-9]$ ]] || die "BACKUP_FULL_TIME is HH:MM (not '$FULL_TIME')"
  printf '%s *-*-* %s:00' "$FULL_DAY" "$FULL_TIME"
}
install_timer() {   # writes and starts PROJECT-backup.timer at CAL
  need_root "$([[ $ACTION == schedule ]] && echo "schedule \"$WHEN\"" || echo --install-timer)"
  command -v systemctl >/dev/null 2>&1 || die "no systemd here: run $0 from the host's own scheduler (cron: $0 >> /var/log/${PROJECT}-backup.log 2>&1)"
  RUN_USER="${SUDO_USER:-root}"
  # The folders the timer writes, the user's: made now, or taken back from root when
  # Docker made one first (it does for a folder it mounts that is not there yet).
  if [[ $RUN_USER != root ]]; then
    RUN_GROUP="$(id -gn "$RUN_USER")"
    for dir in "$BACKUP_DIR" ${COPY_DIR:+"$COPY_DIR"}; do
      if [[ ! -e "$dir" ]]; then
        install -d -m 700 -o "$RUN_USER" -g "$RUN_GROUP" "$dir" && say "  made $dir for $RUN_USER"
      elif [[ "$(stat -c %u "$dir")" == 0 ]]; then
        chown "$RUN_USER:$RUN_GROUP" "$dir" && chmod 700 "$dir" && say "  $dir was root's (Docker made it?): now $RUN_USER's"
      fi
    done
  fi
  # Docker's daemon is a system service; rootless Podman's socket is the user's own.
  if [[ $ENGINE == podman ]]; then
    NEEDS="Environment=XDG_RUNTIME_DIR=/run/user/$(id -u "$RUN_USER")"
  else
    NEEDS=$'Requires=docker.service\nAfter=docker.service'
  fi
  cat > "$UNIT_DIR/${PROJECT}-backup.service" <<EOF
[Unit]
Description=${PROJECT}: complete backup of the LLM stack into ${BACKUP_DIR}
$([[ $ENGINE == docker ]] && echo "$NEEDS")
RequiresMountsFor=${BACKUP_DIR} ${COPY_DIR}

[Service]
Type=oneshot
User=${RUN_USER}
WorkingDirectory=${ROOT}
$([[ $ENGINE == podman ]] && echo "$NEEDS")
Environment=BACKUP_SCHEDULED=1
ExecStart=${ROOT}/scripts/backup.sh$([[ $ENGINE == podman ]] && echo " --podman")
Nice=10
IOSchedulingClass=idle
EOF
  cat > "$UNIT_DIR/${PROJECT}-backup.timer" <<EOF
[Unit]
Description=${PROJECT}: backup (${CAL})

[Timer]
OnCalendar=${CAL}
$([[ $INCREMENTAL == 1 ]] && echo "OnCalendar=$(full_calendar)")
Persistent=true
RandomizedDelaySec=5min

[Install]
WantedBy=timers.target
EOF
  systemctl daemon-reload && systemctl enable --now "${PROJECT}-backup.timer" >/dev/null || die "systemd did not take ${PROJECT}-backup.timer"
  # A timer already there takes its new calendar now, not at its next start.
  systemctl restart "${PROJECT}-backup.timer" >/dev/null 2>&1 || :
  [[ $INCREMENTAL == 1 ]] && say "  incremental backups, and a full one each ${FULL_DAY} at ${FULL_TIME}"
  say "  ${PROJECT}-backup.timer: ${CAL}, as ${RUN_USER}; keeps the newest ${KEEP}$([[ -n "$COPY_DIR" ]] && echo ", a copy in $COPY_DIR")"
  systemctl list-timers "${PROJECT}-backup.timer" --no-pager | sed -n '1,2p' | sed 's/^/  /'
  say "  run one now:   sudo systemctl start ${PROJECT}-backup.service"
  say "  last result:   $0 schedule show (journalctl -u ${PROJECT}-backup.service -n 30)"
}
show_schedule() {
  local latest
  say "Backups of $PROJECT in $BACKUP_DIR: the newest $KEEP kept$([[ -n "$COPY_DIR" ]] && echo ", each good one copied to $COPY_DIR")"
  if [[ $INCREMENTAL == 1 ]]; then say "  incremental backups at BACKUP_TIME, a full one each $FULL_DAY at $FULL_TIME (BACKUP_INCREMENTAL=0: every one full)"
  else say "  every scheduled backup full (BACKUP_INCREMENTAL=0)"; fi
  say "  BACKUP_TIME: $BACKUP_TIME ($(calendar_of "$BACKUP_TIME" 2>/dev/null || echo "not a time systemd knows"))"
  if command -v systemctl >/dev/null 2>&1 && systemctl cat "${PROJECT}-backup.timer" >/dev/null 2>&1; then
    say "  timer: $(systemctl is-enabled "${PROJECT}-backup.timer" 2>/dev/null), $(systemctl is-active "${PROJECT}-backup.timer" 2>/dev/null); $(systemctl show -p OnCalendar --value "${PROJECT}-backup.timer" 2>/dev/null | head -n1)"
    systemctl list-timers "${PROJECT}-backup.timer" --no-pager 2>/dev/null | sed -n '2p' | sed 's/^/  next: /'
    say "  the last run: $(systemctl show -p Result --value "${PROJECT}-backup.service" 2>/dev/null) ($(systemctl show -p ExecMainExitTimestamp --value "${PROJECT}-backup.service" 2>/dev/null || echo never))"
  else
    say "  timer: none (sudo $0 schedule 03:30 makes one)"
  fi
  latest="$(ls -1d "$BACKUP_DIR"/20[0-9][0-9]-*_* 2>/dev/null | grep -v '\.part$' | sort | tail -n1)"
  if [[ -n "$latest" ]]; then say "  latest backup: $(basename "$latest") $(cat "$latest/RESULT" 2>/dev/null)"; else say "  latest backup: none yet"; fi
}
if [[ $ACTION == timer ]]; then
  CAL="$(calendar_of "$BACKUP_TIME")" || die "BACKUP_TIME in .env is no time systemd knows: $BACKUP_TIME"
  install_timer
  exit 0
fi
if [[ $ACTION == schedule ]]; then
  case "$WHEN" in
    show) show_schedule; exit 0 ;;
    off)
      need_root "schedule off"
      systemctl disable --now "${PROJECT:?}-backup.timer" >/dev/null 2>&1 || :
      rm -f -- "${UNIT_DIR:?}/${PROJECT:?}-backup.timer" "${UNIT_DIR:?}/${PROJECT:?}-backup.service"
      systemctl daemon-reload >/dev/null 2>&1 || :
      say "No scheduled backups for $PROJECT now; those in $BACKUP_DIR stay. $0 schedule WHEN sets one again."
      exit 0 ;;
  esac
  CAL="$(calendar_of "$WHEN")" || die "\"$WHEN\" is no time systemd knows: 03:30, hourly, \"every 6h\", \"Mon 02:00\", weekly, or a calendar (systemd.time(7))"
  need_root "schedule \"$WHEN\""
  if [[ -n "$COPY_SET" ]]; then
    case "$COPY_SET" in /*) ;; *) die "--copy-dir is an absolute folder, on another disk than $BACKUP_DIR" ;; esac
    [[ "$(cd "$(dirname "$COPY_SET")" 2>/dev/null && pwd)" != "" ]] || die "no folder above $COPY_SET"
    COPY_DIR="$COPY_SET"
    env_put BACKUP_COPY_DIR "$COPY_SET"
  fi
  [[ -n "$KEEP_SET" ]] && env_put BACKUP_KEEP "$KEEP_SET"
  env_put BACKUP_TIME "$WHEN"
  BACKUP_TIME="$WHEN"
  install_timer
  exit 0
fi

# ============================================================================ open
if [[ $ACTION == open ]]; then
  [[ -d "$FROM" ]] || die "no backup at $FROM"
  is_encrypted "$FROM" || die "$FROM is not encrypted: use it as it is"
  [[ -n "$OPEN_TO" ]] || die "--open needs --to OUT"
  [[ ! -e "$OPEN_TO" || -z "$(ls -A "$OPEN_TO" 2>/dev/null)" ]] || die "$OPEN_TO is not empty"
  verify_dir "$FROM" || die "the backup does not verify"
  open_backup "$FROM" "$OPEN_TO"
  say "  opened: $OPEN_TO ($(wc -l < "$OPEN_TO/SHA256SUMS") files); remove it when done, it holds every secret of the stack"
  exit 0
fi

# What an incremental's list does not have (deleted, or now another kind of thing) goes from the restored volume.
PRUNE_PY='
import gzip, json, os, shutil, stat, sys
kind = lambda m: "d" if stat.S_ISDIR(m) else "l" if stat.S_ISLNK(m) else "f"
with gzip.open(sys.argv[1], "rt") as fh:
    listed = {e[0]: e[1] for e in map(json.loads, fh)}
for dirpath, dirnames, filenames in os.walk("/target", topdown=False):
    for name in filenames + dirnames:
        path = os.path.join(dirpath, name)
        arc = os.path.relpath(path, "/target")
        k = kind(os.lstat(path).st_mode)
        if listed.get(arc) != k:
            shutil.rmtree(path) if k == "d" else os.remove(path)
'

# ========================================================================= restore
if [[ $ACTION == restore ]]; then
  [[ -n "$FROM" && -d "$FROM" ]] || die "pass --from <backup directory>"
  FROM="$(cd "$FROM" && pwd)"
  # CHAIN: the backup asked for, then (an incremental) those it is built on, newest first.
  CHAIN=(); chain="$(chain_of "$FROM")" || die "$FROM is incremental, and a backup it is built on is not beside it ($(dirname "$FROM")): restore from a copy that has them all"
  mapfile -t CHAIN <<<"$chain"
  for i in "${!CHAIN[@]}"; do
    verify_dir "${CHAIN[$i]}" || die "the backup ${CHAIN[$i]} does not verify; not restoring from it"
  done
  PLAINS=()
  trap 'rm -rf ${PLAINS[@]+"${PLAINS[@]}"}' EXIT
  for i in "${!CHAIN[@]}"; do
    is_encrypted "${CHAIN[$i]}" || continue
    # Restored from a plain copy beside it, removed however the restore ends.
    plain="$(mktemp -d "$(dirname "$FROM")/.restore-XXXXXX")" || die "cannot make a folder to open the backup in"
    PLAINS+=("$plain")
    rmdir "$plain" && open_backup "${CHAIN[$i]}" "$plain"
    CHAIN[$i]="$plain"
  done
  FROM="${CHAIN[0]}"
  # The volumes it holds: whole, or as changes on a whole one further back.
  VOLUMES=()
  for a in "$FROM"/volumes/*.tar.gz; do
    [[ -f "$a" ]] || continue
    vol="$(basename "$a" .tar.gz)"; VOLUMES+=("${vol%.inc}")
  done
  "$ENGINE" image inspect "$HELPER" >/dev/null 2>&1 || die "$HELPER_MISSING"
  # The maintenance page's container mounts none of the data: it may stay up.
  if "$ENGINE" compose ps --services 2>/dev/null | grep -vx maintenance | grep -q .; then
    die "the stack is running. Stop it first: $ENGINE compose down   (volumes are kept)"
  fi
  say "Restoring from $FROM. This OVERWRITES the current volumes$([[ $WITH_CONFIG -eq 1 ]] && echo " and config")."
  if [[ $YES -eq 0 ]]; then
    read -r -p "Type RESTORE to continue: " answer; [[ "$answer" == "RESTORE" ]] || die "aborted"
  fi

  if [[ $WITH_CONFIG -eq 1 && -d "$FROM/config" ]]; then
    say "==> config (written through links, so files land where the live ones are)"
    cp "$FROM/config/.env" .env
    while IFS= read -r f; do
      rel="${f#"$FROM/config/stack-config/"}"; [[ "$rel" == traefik/maintenance.yml ]] && continue; mkdir -p "$CFG/$(dirname "$rel")"; cp -p "$f" "$CFG/$rel"
    done < <(find "$FROM/config/stack-config" -type f)
    for f in "$FROM"/config/compose/*; do
      [[ -f "$f" ]] || continue
      dst="$(tr ':' '\n' <<<"$(env_get COMPOSE_FILE)" | grep -F "/$(basename "$f")" | head -n1)"
      [[ -n "$dst" ]] && cp -p "$f" "$dst" && say "  $dst"
    done
  fi

  say "==> volumes (created exactly as compose defines them, then filled)"
  # A volume made otherwise than compose defines it now (in the engine's storage before DATA_DIR, or
  # bound elsewhere) would stop compose at its question: its data is replaced anyway, so it goes first.
  # A bound volume's folder stays; it is emptied and filled below.
  for vol in ${VOLUMES[@]+"${VOLUMES[@]}"} $([[ -f "$FROM/postgres.sql.gz" ]] && echo postgres); do
    "$ENGINE" volume rm "${PROJECT}_${vol}" >/dev/null 2>&1 || :
  done
  # Bound volumes need their folders before compose makes them.
  data_dir="$(env_get DATA_DIR)"
  if [[ -n "$data_dir" ]]; then
    for vol in $(sed -n 's/.*device: "\${DATA_DIR[^}]*}\/\([a-z0-9-]*\)".*/\1/p' docker-compose.yml 2>/dev/null); do mkdir -p "$data_dir/$vol" || die "cannot make $data_dir/$vol"; done
  fi
  "$ENGINE" compose up --no-start --no-build --pull never >/dev/null 2>&1 || die "$ENGINE compose up --no-start failed"
  for vol in ${VOLUMES[@]+"${VOLUMES[@]}"}; do
    # The whole archive, the newest at or before the backup asked for; then each one's changes, oldest first.
    start=-1
    for i in "${!CHAIN[@]}"; do [[ -f "${CHAIN[$i]}/volumes/$vol.tar.gz" ]] && { start=$i; break; }; done
    (( start >= 0 )) || die "restoring $vol failed: no backup in the chain has it whole"
    "$ENGINE" run --rm --pull never --network none --label arena.helper=1 -v "${PROJECT}_${vol}:/target" -v "${CHAIN[$start]}/volumes:/backup:ro" "$HELPER" \
      sh -c "find /target -mindepth 1 -delete && tar -xzpf /backup/${vol}.tar.gz --numeric-owner -C /target" || die "restoring $vol failed"
    for (( i = start - 1; i >= 0; i-- )); do
      [[ -f "${CHAIN[$i]}/volumes/$vol.inc.tar.gz" ]] || die "restoring $vol failed: ${CHAIN[$i]} has no changes of it"
      # What was gone by then (the list of files then) goes first; then what changed comes in.
      "$ENGINE" run --rm --pull never --network none --label arena.helper=1 -v "${PROJECT}_${vol}:/target" -v "${CHAIN[$i]}/volumes:/backup:ro" "$HELPER" \
        sh -c "python -c '$PRUNE_PY' /backup/${vol}.files.gz && tar -xzpf /backup/${vol}.inc.tar.gz --numeric-owner -C /target" || die "restoring $vol failed"
    done
    say "  restored  $vol$( (( start > 0 )) && echo "  (a full backup and $start incremental(s))")"
  done

  if [[ -f "$FROM/postgres.sql.gz" ]]; then
    say "==> the databases"
    # Postgres up, over TCP (the temporary server a first start runs listens on its socket only, and is shut down
    # when its setup is done: a restore into it is lost), however long its start takes: waited for while its log moves,
    # given up on after ARENA_PG_STALL seconds (default 30 min) without a new line.
    pg_wait() {
      local stall="${ARENA_PG_STALL:-1800}" last=$SECONDS prev="" line
      while :; do
        "$ENGINE" compose exec -T postgres pg_isready -h 127.0.0.1 -U "$PG_USER" -d postgres >/dev/null 2>&1 && return 0
        line="$("$ENGINE" compose logs --no-color --tail 40 postgres 2>/dev/null | grep -v -e FATAL -e 'starting up' -e 'in recovery mode' | tail -n1)"
        line="${line#* UTC \[*\] }"
        if [[ "$line" != "$prev" ]]; then prev=$line; last=$SECONDS; fi
        (( SECONDS - last >= stall )) && return 1
        sleep 2
      done
    }
    "$ENGINE" run --rm --pull never --network none --label arena.helper=1 -v "${PROJECT}_postgres:/target" "$HELPER" sh -c "find /target -mindepth 1 -delete"
    # With pitr.yml, Postgres archives its WAL through pgBackRest, whose stanza is the old cluster's: a restore makes a new
    # one, pgBackRest refuses its WAL, and its archiver brought Postgres down half way through. Restored without pitr.yml
    # (the same Postgres and data; no archiving), then pgBackRest starts again with a stanza of the new cluster's.
    CF_NOW="${COMPOSE_FILE:-$(env_get COMPOSE_FILE)}"
    PITR=0; [[ ":$CF_NOW:" == *":pitr.yml:"* ]] && PITR=1
    if [[ $PITR -eq 1 ]]; then
      COMPOSE_FILE="$(tr ':' '\n' <<<"$CF_NOW" | grep -vx 'pitr.yml' | paste -sd: -)"; export COMPOSE_FILE
      say "  pitr.yml: restored without its WAL archiving, which starts again afterwards"
    fi
    "$ENGINE" compose up -d --no-build --pull never postgres >/dev/null 2>&1 || die "postgres did not start"
    # Through compose: the project's own postgres, whatever the project is called.
    pg_wait || die "postgres did not come up in the emptied data folder (its log: $ENGINE compose logs postgres): run the restore again, it starts from an empty folder"
    zcat "$FROM/postgres.sql.gz" | "$ENGINE" compose exec -T postgres psql -q -U "$PG_USER" -d postgres >/dev/null 2>"$FROM/.restore-psql.log"
    rcs=("${PIPESTATUS[@]}")
    # SQL errors are not fatal (the dump's roles exist already in a new cluster: psql goes on and exits 0); a connection
    # that went away half way, or a dump that cannot be read, is: the data is not all there, and the restore is not done.
    if (( rcs[0] != 0 || rcs[1] != 0 )); then
      die "restoring postgres failed (reading the dump: ${rcs[0]}, psql: ${rcs[1]}; see $FROM/.restore-psql.log): the data folder is part way, and the restore run again starts it over from empty"
    fi
    # psql goes on after a statement fails and exits 0: a COPY that ran out of disk leaves the table short and the tables there.
    if grep -E -q 'CONTEXT: +COPY|No space left on device|could not (extend|write)|out of memory|server closed the connection|connection to server was lost|terminating connection' "$FROM/.restore-psql.log" 2>/dev/null; then
      die "restoring postgres met an error that leaves data out ($(grep -E -m1 'No space left|could not|out of memory|COPY|terminating|closed|lost' "$FROM/.restore-psql.log" | cut -c1-160)): see $FROM/.restore-psql.log; run the restore again, it starts over from an empty data folder"
    fi
    tables="$("$ENGINE" compose exec -T postgres psql -X -qAt -U "$PG_USER" -d llmapp -c "select count(*) from pg_tables where schemaname = 'public'" 2>/dev/null | head -n1)"
    [[ "$tables" == 0 ]] && die "restoring postgres ended with no tables in the app's database (see $FROM/.restore-psql.log): run the restore again"
    # A stop that gives it time to write its checkpoint after a big load: killed, the next start replays the whole load.
    "$ENGINE" compose stop -t "${ARENA_PG_STOP_SECS:-600}" postgres >/dev/null 2>&1
    say "  restored  postgres (people, chats, keys, credit, the ledger)"
    if [[ $PITR -eq 1 ]]; then
      # The archive of the cluster before is kept beside, never removed: its backups restore that cluster.
      repo="$BACKUP_DIR/pgbackrest"
      # The folder is Postgres's own in the container, and this host's user often cannot list it (made under umask 077):
      # one that cannot be listed holds an archive. It is renamed all the same, which its parent's owner may.
      if [[ -d "$repo" ]] && { ! ls -A "$repo" >/dev/null 2>&1 || [[ -n "$(ls -A "$repo" 2>/dev/null)" ]]; }; then
        aside="$repo-before-$(date +%Y%m%d-%H%M%S)"
        { mv "$repo" "$aside" && mkdir -p "$repo"; } || die "could not keep pgBackRest's archive of the cluster before aside ($repo to $aside): move it yourself, then restore again"
        say "  pgBackRest's archive of the cluster before: $aside"
      fi
      COMPOSE_FILE="$CF_NOW"; export COMPOSE_FILE
      "$ENGINE" compose up -d --no-build --pull never postgres >/dev/null 2>&1 || die "postgres did not start with pitr.yml"
      pg_wait || die "postgres did not come up with pitr.yml"
      "$ENGINE" compose exec -T -u root postgres chown postgres:postgres /pgbackrest >/dev/null 2>&1
      if why="$("$ENGINE" compose exec -T -u postgres postgres pgbackrest --stanza=arena stanza-create 2>&1)"; then
        say "  pgBackRest: a new stanza for the restored cluster (take a full backup: backup.sh --pitr full)"
      else
        say "  pgBackRest: the stanza could not be made, so no WAL is archived until it is:"
        grep -E 'ERROR|HINT|[Ee]rror' <<<"$why" | head -n 4 | sed 's/^/    /'
        say "    put that right (its log: /var/log/pgbackrest in the postgres container), then: backup.sh --pitr full"
      fi
      "$ENGINE" compose stop -t "${ARENA_PG_STOP_SECS:-600}" postgres >/dev/null 2>&1
    fi
  fi
  # The files are not the ones the last backup listed: the next backup is a full one.
  { [[ -d "$BACKUP_DIR" ]] && : > "$BACKUP_DIR/.restored"; } 2>/dev/null || :
  say ""; say "Done. Start the stack: $ENGINE compose up -d"
  exit 0
fi

# ========================================================================== backup
command -v "$ENGINE" >/dev/null || die "$ENGINE not found"
[[ -f .env ]] || die "no .env in $ROOT"
check_keep
own_dir "$BACKUP_DIR"
if [[ -n "$KEY_FILE" ]]; then
  need_key "BACKUP_KEY_FILE is set"
  # Inside deploy/ (config/ is copied) or BACKUP_DIR, the key would travel with the backups it opens.
  key_at="$(readlink -f "$KEY_FILE")"
  for apart in "$ROOT" "$BACKUP_DIR" ${COPY_DIR:+"$COPY_DIR"}; do
    [[ "$key_at" == "$(readlink -f "$apart")"/* ]] && die "BACKUP_KEY_FILE ($KEY_FILE) is inside $apart: it would travel with the backups it opens. Keep it apart (/root, a vault)."
  done
fi
exec 9>"$BACKUP_DIR/.backup.lock"
flock -n 9 || die "another backup is running"

good_full_today() {
  local d
  for d in "$BACKUP_DIR/$(date +%Y-%m-%d)"_*; do
    [[ -d "$d" && -z "$(manifest_get "$d" base)" && "$(head -n1 "$d/RESULT" 2>/dev/null)" == ok ]] && return 0
  done
  return 1
}
# The backup to build an incremental on: the newest one, when it and all it is built on ended well, list their files,
# are of this project and the same key, and the full one under them is a week old at most. Else why not, in WHY.
find_base() {
  local d chain full started
  BASE=""; FULL_STAMP=""; WHY="there is no backup yet"
  d="$(latest_backup)"; [[ -n "$d" ]] || return 1
  [[ ! -e "$BACKUP_DIR/.restored" ]] || { WHY="the data was restored since the last one"; return 1; }
  chain="$(chain_of "$d")" || { WHY="a backup the last one is built on is gone"; return 1; }
  while IFS= read -r full; do
    [[ "$(head -n1 "$full/RESULT" 2>/dev/null)" == ok ]] || { WHY="$(basename "$full") did not end well"; return 1; }
  done <<<"$chain"
  full="$(tail -n1 <<<"$chain")"
  [[ "$(manifest_get "$d" lists)" == 1 ]] || { WHY="the last one lists no files (an earlier release's)"; return 1; }
  [[ "$(manifest_get "$d" project | awk '{print $1}')" == "$PROJECT" ]] || { WHY="the last one is another project's"; return 1; }
  if [[ -n "$KEY_FILE" ]]; then
    [[ "$(manifest_get "$d" encrypted)" == *"sha256 $(key_id)" ]] || { WHY="the last one is not encrypted with this key"; return 1; }
  else
    ! is_encrypted "$d" || { WHY="the last one is encrypted, and there is no key now"; return 1; }
  fi
  started="$(date -d "$(manifest_get "$full" started)" +%s 2>/dev/null)" || { WHY="the full backup says no time"; return 1; }
  (( $(date +%s) - started < CHAIN_DAYS * 86400 )) || { WHY="the full backup is over $CHAIN_DAYS days old"; return 1; }
  BASE="$(basename "$d")"; FULL_STAMP="$(basename "$full")"
}
if [[ $KIND == full && ${BACKUP_SCHEDULED:-0} == 1 ]]; then KIND=scheduled; fi
if [[ $KIND == scheduled ]]; then
  KIND=incremental
  [[ $INCREMENTAL == 1 ]] || KIND=full
  [[ $KIND == incremental && "$(LC_ALL=C date +%a)" == "$FULL_DAY" ]] && ! good_full_today && KIND=full
fi
BASE=""; FULL_STAMP=""; WHY=""
if [[ $KIND == incremental ]]; then find_base || KIND=full; fi

# The folder is named in the host's local time; MANIFEST says when in UTC as well.
START=$(date +%s)
STAMP="$(date -d "@$START" +%Y-%m-%d_%H%M%S)"
OUT="$BACKUP_DIR/$STAMP"
mkdir -p "$OUT/volumes" "$OUT/config/compose" || die "cannot create $OUT"
LOG="$OUT/backup.log"
exec > >(tee -a "$LOG") 2>&1
FAILED=0
fail() { say "  FAILED: $*"; FAILED=$((FAILED+1)); }
UIDGID="$(id -u):$(id -g)"
# Rootless Podman: the container's root is this user here (its uid 1000 is another host uid).
[[ $ENGINE == podman ]] && UIDGID="0:0"

say "backup $STAMP ($KIND$([[ -n "$BASE" ]] && echo " on $BASE")) -> $OUT"
[[ -n "$WHY" && $KIND == full ]] && say "  full, not incremental: $WHY"

# ---- 1. configuration and credentials ---------------------------------------
say "==> config and credentials"
cp -L .env "$OUT/config/.env" || fail ".env"
IFS=':' read -r -a CFILES <<< "${COMPOSE_FILE:-$(env_get COMPOSE_FILE)}"
for f in "${CFILES[@]}"; do
  [[ -z "$f" ]] && continue
  [[ "$f" == /* ]] || f="$ROOT/$f"
  [[ -f "$f" ]] && cp -L "$f" "$OUT/config/compose/" || fail "compose file $f"
done
[[ ${#CFILES[@]} -eq 0 ]] && cp docker-compose.yml "$OUT/config/compose/"
cp -rL "$CFG" "$OUT/config/stack-config" 2>/dev/null || fail "config/ (a link that points nowhere?)"
# The maintenance page's route and files are of the moment (an upgrade takes its backup with the page up):
# restored, the route would answer every address with a page that is not running.
rm -rf "${OUT:?}/config/stack-config/maintenance" "${OUT:?}/config/stack-config/traefik/maintenance.yml"
{ git -C "$ROOT" rev-parse HEAD; git -C "$ROOT" status --short; } > "$OUT/config/git-state.txt" 2>/dev/null || true
git -C "$ROOT" diff > "$OUT/config/git-local-changes.patch" 2>/dev/null || true
say "  $(find "$OUT/config" -type f | wc -l) files (.env, $(ls "$OUT/config/compose" | wc -l) compose file(s), config/ with links followed)"

# ---- 2. the databases -----------------------------------------------------------
say "==> postgres"
if "$ENGINE" exec postgres pg_isready -U "$PG_USER" -d postgres >/dev/null 2>&1; then
  PACK="gzip -1"; command -v pigz >/dev/null 2>&1 && PACK="pigz -1"
  if "$ENGINE" exec postgres pg_dumpall -U "$PG_USER" --clean --if-exists | $PACK > "$OUT/postgres.sql.gz" \
     && zcat "$OUT/postgres.sql.gz" | tail -n 5 | grep -q "PostgreSQL database cluster dump complete"; then
    say "  postgres.sql.gz $(du -h "$OUT/postgres.sql.gz" | cut -f1) (pg_dumpall)"
  else
    fail "pg_dumpall"
  fi
else
  SKIP_VOLUMES="${SKIP_VOLUMES/ postgres / }"
  say "  postgres is not running: its volume is archived instead (the stack is presumably stopped, so the files are consistent)"
fi

# ---- 3. volumes -------------------------------------------------------------------
say "==> volumes"
SNAPSHOT_PY='
import collections, gzip, json, os, sqlite3, stat, sys, tarfile, tempfile, zlib
from concurrent.futures import ThreadPoolExecutor
src, out, listing = "/src", sys.argv[1], sys.argv[2]
previous = {}
if len(sys.argv) > 3:
    with gzip.open(sys.argv[3], "rt") as fh:
        for e in map(json.loads, fh): previous[e[0]] = e[1:]
companions = ("-wal", "-shm", "-journal")
kind = lambda m: "d" if stat.S_ISDIR(m) else "l" if stat.S_ISLNK(m) else "f"
def is_sqlite(p):
    # Only a regular file is opened: a pipe (the log of a server) would wait for ever for a writer.
    try:
        if not stat.S_ISREG(os.lstat(p).st_mode): return False
        with open(p, "rb") as fh: return fh.read(16) == b"SQLite format 3\x00"
    except OSError: return False
def mark(path, st):
    return [kind(st.st_mode), st.st_size, st.st_mtime_ns, st.st_ctime_ns, st.st_ino]

class Gzip:
    # gzip members of a megabyte each, compressed on several cores; what does not shrink (compressed already:
    # the logs, pictures) is stored as it is. Any gzip reads them as one file.
    def __init__(self, path):
        self.f, self.buf, self.n = open(path, "wb"), bytearray(), min(8, os.cpu_count() or 2)
        self.pool, self.queue = ThreadPoolExecutor(self.n), collections.deque()
    @staticmethod
    def pack(chunk):
        head = chunk[:65536]
        level = 0 if len(zlib.compress(head, 1)) > 0.95 * len(head) else 1
        return gzip.compress(chunk, level, mtime=0)
    def push(self, chunk):
        self.queue.append(self.pool.submit(self.pack, chunk))
        while len(self.queue) > 2 * self.n: self.f.write(self.queue.popleft().result())
    def write(self, data):
        self.buf += data
        while len(self.buf) >= 1 << 20:
            self.push(bytes(self.buf[: 1 << 20])); del self.buf[: 1 << 20]
        return len(data)
    def close(self):
        if self.buf or not self.queue: self.push(bytes(self.buf))
        while self.queue: self.f.write(self.queue.popleft().result())
        self.f.close()

n_sql = 0
packed, lines = Gzip(out), Gzip(listing)
with tarfile.open(fileobj=packed, mode="w|") as tar:
    for dirpath, dirnames, filenames in os.walk(src):
        dirnames.sort()
        rel = os.path.relpath(dirpath, src)
        if rel != ".":
            tar.add(dirpath, arcname=rel, recursive=False)
            lines.write((json.dumps([rel, "d"]) + "\n").encode())
        # A link to a folder is not walked into: taken as the link it is.
        for name in sorted(filenames + [d for d in dirnames if os.path.islink(os.path.join(dirpath, d))]):
            path = os.path.join(dirpath, name)
            arc = os.path.normpath(os.path.join(rel, name))
            if name.endswith(companions) and is_sqlite(path[: -len(next(c for c in companions if name.endswith(c)))]):
                continue  # folded into the snapshot of its database
            try: st = os.lstat(path)
            except OSError: continue
            sql = not stat.S_ISLNK(st.st_mode) and is_sqlite(path)
            now = mark(path, st)
            if sql and os.path.exists(path + "-wal"):
                now += mark(path, os.lstat(path + "-wal"))[1:]
            lines.write((json.dumps([arc] + now) + "\n").encode())
            if previous.get(arc) == now:
                continue
            if sql:
                with tempfile.NamedTemporaryFile(dir="/tmp", delete=False) as tmp:
                    tmp_path = tmp.name
                s = sqlite3.connect(f"file:{path}?mode=ro", uri=True, timeout=30)
                d = sqlite3.connect(tmp_path)
                s.backup(d); d.close(); s.close()
                info = tar.gettarinfo(path, arcname=arc)
                info.size = os.path.getsize(tmp_path)
                with open(tmp_path, "rb") as fh: tar.addfile(info, fh)
                os.unlink(tmp_path); n_sql += 1
            else:
                tar.add(path, arcname=arc, recursive=False)
packed.close(); lines.close()
print(n_sql)
'
HAVE_HELPER=1
"$ENGINE" image inspect "$HELPER" >/dev/null 2>&1 || { HAVE_HELPER=0; fail "$HELPER_MISSING"; }
# A backup stopped between a helper's create and its start left it (--rm removes only one that ran): gone first.
stale=$( { "$ENGINE" ps -aq --filter label=arena.helper=1 --filter status=created; "$ENGINE" ps -aq --filter label=arena.helper=1 --filter status=exited; } 2>/dev/null | sort -u)
# shellcheck disable=SC2086
[[ -z "$stale" ]] || "$ENGINE" rm -f $stale >/dev/null 2>&1 || :
for vol in $(compose_volumes); do
  [[ $HAVE_HELPER -eq 1 ]] || break
  case "$SKIP_VOLUMES" in *" $vol "*) continue ;; esac
  if [[ "$INCLUDE_LOGS" != 1 ]]; then case "$LOG_VOLUMES" in *" $vol "*) continue ;; esac; fi
  "$ENGINE" volume inspect "${PROJECT}_${vol}" >/dev/null 2>&1 || continue
  # Changes on the base's list of this volume; whole where it has none (a volume added since).
  tar="${vol}.tar.gz"; prev=""
  if [[ -n "$BASE" && -f "$BACKUP_DIR/$BASE/volumes/${vol}.files.gz" ]]; then
    tar="${vol}.inc.tar.gz"; prev=/out/.previous.gz; cp "$BACKUP_DIR/$BASE/volumes/${vol}.files.gz" "$OUT/volumes/.previous.gz"
  elif [[ -n "$BASE" && -f "$BACKUP_DIR/$BASE/volumes/${vol}.files.gz.enc" ]]; then
    tar="${vol}.inc.tar.gz"; prev=/out/.previous.gz; open_stream "$BACKUP_DIR/$BASE/volumes/${vol}.files.gz.enc" > "$OUT/volumes/.previous.gz"
  fi
  files="${vol}.files.gz"
  n_sql=$("$ENGINE" run --rm --pull never --network none --label arena.helper=1 -v "${PROJECT}_${vol}:/src" -v "$OUT/volumes:/out" "$HELPER" \
          sh -c "python -c '$SNAPSHOT_PY' /out/$tar /out/$files $prev && chown ${UIDGID} /out/$tar /out/$files && chmod 600 /out/$tar /out/$files" 2>>"$LOG")
  rc=$?
  rm -f "$OUT/volumes/.previous.gz"
  if [[ $rc -eq 0 && -s "$OUT/volumes/$tar" ]]; then
    printf '  %-22s %7s%s%s\n' "$vol" "$(du -h "$OUT/volumes/$tar" | cut -f1)" "$([[ -n "$prev" ]] && echo "  changes")" \
      "$([[ "${n_sql:-0}" -gt 0 ]] && echo "  (${n_sql} SQLite database(s) via online backup)")"
  else
    fail "volume $vol"
  fi
done

# ---- 3b. encrypted, with BACKUP_KEY_FILE ---------------------------------------------
ENCRYPTED=""
if [[ -n "$KEY_FILE" ]]; then
  say "==> encrypting each file (AES-256, key $(key_id))"
  if tar -czf "$OUT/config.tar.gz" -C "$OUT" config && rm -rf "$OUT/config"; then
    while IFS= read -r f; do seal_file "$f" || fail "encrypting ${f#"$OUT/"}"; done < <(find "$OUT" -type f -name '*.gz')
    ENCRYPTED="aes-256-cbc, pbkdf2 sha256 200000 rounds; key BACKUP_KEY_FILE, sha256 $(key_id)"
  else
    fail "config/ into config.tar.gz"
  fi
fi

# ---- 4. manifest, checksums, verify ----------------------------------------------
{
  echo "backup: $STAMP"
  echo "kind: $KIND"
  echo "lists: 1"
  if [[ -n "$BASE" ]]; then echo "base: $BASE"; echo "full: $FULL_STAMP"; fi
  echo "started: $(date -u -d "@$START" +%Y-%m-%dT%H:%M:%SZ)"
  echo "host: $(hostname)"
  echo "project: $PROJECT   domain: $(env_get DOMAIN)"
  echo "commit: $(git -C "$ROOT" rev-parse --short HEAD 2>/dev/null)"
  echo "services running: $("$ENGINE" compose ps --services 2>/dev/null | tr '\n' ' ')"
  echo "include logs: $INCLUDE_LOGS"
  echo "engine: $ENGINE"
  echo "restore: $ROOT/scripts/backup.sh$([[ $ENGINE == podman ]] && echo " --podman") --restore --from $OUT [--with-config]"
  [[ -n "$ENCRYPTED" ]] && echo "encrypted: $ENCRYPTED"
} > "$OUT/MANIFEST"
(cd "$OUT" && find . -type f ! -name SHA256SUMS ! -name backup.log ! -name RESULT ! -name .restore-psql.log -printf '%P\n' | sort \
  | xargs -d '\n' -n1 -P "$JOBS" sha256sum | sort -k2 > SHA256SUMS)
if verify_dir "$OUT"; then say "==> verified: $(wc -l < "$OUT/SHA256SUMS") files match their checksums"; else fail "verification"; fi
chmod -R go-rwx "$OUT"

RESULT="ok"; [[ $FAILED -gt 0 ]] && RESULT="FAILED ($FAILED problem(s))"
echo "$RESULT" > "$OUT/RESULT"
[[ $FAILED -eq 0 && -z "$BASE" ]] && rm -f "$BACKUP_DIR/.restored"

# ---- 5. second copy on another disk, verified there ---------------------------------
# Copied under a .part name and renamed only once its checksums match, so a
# half-written copy is never taken for a backup. A failed copy fails the run
# (the timer shows it) but does not taint the backup itself.
COPY="none"
if [[ -n "$COPY_DIR" && $FAILED -eq 0 ]]; then
  say "==> second copy -> $COPY_DIR"
  COPY="ok"
  # Oldest first, and only those the copy does not have yet: an incremental there needs all it is built on.
  while IFS= read -r d; do
    name="$(basename "$d")"
    [[ -f "$COPY_DIR/$name/SHA256SUMS" ]] && continue
    if mkdir -p "$COPY_DIR" && chmod 700 "$COPY_DIR" && rm -rf "$COPY_DIR/$name.part" \
       && cp -a "$d" "$COPY_DIR/$name.part" && verify_dir "$COPY_DIR/$name.part" && mv "$COPY_DIR/$name.part" "$COPY_DIR/$name"; then
      say "  verified: $COPY_DIR/$name"
    else
      COPY="FAILED"; say "  FAILED: second copy to $COPY_DIR"; break
    fi
  done < <(chain_of "$OUT" | tac)
fi
printf '%s  %-8s %6s  %ss  %s%s\n' "$STAMP" "$RESULT" "$(du -sh "$OUT" | cut -f1)" "$(( $(date +%s) - START ))" "$OUT" \
  "$([[ $COPY != none ]] && echo "  copy $COPY")" >> "$BACKUP_DIR/history.log"

# ---- 6. retention: only after a good backup ----------------------------------------
prune() {   # prune <dir>: point latest at this backup and keep the newest KEEP
  local dir=$1 old
  local -a all
  ln -sfn "$STAMP" "$dir/latest"
  mapfile -t all < <(ls -1d "$dir"/20[0-9][0-9]-*_* 2>/dev/null | grep -v '\.part$' | sort)
  if (( ${#all[@]} > KEEP )); then
    local -a need
    mapfile -t need < <(needed_by "${all[@]:${#all[@]}-KEEP}")
    for old in "${all[@]:0:${#all[@]}-KEEP}"; do
      printf '%s\n' "${need[@]}" | grep -qxF "$old" && continue   # a kept incremental is built on it
      rm -rf "$old" && say "  removed old backup $old"
    done
  fi
}
if [[ $FAILED -eq 0 ]]; then
  prune "$BACKUP_DIR"
  [[ $COPY == ok ]] && prune "$COPY_DIR"
fi
say "backup $RESULT: $OUT ($(du -sh "$OUT" | cut -f1), $(( $(date +%s) - START ))s)"
[[ $COPY != none ]] && say "second copy $COPY: $COPY_DIR/$STAMP"
[[ $FAILED -eq 0 && $COPY != FAILED ]]
