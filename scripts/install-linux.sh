#!/usr/bin/env bash
# Installs ZANGETSU as a clickable Linux/Zorin OS desktop app:
#   - Builds dist/app/ZangetsuCore and dist/app/zangetsu-cli (if missing or --rebuild)
#   - Installs app menu launcher + Desktop icon
#   - Automatically binds Shift+Ctrl+Alt+O / Z / X / C in GNOME/Zorin Settings
#   - Extracts local sound.zip MP3s into gitignored data/sounds/ if found
#   - Optional --autostart starts ZangetsuCore quietly at login
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$PATH"
fi

REBUILD=0
AUTOSTART=0
SOUND_ZIP=""
while [ $# -gt 0 ]; do
  case "$1" in
    --rebuild) REBUILD=1 ;;
    --autostart) AUTOSTART=1 ;;
    --sounds) shift; SOUND_ZIP="${1:-}" ;;
  esac
  shift || true
done

chmod +x "$ROOT/run.sh" "$ROOT/ui.sh" "$ROOT/scripts/install-linux.sh" 2>/dev/null || true

if [ "$REBUILD" -eq 1 ] || [ ! -x "$ROOT/dist/app/ZangetsuCore" ] || [ ! -x "$ROOT/dist/app/zangetsu-cli" ]; then
  echo "Building ZANGETSU..."
  rm -rf "$ROOT/dist/app"
  "$ROOT/run.sh" --build-only
fi

# Generate & install app icon
if command -v python3 >/dev/null 2>&1 && [ ! -f "$ROOT/assets/zangetsu.png" ]; then
  python3 "$ROOT/scripts/make-icon.py"
fi
ICON_DIR="$HOME/.local/share/icons/hicolor/256x256/apps"
mkdir -p "$ICON_DIR"
ICON_PATH="$ICON_DIR/zangetsu.png"
if [ -f "$ROOT/assets/zangetsu.png" ]; then
  cp "$ROOT/assets/zangetsu.png" "$ICON_PATH"
fi

# Extract optional local transformation MP3s (kept strictly inside gitignored data/sounds/)
if [ -z "$SOUND_ZIP" ] && [ -f "$HOME/Downloads/sound.zip" ]; then
  SOUND_ZIP="$HOME/Downloads/sound.zip"
fi
if [ -n "$SOUND_ZIP" ] && [ -f "$SOUND_ZIP" ] && command -v unzip >/dev/null 2>&1; then
  mkdir -p "$ROOT/data/sounds"
  unzip -jo "$SOUND_ZIP" "*.mp3" "*.wav" -d "$ROOT/data/sounds" >/dev/null 2>&1 || true
  echo "Installed local transformation sound clips into $ROOT/data/sounds"
fi

# Extract optional local 3D GLB sword models from ~/Downloads (kept strictly inside gitignored data/swords/)
if command -v unzip >/dev/null 2>&1; then
  extract_sword() {
    local zip="$1" slot="$2"
    [ -f "$zip" ] || return 0
    local tmp
    tmp="$(mktemp -d)"
    unzip -jo "$zip" "*.glb" -d "$tmp" >/dev/null 2>&1 || true
    local glb
    glb="$(find "$tmp" -maxdepth 1 -type f -name '*.glb' | head -n 1)"
    if [ -n "$glb" ]; then
      mkdir -p "$ROOT/data/swords"
      mv -f "$glb" "$ROOT/data/swords/${slot}.glb"
      echo "Installed local 3D sword model: data/swords/${slot}.glb"
    fi
    rm -rf "$tmp"
  }
  extract_sword "$HOME/Downloads/original_zangetsu_-_bleach.zip" "sealed"
  extract_sword "$HOME/Downloads/zangetsu_-_bleach.zip" "shikai"
  extract_sword "$HOME/Downloads/bankai__tensa_zangetsu_-_bleach.zip" "bankai"
fi

# App menu launcher
APP_DIR="$HOME/.local/share/applications"
mkdir -p "$APP_DIR"
DESKTOP_FILE="$APP_DIR/zangetsu.desktop"
cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Type=Application
Name=ZANGETSU
Comment=Personal Intelligence System (Shikai / Bankai)
Exec=$ROOT/ui.sh --app
Icon=$ICON_PATH
Terminal=false
Categories=Utility;Development;
StartupWMClass=Zangetsu
EOF
chmod +x "$DESKTOP_FILE"

# Desktop shortcut
if [ -d "$HOME/Desktop" ]; then
  cp "$DESKTOP_FILE" "$HOME/Desktop/ZANGETSU.desktop"
  chmod +x "$HOME/Desktop/ZANGETSU.desktop"
  command -v gio >/dev/null 2>&1 && gio set "$HOME/Desktop/ZANGETSU.desktop" metadata::trusted true 2>/dev/null || true
fi

command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APP_DIR" 2>/dev/null || true

# Optional autostart core silently on login
if [ "$AUTOSTART" -eq 1 ]; then
  mkdir -p "$HOME/.config/autostart"
  cat > "$HOME/.config/autostart/zangetsu.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=ZANGETSU Core
Exec=$ROOT/dist/app/ZangetsuCore
Terminal=false
X-GNOME-Autostart-enabled=true
EOF
  echo "Enabled ZANGETSU Core autostart."
fi

# Auto-bind GNOME / Zorin custom keyboard shortcuts cleanly via gsettings
if command -v gsettings >/dev/null 2>&1 && command -v python3 >/dev/null 2>&1; then
  if gsettings get org.gnome.settings-daemon.plugins.media-keys custom-keybindings >/dev/null 2>&1; then
    python3 - "$ROOT" <<'PY'
import ast, subprocess, sys
root = sys.argv[1]
base = "org.gnome.settings-daemon.plugins.media-keys"
schema_item = "org.gnome.settings-daemon.plugins.media-keys.custom-keybinding"
desired = [
    ("zangetsu-open", "ZANGETSU Open", f"{root}/ui.sh --app", "<Shift><Control><Alt>o"),
    ("zangetsu-listen", "ZANGETSU Listen", f"{root}/dist/app/zangetsu-cli listen", "<Shift><Control><Alt>z"),
    ("zangetsu-brief", "ZANGETSU Briefing", f"{root}/dist/app/zangetsu-cli brief", "<Shift><Control><Alt>x"),
    ("zangetsu-mode", "ZANGETSU Toggle SHIKAI/BANKAI", f"{root}/dist/app/zangetsu-cli stop", "<Shift><Control><Alt>c"),
]
raw = subprocess.check_output(["gsettings", "get", base, "custom-keybindings"]).decode().strip()
raw = raw.replace("@as ", "")
paths = list(ast.literal_eval(raw)) if raw and raw != "[]" else []
# Remove stale ITACHI/ZANGETSU slots we created earlier
kept = []
for p in paths:
    if any(tag in p for tag in ("/zangetsu-", "/itachi-")):
        continue
    kept.append(p)
for slot, name, cmd, bind in desired:
    p = f"/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/{slot}/"
    kept.append(p)
    subprocess.check_call(["gsettings", "set", f"{schema_item}:{p}", "name", name])
    subprocess.check_call(["gsettings", "set", f"{schema_item}:{p}", "command", cmd])
    subprocess.check_call(["gsettings", "set", f"{schema_item}:{p}", "binding", bind])
subprocess.check_call(["gsettings", "set", base, "custom-keybindings", str(kept)])
print("Configured GNOME/Zorin shortcuts: Shift+Ctrl+Alt+O / Z / X / C ->", root)
PY
  fi
fi

echo "ZANGETSU desktop app installed! Launch it from your app menu, Desktop icon, or $ROOT/ui.sh"
echo "Optional (for full BANKAI X11 cursor, OCR clicking & minimized screen reading on 'Zorin Desktop on Xorg'):"
echo "  sudo apt install -y xdotool wmctrl scrot tesseract-ocr python3-gi gir1.2-gtk-3.0 python3-cairo"
