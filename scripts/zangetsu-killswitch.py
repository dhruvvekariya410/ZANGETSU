#!/usr/bin/env python3
"""
XInput2 raw kill switch for ZANGETSU (no root required).
Strict safety boundary:
  - Double-tap physical Escape (within 450 ms) triggers emergency-stop anytime in BANKAI.
  - Physical mouse/touchpad motion may ONLY trigger emergency-stop when an automated
    pointer/click action is ACTIVELY executing in flight (ARM_POINTER x y ... DISARM_POINTER)
    AND the actual cursor deviates deliberately (> 50 px) from the expected start->target path.
  - Moving the mouse/touchpad while BANKAI is merely armed/idle NEVER reverts BANKAI to SHIKAI.
  - Explicitly ignores events originating from XTEST devices (e.g. xdotool synthetic input).
"""
import ctypes
import math
import os
import select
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


def point_to_segment_distance(px: float, py: float, ax: float, ay: float, bx: float, by: float) -> float:
    """Shortest Euclidean distance from point P to line segment A->B."""
    vx, vy = bx - ax, by - ay
    denom = vx * vx + vy * vy
    if denom <= 1e-6:
        return math.hypot(px - ax, py - ay)
    t = max(0.0, min(1.0, ((px - ax) * vx + (py - ay) * vy) / denom))
    proj_x, proj_y = ax + t * vx, ay + t * vy
    return math.hypot(px - proj_x, py - proj_y)


class KillSwitchDetector:
    """Strict state machine: double-Esc anytime; mouse motion ONLY when pointer action is in flight."""

    def __init__(
        self,
        esc_window_s: float = 0.45,
        deviation_threshold_px: float = 50.0,
        trigger_cooldown_s: float = 1.0,
    ) -> None:
        self.esc_window_s = esc_window_s
        self.deviation_threshold_px = deviation_threshold_px
        self.trigger_cooldown_s = trigger_cooldown_s
        self.mouse_enabled = os.environ.get("ZANGETSU_KILLSWITCH_MOUSE", "1") != "0"
        self._last_esc = 0.0
        self._last_trigger = 0.0
        self.pointer_in_flight = False
        self._start_xy: tuple[float, float] | None = None
        self._target_xy: tuple[float, float] | None = None

    def arm_pointer(self, start_x: float, start_y: float, target_x: float, target_y: float) -> None:
        self.pointer_in_flight = True
        self._start_xy = (float(start_x), float(start_y))
        self._target_xy = (float(target_x), float(target_y))

    def disarm_pointer(self) -> None:
        self.pointer_in_flight = False
        self._start_xy = None
        self._target_xy = None

    def on_key(self, is_esc: bool, is_physical: bool, now: float | None = None) -> str | None:
        if not is_physical or not is_esc:
            return None
        t = time.monotonic() if now is None else now
        if t - self._last_trigger < self.trigger_cooldown_s:
            return None
        if self._last_esc > 0 and (t - self._last_esc) <= self.esc_window_s:
            self._last_esc = 0.0
            self._last_trigger = t
            return "double_esc"
        self._last_esc = t
        return None

    def on_pointer_position(self, cursor_x: float, cursor_y: float, is_physical: bool, now: float | None = None) -> str | None:
        """ONLY fires when a pointer action is actively in flight and cursor deviates > 50px off path."""
        if not is_physical or not self.mouse_enabled or not self.pointer_in_flight:
            return None
        if self._start_xy is None or self._target_xy is None:
            return None
        t = time.monotonic() if now is None else now
        if t - self._last_trigger < self.trigger_cooldown_s:
            return None
        dev = point_to_segment_distance(
            cursor_x, cursor_y,
            self._start_xy[0], self._start_xy[1],
            self._target_xy[0], self._target_xy[1],
        )
        if dev > self.deviation_threshold_px:
            self.disarm_pointer()
            self._last_trigger = t
            return f"mouse_takeover_deviation({int(dev)}px)"
        return None


def trigger_emergency_stop(reason: str) -> None:
    print(f"KILL {reason}", flush=True)
    # When launched by KillSwitchMonitor inside ZangetsuCore, stdout triggers Host.Emergency directly.
    if os.environ.get("ZANGETSU_KILLSWITCH_MANAGED") == "1" or os.environ.get("ZANGETSU_KILLSWITCH_NO_CLI") == "1":
        return
    if os.path.exists(CLI):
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
    x11.XConnectionNumber.restype = c_int
    x11.XConnectionNumber.argtypes = [c_void_p]
    x11.XQueryExtension.argtypes = [c_void_p, c_char_p, POINTER(c_int), POINTER(c_int), POINTER(c_int)]
    x11.XKeysymToKeycode.argtypes = [c_void_p, c_ulong]
    x11.XKeysymToKeycode.restype = c_int
    x11.XNextEvent.argtypes = [c_void_p, POINTER(XEvent)]
    x11.XPending.argtypes = [c_void_p]
    x11.XPending.restype = c_int
    x11.XGetEventData.argtypes = [c_void_p, POINTER(XGenericEventCookie)]
    x11.XFreeEventData.argtypes = [c_void_p, POINTER(XGenericEventCookie)]
    x11.XSync.argtypes = [c_void_p, c_int]
    x11.XQueryPointer.argtypes = [
        c_void_p, c_ulong,
        POINTER(c_ulong), POINTER(c_ulong),
        POINTER(c_int), POINTER(c_int),
        POINTER(c_int), POINTER(c_int),
        POINTER(c_uint),
    ]
    x11.XQueryPointer.restype = c_int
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
    xfd = x11.XConnectionNumber(dpy)

    def query_cursor() -> tuple[int, int]:
        r_ret, c_ret = c_ulong(), c_ulong()
        rx, ry, wx, wy = c_int(), c_int(), c_int(), c_int()
        mask = c_uint()
        if x11.XQueryPointer(dpy, root, byref(r_ret), byref(c_ret), byref(rx), byref(ry), byref(wx), byref(wy), byref(mask)):
            return rx.value, ry.value
        return 0, 0

    mask_bytes = (c_ubyte * 4)(0, 0, 0, 0)
    for ev_type in (XI_RAW_KEY_PRESS, XI_RAW_MOTION):
        mask_bytes[ev_type >> 3] |= (1 << (ev_type & 7))
    ev_mask = XIEventMask(XI_ALL_MASTER_DEVICES, 4, mask_bytes)
    xi.XISelectEvents(dpy, root, byref(ev_mask), 1)
    x11.XSync(dpy, 0)

    detector = KillSwitchDetector()
    print(f"READY xtest={sorted(xtest_ids)} esc={esc_kc}", flush=True)

    stdin_fd = sys.stdin.fileno()
    stdin_buf = b""
    stdin_open = not os.isatty(stdin_fd)
    ev = XEvent()

    while True:
        watch = [xfd] + ([stdin_fd] if stdin_open else [])
        try:
            readable, _, _ = select.select(watch, [], [], 0.5)
        except Exception:
            continue

        if stdin_open and stdin_fd in readable:
            chunk = os.read(stdin_fd, 4096)
            if not chunk:
                stdin_open = False
            else:
                stdin_buf += chunk
                while b"\n" in stdin_buf:
                    raw_line, stdin_buf = stdin_buf.split(b"\n", 1)
                    cmd = raw_line.decode(errors="ignore").strip()
                    if cmd.startswith("ARM_POINTER "):
                        parts = cmd.split()
                        if len(parts) >= 3:
                            try:
                                tx, ty = float(parts[1]), float(parts[2])
                                sx, sy = query_cursor()
                                detector.arm_pointer(sx, sy, tx, ty)
                            except ValueError:
                                pass
                    elif cmd == "DISARM_POINTER":
                        detector.disarm_pointer()
                    elif cmd == "QUIT":
                        return 0

        while x11.XPending(dpy) > 0:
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
                elif cookie.evtype == XI_RAW_MOTION and phys and detector.pointer_in_flight:
                    cx, cy = query_cursor()
                    reason = detector.on_pointer_position(cx, cy, phys)
                    if reason:
                        trigger_emergency_stop(reason)
            finally:
                x11.XFreeEventData(dpy, byref(cookie))


if __name__ == "__main__":
    raise SystemExit(main())
