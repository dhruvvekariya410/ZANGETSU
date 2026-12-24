#!/usr/bin/env python3
"""
ZANGETSU visible software AI cursor & target-annotation overlay for Linux X11 (Zorin Desktop on Xorg).
Original MIT implementation — reads newline-delimited JSON commands from stdin (no network ports):
  {"op":"move","x":500,"y":300,"ms":300}
  {"op":"press"}
  {"op":"scroll","x":500,"y":300,"down":true}
  {"op":"mark","kind":"ring|box|arrow|underline|spotlight","x":10,"y":20,"w":80,"h":30,"label":"Save"}
  {"op":"clear","now":false}
  {"op":"mode","bankai":true}
  {"op":"quit"}

Pass --self-test to verify command parsing without requiring an X11 display.
"""
import json
import math
import sys
import threading
import time
from collections import deque

def cubic_ease_out(t):
    return 1.0 - (1.0 - t) ** 3

def quad_ease_out(t):
    return 1.0 - (1.0 - t) ** 2

class PointerState:
    def __init__(self):
        self.lock = threading.Lock()
        self.visible = False
        self.bankai = True
        self.x = 640.0
        self.y = 360.0
        self.from_x = 640.0
        self.from_y = 360.0
        self.to_x = 640.0
        self.to_y = 360.0
        self.move_start = 0.0
        self.move_dur = 0.25
        self.alpha = 0.0
        self.target_alpha = 0.0
        self.press_at = -10.0
        self.scroll_at = -10.0
        self.scroll_down = True
        self.mark = None  # dict with kind, x, y, w, h, label, alpha, at
        self.trail = deque(maxlen=10)
        self.last_active = time.monotonic()

    def apply(self, cmd):
        now = time.monotonic()
        op = str(cmd.get("op", "")).lower()
        with self.lock:
            if op == "move":
                tx = float(cmd.get("x", self.x))
                ty = float(cmd.get("y", self.y))
                ms = max(60.0, min(1200.0, float(cmd.get("ms", 280.0))))
                if not self.visible:
                    self.x, self.y = tx, ty
                    self.visible = True
                self.from_x, self.from_y = self.x, self.y
                self.to_x, self.to_y = tx, ty
                self.move_start = now
                self.move_dur = ms / 1000.0
                self.target_alpha = 1.0
                self.last_active = now
            elif op == "press":
                self.press_at = now
                self.visible = True
                self.target_alpha = 1.0
                self.last_active = now
            elif op == "scroll":
                self.x = float(cmd.get("x", self.x))
                self.y = float(cmd.get("y", self.y))
                self.scroll_down = bool(cmd.get("down", True))
                self.scroll_at = now
                self.visible = True
                self.target_alpha = 1.0
                self.last_active = now
            elif op == "mark":
                self.mark = {
                    "kind": str(cmd.get("kind", "ring")),
                    "x": float(cmd.get("x", 0)),
                    "y": float(cmd.get("y", 0)),
                    "w": max(12.0, float(cmd.get("w", 40))),
                    "h": max(12.0, float(cmd.get("h", 24))),
                    "label": str(cmd.get("label") or "").strip(),
                    "at": now,
                }
                self.visible = True
                self.target_alpha = 1.0
                self.last_active = now
            elif op == "mode":
                self.bankai = bool(cmd.get("bankai", True))
            elif op == "clear":
                self.mark = None
                self.target_alpha = 0.0
                self.trail.clear()
                if cmd.get("now"):
                    self.alpha = 0.0
                    self.visible = False
            elif op == "quit":
                return False
        return True

    def step(self, dt):
        now = time.monotonic()
        with self.lock:
            # Auto-fade when idle for 8 seconds
            if self.target_alpha > 0 and now - self.last_active > 8.0:
                self.target_alpha = 0.0
                self.mark = None
            if self.move_dur > 0:
                p = min(1.0, (now - self.move_start) / self.move_dur)
                if p < 1.0:
                    # Slight wrist curve using different easing per axis
                    self.x = self.from_x + (self.to_x - self.from_x) * cubic_ease_out(p)
                    self.y = self.from_y + (self.to_y - self.from_y) * quad_ease_out(p)
                    self.trail.append((self.x, self.y, now))
                else:
                    self.x, self.y = self.to_x, self.to_y
            rate = dt * (8.0 if self.target_alpha > self.alpha else 4.5)
            self.alpha += (self.target_alpha - self.alpha) * min(1.0, rate)
            if self.alpha < 0.01 and self.target_alpha == 0.0:
                self.alpha = 0.0
                self.visible = False

def self_test():
    st = PointerState()
    assert st.apply({"op": "mode", "bankai": True})
    assert st.apply({"op": "move", "x": 120, "y": 240, "ms": 200})
    assert st.apply({"op": "mark", "kind": "ring", "x": 100, "y": 220, "w": 40, "h": 40, "label": "Play"})
    assert st.apply({"op": "press"})
    assert st.apply({"op": "scroll", "x": 120, "y": 240, "down": True})
    st.step(0.1)
    assert st.visible and st.mark and st.mark["label"] == "Play"
    assert st.apply({"op": "clear", "now": True})
    assert not st.visible and st.mark is None
    assert not st.apply({"op": "quit"})
    print("SELF-TEST OK")

def run_overlay():
    import gi
    gi.require_version("Gtk", "3.0")
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk, GLib, Gtk
    import cairo

    st = PointerState()

    win = Gtk.Window(type=Gtk.WindowType.POPUP)
    win.set_title("ZANGETSU Pointer")
    win.set_decorated(False)
    win.set_app_paintable(True)
    win.set_accept_focus(False)
    win.set_skip_taskbar_hint(True)
    win.set_skip_pager_hint(True)
    win.set_keep_above(True)

    screen = win.get_screen()
    visual = screen.get_rgba_visual()
    if visual is not None:
        win.set_visual(visual)

    display = Gdk.Display.get_default()
    mon = display.get_primary_monitor() or display.get_monitor(0)
    geo = mon.get_geometry()
    win.move(geo.x, geo.y)
    win.set_default_size(geo.width, geo.height)
    win.resize(geo.width, geo.height)

    area = Gtk.DrawingArea()
    area.set_app_paintable(True)
    win.add(area)

    def make_click_through(_w=None):
        empty = cairo.Region(cairo.RectangleInt(0, 0, 0, 0))
        win.input_shape_combine_region(empty)
        if win.get_window() is not None:
            win.get_window().input_shape_combine_region(empty, 0, 0)
            win.get_window().set_override_redirect(True)

    def draw(_widget, ctx):
        now = time.monotonic()
        ctx.set_operator(cairo.OPERATOR_SOURCE)
        ctx.set_source_rgba(0, 0, 0, 0)
        ctx.paint()
        ctx.set_operator(cairo.OPERATOR_OVER)

        with st.lock:
            alpha = st.alpha
            if alpha <= 0.01 and st.mark is None:
                return False
            x, y = st.x - geo.x, st.y - geo.y
            bankai = st.bankai
            press_age = now - st.press_at
            scroll_age = now - st.scroll_at
            scroll_down = st.scroll_down
            mark = dict(st.mark) if st.mark else None
            trail = list(st.trail)

        accent = (0.937, 0.267, 0.267) if bankai else (0.502, 0.859, 0.929)
        ice = (0.945, 0.965, 0.976)

        # Target mark (ring / box / arrow / underline / spotlight)
        if mark is not None:
            mx, my, mw, mh = mark["x"] - geo.x, mark["y"] - geo.y, mark["w"], mark["h"]
            kind = mark["kind"]
            ma = min(1.0, (now - mark["at"]) * 5.0) * max(0.35, alpha)
            pad = 10.0
            if kind == "spotlight":
                ctx.set_source_rgba(0.03, 0.04, 0.05, 0.45 * ma)
                ctx.rectangle(0, 0, geo.width, geo.height)
                ctx.set_fill_rule(cairo.FILL_RULE_EVEN_ODD)
                ctx.rectangle(mx - pad, my - pad, mw + pad * 2, mh + pad * 2)
                ctx.fill()
                ctx.set_fill_rule(cairo.FILL_RULE_WINDING)
            elif kind == "underline":
                ctx.set_source_rgba(*accent, 0.95 * ma)
                ctx.set_line_width(3.0)
                ctx.move_to(mx - 2, my + mh + 4)
                ctx.line_to(mx + mw + 2, my + mh + 4)
                ctx.stroke()
            elif kind == "ring":
                rx, ry = mw / 2 + pad, mh / 2 + pad
                cx, cy = mx + mw / 2, my + mh / 2
                ctx.save()
                ctx.translate(cx, cy)
                ctx.scale(rx, ry)
                ctx.set_source_rgba(0.02, 0.02, 0.03, 0.65 * ma)
                ctx.set_line_width(5.0 / max(rx, ry))
                ctx.arc(0, 0, 1.0, 0, math.tau)
                ctx.stroke()
                ctx.set_source_rgba(*accent, 0.95 * ma)
                ctx.set_line_width(2.5 / max(rx, ry))
                ctx.arc(0, 0, 1.0, 0, math.tau)
                ctx.stroke()
                ctx.restore()
            elif kind == "arrow":
                tx, ty = mx + mw / 2, my + mh + 8
                ctx.set_line_width(3.0)
                ctx.set_source_rgba(*accent, 0.95 * ma)
                ctx.move_to(tx - 24, ty + 34)
                ctx.line_to(tx, ty)
                ctx.line_to(tx - 12, ty + 5)
                ctx.move_to(tx, ty)
                ctx.line_to(tx + 2, ty + 14)
                ctx.stroke()
            else:  # box
                ctx.set_source_rgba(0.02, 0.02, 0.03, 0.6 * ma)
                ctx.set_line_width(5.0)
                ctx.rectangle(mx - pad, my - pad, mw + pad * 2, mh + pad * 2)
                ctx.stroke()
                ctx.set_source_rgba(*accent, 0.95 * ma)
                ctx.set_line_width(2.2)
                ctx.rectangle(mx - pad, my - pad, mw + pad * 2, mh + pad * 2)
                ctx.stroke()

            label = mark["label"]
            if label:
                ctx.select_font_face("Sans", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
                ctx.set_font_size(13)
                ext = ctx.text_extents(label)
                lx = mx + mw + pad + 12
                if lx + ext.width + 20 > geo.width:
                    lx = max(12, mx - ext.width - 32)
                ly = max(24, my + mh / 2 + 5)
                ctx.set_source_rgba(0.05, 0.06, 0.08, 0.88 * ma)
                ctx.rectangle(lx - 8, ly - 15, ext.width + 16, 22)
                ctx.fill()
                ctx.set_source_rgba(*accent, 0.85 * ma)
                ctx.set_line_width(1.2)
                ctx.rectangle(lx - 8, ly - 15, ext.width + 16, 22)
                ctx.stroke()
                ctx.set_source_rgba(*ice, 0.98 * ma)
                ctx.move_to(lx, ly)
                ctx.show_text(label)

        # Subtle motion trail
        for px, py, pt in trail:
            age = now - pt
            if age > 0.25:
                continue
            ta = (1.0 - age / 0.25) * 0.35 * alpha
            ctx.set_source_rgba(*accent, ta)
            ctx.arc(px - geo.x, py - geo.y, 3.0 * (1.0 - age / 0.25), 0, math.tau)
            ctx.fill()

        # Click shockwave ring
        if 0.0 <= press_age < 0.42:
            p = press_age / 0.42
            r = 6.0 + p * 34.0
            ctx.set_source_rgba(*accent, (1.0 - p) * 0.9)
            ctx.set_line_width((1.0 - p) * 3.5)
            ctx.arc(x, y, r, 0, math.tau)
            ctx.stroke()

        # Scroll chevron feedback
        if 0.0 <= scroll_age < 0.45:
            p = scroll_age / 0.45
            dy = (12.0 + p * 16.0) * (1.0 if scroll_down else -1.0)
            ctx.set_source_rgba(*accent, (1.0 - p) * 0.9)
            ctx.set_line_width(2.2)
            ctx.move_to(x - 8, y + dy - (4 if scroll_down else -4))
            ctx.line_to(x, y + dy)
            ctx.line_to(x + 8, y + dy - (4 if scroll_down else -4))
            ctx.stroke()

        # Miniature Zangetsu / Tensa Zangetsu blade cursor (exact hotspot at tip (0,0)!)
        sc = 0.84 if 0.0 <= press_age < 0.16 else 1.0
        ctx.save()
        ctx.translate(x, y)
        ctx.scale(sc, sc)
        # Blade body
        ctx.new_path()
        ctx.move_to(0, 0)
        ctx.line_to(9, 28)
        ctx.line_to(16, 20)
        ctx.line_to(28, 12)
        ctx.close_path()
        ctx.set_source_rgba(0.05, 0.06, 0.08, 0.94 * alpha)
        ctx.fill_preserve()
        ctx.set_source_rgba(*accent, 0.98 * alpha)
        ctx.set_line_width(1.7)
        ctx.stroke()
        # Specular silver inner edge
        ctx.new_path()
        ctx.move_to(1.5, 1.5)
        ctx.line_to(15, 19)
        ctx.set_source_rgba(*ice, 0.9 * alpha)
        ctx.set_line_width(1.4)
        ctx.stroke()
        # Tiny crossguard bar (Tensa Zangetsu hint in BANKAI)
        if bankai:
            ctx.set_source_rgba(*accent, 0.95 * alpha)
            ctx.set_line_width(2.0)
            ctx.move_to(11, 25)
            ctx.line_to(24, 15)
            ctx.stroke()
        ctx.restore()
        return False

    area.connect("draw", draw)
    win.connect("realize", make_click_through)
    win.connect("map", make_click_through)
    win.show_all()
    make_click_through()

    last = [time.monotonic()]
    def tick():
        now = time.monotonic()
        dt = min(0.05, now - last[0])
        last[0] = now
        st.step(dt)
        area.queue_draw()
        return True

    GLib.timeout_add(16, tick)

    def read_stdin():
        for line in sys.stdin:
            line = line.strip()
            if not line:
                continue
            try:
                cmd = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not st.apply(cmd):
                GLib.idle_add(Gtk.main_quit)
                return
        GLib.idle_add(Gtk.main_quit)

    t = threading.Thread(target=read_stdin, daemon=True)
    t.start()
    Gtk.main()

if __name__ == "__main__":
    if "--self-test" in sys.argv:
        self_test()
    else:
        run_overlay()
