#!/usr/bin/env python3
"""
Persistent, low-latency X11 vision & AT-SPI accessibility helper for ZANGETSU.
Communicates over stdin/stdout JSON lines so Python stays warm (no per-turn cold start).
Supports:
  - ping: capability probe
  - capture: JPEG (maxWidth<=1280, quality=70) via mss -> ctypes libX11 XGetImage -> maim -> scrot/import
             with active window metadata, geometry, window list, and password-manager guard
  - a11y_tree / a11y_find / focused_password: AT-SPI interactive controls & password field guard
"""
import base64
import ctypes
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import time
from ctypes import POINTER, Structure, c_char_p, c_int, c_ubyte, c_uint, c_ulong, c_void_p

PROTECTED_RE = re.compile(
    r"(1password|bitwarden|keepass|keepassxc|seahorse|gnome-keyring|polkit|gcr-prompter|pinentry|lastpass|dashlane|enpass|proton-pass|unlock keyring|unlock login keyring)",
    re.I,
)
OWN_RE = re.compile(r"^(zangetsu|zangetsu-app|zangetsu-pointer)$", re.I)

try:
    from PIL import Image
    HAS_PIL = True
except Exception:
    HAS_PIL = False

try:
    import mss
    HAS_MSS = True
except Exception:
    HAS_MSS = False

try:
    import pyatspi
    HAS_PYATSPI = True
except Exception:
    HAS_PYATSPI = False

try:
    import gi
    gi.require_version("Atspi", "2.0")
    from gi.repository import Atspi
    HAS_GI_ATSPI = True
except Exception:
    HAS_GI_ATSPI = False


class XImage(Structure):
    _fields_ = [
        ("width", c_int), ("height", c_int), ("xoffset", c_int), ("format", c_int),
        ("data", POINTER(c_ubyte)), ("byte_order", c_int), ("bitmap_unit", c_int),
        ("bitmap_bit_order", c_int), ("bitmap_pad", c_int), ("depth", c_int),
        ("bytes_per_line", c_int), ("bits_per_pixel", c_int),
        ("red_mask", c_ulong), ("green_mask", c_ulong), ("blue_mask", c_ulong),
        ("obdata", c_void_p),
    ]


class XWindowAttributes(Structure):
    _fields_ = [
        ("x", c_int), ("y", c_int), ("width", c_int), ("height", c_int),
        ("border_width", c_int), ("depth", c_int), ("visual", c_void_p), ("root", c_ulong),
        ("c_class", c_int), ("bit_gravity", c_int), ("win_gravity", c_int),
        ("backing_store", c_int), ("backing_planes", c_ulong), ("backing_pixel", c_ulong),
        ("save_under", c_int), ("colormap", c_void_p), ("map_installed", c_int),
        ("map_state", c_int), ("all_event_masks", c_long := ctypes.c_long), ("your_event_mask", c_long),
        ("do_not_propagate_mask", c_long), ("override_redirect", c_int), ("screen", c_void_p),
    ]


_X11 = None
_DPY = None
_MSS_SCT = None


def init_x11():
    global _X11, _DPY
    if _X11 is not None and _DPY:
        return _X11, _DPY
    try:
        x11 = ctypes.CDLL("libX11.so.6")
        x11.XOpenDisplay.restype = c_void_p
        x11.XOpenDisplay.argtypes = [c_char_p]
        x11.XDefaultRootWindow.restype = c_ulong
        x11.XDefaultRootWindow.argtypes = [c_void_p]
        x11.XGetWindowAttributes.argtypes = [c_void_p, c_ulong, POINTER(XWindowAttributes)]
        x11.XGetImage.restype = POINTER(XImage)
        x11.XGetImage.argtypes = [c_void_p, c_ulong, c_int, c_int, c_uint, c_uint, c_ulong, c_int]
        x11.XDestroyImage.argtypes = [POINTER(XImage)]
        dpy = x11.XOpenDisplay(None)
        if not dpy:
            return None, None
        _X11, _DPY = x11, dpy
        return _X11, _DPY
    except Exception:
        return None, None


def get_active_and_windows():
    active_id = 0
    active_title = ""
    active_app = ""
    win_x, win_y, win_w, win_h = 0, 0, 0, 0

    if shutil.which("xdotool"):
        try:
            r = subprocess.run(["xdotool", "getactivewindow"], capture_output=True, text=True, timeout=0.6)
            if r.returncode == 0 and r.stdout.strip().isdigit():
                active_id = int(r.stdout.strip())
                r2 = subprocess.run(["xdotool", "getwindowname", str(active_id)], capture_output=True, text=True, timeout=0.6)
                active_title = r2.stdout.strip() if r2.returncode == 0 else ""
                r3 = subprocess.run(["xdotool", "getwindowgeometry", "--shell", str(active_id)], capture_output=True, text=True, timeout=0.6)
                if r3.returncode == 0:
                    vals = dict(line.split("=", 1) for line in r3.stdout.splitlines() if "=" in line)
                    win_x = int(vals.get("X", 0) or 0)
                    win_y = int(vals.get("Y", 0) or 0)
                    win_w = int(vals.get("WIDTH", 0) or 0)
                    win_h = int(vals.get("HEIGHT", 0) or 0)
                if shutil.which("xprop"):
                    r4 = subprocess.run(["xprop", "-id", str(active_id), "WM_CLASS"], capture_output=True, text=True, timeout=0.6)
                    parts = r4.stdout.split('"')
                    if len(parts) >= 2:
                        active_app = parts[1]
        except Exception:
            pass

    windows = []
    if shutil.which("wmctrl"):
        try:
            rw = subprocess.run(["wmctrl", "-lpx"], capture_output=True, text=True, timeout=0.8)
            for line in rw.stdout.splitlines():
                p = line.split(None, 4)
                if len(p) < 5:
                    continue
                wid = int(p[0], 16)
                cls = p[3].split(".")[0]
                title = p[4].strip()
                if OWN_RE.match(cls) or title == "ZANGETSU" or title == "ZANGETSU AI Cursor":
                    continue
                windows.append({"handle": wid, "app": cls, "title": title})
                if wid == active_id and not active_app:
                    active_app = cls
        except Exception:
            pass
    return {
        "activeId": active_id,
        "activeApp": active_app,
        "activeTitle": active_title,
        "winX": win_x,
        "winY": win_y,
        "winW": win_w,
        "winH": win_h,
        "windows": windows,
    }


def is_protected(meta: dict) -> bool:
    s = f"{meta.get('activeApp', '')} {meta.get('activeTitle', '')}"
    return bool(PROTECTED_RE.search(s))


def resize_and_encode(img, max_width: int, quality: int, shm_path: str | None) -> tuple[bytes, int, int]:
    orig_w, orig_h = img.size
    if max_width > 0 and orig_w > max_width:
        new_h = max(1, int(round(orig_h * (max_width / float(orig_w)))))
        img = img.resize((max_width, new_h), Image.Resampling.BILINEAR)
    img_w, img_h = img.size
    buf = io.BytesIO()
    img.save(buf, format="JPEG", quality=quality)
    data = buf.getvalue()
    if shm_path:
        try:
            with open(shm_path, "wb") as f:
                f.write(data)
        except Exception:
            pass
    return data, img_w, img_h


def capture_screen(req: dict) -> dict:
    t0 = time.perf_counter()
    max_width = int(req.get("maxWidth") or 1280)
    quality = int(req.get("quality") or 70)
    use_shm = bool(req.get("shm", True))
    shm_path = "/dev/shm/zangetsu-vision.jpg" if (use_shm and os.path.isdir("/dev/shm")) else None

    meta = get_active_and_windows()
    if is_protected(meta):
        return {
            "ok": False,
            "protected": True,
            "error": f"Password manager or security prompt ({meta.get('activeTitle') or meta.get('activeApp')}) is active; screen capture skipped.",
            **meta,
        }

    if not HAS_PIL:
        return {"ok": False, "error": "python3-pil (Pillow) is required for fast JPEG encoding.", **meta}

    method = ""
    img = None
    cap_w = cap_h = 0

    # 1. Fastest path: mss (persistent ScreenCapture)
    if HAS_MSS:
        global _MSS_SCT
        try:
            if _MSS_SCT is None:
                _MSS_SCT = mss.mss()
            mon = _MSS_SCT.monitors[0]
            raw = _MSS_SCT.grab(mon)
            cap_w, cap_h = raw.size
            img = Image.frombytes("RGB", raw.size, raw.rgb)
            method = "mss"
        except Exception:
            _MSS_SCT = None
            img = None

    # 2. Fast C-level libX11 XGetImage
    if img is None:
        x11, dpy = init_x11()
        if x11 and dpy:
            try:
                root = x11.XDefaultRootWindow(dpy)
                attrs = XWindowAttributes()
                x11.XGetWindowAttributes(dpy, root, ctypes.byref(attrs))
                cap_w, cap_h = attrs.width, attrs.height
                if cap_w > 0 and cap_h > 0:
                    xi = x11.XGetImage(dpy, root, 0, 0, cap_w, cap_h, 0xFFFFFFFF, 2)
                    if xi:
                        try:
                            bpl = xi.contents.bytes_per_line
                            buf = ctypes.string_at(xi.contents.data, bpl * cap_h)
                            img = Image.frombuffer("RGB", (cap_w, cap_h), buf, "raw", "BGRX", bpl, 1).copy()
                            method = "x11-xgetimage"
                        finally:
                            x11.XDestroyImage(xi)
            except Exception:
                img = None

    # 3. External screenshot fallbacks: maim -> scrot -> import
    if img is None:
        tmp = "/dev/shm/zangetsu-raw.png" if os.path.isdir("/dev/shm") else "/tmp/zangetsu-raw.png"
        for tool, args in (
            ("maim", [tmp]),
            ("scrot", ["-o", tmp]),
            ("import", ["-window", "root", tmp]),
        ):
            if shutil.which(tool):
                try:
                    r = subprocess.run([tool, *args], capture_output=True, text=True, timeout=4)
                    if r.returncode == 0 and os.path.exists(tmp):
                        with Image.open(tmp) as loaded:
                            img = loaded.convert("RGB")
                            cap_w, cap_h = img.size
                        os.remove(tmp)
                        method = tool
                        break
                except Exception:
                    pass

    if img is None:
        return {"ok": False, "error": "Screen capture failed (no X11 display, mss, maim, scrot, or import succeeded).", **meta}

    jpeg_bytes, img_w, img_h = resize_and_encode(img, max_width, quality, shm_path)
    ms = round((time.perf_counter() - t0) * 1000.0, 1)
    sha1 = hashlib.sha1(jpeg_bytes).hexdigest()
    b64 = base64.b64encode(jpeg_bytes).decode("ascii")
    res = {
        "ok": True,
        "protected": False,
        "ms": ms,
        "method": method,
        "screenW": cap_w,
        "screenH": cap_h,
        "captureW": cap_w,
        "captureH": cap_h,
        "imgW": img_w,
        "imgH": img_h,
        "capX": 0,
        "capY": 0,
        "jpegB64": b64,
        "jpegBytes": len(jpeg_bytes),
        "sha1": sha1,
        "shmPath": shm_path or "",
        **meta,
    }
    return res


def capture_with_optional_a11y(req: dict) -> dict:
    if not req.get("includeA11y"):
        return capture_screen(req)
    from concurrent.futures import ThreadPoolExecutor
    t0 = time.perf_counter()
    max_width = int(req.get("maxWidth") or 1280)
    quality = int(req.get("quality") or 70)
    use_shm = bool(req.get("shm", True))
    shm_path = "/dev/shm/zangetsu-vision.jpg" if (use_shm and os.path.isdir("/dev/shm")) else None
    meta = get_active_and_windows()
    if is_protected(meta):
        return {
            "ok": False,
            "protected": True,
            "error": f"Password manager or security prompt ({meta.get('activeTitle') or meta.get('activeApp')}) is active; screen capture skipped.",
            **meta,
        }
    if not HAS_PIL:
        return {"ok": False, "error": "python3-pil (Pillow) is required for fast JPEG encoding.", **meta}
    a11y_limit = int(req.get("a11yLimit") or 40)
    # Run AT-SPI walk (D-Bus) concurrently with screen pixel grab + JPEG encode (mss/X11).
    with ThreadPoolExecutor(max_workers=2) as ex:
        fut_a11y = ex.submit(walk_atspi, str(meta.get("activeApp") or ""), a11y_limit, False, 0, 0) if (HAS_GI_ATSPI or HAS_PYATSPI) else None
        cap = capture_screen_pixels(meta, max_width, quality, shm_path, t0)
        if fut_a11y is not None:
            try:
                elems, _ = fut_a11y.result(timeout=2.5)
                sw = max(1, int(cap.get("screenW") or 1280))
                sh = max(1, int(cap.get("screenH") or 720))
                for el in elems:
                    el["cxNorm"] = max(0, min(1000, int(round((el["x"] + el["w"] / 2.0) * 1000.0 / sw))))
                    el["cyNorm"] = max(0, min(1000, int(round((el["y"] + el["h"] / 2.0) * 1000.0 / sh))))
                cap["elements"] = elems
            except Exception:
                cap["elements"] = []
        else:
            cap["elements"] = []
        return cap


def capture_screen_pixels(meta: dict, max_width: int, quality: int, shm_path: str | None, t0: float) -> dict:
    method = ""
    img = None
    cap_w = cap_h = 0

    if HAS_MSS:
        global _MSS_SCT
        try:
            if _MSS_SCT is None:
                _MSS_SCT = mss.mss()
            mon = _MSS_SCT.monitors[0]
            raw = _MSS_SCT.grab(mon)
            cap_w, cap_h = raw.size
            img = Image.frombytes("RGB", raw.size, raw.rgb)
            method = "mss"
        except Exception:
            _MSS_SCT = None
            img = None

    if img is None:
        x11, dpy = init_x11()
        if x11 and dpy:
            try:
                root = x11.XDefaultRootWindow(dpy)
                attrs = XWindowAttributes()
                x11.XGetWindowAttributes(dpy, root, ctypes.byref(attrs))
                cap_w, cap_h = attrs.width, attrs.height
                if cap_w > 0 and cap_h > 0:
                    xi = x11.XGetImage(dpy, root, 0, 0, cap_w, cap_h, 0xFFFFFFFF, 2)
                    if xi:
                        try:
                            bpl = xi.contents.bytes_per_line
                            buf = ctypes.string_at(xi.contents.data, bpl * cap_h)
                            img = Image.frombuffer("RGB", (cap_w, cap_h), buf, "raw", "BGRX", bpl, 1).copy()
                            method = "x11-xgetimage"
                        finally:
                            x11.XDestroyImage(xi)
            except Exception:
                img = None

    if img is None:
        tmp = "/dev/shm/zangetsu-raw.png" if os.path.isdir("/dev/shm") else "/tmp/zangetsu-raw.png"
        for tool, args in (("maim", [tmp]), ("scrot", ["-o", tmp]), ("import", ["-window", "root", tmp])):
            if shutil.which(tool):
                try:
                    r = subprocess.run([tool, *args], capture_output=True, text=True, timeout=4)
                    if r.returncode == 0 and os.path.exists(tmp):
                        with Image.open(tmp) as loaded:
                            img = loaded.convert("RGB")
                            cap_w, cap_h = img.size
                        os.remove(tmp)
                        method = tool
                        break
                except Exception:
                    pass

    if img is None:
        return {"ok": False, "error": "Screen capture failed (no X11 display, mss, maim, scrot, or import succeeded).", **meta}

    jpeg_bytes, img_w, img_h = resize_and_encode(img, max_width, quality, shm_path)
    ms = round((time.perf_counter() - t0) * 1000.0, 1)
    sha1 = hashlib.sha1(jpeg_bytes).hexdigest()
    b64 = base64.b64encode(jpeg_bytes).decode("ascii")
    return {
        "ok": True,
        "protected": False,
        "ms": ms,
        "method": method,
        "screenW": cap_w,
        "screenH": cap_h,
        "captureW": cap_w,
        "captureH": cap_h,
        "imgW": img_w,
        "imgH": img_h,
        "capX": 0,
        "capY": 0,
        "jpegB64": b64,
        "jpegBytes": len(jpeg_bytes),
        "sha1": sha1,
        "shmPath": shm_path or "",
        **meta,
    }


INTERACTIVE_ROLES = {
    "push button", "toggle button", "menu button", "link", "menu item", "check menu item",
    "radio menu item", "page tab", "tab", "check box", "radio button", "switch", "text",
    "password text", "entry", "combo box", "list item", "tree item", "spin button", "slider",
}

APP_ALIASES = {
    "google-chrome": ["chrome", "google chrome", "chromium"],
    "chrome": ["google chrome", "chromium"],
    "brave-browser": ["brave"],
    "firefox-esr": ["firefox"],
    "code": ["visual studio code", "vscode", "code"],
    "gnome-terminal-server": ["terminal", "gnome-terminal"],
    "kgx": ["console", "terminal"],
    "nautilus": ["files", "nautilus"],
}


def norm_app(name: str) -> str:
    s = re.sub(r"^org\.gnome\.", "", (name or "").strip().lower())
    s = re.sub(r"[-_./]+", " ", s)
    s = re.sub(r"\b(browser|server|desktop|bin)\b", " ", s)
    return re.sub(r"\s+", " ", s).strip()


def app_matches_filter(aname: str, app_filter: str) -> bool:
    if not app_filter:
        return True
    fl = app_filter.strip().lower()
    al = aname.strip().lower()
    if fl in al or al in fl:
        return True
    fn = norm_app(fl)
    an = norm_app(al)
    if fn and an and (fn in an or an in fn):
        return True
    for key, aliases in APP_ALIASES.items():
        if key == fl or fn == norm_app(key) or fl in aliases:
            if any(alias in al or norm_app(alias) in an for alias in [key, *aliases]):
                return True
    ftoks = {t for t in fn.split() if len(t) >= 3}
    atoks = {t for t in an.split() if len(t) >= 3}
    return bool(ftoks and atoks and (ftoks & atoks))


def _safe_text_preview(node, is_gi: bool) -> str:
    try:
        if is_gi:
            ti = node.get_text_iface()
            if ti:
                cnt = ti.get_character_count()
                if 0 < cnt <= 500:
                    s = (ti.get_text(0, min(cnt, 60)) or "").strip().replace("\n", " ")
                    return s[:60]
        else:
            ti = node.queryText()
            if ti:
                cnt = ti.characterCount
                if 0 < cnt <= 500:
                    s = (ti.getText(0, min(cnt, 60)) or "").strip().replace("\n", " ")
                    return s[:60]
    except Exception:
        pass
    return ""


def walk_atspi(app_filter: str = "", limit: int = 80, check_focused_only: bool = False, screen_w: int = 0, screen_h: int = 0):
    results = []
    focused_password = False

    def _add_norm(item: dict) -> dict:
        if screen_w > 0 and screen_h > 0:
            item["cxNorm"] = max(0, min(1000, int(round((item["x"] + item["w"] / 2.0) * 1000.0 / screen_w))))
            item["cyNorm"] = max(0, min(1000, int(round((item["y"] + item["h"] / 2.0) * 1000.0 / screen_h))))
        return item

    def collect_gi(apps, target_filter):
        nonlocal focused_password
        matched_any = False
        for app in apps:
            if not app:
                continue
            aname = (app.get_name() or "").strip()
            if OWN_RE.match(aname):
                continue
            if target_filter and not app_matches_filter(aname, target_filter):
                continue
            matched_any = True
            stack = [(app, 0)]
            visited = 0
            while stack and visited < 2600 and len(results) < limit:
                node, depth = stack.pop()
                visited += 1
                if not node or depth > 20:
                    continue
                try:
                    role = (node.get_role_name() or "").lower()
                    states = node.get_state_set()
                    if not check_focused_only and depth >= 2 and not states.contains(Atspi.StateType.VISIBLE):
                        continue
                    focused = states.contains(Atspi.StateType.FOCUSED)
                    if role == "password text" and focused:
                        focused_password = True
                        if check_focused_only:
                            return True
                    if not check_focused_only and role in INTERACTIVE_ROLES:
                        visible = states.contains(Atspi.StateType.VISIBLE) and states.contains(Atspi.StateType.SHOWING)
                        if visible:
                            name = (node.get_name() or "").strip()
                            if not name:
                                try:
                                    name = (node.get_description() or "").strip()
                                except Exception:
                                    name = ""
                            if not name and role in ("text", "entry", "password text"):
                                name = role
                            if name:
                                comp = node.get_component_iface()
                                if comp:
                                    rect = comp.get_extents(Atspi.CoordType.SCREEN)
                                    if rect.width > 4 and rect.height > 4 and rect.x >= -10 and rect.y >= -10:
                                        val = ""
                                        if role in ("entry", "text", "combo box") and role != "password text":
                                            val = _safe_text_preview(node, True)
                                        results.append(_add_norm({
                                            "app": aname,
                                            "kind": role.replace(" ", "_"),
                                            "name": name[:140],
                                            "x": int(rect.x),
                                            "y": int(rect.y),
                                            "w": int(rect.width),
                                            "h": int(rect.height),
                                            "password": role == "password text",
                                            "focused": focused,
                                            "value": val,
                                        }))
                    cnt = min(node.get_child_count(), 90)
                    for c_idx in range(cnt - 1, -1, -1):
                        ch = node.get_child_at_index(c_idx)
                        if ch:
                            stack.append((ch, depth + 1))
                except Exception:
                    continue
        return matched_any

    if HAS_GI_ATSPI:
        desktop = Atspi.get_desktop(0)
        apps = [desktop.get_child_at_index(i) for i in range(desktop.get_child_count())]
        matched = collect_gi(apps, app_filter)
        if not check_focused_only and app_filter and (not matched or not results):
            collect_gi(apps, "")
        return results, focused_password

    def collect_py(apps, target_filter):
        nonlocal focused_password
        matched_any = False
        for app in apps:
            if not app:
                continue
            aname = (app.name or "").strip()
            if OWN_RE.match(aname):
                continue
            if target_filter and not app_matches_filter(aname, target_filter):
                continue
            matched_any = True
            stack = [(app, 0)]
            visited = 0
            while stack and visited < 2600 and len(results) < limit:
                node, depth = stack.pop()
                visited += 1
                if not node or depth > 20:
                    continue
                try:
                    role = (node.getRoleName() or "").lower()
                    st = node.getState()
                    if not check_focused_only and depth >= 2 and not st.contains(pyatspi.STATE_VISIBLE):
                        continue
                    focused = st.contains(pyatspi.STATE_FOCUSED)
                    if role == "password text" and focused:
                        focused_password = True
                        if check_focused_only:
                            return True
                    if not check_focused_only and role in INTERACTIVE_ROLES:
                        if st.contains(pyatspi.STATE_VISIBLE) and st.contains(pyatspi.STATE_SHOWING):
                            name = (node.name or "").strip() or (getattr(node, "description", "") or "").strip() or role
                            comp = node.queryComponent()
                            ext = comp.getExtents(pyatspi.DESKTOP_COORDS)
                            if ext.width > 4 and ext.height > 4:
                                val = ""
                                if role in ("entry", "text", "combo box") and role != "password text":
                                    val = _safe_text_preview(node, False)
                                results.append(_add_norm({
                                    "app": aname,
                                    "kind": role.replace(" ", "_"),
                                    "name": name[:140],
                                    "x": int(ext.x),
                                    "y": int(ext.y),
                                    "w": int(ext.width),
                                    "h": int(ext.height),
                                    "password": role == "password text",
                                    "focused": focused,
                                    "value": val,
                                }))
                    for idx in range(min(len(node), 90) - 1, -1, -1):
                        ch = node[idx]
                        if ch:
                            stack.append((ch, depth + 1))
                except Exception:
                    continue
        return matched_any

    if HAS_PYATSPI:
        desktop = pyatspi.Registry.getDesktop(0)
        apps = list(desktop)
        matched = collect_py(apps, app_filter)
        if not check_focused_only and app_filter and (not matched or not results):
            collect_py(apps, "")
        return results, focused_password

    return results, focused_password


def handle(req: dict) -> dict:
    op = req.get("op", "ping")
    if op == "ping":
        return {
            "ok": True,
            "hasPil": HAS_PIL,
            "hasMss": HAS_MSS,
            "hasAtspi": HAS_GI_ATSPI or HAS_PYATSPI,
            "hasMaim": shutil.which("maim") is not None,
            "hasScrot": shutil.which("scrot") is not None,
            "hasTesseract": shutil.which("tesseract") is not None,
        }
    if op == "capture":
        return capture_with_optional_a11y(req)
    if op == "focused_password":
        _, is_pw = walk_atspi("", 5, check_focused_only=True)
        return {"ok": True, "isPassword": is_pw, "hasAtspi": HAS_GI_ATSPI or HAS_PYATSPI}
    if op == "a11y_tree":
        if not (HAS_GI_ATSPI or HAS_PYATSPI):
            return {"ok": False, "elements": [], "error": "AT-SPI Python bindings unavailable (install python3-pyatspi gir1.2-atspi-2.0)."}
        sw = int(req.get("screenW") or 0)
        sh = int(req.get("screenH") or 0)
        elems, is_pw = walk_atspi(str(req.get("app") or ""), int(req.get("limit") or 80), False, sw, sh)
        return {"ok": True, "elements": elems, "focusedPassword": is_pw}
    return {"ok": False, "error": f"Unknown op {op}"}


def main() -> int:
    for line in sys.stdin:
        s = line.strip()
        if not s:
            continue
        try:
            req = json.loads(s)
        except Exception as exc:
            print(json.dumps({"ok": False, "error": f"bad json: {exc}"}), flush=True)
            continue
        if req.get("op") == "quit":
            break
        try:
            res = handle(req)
        except Exception as exc:
            res = {"ok": False, "error": str(exc)}
        print(json.dumps(res), flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
