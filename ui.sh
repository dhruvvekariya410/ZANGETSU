#!/usr/bin/env bash
# Builds ITACHI (if missing) and launches the live local Cockpit UI on http://127.0.0.1:3737/
set -e
cd "$(dirname "$0")"
if [ ! -x dist/app/itachi-cli ] || [ ! -x dist/app/ItachiCore ]; then
  ./run.sh --build-only
fi
exec ./dist/app/itachi-cli ui --open "$@"
