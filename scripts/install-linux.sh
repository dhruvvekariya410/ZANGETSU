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

chmod +x "$ROOT/run.sh" "$ROOT/ui.sh" "$ROOT/scripts/install-linux.sh" "$ROOT/scripts/zangetsu-key.sh" "$ROOT/scripts/zangetsu-app.py" "$ROOT/scripts/zangetsu-shortcuts.py" "$ROOT/scripts/zangetsu-hotkeys.py" "$ROOT/scripts/zangetsu-killswitch.py" "$ROOT/scripts/zangetsu-vision.py" 2>/dev/null || true

# Install convenient ~/.local/bin/zangetsu command
mkdir -p "$HOME/.local/bin"
cat > "$HOME/.local/bin/zangetsu" <<EOF
#!/usr/bin/env bash
exec "$ROOT/ui.sh" --app "\$@"
EOF
chmod +x "$HOME/.local/bin/zangetsu"

# Auto-bind GNOME / Zorin custom keyboard shortcuts (<Super><Alt>o/z/c/x) cleanly
if command -v python3 >/dev/null 2>&1 && [ -f "$ROOT/scripts/zangetsu-shortcuts.py" ]; then
  python3 "$ROOT/scripts/zangetsu-shortcuts.py" --apply || echo "Note: GNOME gsettings shortcuts not applied (X11 grab fallback will handle hotkeys when running)."
fi

# Fetch local VAD + wake-word ("Zangetsu") models so voice can start on a clean install.
if [ "${ZANGETSU_SKIP_MODEL_DOWNLOAD:-0}" != "1" ] && [ -x "$ROOT/scripts/get-models.sh" -o -f "$ROOT/scripts/get-models.sh" ]; then
  chmod +x "$ROOT/scripts/get-models.sh" 2>/dev/null || true
  echo "Checking local VAD & wake-word models (small)..."
  bash "$ROOT/scripts/get-models.sh" small || echo "Warning: could not download voice models (check internet); run ./scripts/get-models.sh small later."
fi

echo "ZANGETSU desktop app installed! Launch it from your app menu, Desktop icon, 'zangetsu', or $ROOT/ui.sh"
echo "Install required X11 control, fast vision, accessibility, audio & native window packages with:"
echo "  sudo apt install -y xdotool wmctrl maim scrot imagemagick tesseract-ocr python3-gi gir1.2-gtk-3.0 gir1.2-webkit2-4.1 python3-cairo python3-mss python3-pil python3-xlib python3-pyatspi gir1.2-atspi-2.0 pulseaudio-utils libnotify-bin unzip"
