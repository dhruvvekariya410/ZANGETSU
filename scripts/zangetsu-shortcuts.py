#!/usr/bin/env python3
"""
Configure and verify ZANGETSU global shortcuts in GNOME / Zorin OS.
Defaults:
  open   -> <Super><Alt>o  (focus/open ZANGETSU without changing mode)
  listen -> <Super><Alt>z  (start voice listening)
  mode   -> <Super><Alt>c  (toggle SHIKAI <-> BANKAI)
  look   -> <Super><Alt>x  (look at screen / summary)
"""
import argparse
import ast
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BASE = "org.gnome.settings-daemon.plugins.media-keys"
SCHEMA = "org.gnome.settings-daemon.plugins.media-keys.custom-keybinding"
SLOTS = [
    ("zangetsu-open", "open", "ZANGETSU Open", "<Super><Alt>o"),
    ("zangetsu-listen", "listen", "ZANGETSU Listen", "<Super><Alt>z"),
    ("zangetsu-mode", "mode", "ZANGETSU Toggle SHIKAI/BANKAI", "<Super><Alt>c"),
    ("zangetsu-look", "look", "ZANGETSU Look at Screen", "<Super><Alt>x"),
]


def ensure_session_env() -> None:
    uid = os.getuid()
    os.environ.setdefault("XDG_RUNTIME_DIR", f"/run/user/{uid}")
    os.environ.setdefault("DISPLAY", ":0")
    if "DBUS_SESSION_BUS_ADDRESS" not in os.environ:
        bus = Path(os.environ["XDG_RUNTIME_DIR"]) / "bus"
        if bus.exists():
            os.environ["DBUS_SESSION_BUS_ADDRESS"] = f"unix:path={bus}"


def get_paths() -> list[str]:
    raw = subprocess.check_output(["gsettings", "get", BASE, "custom-keybindings"], text=True).strip()
    raw = raw.replace("@as ", "")
    return list(ast.literal_eval(raw)) if raw and raw != "[]" else []


def gsd_running() -> bool:
    for name in ("gsd-media-keys", "gnome-shell"):
        if subprocess.run(["pgrep", "-x", name], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode == 0:
            return True
    return False


def apply_shortcuts(bindings: dict[str, str]) -> dict:
    ensure_session_env()
    wrapper = str(ROOT / "scripts" / "zangetsu-key.sh")
    if shutil.which("gsettings") is None:
        return {"ok": False, "reason": "gsettings not found (non-GNOME desktop).", "fallbackRecommended": True}
    try:
        paths = get_paths()
    except Exception as exc:
        return {"ok": False, "reason": f"gsettings unavailable: {exc}", "fallbackRecommended": True}

    kept = [p for p in paths if not any(tag in p for tag in ("/zangetsu-", "/itachi-"))]
    saved = {}
    for slot, action, name, default_bind in SLOTS:
        bind = (bindings.get(action) or default_bind).strip()
        p = f"/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/{slot}/"
        kept.append(p)
        cmd = f"{wrapper} {action}"
        subprocess.check_call(["gsettings", "set", f"{SCHEMA}:{p}", "name", name])
        subprocess.check_call(["gsettings", "set", f"{SCHEMA}:{p}", "command", cmd])
        subprocess.check_call(["gsettings", "set", f"{SCHEMA}:{p}", "binding", bind])
        got = subprocess.check_output(["gsettings", "get", f"{SCHEMA}:{p}", "binding"], text=True).strip().strip("'")
        saved[action] = {"binding": got, "command": cmd, "path": p}

    gval = "[" + ", ".join(f"'{p}'" for p in kept) + "]"
    subprocess.check_call(["gsettings", "set", BASE, "custom-keybindings", gval])
    return {"ok": True, "bindings": saved, "gsdRunning": gsd_running()}


def check_shortcuts() -> dict:
    ensure_session_env()
    wrapper = ROOT / "scripts" / "zangetsu-key.sh"
    res = {
        "session": os.environ.get("XDG_SESSION_TYPE", ""),
        "display": os.environ.get("DISPLAY", ""),
        "wrapperExists": wrapper.exists(),
        "wrapperExecutable": os.access(wrapper, os.X_OK),
        "hasGsettings": shutil.which("gsettings") is not None,
        "hasXdotool": shutil.which("xdotool") is not None,
        "gsdRunning": gsd_running(),
        "bindings": {},
        "recentLog": [],
    }
    if res["hasGsettings"]:
        try:
            paths = get_paths()
            res["registeredPaths"] = [p for p in paths if "/zangetsu-" in p]
            for slot, action, _, _ in SLOTS:
                p = f"/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/{slot}/"
                if p in paths:
                    b = subprocess.check_output(["gsettings", "get", f"{SCHEMA}:{p}", "binding"], text=True).strip().strip("'")
                    c = subprocess.check_output(["gsettings", "get", f"{SCHEMA}:{p}", "command"], text=True).strip().strip("'")
                    res["bindings"][action] = {"binding": b, "command": c}
        except Exception as exc:
            res["gsettingsError"] = str(exc)

    log_file = Path("/tmp/zangetsu-shortcut.log")
    if log_file.exists():
        res["recentLog"] = log_file.read_text(errors="replace").splitlines()[-10:]
    res["ok"] = bool(res["wrapperExecutable"] and (len(res["bindings"]) == 4 or res["hasXdotool"]))
    return res


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--apply", action="store_true")
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--open-bind", default="")
    ap.add_argument("--listen-bind", default="")
    ap.add_argument("--mode-bind", default="")
    ap.add_argument("--look-bind", default="")
    args = ap.parse_args()

    if args.apply:
        out = apply_shortcuts({
            "open": args.open_bind,
            "listen": args.listen_bind,
            "mode": args.mode_bind,
            "look": args.look_bind,
        })
        print(json.dumps(out))
        return 0 if out.get("ok") else 1
    out = check_shortcuts()
    print(json.dumps(out))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
