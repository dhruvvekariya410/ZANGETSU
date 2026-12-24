#!/usr/bin/env python3
"""
Standalone native GTK3 + WebKit2GTK desktop app window for ZANGETSU on Linux.
Zero browser tabs, zero address bar, native icon, native window controls,
WebGL enabled for 3D GLB swords, and local-only microphone permission.
"""
import os
import signal
import socket
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PORT = 3737
for arg in sys.argv[1:]:
    if arg.startswith("port="):
        try:
            PORT = max(1024, min(65535, int(arg.split("=", 1)[1])))
        except ValueError:
            pass

URL = f"http://127.0.0.1:{PORT}/"


def is_listening(port: int) -> bool:
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=0.25):
            return True
    except OSError:
        return False


def focus_existing() -> bool:
    for cmd in (["xdotool", "search", "--class", "Zangetsu"],):
        try:
            out = subprocess.check_output(cmd, stderr=subprocess.DEVNULL, text=True).strip().splitlines()
            if out:
                subprocess.run(["xdotool", "windowactivate", out[0]], stderr=subprocess.DEVNULL, check=False)
                return True
        except Exception:
            pass
    try:
        out = subprocess.check_output(["wmctrl", "-lx"], stderr=subprocess.DEVNULL, text=True)
        if "Zangetsu." in out or "\tZANGETSU" in out or " ZANGETSU\n" in out:
            subprocess.run(["wmctrl", "-xa", "Zangetsu"], stderr=subprocess.DEVNULL, check=False)
            return True
    except Exception:
        pass
    return False


def ensure_bridge():
    """Start ZangetsuCore + local bridge if not already running (preserving mode if alive)."""
    if is_listening(PORT):
        return None
    env = os.environ.copy()
    dotnet_dir = Path.home() / ".dotnet"
    if dotnet_dir.is_dir():
        env.setdefault("DOTNET_ROOT", str(dotnet_dir))
        env["PATH"] = f"{dotnet_dir}:{env.get('PATH', '')}"

    cli = ROOT / "dist" / "app" / "zangetsu-cli"
    core = ROOT / "dist" / "app" / "ZangetsuCore"
    if not cli.exists() or not core.exists():
        subprocess.run([str(ROOT / "run.sh"), "--build-only"], cwd=ROOT, env=env, check=False)

    log_path = Path("/tmp/zangetsu-ui.log")
    log_f = open(log_path, "ab")
    proc = subprocess.Popen(
        [str(cli), "ui", f"port={PORT}"],
        cwd=ROOT,
        env=env,
        stdout=log_f,
        stderr=log_f,
        start_new_session=True,
    )
    for _ in range(50):
        if is_listening(PORT):
            return proc
        if proc.poll() is not None:
            break
        time.sleep(0.2)
    return proc


def register_own_pid():
    cli = ROOT / "dist" / "app" / "zangetsu-cli"
    if cli.exists():
        try:
            subprocess.Popen(
                [str(cli), "own.register", f"pid={os.getpid()}"],
                cwd=ROOT,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
        except Exception:
            pass


def main() -> int:
    if os.environ.get("ZANGETSU_NO_FOCUS_EXISTING") != "1" and focus_existing():
        return 0
    try:
        import gi
        gi.require_version("Gtk", "3.0")
        try:
            gi.require_version("WebKit2", "4.1")
        except ValueError:
            gi.require_version("WebKit2", "4.0")
        from gi.repository import GdkPixbuf, Gtk, WebKit2
    except Exception as exc:
        print(f"NATIVE_WEBKIT_UNAVAILABLE: {exc}", file=sys.stderr)
        return 3

    ensure_bridge()
    register_own_pid()

    # Keep Ctrl+C working cleanly from a terminal.
    signal.signal(signal.SIGINT, signal.SIG_DFL)

    win = Gtk.Window(title="ZANGETSU")
    win.set_wmclass("Zangetsu", "Zangetsu")
    win.set_role("Zangetsu")
    win.set_default_size(1280, 820)
    win.set_position(Gtk.WindowPosition.CENTER)

    icon_path = ROOT / "assets" / "zangetsu.png"
    if icon_path.exists():
        try:
            win.set_icon(GdkPixbuf.Pixbuf.new_from_file(str(icon_path)))
        except Exception:
            pass

    ctx = WebKit2.WebContext.get_default()
    settings = WebKit2.Settings()
    settings.set_enable_webgl(True)
    settings.set_enable_webaudio(True)
    settings.set_enable_media_stream(True)
    settings.set_media_playback_requires_user_gesture(False)
    settings.set_hardware_acceleration_policy(WebKit2.HardwareAccelerationPolicy.ON_DEMAND)
    settings.set_enable_smooth_scrolling(True)

    view = WebKit2.WebView.new_with_context(ctx)
    view.set_settings(settings)

    def on_permission(_view, req):
        # Allow local loopback audio/mic only; deny everything else.
        uri = _view.get_uri() or ""
        if uri.startswith(f"http://127.0.0.1:{PORT}/") and isinstance(req, WebKit2.UserMediaPermissionRequest):
            req.allow()
            return True
        req.deny()
        return True

    def on_decide_policy(_view, decision, dtype):
        # Open external http(s) links (Google Cloud console, GitHub, etc.) in the default browser.
        if dtype == WebKit2.PolicyDecisionType.NEW_WINDOW_ACTION:
            nav = decision.get_navigation_action()
            uri = nav.get_request().get_uri() or ""
            if uri.startswith(("http://", "https://")) and not uri.startswith(f"http://127.0.0.1:{PORT}/"):
                subprocess.Popen(["xdg-open", uri], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                decision.ignore()
                return True
        return False

    view.connect("permission-request", on_permission)
    view.connect("decide-policy", on_decide_policy)

    # Dark ground matches ZANGETSU so there is zero white flash while loading.
    try:
        from gi.repository import Gdk
        bg = Gdk.RGBA()
        bg.parse("#0a0c0f")
        view.set_background_color(bg)
    except Exception:
        pass

    view.load_uri(URL)
    win.add(view)
    win.connect("destroy", Gtk.main_quit)
    win.show_all()
    Gtk.main()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
