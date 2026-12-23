#!/usr/bin/env bash
# Launches ZANGETSU as a standalone desktop app window (Chrome/Chromium/Brave --app mode)
# with fallback to xdg-open. Reuses the already-running local bridge on port 3737.
set -e
cd "$(dirname "$0")"

# GNOME custom shortcuts and .desktop launchers do not source ~/.bashrc.
if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$PATH"
fi

PORT=3737
PASS_ARGS=()
for arg in "$@"; do
  case "$arg" in
    port=*) PORT="${arg#port=}"; PASS_ARGS+=("$arg") ;;
    --app|--no-app) ;;
    *) PASS_ARGS+=("$arg") ;;
  esac
done
URL="http://127.0.0.1:${PORT}/"

open_app_window() {
  for bin in google-chrome chromium chromium-browser brave-browser microsoft-edge; do
    if command -v "$bin" >/dev/null 2>&1; then
      nohup "$bin" --app="$URL" --window-size=1260,790 --class=Zangetsu >/dev/null 2>&1 </dev/null &
      return 0
    fi
  done
  if command -v xdg-open >/dev/null 2>&1; then
    nohup xdg-open "$URL" >/dev/null 2>&1 </dev/null &
  fi
}

# If already listening on the port, just open the app window instead of failing.
if (exec 3<>"/dev/tcp/127.0.0.1/${PORT}") 2>/dev/null; then
  exec 3>&-
  open_app_window
  exit 0
fi

if [ ! -x dist/app/zangetsu-cli ] || [ ! -x dist/app/ZangetsuCore ]; then
  ./run.sh --build-only >>/tmp/zangetsu-ui.log 2>&1
fi

# Start bridge without letting zangetsu-cli launch a plain browser tab, then open --app window.
nohup ./dist/app/zangetsu-cli ui "${PASS_ARGS[@]}" >>/tmp/zangetsu-ui.log 2>&1 </dev/null &
for _ in $(seq 1 40); do
  if (exec 3<>"/dev/tcp/127.0.0.1/${PORT}") 2>/dev/null; then
    exec 3>&-
    break
  fi
  sleep 0.2
done
open_app_window
