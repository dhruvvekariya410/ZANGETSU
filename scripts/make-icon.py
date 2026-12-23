#!/usr/bin/env python3
"""Generates assets/zangetsu.png (256x256) using only Python stdlib."""
import math, os, struct, zlib

W = H = 256
out_path = os.path.join(os.path.dirname(__file__), "..", "assets", "zangetsu.png")

def clamp(v, lo=0.0, hi=1.0):
    return lo if v < lo else hi if v > hi else v

rows = []
for y in range(H):
    row = bytearray()
    for x in range(W):
        # Normalized coords [-1, 1]
        nx = (x - W / 2) / (W / 2)
        ny = (y - H / 2) / (H / 2)
        r = math.hypot(nx, ny)

        # Rounded-square obsidian background
        sq = max(abs(nx), abs(ny))
        corner = math.hypot(max(abs(nx) - 0.72, 0.0), max(abs(ny) - 0.72, 0.0))
        inside = sq <= 0.96 and corner <= 0.24
        if not inside:
            row.extend((0, 0, 0, 0))
            continue

        # Base gradient + subtle cyan/crimson diagonal aura
        bg_r = 10 + 18 * clamp(1 - r)
        bg_g = 13 + 22 * clamp(1 - r)
        bg_b = 18 + 30 * clamp(1 - r)

        # Subtle crimson aura in lower-left, cyan in upper-right
        aura_c = clamp(1 - math.hypot(nx - 0.35, ny + 0.35) * 1.1)
        aura_r = clamp(1 - math.hypot(nx + 0.38, ny - 0.38) * 1.2)
        bg_r += aura_r * 52 + aura_c * 14
        bg_g += aura_r * 8 + aura_c * 52
        bg_b += aura_r * 12 + aura_c * 68

        # Border rim
        edge_d = min(0.96 - sq, 0.24 - corner)
        if edge_d < 0.03:
            bg_r += 42; bg_g += 72; bg_b += 86

        # Diagonal Zangetsu Shikai silhouette (rotated -42 deg)
        ca, sa = math.cos(0.73), math.sin(0.73)
        sx = nx * ca - ny * sa
        sy = nx * sa + ny * ca

        on_sword = False
        sr = sg = sb = 0.0
        # Cloth-wrapped tang (left)
        if -0.78 <= sx <= -0.32 and abs(sy) <= 0.065:
            on_sword = True
            stripe = ((sx * 28 + sy * 8) % 1.0)
            if stripe < 0.62:
                sr, sg, sb = 228, 236, 244
            else:
                sr, sg, sb = 148, 162, 176
        # Oversized cleaver blade (right) — straight razor tip taper
        elif -0.32 < sx <= 0.80:
            t = (sx + 0.32) / 1.12
            top_y = -0.075 - t * 0.065
            if t <= 0.72:
                bot_y = 0.08 + math.sin((t / 0.72) * (math.pi * 0.5)) * 0.14
            else:
                k = (t - 0.72) / 0.28
                bot_y = 0.22 * (1 - k) + top_y * k
            if top_y <= sy <= bot_y:
                on_sword = True
                split = top_y + (bot_y - top_y) * 0.54
                if sy < split:
                    # Blackened iron spine
                    st = (sy - top_y) / max(0.01, split - top_y)
                    sr, sg, sb = 22 + st * 14, 27 + st * 16, 34 + st * 20
                else:
                    # Silver mirror cutting edge
                    et = (sy - split) / max(0.01, bot_y - split)
                    sr = 155 + et * 96
                    sg = 180 + et * 72
                    sb = 200 + et * 54

        if not on_sword:
            # Thin crimson Bankai slash accent behind the sword
            sd = abs(ny + nx * 0.55 - 0.04)
            if sd < 0.018 and abs(nx) < 0.74:
                glow = (1 - sd / 0.018) * 0.72
                bg_r = bg_r * (1 - glow) + 239 * glow
                bg_g = bg_g * (1 - glow) + 68 * glow
                bg_b = bg_b * (1 - glow) + 68 * glow
        else:
            bg_r, bg_g, bg_b = sr, sg, sb

        row.extend((int(clamp(bg_r, 0, 255)), int(clamp(bg_g, 0, 255)), int(clamp(bg_b, 0, 255)), 255))
    rows.append(b"\x00" + bytes(row))

def chunk(tag, data):
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

png = b"\x89PNG\r\n\x1a\n"
png += chunk(b"IHDR", struct.pack(">IIBBBBB", W, H, 8, 6, 0, 0, 0))
png += chunk(b"IDAT", zlib.compress(b"".join(rows), 9))
png += chunk(b"IEND", b"")

os.makedirs(os.path.dirname(out_path), exist_ok=True)
with open(out_path, "wb") as f:
    f.write(png)
print(f"Wrote {out_path} ({len(png)} bytes)")
