#!/usr/bin/env python3
"""
XInput2 raw kill switch for ZANGETSU (no root required).
Monitors XI_RawKeyPress (double-tap Escape within 450 ms) and XI_RawMotion
(deliberate physical mouse movement >= threshold px within 350 ms) while BANKAI is active.
Explicitly ignores events originating from XTEST devices (e.g. xdotool synthetic input).
Triggers `zangetsu-cli emergency-stop` (NEVER `stop`, which toggles modes) and emits `KILL <reason>`.
"""
import ctypes
import math
import os
import subprocess
import sys
import time
from ctypes import POINTER, Structure, byref, c_char_p, c_double, c_int, c_ubyte, c_uint, c_ulong, c_void_p
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CLI = str(ROOT / "dist" / "app" / "zangetsu-cli")

# XInput2 constants
XI_ALL_DEVICES = 0
XI_ALL_MASTER_DEVICES = 1
XI_RAW_KEY_PRESS = 13
XI_RAW_MOTION = 17
GENERIC_EVENT = 35
KEY_ESC_SYM = 0xFF1B


class XIDeviceInfo(Structure):
    _fields_ = [
        ("deviceid", c_int),
        ("name", c_char_p),
        ("use", c_int),
        ("attachment", c_int),
        ("enabled", c_int),
        ("num_classes", c_int),
        ("classes", c_void_p),
    ]


class XIEventMask(Structure):
    _fields_ = [
        ("deviceid", c_int),
        ("mask_len", c_int),
        ("mask", POINTER(c_ubyte)),
    ]


class XIValuatorState(Structure):
    _fields_ = [
        ("mask_len", c_int),
        ("mask", POINTER(c_ubyte)),
        ("values", POINTER(c_double)),
    ]


class XIRawEvent(Structure):
    _fields_ = [
        ("type", c_int),
        ("serial", c_ulong),
        ("send_event", c_int),
        ("display", c_void_p),
        ("extension", c_int),
        ("evtype", c_int),
        ("time", c_ulong),
        ("deviceid", c_int),
        ("sourceid", c_int),
        ("detail", c_int),
        ("flags", c_int),
        ("valuators", XIValuatorState),
        ("raw_values", POINTER(c_double)),
    ]


class XGenericEventCookie(Structure):
    _fields_ = [
        ("type", c_int),
        ("serial", c_ulong),
        ("send_event", c_int),
        ("display", c_void_p),
        ("extension", c_int),
        ("evtype", c_int),
        ("cookie", c_uint),
        ("data", c_void_p),
    ]


class XEvent(ctypes.Union):
    _fields_ = [
        ("type", c_int),
        ("xcookie", XGenericEventCookie),
        ("pad", c_ulong * 24),
    ]


def is_physical_source(device_id: int, source_id: int, xtest_ids: set[int]) -> bool:
    """Return True only when neither deviceid nor sourceid belongs to an XTEST synthetic device."""
    return device_id not in xtest_ids and source_id not in xtest_ids


class KillSwitchDetector:
    """Pure state machine for double-tap Esc and deliberate physical mouse movement."""

    def __init__(
        self,
        esc_window_s: float = 0.45,
        move_threshold_px: float = 650.0,
        move_window_s: float = 0.35,
        trigger_cooldown_s: float = 1.0,
        min_motion_samples: int = 3,
        max_single_step_px: float = 250.0,
    ) -> None:
        self.esc_window_s = esc_window_s
        self.move_threshold_px = move_threshold_px
        self.move_window_s = move_window_s
        self.trigger_cooldown_s = trigger_cooldown_s
        self.min_motion_samples = min_motion_samples
        self.max_single_step_px = max_single_step_px
        self.mouse_enabled = os.environ.get("ZANGETSU_KILLSWITCH_MOUSE", "1") != "0"
        self._last_esc = 0.0
        self._motion_samples: list[tuple[float, float]] = []
        self._last_trigger = 0.0

    def on_key(self, is_esc: bool, is_physical: bool, now: float | None = None) -> str | None:
        if not is_physical or not is_esc:
            return None
        t = time.monotonic() if now is None else now
        if t - self._last_trigger < self.trigger_cooldown_s:
            return None
        if self._last_esc > 0 and (t - self._last_esc) <= self.esc_window_s:
            self._last_esc = 0.0
            self._last_trigger = t
            return "double-esc"
        self._last_esc = t
        return None

    def on_motion(self, dx: float, dy: float, is_physical: bool, now: float | None = None) -> str | None:
        if not is_physical or not self.mouse_enabled:
            return None
        dist = math.hypot(dx, dy)
        # Ignore zero noise and single-event absolute touchpad/tablet jumps.
        if dist <= 0.0 or dist > self.max_single_step_px:
            return None
        t = time.monotonic() if now is None else now
        if t - self._last_trigger < self.trigger_cooldown_s:
            return None
        self._motion_samples = [(ts, d) for ts, d in self._motion_samples if (t - ts) <= self.move_window_s]
        self._motion_samples.append((t, dist))
        total = sum(d for _, d in self._motion_samples)
        if len(self._motion_samples) >= self.min_motion_samples and total >= self.move_threshold_px:
            self._motion_samples.clear()
            self._last_trigger = t
            return f"mouse-move({int(total)}px)"
        return None


def trigger_emergency_stop(reason: str) -> None:
    print(f"KILL {reason}", flush=True)
    if os.path.exists(CLI) and os.environ.get("ZANGETSU_KILLSWITCH_NO_CLI") != "1":
        try:
            subprocess.Popen([CLI, "emergency-stop"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        except Exception:
            pass


def main() -> int:
    try:
        x11 = ctypes.CDLL("libX11.so.6")
        xi = ctypes.CDLL("libXi.so.6")
    except Exception as exc:
        print(f"XINPUT2_UNAVAILABLE: {exc}", file=sys.stderr)
        return 3

    x11.XOpenDisplay.restype = c_void_p
    x11.XOpenDisplay.argtypes = [c_char_p]
    x11.XDefaultRootWindow.restype = c_ulong
    x11.XDefaultRootWindow.argtypes = [c_void_p]
    x11.XQueryExtension.argtypes = [c_void_p, c_char_p, POINTER(c_int), POINTER(c_int), POINTER(c_int)]
    x11.XKeysymToKeycode.argtypes = [c_void_p, c_ulong]
    x11.XKeysymToKeycode.restype = c_int
    x11.XNextEvent.argtypes = [c_void_p, POINTER(XEvent)]
    x11.XGetEventData.argtypes = [c_void_p, POINTER(XGenericEventCookie)]
    x11.XFreeEventData.argtypes = [c_void_p, POINTER(XGenericEventCookie)]
    x11.XSync.argtypes = [c_void_p, c_int]
    xi.XIQueryVersion.argtypes = [c_void_p, POINTER(c_int), POINTER(c_int)]
    xi.XIQueryDevice.restype = POINTER(XIDeviceInfo)
    xi.XIQueryDevice.argtypes = [c_void_p, c_int, POINTER(c_int)]
    xi.XIFreeDeviceInfo.argtypes = [POINTER(XIDeviceInfo)]
    xi.XISelectEvents.argtypes = [c_void_p, c_ulong, POINTER(XIEventMask), c_int]

    dpy = x11.XOpenDisplay(None)
    if not dpy:
        print("DISPLAY_UNAVAILABLE", file=sys.stderr)
        return 4

    op, ev_base, err_base = c_int(), c_int(), c_int()
    if not x11.XQueryExtension(dpy, b"XInputExtension", byref(op), byref(ev_base), byref(err_base)):
        print("XINPUT_EXTENSION_MISSING", file=sys.stderr)
        return 5

    maj, min_v = c_int(2), c_int(0)
    if xi.XIQueryVersion(dpy, byref(maj), byref(min_v)) != 0:
        print("XI2_UNSUPPORTED", file=sys.stderr)
        return 6

    n_devs = c_int(0)
    devs = xi.XIQueryDevice(dpy, XI_ALL_DEVICES, byref(n_devs))
    xtest_ids: set[int] = set()
    for i in range(n_devs.value):
        name = (devs[i].name or b"").decode(errors="ignore")
        if "xtest" in name.lower():
            xtest_ids.add(devs[i].deviceid)
    xi.XIFreeDeviceInfo(devs)

    esc_kc = x11.XKeysymToKeycode(dpy, KEY_ESC_SYM)
    root = x11.XDefaultRootWindow(dpy)

    mask_bytes = (c_ubyte * 4)(0, 0, 0, 0)
    for ev_type in (XI_RAW_KEY_PRESS, XI_RAW_MOTION):
        mask_bytes[ev_type >> 3] |= (1 << (ev_type & 7))
    ev_mask = XIEventMask(XI_ALL_MASTER_DEVICES, 4, mask_bytes)
    xi.XISelectEvents(dpy, root, byref(ev_mask), 1)
    x11.XSync(dpy, 0)

    detector = KillSwitchDetector()
    print(f"READY xtest={sorted(xtest_ids)} esc={esc_kc}", flush=True)

    ev = XEvent()
    while True:
        x11.XNextEvent(dpy, byref(ev))
        if ev.type != GENERIC_EVENT:
            continue
        cookie = ev.xcookie
        if cookie.extension != op.value or not x11.XGetEventData(dpy, byref(cookie)):
            continue
        try:
            if cookie.evtype not in (XI_RAW_KEY_PRESS, XI_RAW_MOTION):
                continue
            raw = ctypes.cast(cookie.data, POINTER(XIRawEvent)).contents
            phys = is_physical_source(raw.deviceid, raw.sourceid, xtest_ids)
            if cookie.evtype == XI_RAW_KEY_PRESS:
                reason = detector.on_key(raw.detail == esc_kc, phys)
                if reason:
                    trigger_emergency_stop(reason)
            elif cookie.evtype == XI_RAW_MOTION and phys:
                dx = dy = 0.0
                if raw.valuators.mask_len > 0 and raw.valuators.mask and raw.raw_values:
                    m0 = raw.valuators.mask[0]
                    idx = 0
                    if m0 & 1:
                        dx = raw.raw_values[idx]
                        idx += 1
                    if m0 & 2:
                        dy = raw.raw_values[idx]
                reason = detector.on_motion(dx, dy, phys)
                if reason:
                    trigger_emergency_stop(reason)
        finally:
            x11.XFreeEventData(dpy, byref(cookie))


if __name__ == "__main__":
    raise SystemExit(main())
