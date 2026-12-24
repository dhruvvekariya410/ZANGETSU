#!/usr/bin/env bash
# Reliable GNOME / Zorin OS global keyboard shortcut handler for ZANGETSU.
# Exports DISPLAY, XAUTHORITY, XDG_RUNTIME_DIR, DBUS_SESSION_BUS_ADDRESS, and PATH
# so triggers from gsd-media-keys or X11 fallback never fail silently, and logs exit codes.
set -u

ACTION="${1:-open}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
LOG="/tmp/zangetsu-shortcut.log"

export HOME="${HOME:-/home/$(id -un)}"
if [ -z "${XDG_RUNTIME_DIR:-}" ] && [ -d "/run/user/$(id -u)" ]; then
  export XDG_RUNTIME_DIR="/run/user/$(id -u)"
fi
export DISPLAY="${DISPLAY:-:0}"
if [ -z "${DBUS_SESSION_BUS_ADDRESS:-}" ] && [ -n "${XDG_RUNTIME_DIR:-}" ] && [ -S "${XDG_RUNTIME_DIR}/bus" ]; then
  export DBUS_SESSION_BUS_ADDRESS="unix:path=${XDG_RUNTIME_DIR}/bus"
fi
if [ -z "${XAUTHORITY:-}" ]; then
  for cand in "$HOME/.Xauthority" "${XDG_RUNTIME_DIR}/gdm/Xauthority" /run/user/"$(id -u)"/.mutter-Xwaylandauth.*; do
    if [ -r "$cand" ]; then
      export XAUTHORITY="$cand"
      break
    fi
  done
fi
if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$HOME/.local/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:${PATH:-}"
else
  export PATH="$HOME/.local/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:${PATH:-}"
fi

trap 'RC=$?; echo "[$(date "+%F %T")] exit action=${ACTION} code=${RC}" >>"$LOG"' EXIT

notify() {
  local title="$1" body="$2"
  command -v notify-send >/dev/null 2>&1 && notify-send -a "ZANGETSU" "$title" "$body" 2>/dev/null || true
}

echo "[$(date '+%F %T')] trigger action=$ACTION display=${DISPLAY:-} xauth=${XAUTHORITY:-unset} dbus=${DBUS_SESSION_BUS_ADDRESS:-unset} session=${XDG_SESSION_TYPE:-}" >>"$LOG"

ensure_core() {
  local cli="$ROOT/dist/app/zangetsu-cli"
  local core="$ROOT/dist/app/ZangetsuCore"
  if "$cli" status >/dev/null 2>&1; then
    return 0
  fi
  if [ -x "$core" ]; then
    nohup "$core" >>/tmp/zangetsu-core.log 2>&1 </dev/null &
    for _ in $(seq 1 25); do
      if "$cli" status >/dev/null 2>&1; then
        return 0
      fi
      sleep 0.2
    done
  fi
  return 1
}

case "$ACTION" in
  open)
    "$ROOT/ui.sh" --app >>"$LOG" 2>&1
    exit $?
    ;;
  listen)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" listen 2>&1)"
      RC=$?
      echo "  listen (rc=$RC) -> $OUT" >>"$LOG"
      notify "ZANGETSU" "Listening…"
      exit $RC
    else
      echo "  listen FAILED: core not running" >>"$LOG"
      notify "ZANGETSU" "Core isn't running — press Super+Alt+O first."
      exit 1
    fi
    ;;
  look)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" screen.ocr 2>&1)"
      RC=$?
      echo "  look (rc=$RC) -> $OUT" >>"$LOG"
      TITLE="$(printf '%s' "$OUT" | python3 -c 'import json,sys
try:
 d=json.loads(sys.stdin.read()); print((d.get("title") or d.get("app") or d.get("note") or "Captured screen")[:120])
except Exception: print("Screen check done")' 2>/dev/null || echo "Screen check done")"
      notify "ZANGETSU · Screen" "$TITLE"
      exit $RC
    else
      echo "  look FAILED: core not running" >>"$LOG"
      notify "ZANGETSU" "Core isn't running — press Super+Alt+O first."
      exit 1
    fi
    ;;
  brief)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" brief 2>&1)"
      RC=$?
      echo "  brief (rc=$RC) -> $OUT" >>"$LOG"
      notify "ZANGETSU Briefing" "${OUT:-No briefing text.}"
      exit $RC
    else
      notify "ZANGETSU" "Core isn't running — press Super+Alt+O first."
      exit 1
    fi
    ;;
  mode|stop|toggle)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" stop 2>&1)"
      RC=$?
      echo "  mode (rc=$RC) -> $OUT" >>"$LOG"
      if echo "$OUT" | grep -qiE "^SHIKAI|standby: ON|halted mode"; then
        notify "ZANGETSU · SHIKAI" "Standby mode active (actions paused)."
      elif echo "$OUT" | grep -qi "BANKAI"; then
        notify "ZANGETSU · BANKAI" "Full active mode unleashed!"
      else
        notify "ZANGETSU" "${OUT:-Mode toggled.}"
      fi
      exit $RC
    else
      notify "ZANGETSU" "Core isn't running — press Super+Alt+O first."
      exit 1
    fi
    ;;
  test)
    notify "ZANGETSU · Shortcuts" "Shortcut wrapper fired cleanly."
    echo "  test -> OK" >>"$LOG"
    exit 0
    ;;
  *)
    echo "Usage: $0 {open|listen|look|brief|mode|test}" >>"$LOG"
    exit 2
    ;;
esac
