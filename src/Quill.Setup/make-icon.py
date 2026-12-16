"""Draws Quill.ico and QuillLogo.png next to this script. Needs Pillow: pip install pillow."""
import math
from PIL import Image, ImageDraw

S = 1024
def feather(size):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # Rounded tile with a vertical gradient.
    tile = Image.new("RGBA", (S, S))
    top, bottom = (58, 92, 204), (33, 52, 138)
    for y in range(S):
        t = y / (S - 1)
        c = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        ImageDraw.Draw(tile).line([(0, y), (S, y)], fill=c)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([24, 24, S - 24, S - 24], radius=220, fill=255)
    img.paste(tile, (0, 0), mask)

    # Feather: a vane drawn along an axis from bottom-left to top-right.
    ax0, ay0 = 250, 790   # where the vane starts (near the nib)
    ax1, ay1 = 800, 210   # tip
    L = math.hypot(ax1 - ax0, ay1 - ay0)
    ux, uy = (ax1 - ax0) / L, (ay1 - ay0) / L
    nx, ny = -uy, ux
    pts_left, pts_right = [], []
    n = 60
    for i in range(n + 1):
        t = i / n
        # Vane width: grows quickly, then tapers to the tip; the left side is a bit fuller.
        w = math.sin(math.pi * min(1.0, t * 1.05)) ** 0.8
        wl = 175 * w * (1 - 0.15 * t)
        wr = 120 * w
        px, py = ax0 + ux * L * t, ay0 + uy * L * t
        pts_left.append((px + nx * wl, py + ny * wl))
        pts_right.append((px - nx * wr, py - ny * wr))
    vane = pts_left + list(reversed(pts_right))
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    d.polygon(vane, fill=(255, 255, 255, 255))
    # Notches in the vane.
    for t, side in ((0.45, 1), (0.62, -1), (0.33, -1)):
        px, py = ax0 + ux * L * t, ay0 + uy * L * t
        w = 220
        a = (px + nx * w * side - ux * 60, py + ny * w * side - uy * 60)
        b = (px + nx * 70 * side + ux * 10, py + ny * 70 * side + uy * 10)
        d.line([a, b], fill=(0, 0, 0, 0), width=22)
    img.alpha_composite(layer)
    d = ImageDraw.Draw(img)
    # Rachis (shaft) running through the vane and out as the nib.
    sx0, sy0 = 175, 865
    d.line([(sx0, sy0), (ax0 + ux * L * 0.92, ay0 + uy * L * 0.92)], fill=(44, 66, 160, 255), width=22)
    d.line([(sx0, sy0), (ax0 + 10, ay0 - 10)], fill=(255, 255, 255, 255), width=30)
    img = img.resize((size, size), Image.LANCZOS)
    return img

if __name__ == "__main__":
    import os
    here = os.path.dirname(os.path.abspath(__file__))
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    imgs = [feather(s) for s in sizes]
    imgs[-1].save(os.path.join(here, "Quill.ico"), format="ICO", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
    feather(128).save(os.path.join(here, "QuillLogo.png"))
