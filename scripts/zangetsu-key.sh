#!/usr/bin/env bash
# Reliable GNOME / Zorin OS global keyboard shortcut handler for ZANGETSU.
# Ensures DOTNET_ROOT, PATH, DISPLAY, and logging are always present even when
# launched directly by gnome-settings-daemon (which does not source ~/.bashrc).
set -u

ACTION="${1:-open}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
LOG="/tmp/zangetsu-shortcut.log"

export HOME="${HOME:-/home/$(id -un)}"
if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$PATH"
fi
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"
export DISPLAY="${DISPLAY:-:0}"

notify() {
  local title="$1" body="$2"
  command -v notify-send >/dev/null 2>&1 && notify-send -a "ZANGETSU" "$title" "$body" 2>/dev/null || true
}

echo "[$(date '+%F %T')] action=$ACTION display=${DISPLAY:-} session=${XDG_SESSION_TYPE:-}" >>"$LOG"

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
    exec "$ROOT/ui.sh" --app >>"$LOG" 2>&1
    ;;
  listen)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" listen 2>&1 || true)"
      echo "  listen -> $OUT" >>"$LOG"
      notify "ZANGETSU" "Listening…"
    else
      echo "  listen FAILED: core not running" >>"$LOG"
      notify "ZANGETSU" "Core isn't running — press Shift+Ctrl+Alt+O first."
    fi
    ;;
  brief)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" brief 2>&1 || true)"
      echo "  brief -> $OUT" >>"$LOG"
      notify "ZANGETSU Briefing" "${OUT:-No briefing text.}"
    else
      notify "ZANGETSU" "Core isn't running — press Shift+Ctrl+Alt+O first."
    fi
    ;;
  mode|stop|toggle)
    if ensure_core; then
      OUT="$("$ROOT/dist/app/zangetsu-cli" stop 2>&1 || true)"
      echo "  mode -> $OUT" >>"$LOG"
      if echo "$OUT" | grep -qiE "^SHIKAI|standby: ON|halted mode"; then
        notify "ZANGETSU · SHIKAI" "Standby mode active (actions paused)."
      elif echo "$OUT" | grep -qi "BANKAI"; then
        notify "ZANGETSU · BANKAI" "Full active mode unleashed!"
      else
        notify "ZANGETSU" "${OUT:-Mode toggled.}"
      fi
    else
      notify "ZANGETSU" "Core isn't running — press Super+Alt+O first."
    fi
    ;;
  *)
    echo "Usage: $0 {open|listen|brief|mode}" >>"$LOG"
    exit 2
    ;;
esac
