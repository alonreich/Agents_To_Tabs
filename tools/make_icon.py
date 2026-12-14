"""Generates the original Agents To Tabs icon (multi-size .ico + PNGs).

Design: a rounded indigo-to-violet tile, three browser-style tabs across the top,
and an "agent constellation" (three linked nodes around a glowing core) below.
Rendered at 1024 px and downsampled for crisp small sizes.
Usage: python -I tools/make_icon.py <output_dir>
"""
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

S = 1024


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def gradient(size, top, bottom):
    img = Image.new("RGBA", (size, size))
    d = ImageDraw.Draw(img)
    for y in range(size):
        t = y / (size - 1)
        d.line([(0, y), (size, y)], fill=lerp(top, bottom, t) + (255,))
    return img


def rounded_mask(size, radius, inset=0):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle([inset, inset, size - 1 - inset, size - 1 - inset], radius, fill=255)
    return m


def render(simple=False):
    base = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    tile = gradient(S, (67, 56, 202), (126, 34, 206))  # indigo-700 -> purple-700
    base.paste(tile, (0, 0), rounded_mask(S, 220, 24))
    d = ImageDraw.Draw(base)

    # Tabs strip: three tabs, middle one active (brighter, taller).
    tab_w, tab_h, top = 250, 150, 150
    xs = [118, 387, 656]
    for i, x in enumerate(xs):
        active = i == 1
        fill = (255, 255, 255, 245) if active else (255, 255, 255, 120)
        y0 = top - (30 if active else 0)
        y1 = top + (tab_h if active else 92)
        d.rounded_rectangle([x + 8, y0, x + tab_w - 8, y1], 40, fill=fill)
    # Window body below the tabs (joins only the active tab).
    d.rounded_rectangle([118, top + 120, 906, 880], 60, fill=(255, 255, 255, 245))

    # Agent constellation inside the window body.
    cx, cy = 512, 585
    nodes = [(cx - 200, cy + 120), (cx + 200, cy + 120), (cx, cy - 175)]
    line = (99, 102, 241, 255)
    for nx, ny in nodes:
        d.line([(cx, cy), (nx, ny)], fill=line, width=34 if not simple else 46)
    if not simple:
        for a, b in [(0, 1), (1, 2), (2, 0)]:
            d.line([nodes[a], nodes[b]], fill=(165, 180, 252, 255), width=18)
    r = 62 if not simple else 78
    for nx, ny in nodes:
        d.ellipse([nx - r, ny - r, nx + r, ny + r], fill=(79, 70, 229, 255))
        d.ellipse([nx - r // 2.4, ny - r // 2.4, nx + r // 2.4, ny + r // 2.4], fill=(224, 231, 255, 255))

    # Glowing core: a four-point spark (the "AI" mark).
    glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(glow).ellipse([cx - 150, cy - 150, cx + 150, cy + 150], fill=(192, 132, 252, 170))
    glow = glow.filter(ImageFilter.GaussianBlur(40))
    base = Image.alpha_composite(base, glow)
    d = ImageDraw.Draw(base)
    R, rr = (118, 34) if not simple else (140, 44)
    pts = []
    for k in range(8):
        ang = math.pi / 2 + k * math.pi / 4
        rad = R if k % 2 == 0 else rr
        pts.append((cx + rad * math.cos(ang), cy - rad * math.sin(ang)))
    d.polygon(pts, fill=(147, 51, 234, 255))
    inner = [(cx + (p[0] - cx) * 0.55, cy + (p[1] - cy) * 0.55) for p in pts]
    d.polygon(inner, fill=(250, 245, 255, 255))
    return base


def main():
    out = Path(sys.argv[1] if len(sys.argv) > 1 else "assets")
    out.mkdir(parents=True, exist_ok=True)
    big = render()
    small = render(simple=True)
    big.resize((512, 512), Image.LANCZOS).save(out / "agentstotabs-512.png")
    big.resize((256, 256), Image.LANCZOS).save(out / "agentstotabs-256.png")
    big.resize((64, 64), Image.LANCZOS).save(out / "agentstotabs-64.png")
    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    frames = [(small if s <= 32 else big).resize((s, s), Image.LANCZOS) for s in sizes]
    frames[-1].save(out / "agentstotabs.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    print("icon written to", out)


if __name__ == "__main__":
    main()
