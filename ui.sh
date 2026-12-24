#!/usr/bin/env bash
# Launches ZANGETSU as a native standalone desktop app window (GTK3 + WebKit2GTK),
# falling back to frameless Chrome/Chromium/Brave --app mode if WebKit2GTK is missing.
# Reopening focuses the existing window and preserves the active SHIKAI / BANKAI mode.
set -e
ROOT="$(cd "$(dirname "$0")" && pwd)"
cd "$ROOT"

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
    --app|--no-app|--standby) ;;
    *) PASS_ARGS+=("$arg") ;;
  esac
done
URL="http://127.0.0.1:${PORT}/"

focus_existing_window() {
  if [ "${ZANGETSU_NO_FOCUS_EXISTING:-0}" = "1" ]; then
    return 1
  fi
  if command -v xdotool >/dev/null 2>&1; then
    local wid
    wid="$(xdotool search --class "Zangetsu" 2>/dev/null | head -n 1 || true)"
    if [ -n "$wid" ]; then
      xdotool windowactivate "$wid" 2>/dev/null || true
      return 0
    fi
  fi
  if command -v wmctrl >/dev/null 2>&1; then
    if wmctrl -lx 2>/dev/null | grep -qiE '\bZangetsu\.'; then
      wmctrl -xa "Zangetsu" 2>/dev/null || true
      return 0
    fi
  fi
  return 1
}

if focus_existing_window; then
  exit 0
fi

# Prefer the true native GTK3 + WebKit2GTK desktop app window (zero browser tabs).
if command -v python3 >/dev/null 2>&1 && [ -f "$ROOT/scripts/zangetsu-app.py" ]; then
  if python3 -c "import gi; gi.require_version('Gtk','3.0'); gi.require_version('WebKit2','4.1')" 2>/dev/null \
     || python3 -c "import gi; gi.require_version('Gtk','3.0'); gi.require_version('WebKit2','4.0')" 2>/dev/null; then
    nohup python3 "$ROOT/scripts/zangetsu-app.py" "port=${PORT}" >>/tmp/zangetsu-ui.log 2>&1 </dev/null &
    exit 0
  fi
fi

open_app_window() {
  if focus_existing_window; then
    return 0
  fi
  for bin in google-chrome chromium chromium-browser brave-browser microsoft-edge; do
    if command -v "$bin" >/dev/null 2>&1; then
      nohup "$bin" --app="$URL" --window-size=1280,820 --class=Zangetsu >/dev/null 2>&1 </dev/null &
      return 0
    fi
  done
  if command -v xdg-open >/dev/null 2>&1; then
    nohup xdg-open "$URL" >/dev/null 2>&1 </dev/null &
  fi
}

# If already listening on the port, focus/open the app window instead of resetting mode or failing.
if (exec 3<>"/dev/tcp/127.0.0.1/${PORT}") 2>/dev/null; then
  exec 3>&-
  open_app_window
  exit 0
fi

if [ ! -x dist/app/zangetsu-cli ] || [ ! -x dist/app/ZangetsuCore ]; then
  ./run.sh --build-only >>/tmp/zangetsu-ui.log 2>&1
fi

# Start bridge without forcing mode reset (fresh ZangetsuCore always starts in SHIKAI).
nohup ./dist/app/zangetsu-cli ui "${PASS_ARGS[@]}" >>/tmp/zangetsu-ui.log 2>&1 </dev/null &
for _ in $(seq 1 40); do
  if (exec 3<>"/dev/tcp/127.0.0.1/${PORT}") 2>/dev/null; then
    exec 3>&-
    break
  fi
  sleep 0.2
done
open_app_window
