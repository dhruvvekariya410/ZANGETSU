#!/usr/bin/env bash
# Builds ZANGETSU (if missing), reopens the existing tab if already running,
# or starts the live local Cockpit UI on http://127.0.0.1:3737/.
set -e
cd "$(dirname "$0")"

# GNOME custom shortcuts and .desktop launchers do not source ~/.bashrc.
if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$PATH"
fi

PORT=3737
for arg in "$@"; do
  case "$arg" in
    port=*) PORT="${arg#port=}" ;;
  esac
done
URL="http://127.0.0.1:${PORT}/"

# If already listening on the port, just open the browser tab instead of failing.
if (exec 3<>"/dev/tcp/127.0.0.1/${PORT}") 2>/dev/null; then
  exec 3>&-
  command -v xdg-open >/dev/null 2>&1 && xdg-open "$URL" >/dev/null 2>&1 &
  exit 0
fi

if [ ! -x dist/app/zangetsu-cli ] || [ ! -x dist/app/ZangetsuCore ]; then
  ./run.sh --build-only >>/tmp/zangetsu-ui.log 2>&1
fi

if [ -t 1 ]; then
  exec ./dist/app/zangetsu-cli ui --open "$@"
else
  nohup ./dist/app/zangetsu-cli ui --open "$@" >>/tmp/zangetsu-ui.log 2>&1 </dev/null &
fi
