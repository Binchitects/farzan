#!/bin/sh
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# One llama-server with one model, outside the app's list of models: the embedder's and the reranker's.
#
#   small.sh NAME FILE [llama-server's options ...]
#
# It waits for the model's file, which the app fetches, and runs llama-server while the model is in its working hours:
# /presets/closed (the app writes it) names the models that are outside theirs, one a line. Outside them llama-server is
# stopped, so the model is out of memory and nothing on the stack's network can ask it; it starts again when they begin.
#
# llama-server is stopped with TERM, and killed when it has not ended within SMALL_DRAIN seconds (15).
set -u
name=${1:?small.sh NAME FILE [options]} file=${2:?small.sh NAME FILE [options]}
shift 2
closed=/presets/closed
drain=${SMALL_DRAIN:-15}
tick=${SMALL_TICK:-5}

shut() { grep -qxF -- "$name" "$closed" 2>/dev/null; }

halt() {
  kill -TERM "$pid" 2>/dev/null
  i=0
  while kill -0 "$pid" 2>/dev/null && [ "$i" -lt "$drain" ]; do sleep 1; i=$((i + 1)); done
  if kill -0 "$pid" 2>/dev/null; then
    echo "small: llama-server did not stop within ${drain} s; killing it"
    kill -KILL "$pid" 2>/dev/null
  fi
  wait "$pid" 2>/dev/null
  pid=
}

pid=
trap 'if [ -n "$pid" ]; then halt; fi; exit 0' TERM INT
said=
while true; do
  if [ ! -f "$file" ]; then
    [ "$said" = file ] || echo "small: waiting for $file"
    said=file
    sleep "$tick"
    continue
  fi
  if shut; then
    [ "$said" = closed ] || echo "small: $name is outside its working hours; not running"
    said=closed
    sleep "$tick"
    continue
  fi
  said=
  echo "small: starting $name"
  /app/llama-server -m "$file" --alias "$name" --host 0.0.0.0 --port 8080 "$@" &
  pid=$!
  while kill -0 "$pid" 2>/dev/null; do
    sleep "$tick"
    if shut; then
      echo "small: $name's working hours ended; stopping llama-server"
      halt
      continue 2
    fi
  done
  wait "$pid"; code=$?
  pid=
  echo "small: llama-server exited ($code); starting again in $tick s"
  sleep "$tick"
done
