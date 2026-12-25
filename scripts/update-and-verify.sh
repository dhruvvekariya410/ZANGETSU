#!/usr/bin/env bash
# ZANGETSU one-command updater & non-interactive verifier for Linux (Zorin OS / X11).
# Pulls zorin-fix, rebuilds/reinstalls, runs live checks with timings, and saves /tmp/zangetsu-verify.txt.
set -u

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
REPORT="/tmp/zangetsu-verify.txt"
: >"$REPORT"

PASS_COUNT=0
WARN_COUNT=0
FAIL_COUNT=0

log() { printf '%s\n' "$*" | tee -a "$REPORT"; }
pass() { PASS_COUNT=$((PASS_COUNT + 1)); log "[PASS] $*"; }
warn() { WARN_COUNT=$((WARN_COUNT + 1)); log "[WARN] $*"; }
fail() { FAIL_COUNT=$((FAIL_COUNT + 1)); log "[FAIL] $*"; }

now_ms() { python3 -c 'import time; print(int(time.time()*1000))'; }

if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$HOME/.local/bin:$PATH"
fi
if [ -z "${XDG_RUNTIME_DIR:-}" ] && [ -d "/run/user/$(id -u)" ]; then
  export XDG_RUNTIME_DIR="/run/user/$(id -u)"
fi
export DISPLAY="${DISPLAY:-:0}"

log "=== ZANGETSU Update & Verify ($(date '+%F %T')) ==="
log "Repo: $ROOT"
log "Display: ${DISPLAY:-unset}  Session: ${XDG_SESSION_TYPE:-unset}"
if command -v pactl >/dev/null 2>&1; then
  AEC_CLEAN=0
  while read -r mid mname margs; do
    if [ "${mname:-}" = "module-echo-cancel" ] && { [ -z "${margs:-}" ] || printf '%s' "$margs" | grep -qi "zangetsu_aec"; }; then
      pactl unload-module "$mid" >/dev/null 2>&1 && AEC_CLEAN=$((AEC_CLEAN + 1)) || true
    fi
  done < <(pactl list modules short 2>/dev/null || true)
  [ "$AEC_CLEAN" -gt 0 ] && log "Cleaned up $AEC_CLEAN stale echo-cancel virtual mic module(s)."
fi
log ""

# ---------------------------------------------------------------------------
# 1. Pull zorin-fix and reinstall (non-interactive)
# ---------------------------------------------------------------------------
t0="$(now_ms)"
if [ "${ZANGETSU_SKIP_PULL:-0}" = "1" ]; then
  warn "Git pull skipped (ZANGETSU_SKIP_PULL=1)"
else
  REMOTE="origin"
  if git -C "$ROOT" remote | grep -qx "fork"; then
    REMOTE="fork"
  fi
  log "Pulling branch zorin-fix from remote '$REMOTE'..."
  if git -C "$ROOT" fetch "$REMOTE" zorin-fix >>"$REPORT" 2>&1 \
     && git -C "$ROOT" checkout zorin-fix >>"$REPORT" 2>&1 \
     && git -C "$ROOT" pull --ff-only "$REMOTE" zorin-fix >>"$REPORT" 2>&1; then
    pass "Git updated to zorin-fix ($(git -C "$ROOT" rev-parse --short HEAD)) ($(( $(now_ms) - t0 )) ms)"
  else
    fail "Could not pull zorin-fix from $REMOTE ($(( $(now_ms) - t0 )) ms)"
  fi
fi

t0="$(now_ms)"
if [ "${ZANGETSU_SKIP_REBUILD:-0}" = "1" ]; then
  warn "Reinstall/rebuild skipped (ZANGETSU_SKIP_REBUILD=1)"
else
  log "Running scripts/install-linux.sh --rebuild..."
  if bash "$ROOT/scripts/install-linux.sh" --rebuild >>"$REPORT" 2>&1; then
    pass "Reinstalled ZANGETSU ($(( $(now_ms) - t0 )) ms)"
  else
    fail "install-linux.sh --rebuild failed ($(( $(now_ms) - t0 )) ms)"
  fi
fi
log ""

# ---------------------------------------------------------------------------
# 2. X11 session & required packages
# ---------------------------------------------------------------------------
t0="$(now_ms)"
SESSION="${XDG_SESSION_TYPE:-}"
if [ "$SESSION" = "x11" ]; then
  pass "X11 session active (XDG_SESSION_TYPE=x11)"
elif [ "$SESSION" = "wayland" ]; then
  fail "Session is Wayland (XDG_SESSION_TYPE=wayland); switch to Zorin on Xorg at login for full X11 vision/control"
else
  if command -v xdotool >/dev/null 2>&1 && xdotool getdisplaygeometry >/dev/null 2>&1; then
    warn "XDG_SESSION_TYPE is '${SESSION:-unset}', but X11 display $DISPLAY is reachable"
  else
    fail "No active X11 session detected on DISPLAY=${DISPLAY:-unset}"
  fi
fi

MISSING_REQ=()
MISSING_OPT=()
for bin in xdotool python3; do
  command -v "$bin" >/dev/null 2>&1 || MISSING_REQ+=("$bin")
done
for bin in wmctrl maim scrot tesseract pactl notify-send unzip; do
  command -v "$bin" >/dev/null 2>&1 || MISSING_OPT+=("$bin")
done
for mod in PIL Xlib; do
  python3 -c "import $mod" >/dev/null 2>&1 || MISSING_REQ+=("python3-$mod")
done
if ! python3 -c "import gi; gi.require_version('Gtk','3.0'); gi.require_version('WebKit2','4.1'); from gi.repository import Gtk, WebKit2" >/dev/null 2>&1; then
  MISSING_OPT+=("gir1.2-gtk-3.0/gir1.2-webkit2-4.1")
fi
if ! python3 -c "import gi; gi.require_version('Atspi','2.0'); from gi.repository import Atspi" >/dev/null 2>&1 \
   && ! python3 -c "import pyatspi" >/dev/null 2>&1; then
  MISSING_OPT+=("python3-pyatspi/gir1.2-atspi-2.0")
fi
if [ ${#MISSING_REQ[@]} -gt 0 ]; then
  fail "Missing required tools/modules: ${MISSING_REQ[*]}"
else
  pass "Core X11/Python requirements present ($(( $(now_ms) - t0 )) ms)"
fi
if [ ${#MISSING_OPT[@]} -gt 0 ]; then
  warn "Optional packages missing (${MISSING_OPT[*]}). Install with: sudo apt install -y xdotool wmctrl maim scrot imagemagick tesseract-ocr python3-gi gir1.2-gtk-3.0 gir1.2-webkit2-4.1 python3-cairo python3-pil python3-xlib python3-pyatspi gir1.2-atspi-2.0 pulseaudio-utils libnotify-bin unzip"
else
  pass "All optional desktop, vision, AT-SPI, GTK/WebKit2 & audio packages present"
fi

# Check lazy 3D GLB default + Retreat Sword + zero duplicate meshes (no eager module import)
if python3 - "$ROOT/src/Zangetsu.Cli/ui/index.html" <<'PY'
import sys
html = open(sys.argv[1], encoding="utf-8").read()
assert '<script type="module">' not in html.lower()
assert 'settings["sword.mode"] || "3d"' in html
assert 'window.ensureZangetsu3D = function' in html
assert 'id="btn-retreat"' in html
assert 'duplicateMeshesAdded: 0' in html
assert 'id="tools-drawer"' in html
PY
then
  pass "UI uses lazy 3D GLB default, Retreat Sword, 0 duplicate meshes & Tools drawer"
else
  fail "UI 3D/Retreat/Drawer check failed"
fi
log ""

# ---------------------------------------------------------------------------
# 3. Screenshot capture speed & size (cold + warm via persistent helper)
# ---------------------------------------------------------------------------
t0="$(now_ms)"
VISION_OUT="$(python3 - "$ROOT/scripts/zangetsu-vision.py" <<'PY'
import base64, json, subprocess, sys, time
helper = sys.argv[1]
proc = subprocess.Popen(
    [sys.executable, helper],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True
)
def call(payload):
    t = time.perf_counter()
    proc.stdin.write(json.dumps(payload) + "\n")
    proc.stdin.flush()
    line = proc.stdout.readline()
    ms = (time.perf_counter() - t) * 1000.0
    if not line:
        err = proc.stderr.read().strip()
        raise RuntimeError(f"Vision helper exited unexpectedly: {err}")
    d = json.loads(line)
    return d, ms
try:
    c1, m1 = call({"op": "capture", "maxWidth": 1280, "quality": 70, "shm": True})
    c2, m2 = call({"op": "capture", "maxWidth": 1280, "quality": 70, "shm": True})
    try:
        proc.stdin.write(json.dumps({"op": "quit"}) + "\n")
        proc.stdin.flush()
    except Exception:
        pass
    if not c2.get("ok"):
        print(json.dumps({"ok": False, "error": c2.get("error", "unknown"), "cold_ms": round(m1, 1), "warm_ms": round(m2, 1)}))
    else:
        raw = base64.b64decode(c2.get("jpegB64", ""))
        valid_jpg = len(raw) >= 2 and raw[0] == 0xFF and raw[1] == 0xD8
        print(json.dumps({
            "ok": bool(valid_jpg),
            "method": c2.get("method", "unknown"),
            "size": f"{c2.get('imgW', 0)}x{c2.get('imgH', 0)}",
            "bytes": len(raw),
            "cold_ms": round(m1, 1),
            "warm_ms": round(m2, 1),
            "path": c2.get("shmPath", ""),
            "title": c2.get("activeTitle", ""),
        }))
finally:
    proc.terminate()
    try: proc.wait(timeout=2)
    except Exception: proc.kill()
PY
)"
if [ -n "$VISION_OUT" ] && python3 -c 'import json,sys; d=json.loads(sys.argv[1]); sys.exit(0 if d.get("ok") else 1)' "$VISION_OUT" 2>/dev/null; then
  V_SUMMARY="$(python3 -c 'import json,sys; d=json.loads(sys.argv[1]); print("method=%s size=%s bytes=%s cold=%sms warm=%sms" % (d["method"], d["size"], d["bytes"], d["cold_ms"], d["warm_ms"]))' "$VISION_OUT")"
  V_WARM="$(python3 -c 'import json,sys; d=json.loads(sys.argv[1]); print(1 if float(d["warm_ms"])<=120 else 0)' "$VISION_OUT")"
  if [ "$V_WARM" = "1" ]; then
    pass "Screenshot capture verified ($V_SUMMARY, under 120ms target)"
  else
    warn "Screenshot capture works but warm time > 120ms ($V_SUMMARY)"
  fi
else
  fail "Screenshot capture failed: ${VISION_OUT:-no output}"
fi
log ""

# ---------------------------------------------------------------------------
# 4. Real Gemini vision request (if GEMINI_API_KEY is available)
# ---------------------------------------------------------------------------
if [ -n "${GEMINI_API_KEY:-}" ] && [ -f "/dev/shm/zangetsu-vision.jpg" ]; then
  t0="$(now_ms)"
  GEM_OUT="$(python3 - <<'PY'
import base64, json, os, time, urllib.request, urllib.error
key = os.environ["GEMINI_API_KEY"].strip()
img = base64.b64encode(open("/dev/shm/zangetsu-vision.jpg", "rb").read()).decode("ascii")
model = os.environ.get("ZANGETSU_VISION_MODEL", "gemini-flash-latest")
body = {
    "model": model,
    "messages": [{
        "role": "user",
        "content": [
            {"type": "text", "text": "Reply in one short sentence: what is visible in this screenshot?"},
            {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{img}"}},
        ],
    }],
    "max_tokens": 80,
}
req = urllib.request.Request(
    "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
    data=json.dumps(body).encode("utf-8"),
    headers={"Authorization": f"Bearer {key}", "Content-Type": "application/json"},
)
t = time.perf_counter()
try:
    with urllib.request.urlopen(req, timeout=20) as resp:
        data = json.loads(resp.read().decode("utf-8"))
        ms = (time.perf_counter() - t) * 1000.0
        txt = data["choices"][0]["message"]["content"].strip().replace("\n", " ")[:140]
        print(json.dumps({"ok": True, "model": model, "ms": round(ms, 1), "answer": txt}))
except Exception as e:
    ms = (time.perf_counter() - t) * 1000.0
    print(json.dumps({"ok": False, "ms": round(ms, 1), "error": str(e)}))
PY
)"
  if python3 -c 'import json,sys; d=json.loads(sys.argv[1]); sys.exit(0 if d.get("ok") else 1)' "$GEM_OUT" 2>/dev/null; then
    G_DESC="$(python3 -c 'import json,sys; d=json.loads(sys.argv[1]); print("model=%s time=%sms answer=%r" % (d["model"], d["ms"], d["answer"]))' "$GEM_OUT")"
    pass "Gemini vision request succeeded ($G_DESC)"
  else
    fail "Gemini vision request failed: $GEM_OUT"
  fi
else
  CLI_BIN="$ROOT/dist/app/zangetsu-cli"
  if [ -x "$CLI_BIN" ] && "$CLI_BIN" status 2>/dev/null | python3 -c 'import json,sys; d=json.load(sys.stdin); sys.exit(0 if d.get("keys") else 1)' 2>/dev/null; then
    CLOUD_ON="$("$CLI_BIN" settings.get key=mind.cloud 2>/dev/null | tr -d '[:space:]"')"
    if [ "$CLOUD_ON" = "true" ]; then
      t0="$(now_ms)"
      ASK_OUT="$(timeout 35 "$CLI_BIN" ask "Look at my screen and reply in one short sentence." 2>&1 || true)"
      ASK_MS="$(( $(now_ms) - t0 ))"
      if [ -n "$ASK_OUT" ] && ! echo "$ASK_OUT" | grep -qiE "offline|error|not set|no key"; then
        pass "Gemini vision via zangetsu-cli ask (${ASK_MS} ms): $(echo "$ASK_OUT" | tr '\n' ' ' | cut -c1-140)"
      else
        warn "Gemini vision via zangetsu-cli ask returned (${ASK_MS} ms): $(echo "$ASK_OUT" | tr '\n' ' ' | cut -c1-140)"
      fi
    else
      warn "Gemini vision request skipped (Online AI is OFF in Settings; set GEMINI_API_KEY or enable Online AI in Settings)"
    fi
  else
    warn "Gemini vision request skipped (set GEMINI_API_KEY env var or add a Gemini key in ZANGETSU Settings to test live vision)"
  fi
fi
log ""

# ---------------------------------------------------------------------------
# 5. X11 key mapping & hotkey delivery in a small test window
# ---------------------------------------------------------------------------
t0="$(now_ms)"
KEY_OUT="$(timeout 20 python3 - <<'PY'
import subprocess, sys, time
from Xlib import X, XK, display

EXPECTED = ["Return", "Escape", "Tab", "Left", "Right", "Up", "Down", "F5", "BackSpace", "Delete"]
d = display.Display()
screen = d.screen()
win = screen.root.create_window(
    120, 120, 260, 120, 1, screen.root_depth,
    background_pixel=screen.white_pixel,
    event_mask=X.KeyPressMask | X.ExposureMask | X.FocusChangeMask,
)
win.set_wm_name("ZANGETSU KeyTest")
win.map()
d.sync()
wid = str(win.id)

try:
    subprocess.run(["xdotool", "windowactivate", "--sync", wid], check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=5)
    subprocess.run(["xdotool", "windowfocus", "--sync", wid], check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=5)
    # Drain any stale events
    while d.pending_events():
        d.next_event()

    bad = []
    for k in EXPECTED:
        r = subprocess.run(
            ["xdotool", "key", "--clearmodifiers", "--delay", "25", "--window", wid, k],
            capture_output=True, text=True, timeout=5,
        )
        err = (r.stderr or "").strip()
        if r.returncode != 0 or "no such key name" in err.lower() or "unknown" in err.lower():
            bad.append(f"{k}: {err or r.returncode}")

    ks_names = {
        XK.XK_Return: "Return",
        XK.XK_Escape: "Escape",
        XK.XK_Tab: "Tab",
        XK.XK_Left: "Left",
        XK.XK_Right: "Right",
        XK.XK_Up: "Up",
        XK.XK_Down: "Down",
        XK.XK_F5: "F5",
        XK.XK_BackSpace: "BackSpace",
        XK.XK_Delete: "Delete",
    }
    d.sync()
    got = []
    deadline = time.time() + 2.0
    while len(got) < len(EXPECTED) and time.time() < deadline:
        if d.pending_events():
            ev = d.next_event()
            if ev.type == X.KeyPress:
                ks = d.keycode_to_keysym(ev.detail, 0)
                got.append(ks_names.get(ks) or XK.keysym_to_string(ks) or f"ks:{ks}")
        else:
            time.sleep(0.02)

    ok = (not bad) and (got == EXPECTED)
    print(f"OK={int(ok)} got={len(got)}/{len(EXPECTED)} bad={bad} keys={got}")
finally:
    win.destroy()
    d.sync()
PY
)"
if echo "$KEY_OUT" | grep -q "^OK=1 "; then
  pass "X11 key delivery test verified ($KEY_OUT, $(( $(now_ms) - t0 )) ms)"
else
  fail "X11 key delivery test failed (${KEY_OUT:-no output}, $(( $(now_ms) - t0 )) ms)"
fi
log ""

# ---------------------------------------------------------------------------
# 6. GNOME bindings + zangetsu-key.sh direct & synthetic trigger (WARN only)
# ---------------------------------------------------------------------------
t0="$(now_ms)"
SC_JSON="$(python3 "$ROOT/scripts/zangetsu-shortcuts.py" --check 2>/dev/null || echo '{}')"
SC_COUNT="$(python3 -c 'import json,sys; d=json.loads(sys.argv[1]); print(len(d.get("bindings", {})))' "$SC_JSON" 2>/dev/null || echo 0)"
GSD_ON="$(python3 -c 'import json,sys; d=json.loads(sys.argv[1]); print(int(bool(d.get("gsdRunning"))))' "$SC_JSON" 2>/dev/null || echo 0)"
if [ "$SC_COUNT" -ge 4 ]; then
  pass "GNOME gsettings bindings registered ($SC_COUNT/4, gsdRunning=$GSD_ON)"
else
  warn "GNOME gsettings bindings registered: $SC_COUNT/4 (gsdRunning=$GSD_ON; X11 grab fallback applies when running)"
fi

LOG_FILE="/tmp/zangetsu-shortcut.log"
BEFORE_LINES=0
[ -f "$LOG_FILE" ] && BEFORE_LINES="$(wc -l <"$LOG_FILE")"
if bash "$ROOT/scripts/zangetsu-key.sh" test >>"$REPORT" 2>&1; then
  AFTER_LINES="$(wc -l <"$LOG_FILE" 2>/dev/null || echo 0)"
  if [ "$AFTER_LINES" -gt "$BEFORE_LINES" ]; then
    pass "zangetsu-key.sh test ran directly and logged to $LOG_FILE"
  else
    warn "zangetsu-key.sh test exited 0, but no new lines appeared in $LOG_FILE"
  fi
else
  fail "zangetsu-key.sh test exited non-zero"
fi

# Best-effort synthetic xdotool trigger for mode toggle (WARN only if GNOME ignores synthetic keys).
CLI="$ROOT/dist/app/zangetsu-cli"
CORE="$ROOT/dist/app/ZangetsuCore"
if [ "$GSD_ON" = "1" ] && [ -x "$CLI" ] && "$CLI" status >/dev/null 2>&1; then
  BEFORE_MODE="$("$CLI" status 2>/dev/null | grep -oE 'halted[^,}]*' | head -n 1 || true)"
  BEFORE_TRIG="$(wc -l <"$LOG_FILE" 2>/dev/null || echo 0)"
  xdotool key --clearmodifiers super+alt+c >/dev/null 2>&1 || true
  sleep 1.0
  AFTER_TRIG="$(wc -l <"$LOG_FILE" 2>/dev/null || echo 0)"
  AFTER_MODE="$("$CLI" status 2>/dev/null | grep -oE 'halted[^,}]*' | head -n 1 || true)"
  if [ "$AFTER_TRIG" -gt "$BEFORE_TRIG" ]; then
    pass "Synthetic xdotool super+alt+c triggered shortcut handler"
    if [ -n "$BEFORE_MODE" ] && [ "$BEFORE_MODE" != "$AFTER_MODE" ]; then
      "$CLI" stop >/dev/null 2>&1 || true
      log "  (Restored original mode after synthetic shortcut test)"
    fi
  else
    warn "Synthetic xdotool super+alt+c did not fire GNOME binding (normal on Xorg/Mutter security; test pressing Super+Alt+C physically)"
  fi
else
  warn "Synthetic xdotool GNOME trigger skipped (gsdRunning=$GSD_ON or core not yet running)"
fi
log ""

# ---------------------------------------------------------------------------
# 7. Idle memory (ZangetsuCore + UI bridge/app)
# ---------------------------------------------------------------------------
STARTED_TEMP=0
if [ -x "$CORE" ] && ! "$CLI" status >/dev/null 2>&1; then
  nohup "$CORE" >>/tmp/zangetsu-core.log 2>&1 </dev/null &
  TEMP_CORE_PID=$!
  STARTED_TEMP=1
  for _ in $(seq 1 25); do
    "$CLI" status >/dev/null 2>&1 && break
    sleep 0.2
  done
  sleep 1.0
fi

MEM_OUT="$(python3 - <<'PY'
import subprocess
out = subprocess.check_output(["ps", "-eo", "pid,rss,comm,args"], text=True)
rows = []
total_kb = 0
for line in out.splitlines()[1:]:
    parts = line.split(None, 3)
    if len(parts) < 4:
        continue
    pid, rss, comm, args = parts
    if any(k in args for k in ("ZangetsuCore", "zangetsu-cli ui", "zangetsu-app.py", "zangetsu-vision.py", "zangetsu-killswitch.py", "zangetsu-hotkeys.py")):
        if "python3 - " in args:
            continue
        kb = int(rss)
        total_kb += kb
        rows.append((comm, round(kb / 1024.0, 1)))
print(f"TOTAL_MB={total_kb / 1024.0:.1f} PROCS={rows}")
PY
)"
TOTAL_MB="$(echo "$MEM_OUT" | sed -n 's/^TOTAL_MB=\([0-9.]*\).*/\1/p')"
if [ -n "$TOTAL_MB" ] && [ "$TOTAL_MB" != "0.0" ]; then
  UNDER="$(python3 -c 'import sys; print(1 if float(sys.argv[1]) <= 500.0 else 0)' "$TOTAL_MB")"
  if [ "$UNDER" = "1" ]; then
    pass "Idle memory: ${TOTAL_MB} MB (<= 500 MB target) — $MEM_OUT"
  else
    warn "Idle memory: ${TOTAL_MB} MB (> 500 MB target) — $MEM_OUT"
  fi
else
  warn "No ZANGETSU processes detected for memory measurement ($MEM_OUT)"
fi

if [ "$STARTED_TEMP" = "1" ]; then
  kill "${TEMP_CORE_PID:-}" >/dev/null 2>&1 || true
fi

log ""
log "=== Summary: PASS=$PASS_COUNT WARN=$WARN_COUNT FAIL=$FAIL_COUNT ==="
log "Report saved to $REPORT"
[ "$FAIL_COUNT" -eq 0 ]
