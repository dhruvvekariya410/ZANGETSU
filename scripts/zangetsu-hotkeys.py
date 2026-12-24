#!/usr/bin/env python3
"""
Lightweight X11 passive key-grab fallback for ZANGETSU.
Started ONLY when GNOME gsd-media-keys isn't running or the owner enables X11 grab fallback.
Reads binding config from argv/env and triggers scripts/zangetsu-key.sh or prints STOP on Ctrl+Alt+End.
"""
import os
import signal
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
KEY_SH = str(ROOT / "scripts" / "zangetsu-key.sh")


def parse_combo(dpy, XK, X, combo: str):
    mods = 0
    key_name = None
    for part in combo.replace("<", "").replace(">", "+").split("+"):
        p = part.strip()
        if not p:
            continue
        low = p.lower()
        if low in ("ctrl", "control"):
            mods |= X.ControlMask
        elif low == "alt":
            mods |= X.Mod1Mask
        elif low == "shift":
            mods |= X.ShiftMask
        elif low in ("super", "win", "meta"):
            mods |= X.Mod4Mask
        else:
            key_name = p
    if not key_name:
        return None
    sym = XK.string_to_keysym(key_name)
    if sym == 0 and len(key_name) == 1:
        sym = XK.string_to_keysym(key_name.lower())
    if sym == 0:
        return None
    kc = dpy.keysym_to_keycode(sym)
    return (mods, kc) if kc else None


def main() -> int:
    try:
        from Xlib import X, XK, display
    except Exception as exc:
        print(f"XLIB_UNAVAILABLE: {exc}", file=sys.stderr)
        return 3

    signal.signal(signal.SIGINT, signal.SIG_DFL)
    signal.signal(signal.SIGTERM, signal.SIG_DFL)

    try:
        dpy = display.Display()
    except Exception as exc:
        print(f"DISPLAY_UNAVAILABLE: {exc}", file=sys.stderr)
        return 4

    root = dpy.screen().root
    combos = {
        os.environ.get("ZANGETSU_BIND_OPEN", "<Super><Alt>o"): ("sh", "open"),
        os.environ.get("ZANGETSU_BIND_LISTEN", "<Super><Alt>z"): ("sh", "listen"),
        os.environ.get("ZANGETSU_BIND_MODE", "<Super><Alt>c"): ("sh", "mode"),
        os.environ.get("ZANGETSU_BIND_LOOK", "<Super><Alt>x"): ("sh", "look"),
        "Control+Alt+End": ("stop", "Ctrl+Alt+End"),
    }

    lock_masks = (0, X.LockMask, X.Mod2Mask, X.LockMask | X.Mod2Mask)
    bound = {}
    for combo, act in combos.items():
        parsed = parse_combo(dpy, XK, X, combo)
        if not parsed:
            continue
        mods, kc = parsed
        for lm in lock_masks:
            try:
                root.grab_key(kc, mods | lm, True, X.GrabModeAsync, X.GrabModeAsync)
            except Exception:
                pass
        bound[(kc, mods)] = act

    dpy.sync()
    print(f"READY {len(bound)}", flush=True)

    clean_mask = ~(X.LockMask | X.Mod2Mask) & 0xFF
    while True:
        ev = dpy.next_event()
        if ev.type == X.KeyPress:
            mods = ev.state & clean_mask
            act = bound.get((ev.detail, mods))
            if not act:
                continue
            kind, val = act
            if kind == "stop":
                print(f"EVENT stop {val}", flush=True)
            else:
                subprocess.Popen([KEY_SH, val], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                print(f"EVENT key {val}", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
